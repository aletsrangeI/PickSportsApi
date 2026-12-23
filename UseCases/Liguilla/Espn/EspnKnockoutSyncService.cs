using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Domain.Common;
using Domain.Entities;
using Interface.Persistence;
using Interface.UseCases.Knockout;
using Microsoft.Extensions.Logging;
using UseCases.Liguilla.Strategies;

namespace UseCases.Liguilla.Espn;

/// <summary>
/// Sincroniza el cuadro de eliminatorias de una liga desde ESPN: siembra los nodos faltantes con la forma de la
/// estrategia, llena los cruces publicados, resuelve los terminados y avanza ganadores.
/// </summary>
public class EspnKnockoutSyncService : IEspnKnockoutSyncService
{
    private const string EspnClientName = "EspnClient";
    private const string ScoreboardBase = "https://site.web.api.espn.com/apis/site/v2/sports";
    private const string StandingsBase = "https://site.web.api.espn.com/apis/v2/sports";
    private const string PrimaryHost = "site.web.api.espn.com";
    private const string SecondaryHost = "site.api.espn.com";
    private const int ForbiddenStatusCode = 403;
    private const int ScoreboardLimit = 1000;

    private const string InformativePlayoffRound = "PO";
    private const string KnockoutPlayoffsSlug = "knockout-round-playoffs";
    private const string DivisionalRound = "DIV";
    private const int TopSeed = 1;

    private const string FirstRoundCode = "R1";
    private const int NodesPerDivision = 2;
    private static readonly string[] NhlDivisionOrder = ["atlantic", "metropolitan", "central", "pacific"];

    private readonly IUnitOfWork _unitOfWork;
    private readonly IKnockoutStrategyResolver _resolver;
    private readonly IEspnKnockoutParser _parser;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<EspnKnockoutSyncService> _logger;

    public EspnKnockoutSyncService(
        IUnitOfWork unitOfWork,
        IKnockoutStrategyResolver resolver,
        IEspnKnockoutParser parser,
        IHttpClientFactory httpClientFactory,
        ILogger<EspnKnockoutSyncService> logger)
    {
        _unitOfWork = unitOfWork;
        _resolver = resolver;
        _parser = parser;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<int> SyncLeagueAsync(int leagueId, CancellationToken ct = default)
    {
        var league = await _unitOfWork.Leagues.GetAsync(leagueId);
        if (league == null) return 0;

        // SPEC-028 Fase 2: las ligas de proveedor (PandaScore/LoL) no se sincronizan con ESPN.
        if (!league.UsesEspn) return 0;

        var strategy = _resolver.For(league);
        if (strategy == null || !_parser.SupportedFormatCodes.Contains(strategy.FormatCode)) return 0;

        var season = await _unitOfWork.Seasons.GetCurrentSeasonAsync(leagueId);
        if (season == null) return 0;

        IReadOnlyList<EspnKnockoutTie> ties;
        IReadOnlyDictionary<string, TeamSeed> seeds;
        SeasonWindow? espnWindow;
        var health = new CycleHealth();
        try
        {
            (ties, seeds, espnWindow) = await FetchAsync(league, season, strategy.FormatCode, health, ct);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "[EspnKnockoutSync] Fallo de red al consultar ESPN para la liga {LeagueId}.", leagueId);
            return 0;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[EspnKnockoutSync] Tiempo de espera agotado consultando ESPN para la liga {LeagueId}.", leagueId);
            return 0;
        }

        // SPEC-035 (R3): un ciclo sin ningún fallo deja una fila de éxito (la del primer scoreboard).
        if (!health.HadFailure && health.FirstSuccessUrl != null)
            await RecordHealthAsync(health.FirstSuccessUrl, health.FirstSuccessStatusCode, true, null, health.FirstSuccessLatencyMs);

        // ESPN devuelve por año calendario: descarta las eliminatorias de otra temporada (p. ej. los playoffs de enero previos).
        var start = season.StartDate ?? espnWindow?.Start;
        var end = season.EndDate ?? espnWindow?.End;
        if (!start.HasValue || !end.HasValue)
        {
            _logger.LogWarning(
                "[EspnKnockoutSync] Sin ventana de temporada (ni en la temporada {SeasonId} ni en ESPN) para la liga {LeagueId}; no se siembra ni resuelve nada.",
                season.Id, leagueId);
            return 0;
        }

        var tiesBeforeWindow = ties.Count;
        ties = ties.Where(t => IsInSeasonWindow(t, start.Value, end.Value)).ToList();
        if (ties.Count == 0)
        {
            if (tiesBeforeWindow > 0)
                _logger.LogWarning(
                    "[EspnKnockoutSync] Todos los cruces quedaron fuera de la ventana de la temporada ({Start:u} a {End:u}) para la liga {LeagueId} ({LeagueCode}).",
                    start.Value, end.Value, leagueId, league.Code);
            return 0;
        }

        // NFL y NHL dependen de las siembras de standings: sin ellas no se siembra ni resuelve nada (se reintenta en el siguiente ciclo).
        if (UsesStandingsSeeds(strategy.FormatCode) && seeds.Count == 0)
        {
            _logger.LogWarning(
                "[EspnKnockoutSync] Sin siembras de standings ({FormatCode}) para la liga {LeagueId}; se reintentara en el siguiente ciclo.",
                strategy.FormatCode, leagueId);
            return 0;
        }

        var teams = (await _unitOfWork.Teams.GetByLeagueIdAsync(leagueId)).ToList();
        var nodes = await _unitOfWork.Liguilla.GetNodesBySeasonAsync(season.Id, ct);

        var context = new SyncContext(strategy, season.Id, teams, nodes);
        EnsureShape(context);
        PreSeedTopSeeds(context, seeds);
        foreach (var tie in ties)
            ApplyTie(context, tie, seeds);

        foreach (var node in strategy.AdvanceWinners(context.Nodes))
            context.Touched.Add(node);

        return await PersistAsync(context, ct);
    }

    /// <summary>
    /// Un cruce solo pertenece a la temporada vigente si arranca dentro de su ventana [StartDate, EndDate].
    /// Las fechas salen de la temporada y, si faltan, de <c>leagues[0].season</c> de ESPN. Sin KickoffUtc no se puede ubicar: se descarta.
    /// </summary>
    private static bool IsInSeasonWindow(EspnKnockoutTie tie, DateTime start, DateTime end) =>
        tie.KickoffUtc.HasValue && tie.KickoffUtc.Value >= start && tie.KickoffUtc.Value <= end;

    /// <summary>Lee solo <c>leagues[0].season.startDate/endDate</c> del scoreboard; null si falta o no parsea.</summary>
    private static SeasonWindow? ParseEspnWindow(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("leagues", out var leagues)
                || leagues.ValueKind != JsonValueKind.Array || leagues.GetArrayLength() == 0
                || !leagues[0].TryGetProperty("season", out var season)
                || season.ValueKind != JsonValueKind.Object)
                return null;

            var start = ReadUtcDate(season, "startDate");
            var end = ReadUtcDate(season, "endDate");
            return start.HasValue && end.HasValue ? new SeasonWindow(start.Value, end.Value) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static DateTime? ReadUtcDate(JsonElement season, string property)
    {
        if (!season.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String) return null;

        return DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.UtcDateTime
            : null;
    }

    private sealed record SeasonWindow(DateTime Start, DateTime End);

    // ── Descarga ──────────────────────────────────────────────────────────────

    private static bool UsesStandingsSeeds(string formatCode) =>
        formatCode is KnockoutFormatCodes.NflReseededSingleGame or KnockoutFormatCodes.NhlBestOf7 or KnockoutFormatCodes.FmfLiguilla;

    /// <summary>Siembra de un equipo en standings: conferencia, division (solo NHL) y seed de conferencia.</summary>
    private sealed record TeamSeed(string Conference, string? Division, int Seed, bool IsDivisionWinner = false);

    private async Task<(IReadOnlyList<EspnKnockoutTie> Ties, IReadOnlyDictionary<string, TeamSeed> Seeds, SeasonWindow? Window)> FetchAsync(
        League league, Season season, string formatCode, CycleHealth health, CancellationToken ct)
    {
        var (sport, leagueCode) = ResolveEspnPath(league);
        var ties = new Dictionary<string, EspnKnockoutTie>();
        SeasonWindow? yearWindow = null;

        // Las fases finales caen en el año siguiente al de arranque de la temporada (NFL, Champions).
        var years = new[] { season.Year, season.EndDate?.Year ?? season.Year + 1 }.Distinct();
        foreach (var year in years)
        {
            var json = await FetchJsonAsync($"{ScoreboardBase}/{sport}/{leagueCode}/scoreboard?dates={year}&limit={ScoreboardLimit}", health, ct);
            if (json == null) continue;

            yearWindow ??= ParseEspnWindow(json);
            foreach (var tie in _parser.ParseScoreboard(json, formatCode))
            {
                if (!ties.TryGetValue(tie.GroupKey, out var known) || tie.SeriesCompleted || !known.SeriesCompleted)
                    ties[tie.GroupKey] = tie;
            }
        }

        IReadOnlyDictionary<string, TeamSeed> seeds = new Dictionary<string, TeamSeed>();
        if (formatCode == KnockoutFormatCodes.NflReseededSingleGame)
        {
            var standings = await FetchJsonAsync($"{StandingsBase}/{sport}/{leagueCode}/standings?season={season.Year}", health, ct);
            if (standings != null)
                seeds = _parser.ParseNflPlayoffSeeds(standings)
                    .ToDictionary(p => p.Key, p => new TeamSeed(p.Value.Conference, null, p.Value.Seed));
        }
        else if (formatCode == KnockoutFormatCodes.NhlBestOf7)
        {
            var standings = await FetchJsonAsync($"{StandingsBase}/{sport}/{leagueCode}/standings?season={season.Year}&level=3", health, ct);
            if (standings != null)
                seeds = _parser.ParseNhlPlayoffSeeds(standings)
                    .ToDictionary(p => p.Key, p => new TeamSeed(p.Value.Conference, p.Value.Division, p.Value.Seed, p.Value.IsDivisionWinner));
        }
        else if (formatCode == KnockoutFormatCodes.FmfLiguilla)
        {
            var standings = await FetchJsonAsync($"{StandingsBase}/{sport}/{leagueCode}/standings?season={season.Year}", health, ct);
            if (standings != null)
                seeds = _parser.ParseFmfPlayoffSeeds(standings)
                    .ToDictionary(p => p.Key, p => new TeamSeed(string.Empty, null, p.Value));
        }

        // Solo se pide la ventana vigente (scoreboard sin "dates") cuando la temporada no trae ambas fechas.
        SeasonWindow? window = null;
        if (!season.StartDate.HasValue || !season.EndDate.HasValue)
        {
            var current = await FetchJsonAsync($"{ScoreboardBase}/{sport}/{leagueCode}/scoreboard?limit={ScoreboardLimit}", health, ct);
            window = ParseEspnWindow(current) ?? yearWindow;
        }

        return (ties.Values.ToList(), seeds, window);
    }

    /// <summary>
    /// Descarga un JSON de ESPN. Una respuesta final fallida (o un fallo de red) queda en EspnHealthLogs (SPEC-035 R3);
    /// un 403 del primario que el secundario resuelve no cuenta como fallo. Los fallos de red se relanzan
    /// para que SyncLeagueAsync devuelva 0 como antes.
    /// </summary>
    private async Task<string?> FetchJsonAsync(string url, CycleHealth health, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient(EspnClientName);
        var sw = Stopwatch.StartNew();
        EspnReply reply;
        try
        {
            reply = await GetOnceAsync(client, url, ct);
            if (reply.StatusCode == ForbiddenStatusCode)
                reply = await GetOnceAsync(client, url.Replace(PrimaryHost, SecondaryHost), ct);
        }
        catch (Exception ex) when (IsNetworkFailure(ex, ct))
        {
            sw.Stop();
            health.MarkFailure();
            await RecordHealthAsync(url, 0, false, "Sin respuesta de ESPN", (int)sw.ElapsedMilliseconds);
            throw;
        }

        sw.Stop();
        var latencyMs = (int)sw.ElapsedMilliseconds;
        if (reply.Json != null)
        {
            health.MarkSuccess(reply.Url, reply.StatusCode, latencyMs);
            return reply.Json;
        }

        _logger.LogWarning("[EspnKnockoutSync] ESPN respondió {Status} para {Url}.", reply.StatusCode, reply.Url);
        health.MarkFailure();
        await RecordHealthAsync(reply.Url, reply.StatusCode, false, $"HTTP {reply.StatusCode}", latencyMs);
        return null;
    }

    private static async Task<EspnReply> GetOnceAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var response = await client.GetAsync(url, ct);
        var code = (int)response.StatusCode;
        return response.IsSuccessStatusCode
            ? new EspnReply(url, await response.Content.ReadAsStringAsync(ct), code)
            : new EspnReply(url, null, code);
    }

    /// <summary>Fallo de red o tiempo agotado (no una cancelación del llamador).</summary>
    private static bool IsNetworkFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested);

    /// <summary>
    /// Registra una consulta en EspnHealthLogs. Un fallo al guardarla no interrumpe la sincronización.
    /// </summary>
    private async Task RecordHealthAsync(string endpoint, int httpCode, bool isSuccess, string? errorMessage, int latencyMs)
    {
        try
        {
            await _unitOfWork.EspnHealthLogs.InsertAsync(new EspnHealthLog
            {
                EndpointTested = endpoint.Length > 250 ? endpoint[..250] : endpoint,
                HttpStatusCode = httpCode,
                IsSuccess      = isSuccess,
                ErrorMessage   = errorMessage,
                LatencyMs      = latencyMs,
                CheckedAt      = DateTime.UtcNow,
                Active         = true
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[EspnKnockoutSync] No se pudo registrar el estado de ESPN para {Endpoint}.", endpoint);
        }
    }

    /// <summary>Estado de las consultas de un ciclo de SyncLeagueAsync (SPEC-035 R3).</summary>
    private sealed class CycleHealth
    {
        public bool HadFailure { get; private set; }
        public string? FirstSuccessUrl { get; private set; }
        public int FirstSuccessStatusCode { get; private set; }
        public int FirstSuccessLatencyMs { get; private set; }

        public void MarkFailure() => HadFailure = true;

        public void MarkSuccess(string url, int statusCode, int latencyMs)
        {
            if (FirstSuccessUrl != null) return;
            FirstSuccessUrl = url;
            FirstSuccessStatusCode = statusCode;
            FirstSuccessLatencyMs = latencyMs;
        }
    }

    /// <summary>Respuesta de una consulta: Json es null si ESPN no respondió 2xx.</summary>
    private sealed record EspnReply(string Url, string? Json, int StatusCode);

    private static (string Sport, string LeagueCode) ResolveEspnPath(League league)
    {
        var parts = (league.EspnApiPath ?? string.Empty).Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var leagueCode = parts.Length > 0 ? parts[^1] : league.Code;

        var sport = parts.Length >= 2 && parts[^2] != "sports"
            ? parts[^2]
            : string.IsNullOrWhiteSpace(league.SportKey) ? "soccer" : league.SportKey;
        return (sport, leagueCode);
    }

    // ── Siembra y aplicación ──────────────────────────────────────────────────

    /// <summary>Crea los nodos que faltan con la forma de la estrategia (Round/NodeNumber/Conference).</summary>
    private static void EnsureShape(SyncContext context)
    {
        foreach (var round in context.Strategy.Rounds)
        {
            var start = context.RoundStart[round.Code];
            for (var offset = 0; offset < round.NodeCount; offset++)
            {
                var number = start + offset;
                if (context.Nodes.Any(n => n.NodeNumber == number)) continue;

                AddNode(context, new LiguillaNode
                {
                    SeasonId = context.SeasonId,
                    Round = round.Code,
                    NodeNumber = number,
                    Conference = ConferenceOfBlock(context.Strategy.FormatCode, round, offset),
                    Active = true
                });
            }
        }
    }

    private static void AddNode(SyncContext context, LiguillaNode node)
    {
        context.Nodes.Add(node);
        context.Created.Add(node);
    }

    private void ApplyTie(SyncContext context, EspnKnockoutTie tie, IReadOnlyDictionary<string, TeamSeed> seeds)
    {
        var roundCode = RoundCodeOf(context.Strategy.FormatCode, tie);
        if (roundCode == null) return;

        if (roundCode == InformativePlayoffRound)
        {
            ApplyInformativePlayoff(context, tie);
            return;
        }

        if (tie.HomeEspnTeamId == null || tie.AwayEspnTeamId == null) return;
        if (!context.TeamsByEspnId.TryGetValue(tie.HomeEspnTeamId, out var home)
            || !context.TeamsByEspnId.TryGetValue(tie.AwayEspnTeamId, out var away))
        {
            _logger.LogWarning(
                "[EspnKnockoutSync] Cruce {GroupKey} omitido: equipo desconocido en la liga (local {Home}, visita {Away}).",
                tie.GroupKey, tie.HomeEspnTeamId, tie.AwayEspnTeamId);
            return;
        }

        // Liguilla FMF, Cuartos: TeamA = mejor sembrado (el nodo N es el del seed N).
        if (context.Strategy.FormatCode == KnockoutFormatCodes.FmfLiguilla && roundCode == FmfLiguillaStrategy.QuarterFinalRound
            && SeedOf(seeds, away)?.Seed < SeedOf(seeds, home)?.Seed)
            (home, away) = (away, home);

        var node = FindNode(context, roundCode, tie, home, away, seeds);
        if (node == null)
        {
            _logger.LogWarning("[EspnKnockoutSync] Sin nodo libre en {Round} para el cruce {GroupKey}.", roundCode, tie.GroupKey);
            return;
        }

        // Un nodo resuelto (por ESPN o por el admin) no se vuelve a tocar.
        if (node.IsResolved) return;

        FillNode(context, node, tie, home, away, seeds);
        Resolve(context, node, tie);
    }

    private LiguillaNode? FindNode(
        SyncContext context, string roundCode, EspnKnockoutTie tie, Team home, Team away,
        IReadOnlyDictionary<string, TeamSeed> seeds)
    {
        var inRound = context.Nodes.Where(n => n.Round == roundCode).ToList();

        var byKey = inRound.FirstOrDefault(n => n.EspnEventGroupKey == tie.GroupKey);
        if (byKey != null) return byKey;

        // Nodo ya sembrado por AdvanceWinners con alguno de los dos equipos del cruce.
        var tieTeamIds = new[] { home.Id, away.Id };
        var seeded = inRound.FirstOrDefault(n =>
            n.EspnEventGroupKey == null
            && (n.TeamAId.HasValue || n.TeamBId.HasValue)
            && new[] { n.TeamAId, n.TeamBId }.Where(id => id.HasValue).All(id => tieTeamIds.Contains(id!.Value)));
        if (seeded != null) return seeded;

        // NHL R1: la llave es fija, la serie va al nodo de su bracket de division y no al primero libre.
        if (context.Strategy.FormatCode == KnockoutFormatCodes.NhlBestOf7 && roundCode == FirstRoundCode)
        {
            var offset = NhlFirstRoundOffset(SeedOf(seeds, home), SeedOf(seeds, away));
            if (offset.HasValue)
            {
                var slot = context.RoundStart[roundCode] + offset.Value;
                var target = inRound.FirstOrDefault(n => n.NodeNumber == slot);
                return target != null && IsFree(target) ? target : null;
            }
        }

        // FMF Cuartos: el cruce con el mejor seed N va al nodo N (1v8, 2v7, 3v6, 4v5).
        if (context.Strategy.FormatCode == KnockoutFormatCodes.FmfLiguilla && roundCode == FmfLiguillaStrategy.QuarterFinalRound)
        {
            var best = new[] { SeedOf(seeds, home)?.Seed, SeedOf(seeds, away)?.Seed }.Where(s => s.HasValue).Select(s => s!.Value).DefaultIfEmpty().Min();
            if (best > 0)
            {
                var slot = context.RoundStart[roundCode] + best - 1;
                var target = inRound.FirstOrDefault(n => n.NodeNumber == slot);
                return target != null && IsFree(target) ? target : null;
            }
        }

        var blockIndex = BlockIndexOf(tie.Conference);
        var candidates = inRound.Where(n => IsFree(n) && (blockIndex == null || n.Conference == tie.Conference));
        return candidates.OrderBy(n => n.NodeNumber).FirstOrDefault()
               ?? inRound.Where(IsFree).OrderBy(n => n.NodeNumber).FirstOrDefault();
    }

    /// <summary>
    /// Posicion (0..7) de una serie de R1 de NHL. Con un equipo ganador de division (IsDivisionWinner; el seed de conferencia NO lo determina)
    /// va al nodo "ganador vs comodin" de SU division; si ninguno lo es y comparten division es el "2o vs 3o". Null si no se puede clasificar.
    /// </summary>
    private static int? NhlFirstRoundOffset(TeamSeed? first, TeamSeed? second)
    {
        var winner = new[] { first, second }.FirstOrDefault(s => s is { IsDivisionWinner: true });
        if (winner != null)
        {
            var winnerDivision = Array.IndexOf(NhlDivisionOrder, winner.Division);
            return winnerDivision < 0 ? null : winnerDivision * NodesPerDivision;
        }

        if (first == null || second == null || first.Division == null
            || !string.Equals(first.Division, second.Division, StringComparison.Ordinal))
            return null;

        var division = Array.IndexOf(NhlDivisionOrder, first.Division);
        return division < 0 ? null : division * NodesPerDivision + 1;
    }

    private static bool IsFree(LiguillaNode node) =>
        !node.TeamAId.HasValue && !node.TeamBId.HasValue && node.EspnEventGroupKey == null && !node.IsResolved;

    private static void FillNode(
        SyncContext context, LiguillaNode node, EspnKnockoutTie tie, Team home, Team away,
        IReadOnlyDictionary<string, TeamSeed> seeds)
    {
        var changed = false;

        if (node.EspnEventGroupKey != tie.GroupKey)
        {
            node.EspnEventGroupKey = tie.GroupKey;
            changed = true;
        }

        if (!node.TeamAId.HasValue && node.TeamBId != home.Id)
        {
            node.TeamAId = home.Id;
            node.TeamA = home;
            changed = true;
        }
        else if (!node.TeamAId.HasValue)
        {
            node.TeamAId = away.Id;
            node.TeamA = away;
            changed = true;
        }

        if (!node.TeamBId.HasValue)
        {
            var other = node.TeamAId == home.Id ? away : home;
            node.TeamBId = other.Id;
            node.TeamB = other;
            changed = true;
        }

        if (seeds.Count > 0)
        {
            node.SeedA ??= SeedOf(seeds, node.TeamA ?? home)?.Seed;
            node.SeedB ??= SeedOf(seeds, node.TeamB ?? away)?.Seed;
        }

        if (!node.KickoffUtc.HasValue && tie.KickoffUtc.HasValue)
        {
            node.KickoffUtc = tie.KickoffUtc;
            changed = true;
        }

        if (changed) context.Touched.Add(node);
    }

    private static TeamSeed? SeedOf(IReadOnlyDictionary<string, TeamSeed> seeds, Team team) =>
        seeds.TryGetValue(team.EspnTeamId, out var seed) ? seed : null;

    /// <summary>
    /// NFL: el seed 1 de cada conferencia descansa en Wild Card, asi que se pre-siembra como TeamA (SeedA = 1)
    /// del primer nodo DIV de su conferencia. Idempotente: no pisa nodos con equipos, llave ESPN o ya resueltos.
    /// </summary>
    private static void PreSeedTopSeeds(SyncContext context, IReadOnlyDictionary<string, TeamSeed> seeds)
    {
        if (context.Strategy.FormatCode != KnockoutFormatCodes.NflReseededSingleGame) return;

        foreach (var (espnTeamId, seed) in seeds)
        {
            if (seed.Seed != TopSeed) continue;
            if (!context.TeamsByEspnId.TryGetValue(espnTeamId, out var team)) continue;

            var divisional = context.Nodes
                .Where(n => n.Round == DivisionalRound && n.Conference == seed.Conference)
                .OrderBy(n => n.NodeNumber)
                .ToList();
            if (divisional.Any(n => n.TeamAId == team.Id || n.TeamBId == team.Id)) continue;

            var first = divisional.FirstOrDefault();
            if (first == null || !IsFree(first)) continue;

            first.TeamAId = team.Id;
            first.TeamA = team;
            first.SeedA = TopSeed;
            context.Touched.Add(first);
        }
    }

    private static void Resolve(SyncContext context, LiguillaNode node, EspnKnockoutTie tie)
    {
        var outcome = context.Strategy.ResolveFromEspn(node, tie);
        if (!outcome.IsResolved || !outcome.WinnerTeamId.HasValue) return;

        node.IsResolved = true;
        node.WinnerTeamId = outcome.WinnerTeamId;
        node.WinnerTeam = context.TeamsById.GetValueOrDefault(outcome.WinnerTeamId.Value);
        node.ResolvedAtUtc = DateTime.UtcNow;
        context.Touched.Add(node);
    }

    /// <summary>El nodo "PO" (NodeNumber 0) avisa que los playoffs previos existen y se resuelve al terminarlos todos.</summary>
    private static void ApplyInformativePlayoff(SyncContext context, EspnKnockoutTie tie)
    {
        var node = context.Nodes.FirstOrDefault(n => n.Round == InformativePlayoffRound);
        if (node == null)
        {
            node = new LiguillaNode { SeasonId = context.SeasonId, Round = InformativePlayoffRound, NodeNumber = 0, Active = true };
            AddNode(context, node);
        }

        if (node.IsResolved) return;

        context.PlayoffTies.Add(tie);
        var earliest = context.PlayoffTies.Where(t => t.KickoffUtc.HasValue).Min(t => t.KickoffUtc);
        if (node.KickoffUtc != earliest)
        {
            node.KickoffUtc = earliest;
            context.Touched.Add(node);
        }

        node.EspnEventGroupKey ??= KnockoutPlayoffsSlug;
        if (context.PlayoffTies.All(t => t.SeriesCompleted))
        {
            node.IsResolved = true;
            node.ResolvedAtUtc = DateTime.UtcNow;
        }

        context.Touched.Add(node);
    }

    // ── Mapeo de rondas ───────────────────────────────────────────────────────

    private static string? RoundCodeOf(string formatCode, EspnKnockoutTie tie)
    {
        var headline = tie.Headline;
        return formatCode switch
        {
            KnockoutFormatCodes.NhlBestOf7 => Contains(headline, "1st Round") ? "R1"
                : Contains(headline, "2nd Round") ? "R2"
                : Contains(headline, "Conference Final") ? "CF"
                : Contains(headline, "Stanley Cup") ? "FINAL"
                : null,
            KnockoutFormatCodes.NflReseededSingleGame => Contains(headline, "Wild Card") ? "WC"
                : Contains(headline, "Divisional") ? "DIV"
                : Contains(headline, "Conference Championship") ? "CONF"
                : Contains(headline, "Super Bowl") ? "SB"
                : null,
            KnockoutFormatCodes.UefaTwoLeg => tie.RoundSlug switch
            {
                "round-of-16" => "R16",
                "quarterfinals" => "QF",
                "semifinals" => "SF",
                "final" => "FINAL",
                KnockoutPlayoffsSlug => InformativePlayoffRound,
                _ => null
            },
            KnockoutFormatCodes.FmfLiguilla =>
                EndsWithSlug(tie.RoundSlug, "---quarterfinals") ? FmfLiguillaStrategy.QuarterFinalRound
                : EndsWithSlug(tie.RoundSlug, "---semifinals") ? FmfLiguillaStrategy.SemiFinalRound
                : EndsWithSlug(tie.RoundSlug, "---finals") ? FmfLiguillaStrategy.FinalRound
                : null,
            _ => null
        };
    }

    private static bool EndsWithSlug(string? slug, string suffix) =>
        slug != null && slug.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(string text, string fragment) =>
        text.Contains(fragment, StringComparison.OrdinalIgnoreCase);

    /// <summary>Rondas de varios nodos de NHL/NFL: la primera mitad es la conferencia "east"/"afc", la segunda "west"/"nfc".</summary>
    private static string? ConferenceOfBlock(string formatCode, KnockoutRound round, int offset)
    {
        if (round.NodeCount < 2) return null;

        var isFirstHalf = offset < round.NodeCount / 2;
        return formatCode switch
        {
            KnockoutFormatCodes.NhlBestOf7 => isFirstHalf ? "east" : "west",
            KnockoutFormatCodes.NflReseededSingleGame => isFirstHalf ? "afc" : "nfc",
            _ => null
        };
    }

    private static int? BlockIndexOf(string? conference) => conference switch
    {
        "east" or "afc" => 0,
        "west" or "nfc" => 1,
        _ => null
    };

    // ── Persistencia ──────────────────────────────────────────────────────────

    private async Task<int> PersistAsync(SyncContext context, CancellationToken ct)
    {
        var changed = context.Created.Concat(context.Touched).Distinct(ReferenceEqualityComparer.Instance).Cast<LiguillaNode>().ToList();
        if (changed.Count == 0) return 0;

        foreach (var node in changed)
        {
            if (context.Created.Contains(node))
                await _unitOfWork.Liguilla.AddNodeAsync(node, ct);
            else
                await _unitOfWork.Liguilla.UpdateNodeAsync(node, ct);
        }

        await _unitOfWork.Save(ct);
        return changed.Count;
    }

    private sealed class SyncContext
    {
        public SyncContext(IKnockoutFormatStrategy strategy, int seasonId, List<Team> teams, List<LiguillaNode> nodes)
        {
            Strategy = strategy;
            SeasonId = seasonId;
            Nodes = nodes;
            TeamsById = teams.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
            TeamsByEspnId = teams
                .Where(t => !string.IsNullOrEmpty(t.EspnTeamId))
                .GroupBy(t => t.EspnTeamId)
                .ToDictionary(g => g.Key, g => g.First());

            var next = 1;
            foreach (var round in strategy.Rounds.OrderBy(r => r.Order))
            {
                RoundStart[round.Code] = next;
                next += round.NodeCount;
            }

            foreach (var node in nodes)
            {
                node.TeamA ??= node.TeamAId.HasValue ? TeamsById.GetValueOrDefault(node.TeamAId.Value) : null;
                node.TeamB ??= node.TeamBId.HasValue ? TeamsById.GetValueOrDefault(node.TeamBId.Value) : null;
            }
        }

        public IKnockoutFormatStrategy Strategy { get; }
        public int SeasonId { get; }
        public List<LiguillaNode> Nodes { get; }
        public Dictionary<int, Team> TeamsById { get; }
        public Dictionary<string, Team> TeamsByEspnId { get; }
        public Dictionary<string, int> RoundStart { get; } = new();
        public HashSet<LiguillaNode> Created { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<LiguillaNode> Touched { get; } = new(ReferenceEqualityComparer.Instance);
        public List<EspnKnockoutTie> PlayoffTies { get; } = new();
    }
}
