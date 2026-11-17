using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Providers;
using Interface.Persistence;
using Interface.Providers;

namespace UseCases.Esports;

/// <summary>
/// Sincroniza el catálogo de League of Legends contra PandaScore con una única llamada delta global
/// para todo el videojuego (SPEC-028 §5). Patrón tomado de <c>UseCases/Espn/EspnSyncService.cs</c>:
/// resolución de liga, temporada y etapa por repositorio, upsert de equipos y partidos, y un solo
/// <see cref="IUnitOfWork.Save"/> al cierre del ciclo.
/// </summary>
public class ProviderSyncService : IProviderSyncService
{
    /// <summary>Identificador del proveedor en <see cref="ProviderSyncState"/> y en <see cref="League.Provider"/>.</summary>
    public const string Provider = ProviderCodes.PandaScore;

    /// <summary>Prefijo de los identificadores del proveedor (el índice de <c>EspnGameId</c> es global).</summary>
    private const string ProviderIdPrefix = "ps:";

    /// <summary>Traslape aplicado al corte para no perder modificaciones concurrentes (plan.md §2.4).</summary>
    private static readonly TimeSpan CutoffOverlap = TimeSpan.FromMinutes(2);

    /// <summary>Estado inicial de una jornada derivada; otro proceso la publica y bloquea (spec §3.2).</summary>
    private const string DraftStatus = "DRAFT";

    /// <summary>Único estado que publica ganador y marcador final.</summary>
    private const string FinishedStatusState = "post";

    /// <summary>Tamaño máximo de <see cref="ProviderSyncState.LastError"/>.</summary>
    private const int MaxErrorLength = 500;

    /// <summary>
    /// Serializa las sincronizaciones del mismo proceso: el worker y <c>POST run</c> pueden coincidir y
    /// duplicarían llamadas al proveedor y escrituras. El candado es estático porque cada petición crea
    /// una instancia distinta del servicio.
    /// </summary>
    private static readonly SemaphoreSlim SyncGate = new(1, 1);

    private readonly IUnitOfWork _unitOfWork;
    private readonly IEsportsProviderClient _client;
    private readonly ILolStageClassifier _classifier;
    private readonly ILolWeekBuilder _weekBuilder;
    private readonly IProviderStatusMapper _statusMapper;
    private readonly IAppLogger<ProviderSyncService> _logger;

    public ProviderSyncService(
        IUnitOfWork unitOfWork,
        IEsportsProviderClient client,
        ILolStageClassifier classifier,
        ILolWeekBuilder weekBuilder,
        IProviderStatusMapper statusMapper,
        IAppLogger<ProviderSyncService> logger)
    {
        _unitOfWork = unitOfWork;
        _client = client;
        _classifier = classifier;
        _weekBuilder = weekBuilder;
        _statusMapper = statusMapper;
        _logger = logger;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // DELTA GLOBAL
    // ═══════════════════════════════════════════════════════════════════════════

    public async Task<ProviderSyncResultDto> SyncDeltaAsync(CancellationToken ct = default)
    {
        // Dos sincronizaciones simultáneas (worker y POST run) se serializan: la segunda espera aquí.
        await SyncGate.WaitAsync(ct);
        try
        {
            return await SyncDeltaCoreAsync(ct);
        }
        finally
        {
            SyncGate.Release();
        }
    }

    private async Task<ProviderSyncResultDto> SyncDeltaCoreAsync(CancellationToken ct)
    {
        var state = await _unitOfWork.ProviderSyncStates.GetAsync(Provider);
        if (state is null)
        {
            state = new ProviderSyncState
            {
                Provider = Provider,
                Active = true,
                Created = DateTime.UtcNow
            };
            await _unitOfWork.ProviderSyncStates.InsertAsync(state);
        }

        var until = DateTime.UtcNow;
        var since = state.LastModifiedCutoffUtc ?? until.AddDays(-2);
        var requestsBefore = _client.RequestsUsed;
        var accumulator = new SyncAccumulator();

        try
        {
            var delta = await _client.GetModifiedMatchesAsync(since, until, ct);

            _logger.LogInformation(
                "[PandaScore] Delta {0:o} → {1:o}: {2} partidos modificados. Cuota restante: {3}.",
                since, until, delta.Count, _client.RateLimitRemaining);

            await CollectTouchedTournamentsAsync(delta, accumulator, ct);

            // Una sola pasada por torneo: el delta puede traer decenas de partidos del mismo torneo.
            foreach (var tournament in accumulator.TouchedTournaments.Values)
            {
                await SyncTournamentAsync(tournament, accumulator, ct);
            }

            // La temporada vigente de cada liga tocada por el delta se recalcula una sola vez por ciclo
            // (el descubrimiento ya la refrescó si la serie era nueva). Sin esto, las quinielas nuevas
            // seguirían atadas a la primera serie que quedó vigente (SPEC-020/SPEC-026).
            foreach (var league in accumulator.Leagues.Values)
            {
                if (league is null) continue;

                await RefreshCurrentSeasonAsync(league, accumulator);
            }

            var maxModified = delta.Count > 0 ? delta.Max(m => m.ModifiedAtUtc) : until;
            AdvanceCutoff(state, maxModified - CutoffOverlap);
            state.LastRunUtc = DateTime.UtcNow;
            state.LastError = null;
        }
        catch (Exception ex)
        {
            // El corte no avanza: el siguiente ciclo reintenta exactamente el mismo rango.
            _logger.LogError("[PandaScore] Error al sincronizar el delta: {0}", ex.Message);
            state.LastError = Truncate(ex.Message, MaxErrorLength);
            await _unitOfWork.ProviderSyncStates.UpdateAsync(state);
            await _unitOfWork.Save(ct);
            throw;
        }

        await _unitOfWork.ProviderSyncStates.UpdateAsync(state);
        await _unitOfWork.Save(ct);

        accumulator.ProviderRequestsUsed = _client.RequestsUsed - requestsBefore;

        return new ProviderSyncResultDto(
            accumulator.MatchesProcessed,
            accumulator.MatchesCreated,
            accumulator.MatchesUpdated,
            accumulator.StagesCreated,
            accumulator.WeeksCreated,
            accumulator.TeamsCreated,
            accumulator.SkippedUnknownLeague,
            state.LastModifiedCutoffUtc,
            accumulator.ProviderRequestsUsed);
    }

    /// <summary>
    /// Resuelve la liga y la temporada de cada partido del delta y agrupa los torneos tocados.
    /// Los partidos de ligas sin fila se omiten y se cuentan en <see cref="ProviderSyncResultDto.SkippedUnknownLeague"/>
    /// (plan.md §2.4); los de series sin registrar se omiten sin lanzar.
    /// </summary>
    private async Task CollectTouchedTournamentsAsync(
        IReadOnlyList<ProviderMatchDto> delta, SyncAccumulator accumulator, CancellationToken ct)
    {
        var discoverAttempted = false;

        foreach (var leagueGroup in delta.GroupBy(m => m.LeagueId))
        {
            var league = await GetLeagueAsync(leagueGroup.Key, accumulator);
            if (league is null)
            {
                accumulator.SkippedUnknownLeague += leagueGroup.Count();
                _logger.LogWarning(
                    "[PandaScore] Se omiten {0} partidos: liga de proveedor no habilitada ({1}).",
                    leagueGroup.Count(), leagueGroup.Key);
                continue;
            }

            foreach (var serieGroup in leagueGroup.GroupBy(m => m.SerieId))
            {
                var season = await _unitOfWork.Seasons.GetByProviderSerieIdAsync(league.Id, serieGroup.Key);

                if (season is null && !discoverAttempted)
                {
                    // Una sola pasada de descubrimiento por ciclo, nunca una por serie. Se usa la versión
                    // interna: el delta ya tiene el candado y esperar aquí se bloquearía a sí mismo.
                    discoverAttempted = true;
                    await DiscoverNewSeriesCoreAsync(accumulator, ct);
                    season = await _unitOfWork.Seasons.GetByProviderSerieIdAsync(league.Id, serieGroup.Key);
                }

                // Se cuentan los recibidos aunque no se puedan guardar (paso 4 del algoritmo).
                accumulator.MatchesProcessed += serieGroup.Count();

                if (season is null)
                {
                    _logger.LogWarning(
                        "[PandaScore] Se omiten {0} partidos: la serie {1} no está registrada en la liga '{2}'.",
                        serieGroup.Count(), serieGroup.Key, league.Name);
                    continue;
                }

                if (accumulator.DiscoveredSerieIds.Contains(serieGroup.Key))
                {
                    // La serie se acaba de descubrir y ya persistió sus etapas, jornadas y partidos:
                    // volver a sincronizarla repetiría las mismas llamadas y escrituras del ciclo.
                    continue;
                }

                foreach (var providerMatch in serieGroup)
                {
                    accumulator.TouchedTournaments[providerMatch.TournamentId] =
                        new TouchedTournament(providerMatch.TournamentId, league, season, serieGroup.Key);
                }
            }
        }
    }

    private async Task SyncTournamentAsync(TouchedTournament context, SyncAccumulator accumulator, CancellationToken ct)
    {
        var (name, hasBracket) = await GetTournamentMetadataAsync(context.SerieId, context.TournamentId, accumulator, ct);

        // Los partidos del torneo se piden una sola vez y alimentan al clasificador y a las jornadas.
        var allMatches = await _client.GetTournamentMatchesAsync(context.TournamentId, ct);

        var stages = await GetSeasonStagesAsync(context.Season, accumulator);
        var stage = stages.FirstOrDefault(s => s.ProviderTournamentId == context.TournamentId);
        if (stage is null)
        {
            stage = await UpsertStageAsync(context.Season, stages, context.TournamentId, name, hasBracket, allMatches, accumulator);
        }

        var bracket = stage.HasBracket ? await _client.GetBracketAsync(context.TournamentId, ct) : null;

        await RefreshStageDatesAsync(stage, stages, allMatches);

        await PersistStageAsync(context.League, context.Season, stage, allMatches, bracket, accumulator, ct);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // ETAPAS
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Crea la etapa del torneo y reordena las etapas de la temporada por la fecha de su primer partido
    /// (el <c>begin_at</c> del torneo no sirve: el Playoffs de LEC lo comparte con la serie).
    /// </summary>
    private async Task<CompetitionStage> UpsertStageAsync(
        Season season,
        List<CompetitionStage> seasonStages,
        long tournamentId,
        string name,
        bool hasBracket,
        IReadOnlyList<ProviderMatchDto> allMatches,
        SyncAccumulator accumulator)
    {
        var scheduled = allMatches
            .Where(m => m.ScheduledAtUtc.HasValue)
            .Select(m => m.ScheduledAtUtc!.Value)
            .ToList();

        DateTime? firstMatchUtc = scheduled.Count > 0 ? scheduled.Min() : null;
        DateTime? lastMatchUtc = scheduled.Count > 0 ? scheduled.Max() : null;

        var stage = new CompetitionStage
        {
            SeasonId = season.Id,
            ProviderTournamentId = tournamentId,
            Name = name,
            HasBracket = hasBracket,
            Kind = _classifier.Classify(name, hasBracket, allMatches),
            FirstMatchUtc = firstMatchUtc,
            LastMatchUtc = lastMatchUtc,
            Active = true,
            Created = DateTime.UtcNow
        };

        await _unitOfWork.Stages.InsertAsync(stage);
        accumulator.StagesCreated++;

        seasonStages.Add(stage);
        await ReorderStagesAsync(seasonStages);

        return stage;
    }

    /// <summary>
    /// Recalcula los extremos de una etapa existente en cada sincronización: una reprogramación en el
    /// proveedor puede moverlos. Solo se actualiza la etapa si cambiaron y, si cambia el primer partido,
    /// se reordena la temporada (el orden es cronológico y no debe quedarse obsoleto).
    /// </summary>
    private async Task RefreshStageDatesAsync(
        CompetitionStage stage,
        List<CompetitionStage> seasonStages,
        IReadOnlyList<ProviderMatchDto> allMatches)
    {
        var scheduled = allMatches
            .Where(m => m.ScheduledAtUtc.HasValue)
            .Select(m => m.ScheduledAtUtc!.Value)
            .ToList();

        DateTime? firstMatchUtc = scheduled.Count > 0 ? scheduled.Min() : null;
        DateTime? lastMatchUtc = scheduled.Count > 0 ? scheduled.Max() : null;

        if (stage.FirstMatchUtc == firstMatchUtc && stage.LastMatchUtc == lastMatchUtc) return;

        var firstMatchChanged = stage.FirstMatchUtc != firstMatchUtc;
        stage.FirstMatchUtc = firstMatchUtc;
        stage.LastMatchUtc = lastMatchUtc;

        await _unitOfWork.Stages.UpdateAsync(stage);

        if (firstMatchChanged) await ReorderStagesAsync(seasonStages);
    }

    private async Task ReorderStagesAsync(List<CompetitionStage> seasonStages)
    {
        var ordered = seasonStages
            .OrderBy(s => s.FirstMatchUtc ?? DateTime.MaxValue)
            .ThenBy(s => s.ProviderTournamentId)
            .ToList();

        for (var index = 0; index < ordered.Count; index++)
        {
            var expected = index + 1;
            if (ordered[index].Order == expected) continue;

            ordered[index].Order = expected;
            await _unitOfWork.Stages.UpdateAsync(ordered[index]);
        }
    }

    private async Task<(string Name, bool HasBracket)> GetTournamentMetadataAsync(
        long serieId, long tournamentId, SyncAccumulator accumulator, CancellationToken ct)
    {
        if (!accumulator.TournamentsBySerie.TryGetValue(serieId, out var tournaments))
        {
            // Una llamada por serie y ciclo (spec §5).
            tournaments = await _client.GetSerieTournamentsAsync(serieId, ct);
            accumulator.TournamentsBySerie[serieId] = tournaments;
        }

        var tournament = tournaments.FirstOrDefault(t => t.Id == tournamentId);
        if (tournament is null)
        {
            _logger.LogWarning(
                "[PandaScore] El torneo {0} no aparece en la serie {1}; se usa un nombre genérico y sin llave.",
                tournamentId, serieId);
            return ($"Torneo {tournamentId}", false);
        }

        return (tournament.Name, tournament.HasBracket);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // JORNADAS Y PARTIDOS
    // ═══════════════════════════════════════════════════════════════════════════

    private async Task PersistStageAsync(
        League league,
        Season season,
        CompetitionStage stage,
        IReadOnlyList<ProviderMatchDto> allMatches,
        IReadOnlyList<ProviderMatchDto>? bracket,
        SyncAccumulator accumulator,
        CancellationToken ct)
    {
        var plans = _weekBuilder.Build(stage.Kind, allMatches, bracket);

        // Solo los partidos con los dos equipos confirmados generan equipos y partidos (R4 del spec).
        var playableMatches = allMatches.Where(m => m.Opponents.Count == 2).ToList();
        foreach (var providerMatch in playableMatches)
        {
            foreach (var opponent in providerMatch.Opponents)
            {
                await EnsureTeamAsync(league, opponent, accumulator, ct);
            }
        }

        var existingWeeks = await GetSeasonWeeksAsync(season, accumulator);
        var planWeeks = new List<(WeekPlan Plan, Week Week)>();

        var matchById = allMatches
            .GroupBy(m => m.Id)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var plan in plans)
        {
            // Una jornada sin ningún partido jugable y con fecha no se crea ni se actualiza: quedaría
            // vacía en el calendario y bloquearía la publicación de su etapa.
            var hasPlayableMatch = plan.MatchIds.Any(matchId =>
                matchById.TryGetValue(matchId, out var plannedMatch)
                && plannedMatch.Opponents.Count == 2
                && plannedMatch.ScheduledAtUtc.HasValue);

            if (!hasPlayableMatch) continue;

            var week = existingWeeks.FirstOrDefault(w =>
                w.StageId == stage.Id && string.Equals(w.Label, plan.Label, StringComparison.Ordinal));

            if (week is null)
            {
                // WeekNumber se asigna una sola vez, al crear la jornada: máximo + 1, nunca se renumera
                // (hay pronósticos colgando de la jornada).
                var nextNumber = existingWeeks.Count > 0 ? existingWeeks.Max(w => w.WeekNumber) + 1 : 1;

                week = new Week
                {
                    SeasonId = season.Id,
                    WeekNumber = nextNumber,
                    Name = plan.Label,
                    Label = plan.Label,
                    StageId = stage.Id,
                    Status = DraftStatus,
                    StartDate = plan.StartUtc,
                    EndDate = plan.EndUtc,
                    Active = true,
                    Created = DateTime.UtcNow
                };

                await _unitOfWork.Weeks.InsertAsync(week);
                existingWeeks.Add(week);
                accumulator.WeeksCreated++;
            }
            else if (week.StartDate != plan.StartUtc || week.EndDate != plan.EndUtc)
            {
                week.StartDate = plan.StartUtc;
                week.EndDate = plan.EndUtc;
                await _unitOfWork.Weeks.UpdateAsync(week);
            }

            planWeeks.Add((plan, week));
        }

        var candidateIds = planWeeks.SelectMany(p => p.Plan.MatchIds).Distinct().ToList();
        var existingByGameId = new Dictionary<string, Match>(StringComparer.Ordinal);

        if (candidateIds.Count > 0)
        {
            // Una sola consulta de partidos por etapa.
            var existingMatches = await _unitOfWork.Matches.GetByEspnGameIdsAsync(candidateIds.Select(ToProviderGameId));
            foreach (var existing in existingMatches)
            {
                existingByGameId[existing.EspnGameId] = existing;
            }
        }

        var now = DateTime.UtcNow;

        foreach (var (plan, week) in planWeeks)
        {
            foreach (var providerMatchId in plan.MatchIds)
            {
                if (!matchById.TryGetValue(providerMatchId, out var providerMatch)) continue;
                if (providerMatch.Opponents.Count != 2) continue;
                if (providerMatch.ScheduledAtUtc is null) continue;

                await UpsertMatchAsync(league, week, providerMatch, existingByGameId, accumulator, now, ct);
            }
        }

        // El bloqueo de la jornada se decide por el primer partido y debe reflejar reprogramaciones
        // (plan.md §7). Se tienen en cuenta todos los partidos que realmente pertenecen a la jornada:
        // los que ya tenía (Week.Matches) y los del plan, con la fecha recién leída del proveedor.
        // El estado de la jornada no se toca: lo gestiona el proceso de publicación.
        foreach (var (plan, week) in planWeeks)
        {
            var gameDates = week.Matches
                .Where(m => m.Active)
                .Select(m => existingByGameId.TryGetValue(m.EspnGameId, out var loaded) ? loaded.DateUtc : m.DateUtc)
                .ToList();

            gameDates.AddRange(plan.MatchIds
                .Select(id => matchById.TryGetValue(id, out var providerMatch) ? providerMatch : null)
                .Where(m => m is not null && m.Opponents.Count == 2 && m.ScheduledAtUtc.HasValue)
                .Select(m => m!.ScheduledAtUtc!.Value));

            if (gameDates.Count == 0) continue;

            var firstGameUtc = gameDates.Min();
            if (week.FirstGameUtc == firstGameUtc) continue;

            week.FirstGameUtc = firstGameUtc;
            await _unitOfWork.Weeks.UpdateAsync(week);
        }
    }

    private async Task UpsertMatchAsync(
        League league,
        Week week,
        ProviderMatchDto providerMatch,
        IDictionary<string, Match> existingByGameId,
        SyncAccumulator accumulator,
        DateTime now,
        CancellationToken ct)
    {
        var home = providerMatch.Opponents[0];
        var away = providerMatch.Opponents[1];

        var homeTeam = await EnsureTeamAsync(league, home, accumulator, ct);
        var awayTeam = await EnsureTeamAsync(league, away, accumulator, ct);

        var statusState = _statusMapper.ToStatusState(providerMatch.Status);
        var homeScore = ResolveScore(providerMatch, home.TeamId);
        var awayScore = ResolveScore(providerMatch, away.TeamId);
        var bestOf = Math.Max(1, providerMatch.NumberOfGames);
        var winnerAbbr = ResolveWinnerAbbr(providerMatch, statusState, home, away);

        // Un partido terminado con ganador pero sin `results` (walkover, abandono) llegaría 0-0 y el motor
        // de puntuación lo trataría como empatado ("Somnífero"). Se reconstruye el marcador mínimo que
        // gana la serie; un partido sin ganador reconocido conserva 0-0.
        var winnerTeamId = ResolveWinnerTeamId(providerMatch, statusState, home, away);
        if (winnerTeamId is not null && homeScore == 0 && awayScore == 0)
        {
            var winnerGames = bestOf / 2 + 1;
            if (winnerTeamId == home.TeamId) homeScore = winnerGames;
            else awayScore = winnerGames;

            _logger.LogWarning(
                "[PandaScore] El partido {0} terminó con ganador pero sin marcador; marcador reconstruido {1}-{2}.",
                providerMatch.Id, homeScore, awayScore);
        }

        var scheduledAt = providerMatch.ScheduledAtUtc!.Value;
        var gameId = ToProviderGameId(providerMatch.Id);

        if (!existingByGameId.TryGetValue(gameId, out var existing))
        {
            var match = new Match
            {
                WeekId = week.Id,
                EspnGameId = gameId,
                DateUtc = scheduledAt,
                HomeTeamId = homeTeam.Id,
                AwayTeamId = awayTeam.Id,
                StatusState = statusState,
                HomeScore = homeScore,
                AwayScore = awayScore,
                BestOf = bestOf,
                WinnerAbbr = winnerAbbr,
                // En League of Legends no hay sorpresas por sembrado: el marcador es de juegos ganados.
                IsUpset = false,
                LastSyncUtc = now,
                Active = true,
                Created = now
            };

            await _unitOfWork.Matches.InsertAsync(match);
            existingByGameId[gameId] = match;
            accumulator.MatchesCreated++;
            return;
        }

        // Un partido existente conserva siempre su jornada y sus equipos: moverlo de jornada dejaría
        // sus pronósticos colgados de otra. Solo se refresca lo que reporta el proveedor.
        existing.DateUtc = scheduledAt;
        existing.StatusState = statusState;
        existing.HomeScore = homeScore;
        existing.AwayScore = awayScore;
        existing.BestOf = bestOf;
        existing.WinnerAbbr = winnerAbbr;
        existing.Active = true;
        existing.LastSyncUtc = now;
        await _unitOfWork.Matches.UpdateAsync(existing);
        accumulator.MatchesUpdated++;
    }

    private async Task<Team> EnsureTeamAsync(
        League league, ProviderOpponentDto opponent, SyncAccumulator accumulator, CancellationToken ct)
    {
        var espnTeamId = ToProviderGameId(opponent.TeamId);
        var cacheKey = (league.Id, espnTeamId);

        if (accumulator.Teams.TryGetValue(cacheKey, out var cached)) return cached;

        var team = await _unitOfWork.Teams.GetByEspnTeamIdAsync(league.Id, espnTeamId);
        if (team is null)
        {
            team = new Team
            {
                LeagueId = league.Id,
                EspnTeamId = espnTeamId,
                Name = opponent.Name,
                Abbreviation = opponent.Acronym,
                DisplayName = opponent.Name,
                LogoUrl = opponent.ImageUrl,
                Active = true,
                Created = DateTime.UtcNow
            };

            await _unitOfWork.Teams.InsertAsync(team);
            accumulator.TeamsCreated++;
        }

        accumulator.Teams[cacheKey] = team;
        return team;
    }

    private static int ResolveScore(ProviderMatchDto providerMatch, long teamId) =>
        providerMatch.Results.FirstOrDefault(r => r.TeamId == teamId)?.Score ?? 0;

    /// <summary>
    /// Ganador reconocido del partido ya terminado (siempre uno de sus dos oponentes); <c>null</c> en
    /// cualquier otro caso. No registra advertencias: de eso se encarga <see cref="ResolveWinnerAbbr"/>.
    /// </summary>
    private static long? ResolveWinnerTeamId(
        ProviderMatchDto providerMatch,
        string statusState,
        ProviderOpponentDto home,
        ProviderOpponentDto away)
    {
        if (statusState != FinishedStatusState) return null;
        if (providerMatch.WinnerTeamId == home.TeamId) return home.TeamId;
        if (providerMatch.WinnerTeamId == away.TeamId) return away.TeamId;

        return null;
    }

    private string? ResolveWinnerAbbr(
        ProviderMatchDto providerMatch,
        string statusState,
        ProviderOpponentDto home,
        ProviderOpponentDto away)
    {
        if (statusState != FinishedStatusState) return null;

        if (providerMatch.WinnerTeamId is null)
        {
            // Forfeit sin ganador: el contrato deja WinnerAbbr nulo y pide advertencia (plan.md §2.4).
            _logger.LogWarning(
                "[PandaScore] El partido {0} terminó sin ganador; WinnerAbbr queda nulo.", providerMatch.Id);
            return null;
        }

        if (providerMatch.WinnerTeamId == home.TeamId) return home.Acronym;
        if (providerMatch.WinnerTeamId == away.TeamId) return away.Acronym;

        _logger.LogWarning(
            "[PandaScore] El ganador {0} del partido {1} no es ninguno de sus dos oponentes.",
            providerMatch.WinnerTeamId, providerMatch.Id);
        return null;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // ALTA DE SERIES NUEVAS (DIARIA)
    // ═══════════════════════════════════════════════════════════════════════════

    public async Task<int> DiscoverNewSeriesAsync(CancellationToken ct = default)
    {
        // Mismo candado que el delta: el worker puede lanzar el descubrimiento mientras corre un POST run.
        await SyncGate.WaitAsync(ct);
        try
        {
            return await DiscoverNewSeriesCoreAsync(null, ct);
        }
        finally
        {
            SyncGate.Release();
        }
    }

    /// <summary>
    /// Descubrimiento de series con el acumulador del ciclo: las series creadas aquí se anotan para que
    /// el delta no las vuelva a sincronizar en la misma pasada. Sin candado: lo toma el llamador público
    /// y la llamada interna del delta ya lo tiene.
    /// </summary>
    private async Task<int> DiscoverNewSeriesCoreAsync(SyncAccumulator? cycleAccumulator, CancellationToken ct)
    {
        var createdSeasons = 0;
        var utcNow = DateTime.UtcNow;
        var accumulator = cycleAccumulator ?? new SyncAccumulator();

        // CONTRACT_MISMATCH: no hay método dedicado para listar ligas de un proveedor;
        // se filtran en memoria las ligas activas que ya devuelve el repositorio.
        var leagues = (await _unitOfWork.Leagues.GetActiveLeaguesWithSportAsync())
            .Where(l => string.Equals(l.Provider, Provider, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var league in leagues)
        {
            if (league.ProviderLeagueId is null) continue;

            var series = await _client.GetLeagueSeriesAsync(league.ProviderLeagueId.Value, ct);

            foreach (var serie in series)
            {
                // Series cerradas hace más de 3 días o que arrancan en más de 60 días no interesan (spec §5).
                var isCandidate =
                    (serie.EndAtUtc is null || serie.EndAtUtc >= utcNow.AddDays(-3)) &&
                    (serie.BeginAtUtc is null || serie.BeginAtUtc <= utcNow.AddDays(60));

                if (!isCandidate) continue;

                if (await _unitOfWork.Seasons.GetByProviderSerieIdAsync(league.Id, serie.Id) is not null) continue;

                await DiscoverSerieAsync(league, serie, utcNow, accumulator, ct);
                createdSeasons++;
            }
        }

        // La temporada vigente de cada liga de proveedor se decide aquí, una sola vez por liga y ciclo,
        // y ya con las series nuevas registradas: de ella cuelgan las quinielas nuevas.
        foreach (var league in leagues)
        {
            await RefreshCurrentSeasonAsync(league, accumulator);
        }

        await _unitOfWork.Save(ct);
        return createdSeasons;
    }

    private async Task DiscoverSerieAsync(
        League league,
        ProviderSerieDto serie,
        DateTime utcNow,
        SyncAccumulator? cycleAccumulator,
        CancellationToken ct)
    {
        var accumulator = new SyncAccumulator();

        var tournaments = await _client.GetSerieTournamentsAsync(serie.Id, ct);
        accumulator.TournamentsBySerie[serie.Id] = tournaments;

        var matchesByTournament = new List<(ProviderTournamentDto Tournament, IReadOnlyList<ProviderMatchDto> Matches)>();
        foreach (var tournament in tournaments)
        {
            var matches = await _client.GetTournamentMatchesAsync(tournament.Id, ct);
            matchesByTournament.Add((tournament, matches));
        }

        var scheduled = matchesByTournament
            .SelectMany(t => t.Matches)
            .Where(m => m.ScheduledAtUtc.HasValue)
            .Select(m => m.ScheduledAtUtc!.Value)
            .ToList();

        DateTime? firstMatchUtc = scheduled.Count > 0 ? scheduled.Min() : null;
        DateTime? lastMatchUtc = scheduled.Count > 0 ? scheduled.Max() : null;

        var season = new Season
        {
            LeagueId = league.Id,
            ProviderSerieId = serie.Id,
            Year = serie.Year ?? (serie.BeginAtUtc ?? utcNow).Year,
            SeasonType = 1,
            Name = $"{league.Name} {serie.FullName}",
            StartDate = serie.BeginAtUtc ?? firstMatchUtc,
            EndDate = serie.EndAtUtc ?? lastMatchUtc,
            // El refresco de la temporada vigente decide después; aquí la serie nace sin ese papel
            // (antes bastaba con "no haber ninguna vigente" y la primera serie se quedaba para siempre).
            IsCurrent = false,
            Active = true,
            Created = utcNow
        };

        await _unitOfWork.Seasons.InsertAsync(season);

        var stages = new List<CompetitionStage>();
        accumulator.StagesBySeason[season.Id] = stages;

        foreach (var (tournament, matches) in matchesByTournament)
        {
            var stage = await UpsertStageAsync(
                season, stages, tournament.Id, tournament.Name, tournament.HasBracket, matches, accumulator);

            var bracket = stage.HasBracket ? await _client.GetBracketAsync(tournament.Id, ct) : null;
            await PersistStageAsync(league, season, stage, matches, bracket, accumulator, ct);
        }

        // La serie queda anotada solo cuando todas sus etapas y jornadas se persistieron.
        cycleAccumulator?.DiscoveredSerieIds.Add(serie.Id);
    }

    /// <summary>
    /// Recalcula la temporada vigente de una liga de proveedor: la que está en curso, o la próxima por
    /// empezar y, en último caso, la terminada más recientemente. Solo escribe las que cambian y nunca
    /// toca las temporadas sin <see cref="Season.ProviderSerieId"/> (las crea un administrador).
    /// Un solo cálculo por liga y ciclo: descubrimiento y delta comparten el acumulador.
    /// </summary>
    private async Task RefreshCurrentSeasonAsync(League league, SyncAccumulator accumulator)
    {
        if (!accumulator.RefreshedSeasonLeagueIds.Add(league.Id)) return;

        // CONTRACT_MISMATCH: ISeasonRepository no expone un listado de temporadas por liga; se traen
        // todas las activas (GetAllAsync ya filtra Active) y se filtran en memoria por liga y proveedor.
        var providerSeasons = (await _unitOfWork.Seasons.GetAllAsync())
            .Where(s => s.LeagueId == league.Id && s.ProviderSerieId is not null)
            .ToList();

        if (providerSeasons.Count == 0) return;

        var current = SelectCurrentSeason(providerSeasons, DateTime.UtcNow);
        if (current is null) return;

        foreach (var season in providerSeasons)
        {
            var shouldBeCurrent = ReferenceEquals(season, current);
            if (season.IsCurrent == shouldBeCurrent) continue;

            season.IsCurrent = shouldBeCurrent;
            await _unitOfWork.Seasons.UpdateAsync(season);
        }
    }

    /// <summary>
    /// Regla de vigencia, en orden: (a) la que está en curso con el inicio más reciente; (b) la próxima
    /// por empezar con el inicio más cercano; (c) la terminada más recientemente; (d) si ninguna de las
    /// anteriores elige (por ejemplo, una serie sin <c>begin_at</c>/<c>end_at</c> y sin partidos
    /// programados), la última registrada, es decir, la de mayor <see cref="BaseEntity.Id"/>. Una
    /// temporada está en curso desde su inicio hasta un día después de su fin (el día de cierre cuenta).
    /// </summary>
    private static Season? SelectCurrentSeason(List<Season> providerSeasons, DateTime now)
    {
        var inProgress = providerSeasons
            .Where(s => s.StartDate.HasValue
                && s.StartDate.Value <= now
                && (!s.EndDate.HasValue || s.EndDate.Value.AddDays(1) >= now))
            .OrderByDescending(s => s.StartDate)
            .ThenByDescending(s => s.Id)
            .FirstOrDefault();

        if (inProgress is not null) return inProgress;

        var upcoming = providerSeasons
            .Where(s => s.StartDate.HasValue && s.StartDate.Value > now)
            .OrderBy(s => s.StartDate)
            .ThenBy(s => s.Id)
            .FirstOrDefault();

        if (upcoming is not null) return upcoming;

        return providerSeasons
            .Where(s => s.EndDate.HasValue)
            .OrderByDescending(s => s.EndDate)
            .ThenByDescending(s => s.Id)
            .FirstOrDefault()
            // (d) Ninguna temporada tiene fechas utilizables: sin esto la liga se quedaría sin vigente y el
            // aprovisionamiento respondería "se carga automáticamente" para siempre.
            ?? providerSeasons.OrderByDescending(s => s.Id).FirstOrDefault();
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // CACHÉS DEL CICLO Y UTILIDADES
    // ═══════════════════════════════════════════════════════════════════════════

    private async Task<League?> GetLeagueAsync(long providerLeagueId, SyncAccumulator accumulator)
    {
        if (accumulator.Leagues.TryGetValue(providerLeagueId, out var cached)) return cached;

        var league = await _unitOfWork.Leagues.GetByProviderLeagueIdAsync(providerLeagueId);
        accumulator.Leagues[providerLeagueId] = league;
        return league;
    }

    private async Task<List<CompetitionStage>> GetSeasonStagesAsync(Season season, SyncAccumulator accumulator)
    {
        if (accumulator.StagesBySeason.TryGetValue(season.Id, out var cached)) return cached;

        var stages = (await _unitOfWork.Stages.GetBySeasonAsync(season.Id)).ToList();
        accumulator.StagesBySeason[season.Id] = stages;
        return stages;
    }

    private async Task<List<Week>> GetSeasonWeeksAsync(Season season, SyncAccumulator accumulator)
    {
        if (accumulator.WeeksBySeason.TryGetValue(season.Id, out var cached)) return cached;

        var weeks = (await _unitOfWork.Weeks.GetBySeasonAsync(season.Id)).ToList();
        accumulator.WeeksBySeason[season.Id] = weeks;
        return weeks;
    }

    /// <summary>El corte nunca retrocede: si el delta trae partidos viejos se conserva el valor anterior.</summary>
    private static void AdvanceCutoff(ProviderSyncState state, DateTime candidate)
    {
        if (state.LastModifiedCutoffUtc is null || candidate > state.LastModifiedCutoffUtc.Value)
        {
            state.LastModifiedCutoffUtc = candidate;
        }
    }

    private static string ToProviderGameId(long providerId) => $"{ProviderIdPrefix}{providerId}";

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    /// <summary>Contadores y cachés de un ciclo de sincronización.</summary>
    private sealed class SyncAccumulator
    {
        public int MatchesProcessed { get; set; }
        public int MatchesCreated { get; set; }
        public int MatchesUpdated { get; set; }
        public int StagesCreated { get; set; }
        public int WeeksCreated { get; set; }
        public int TeamsCreated { get; set; }
        public int SkippedUnknownLeague { get; set; }
        public int ProviderRequestsUsed { get; set; }

        public Dictionary<long, League?> Leagues { get; } = new();
        public Dictionary<(int LeagueId, string EspnTeamId), Team> Teams { get; } = new();
        public Dictionary<int, List<CompetitionStage>> StagesBySeason { get; } = new();
        public Dictionary<int, List<Week>> WeeksBySeason { get; } = new();
        public Dictionary<long, IReadOnlyList<ProviderTournamentDto>> TournamentsBySerie { get; } = new();
        public Dictionary<long, TouchedTournament> TouchedTournaments { get; } = new();
        /// <summary>Ligas cuya temporada vigente ya se recalculó en este ciclo (una vez por liga).</summary>
        public HashSet<int> RefreshedSeasonLeagueIds { get; } = new();
        /// <summary>Series creadas por el descubrimiento de este ciclo: el delta no las vuelve a procesar.</summary>
        public HashSet<long> DiscoveredSerieIds { get; } = new();
    }

    /// <summary>Torneo tocado por el delta, con la liga y la temporada a las que pertenece.</summary>
    private sealed record TouchedTournament(long TournamentId, League League, Season Season, long SerieId);
}
