using System.Globalization;
using Common;
using Domain.Entities;
using Interface.Persistence;
using Interface.UseCases;
using UseCases.Broadcasters;

namespace UseCases.Espn;

/// <summary>
/// Sincronización ESPN con fallback en cascada:
/// L1 (calendar endpoint) → L2 (scoreboard date-range scan) → L3 (config stubs).
/// </summary>
public class EspnSyncService : IEspnSyncService
{
    private const string PrimaryBase   = "https://site.web.api.espn.com/apis/site/v2/sports";
    private const string SecondaryBase = "https://sports.core.api.espn.com/v2/sports";
    private const int EspnEventLimit   = 1000; // ESPN no pagina el scoreboard: tope duro por respuesta
    private const string EasternTimeZoneId = "America/New_York"; // ESPN agrupa los scoreboards por día del Este de EE. UU.

    private readonly IHttpClientFactory   _httpClientFactory;
    private readonly IUnitOfWork          _unitOfWork;
    private readonly EspnScoreboardParser _parser;
    private readonly IAppLogger<EspnSyncService> _logger;
    private readonly BroadcastRuleEngine  _broadcastRules;
    private readonly TimeProvider         _timeProvider;

    public EspnSyncService(
        IHttpClientFactory httpClientFactory,
        IUnitOfWork unitOfWork,
        EspnScoreboardParser parser,
        IAppLogger<EspnSyncService> logger,
        BroadcastRuleEngine broadcastRules,
        TimeProvider? timeProvider = null)
    {
        _httpClientFactory = httpClientFactory;
        _unitOfWork        = unitOfWork;
        _parser            = parser;
        _logger            = logger;
        _broadcastRules    = broadcastRules;
        _timeProvider      = timeProvider ?? TimeProvider.System;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // RESOLVE ESPN PATH
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Resuelve el deporte y el slug de liga de forma segura sin importar si
    /// EspnApiPath en BD viene como "sports/soccer/mex.1", "soccer/mex.1" o "mex.1".
    /// </summary>
    private static (string sport, string leagueCode) ResolveEspnPath(League league)
    {
        var raw = (league.EspnApiPath ?? "").Trim('/');
        var parts = raw.Split('/', StringSplitOptions.RemoveEmptyEntries);

        var leagueCode = parts.Length > 0 ? parts[^1] : (league.Code ?? "mex.1");

        string sport;
        if (parts.Length >= 2 && parts[^2] != "sports")
            sport = parts[^2];
        else if (!string.IsNullOrWhiteSpace(league.SportKey))
            sport = league.SportKey;
        else
            sport = "soccer";

        return (sport, leagueCode);
    }

    /// <summary>
    /// Indica si la liga se sincroniza con ESPN. Las ligas de proveedor (por ejemplo, PandaScore)
    /// no se sincronizan aquí: no se llama a HTTP ni se escribe nada para ellas (SPEC-028).
    /// </summary>
    private static bool IsEspnLeague(League league) => league.UsesEspn;

    private static SyncResult ProviderNotEspn() =>
        new(false, 0, 0, 0, "ERROR", "La liga no usa ESPN como proveedor");

    // ═══════════════════════════════════════════════════════════════════════════
    // SYNC FULL SEASON   L1 → L2 → L3
    // ═══════════════════════════════════════════════════════════════════════════

    public async Task<SyncResult> SyncFullSeasonAsync(int seasonId, CancellationToken ct = default)
    {
        var season = await _unitOfWork.Seasons.GetAsync(seasonId);
        if (season == null)
            return new SyncResult(false, 0, 0, 0, "ERROR", "Temporada no encontrada.");

        var league = await _unitOfWork.Leagues.GetAsync(season.LeagueId);
        if (league == null)
            return new SyncResult(false, 0, 0, 0, "ERROR", "Liga no encontrada.");

        // SPEC-028: una liga de otro proveedor no se sincroniza con ESPN.
        if (!IsEspnLeague(league))
        {
            _logger.LogWarning("[ESPN] Temporada '{0}' omitida: la liga no usa ESPN como proveedor.", season.Name);
            return ProviderNotEspn();
        }

        // ── L1: ESPN Calendar endpoint ────────────────────────────────────────
        var (l1Weeks, l1Error) = await TryCalendarEndpointAsync(season, league, ct);
        var minExpected = Math.Max(1, (int)(league.WeeksCount * 0.5));

        if (l1Weeks.Count >= minExpected)
        {
            _logger.LogInformation("[ESPN L1] Calendar exitoso: {0} semanas para '{1}'", l1Weeks.Count, season.Name);
            return await UpsertWeeksAndSyncMatchesAsync(season, league, l1Weeks, "L1_CALENDAR", ct);
        }

        _logger.LogWarning("[ESPN L1] Incompleto ({0} semanas, mínimo {1}). Razón: {2}. Activando L2 (Scoreboard)...",
            l1Weeks.Count, minExpected, l1Error ?? "sin semanas suficientes en calendar");

        // ── L2: Scoreboard date-range scan ────────────────────────────────────
        var (l2Weeks, l2Error, l2Irregular) = await TryScoreboardDateRangeAsync(season, league, ct);

        if (l2Weeks.Count > 0)
        {
            _logger.LogInformation("[ESPN L2] Scoreboard exitoso: {0} semanas encontradas. Fallback L2 activo.", l2Weeks.Count);
            var l2Result = await UpsertWeeksAndSyncMatchesAsync(season, league, l2Weeks, "L2_SCOREBOARD", ct);
            // SPEC-033 R-8: el calendario se carga igual, pero el administrador debe enterarse.
            return l2Irregular ? l2Result with { IrregularCalendar = true } : l2Result;
        }

        _logger.LogWarning("[ESPN L2] Fallido también. {0}. Activando L3 (Config)...", l2Error ?? "sin datos");

        // ── L3: Generación por configuración de liga ──────────────────────────
        var l3Weeks = GenerateWeeksFromConfig(season, league);
        _logger.LogWarning("[ESPN L3] Generando {0} semanas stub desde config de liga. Sin partidos.", l3Weeks.Count);

        var (weeksSynced, _, _) = await UpsertWeekStubsAsync(season, l3Weeks, ct);

        await LogHealthAsync(league.EspnApiPath, 0, false,
            $"Fallback L3 activo — {weeksSynced} semanas generadas sin partidos. Sincroniza cada jornada manualmente.");

        return new SyncResult(true, weeksSynced, 0, 0, "L3_CONFIG",
            "Fallback L3: semanas generadas por configuración. Sincroniza cada jornada manualmente.");
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // SYNC WEEK INDIVIDUAL
    // ═══════════════════════════════════════════════════════════════════════════

    public async Task<SyncResult> SyncWeekAsync(int weekId, CancellationToken ct = default)
    {
        var (week, league, error) = await LoadSyncableWeekAsync(weekId);
        if (error != null) return error;

        return await SyncWeekGamesAsync(week!, league!, ct);
    }

    /// <summary>
    /// SPEC-035 (R5): en la ventana en vivo solo se piden los días (Este de EE. UU.) con partidos en juego o por
    /// empezar, y solo se actualizan partidos que ya pertenecen a la jornada. El fútbol americano y las jornadas
    /// sin ningún día calculado delegan en <see cref="SyncWeekAsync"/>.
    /// </summary>
    public async Task<SyncResult> SyncWeekLiveAsync(int weekId, CancellationToken ct = default)
    {
        var (week, league, error) = await LoadSyncableWeekAsync(weekId);
        if (error != null) return error;

        var (sport, leagueCode) = ResolveEspnPath(league!);
        if (sport == "football")
            return await SyncWeekGamesAsync(week!, league!, ct);

        var matches = (await _unitOfWork.Matches.GetByWeekIdAsync(week!.Id)).ToList();
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var easternZone = TimeZoneInfo.FindSystemTimeZoneById(EasternTimeZoneId);

        var days = matches
            .Where(m => IsLiveCandidate(m, nowUtc))
            .Select(m => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(m.DateUtc, DateTimeKind.Utc), easternZone).Date)
            .Distinct()
            .OrderBy(d => d)
            .Select(d => d.ToString("yyyyMMdd", CultureInfo.InvariantCulture))
            .ToList();

        if (days.Count == 0)
            return await SyncWeekGamesAsync(week!, league!, ct);

        var games = new List<ParsedGame>();
        var allAnswered = true;
        foreach (var day in days)
        {
            var url = $"{PrimaryBase}/{sport}/{leagueCode}/scoreboard?dates={day}&limit={EspnEventLimit}";
            var (json, endpointUsed, httpCode, latencyMs) = await FetchWithFallbackAsync(url, ct);
            if (json == null)
            {
                allAnswered = false;
                await TryLogFailureAsync(url, httpCode, latencyMs);
                continue;
            }

            await LogHealthAsync(endpointUsed, httpCode, true, null, latencyMs);
            games.AddRange(_parser.ParseScoreboard(json));
        }

        // SPEC-033 (R-7): la liguilla de Liga MX no entra a ninguna jornada regular.
        games = ExcludeLigaMxKnockout(games, league!, week!);

        // Solo los partidos que ya pertenecen a la jornada; un mismo juego llegado por dos días se procesa una vez.
        var knownIds = matches.Select(m => m.EspnGameId).ToHashSet();
        var knownGames = games
            .Where(g => knownIds.Contains(g.EspnGameId))
            .GroupBy(g => g.EspnGameId)
            .Select(g => g.First())
            .ToList();

        // SPEC-035 (R3): "vacío" solo si ESPN respondió a todas las consultas y ningún partido de la jornada llegó.
        if (knownGames.Count == 0)
            return new SyncResult(false, 0, 0, 0, "ERROR", "No se encontraron partidos en vivo para esta jornada en ESPN.",
                ProviderReturnedEmpty: allAnswered);

        var (upserted, updated, teams) = await UpsertGamesAsync(knownGames, week!, league!);
        return new SyncResult(true, 1, upserted, teams, "L1_CALENDAR", null, MatchesUpdated: updated);
    }

    /// <summary>Validaciones comunes de SyncWeekAsync y SyncWeekLiveAsync: jornada, temporada, liga y proveedor ESPN.</summary>
    private async Task<(Week? Week, League? League, SyncResult? Error)> LoadSyncableWeekAsync(int weekId)
    {
        var week = await _unitOfWork.Weeks.GetAsync(weekId);
        if (week == null)
            return (null, null, new SyncResult(false, 0, 0, 0, "ERROR", "Jornada no encontrada."));

        var season = await _unitOfWork.Seasons.GetAsync(week.SeasonId);
        var league = season != null ? await _unitOfWork.Leagues.GetAsync(season.LeagueId) : null;
        if (season == null || league == null)
            return (null, null, new SyncResult(false, 0, 0, 0, "ERROR", "Temporada o liga no encontrada."));

        // SPEC-028: una liga de otro proveedor no se sincroniza con ESPN.
        if (!IsEspnLeague(league))
        {
            _logger.LogWarning("[ESPN] Jornada {0} omitida: la liga no usa ESPN como proveedor.", week.WeekNumber);
            return (null, null, ProviderNotEspn());
        }

        return (week, league, null);
    }

    /// <summary>Consulta la semana completa (mes o semana de ESPN) y actualiza sus partidos.</summary>
    private async Task<SyncResult> SyncWeekGamesAsync(Week week, League league, CancellationToken ct)
    {
        var (sport, leagueCode) = ResolveEspnPath(league);
        var (games, allAnswered) = await FetchGamesForWeekAsync(week, sport, leagueCode, ct);
        games = ExcludeLigaMxKnockout(games, league, week);

        if (games.Count == 0)
        {
            // SPEC-035 (R3): "vacío" solo si ESPN respondió a todas las consultas de la jornada.
            return new SyncResult(false, 0, 0, 0, "ERROR", "No se encontraron partidos para esta jornada en ESPN.",
                ProviderReturnedEmpty: allAnswered);
        }

        var (matches, updated, teams) = await UpsertGamesAsync(games, week, league);
        return new SyncResult(true, 1, matches, teams, "L1_CALENDAR", null, MatchesUpdated: updated);
    }

    /// <summary>SPEC-033 (R-7): la liguilla de Liga MX no entra a ninguna jornada regular.</summary>
    private static List<ParsedGame> ExcludeLigaMxKnockout(List<ParsedGame> games, League league, Week week) =>
        BroadcastChannelCatalog.IsLigaMx(league) && week.WeekNumber <= league.WeeksCount
            ? games.Where(g => !IsKnockoutPhase(g.SeasonSlug)).ToList()
            : games;

    /// <summary>
    /// SPEC-035 (R5): un partido en "in" siempre cuenta; los demás, salvo "post" y "postponed", cuentan desde
    /// 20 minutos antes de su hora hasta 3 horas y media después (límites incluidos).
    /// </summary>
    private static bool IsLiveCandidate(Match match, DateTime nowUtc)
    {
        if (match.StatusState == "in") return true;
        if (match.StatusState is "post" or "postponed") return false;

        var kickoff = DateTime.SpecifyKind(match.DateUtc, DateTimeKind.Utc);
        return nowUtc >= kickoff.AddMinutes(-20) && nowUtc <= kickoff.AddHours(3.5);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // IMPORT MANUAL JSON
    // ═══════════════════════════════════════════════════════════════════════════

    public async Task<SyncResult> ImportManualJsonAsync(int weekId, string rawJson)
    {
        var week = await _unitOfWork.Weeks.GetAsync(weekId);
        if (week == null)
            return new SyncResult(false, 0, 0, 0, "ERROR", "Jornada no encontrada.");

        var season = await _unitOfWork.Seasons.GetAsync(week.SeasonId);
        var league = season != null ? await _unitOfWork.Leagues.GetAsync(season.LeagueId) : null;
        if (season == null || league == null)
            return new SyncResult(false, 0, 0, 0, "ERROR", "Temporada o liga no encontrada.");

        // SPEC-028: una liga de otro proveedor no se sincroniza con ESPN.
        if (!IsEspnLeague(league))
        {
            _logger.LogWarning("[ESPN Manual] Jornada {0} omitida: la liga no usa ESPN como proveedor.", week.WeekNumber);
            return ProviderNotEspn();
        }

        try
        {
            var games = _parser.ParseScoreboard(rawJson);
            if (games.Count == 0)
                return new SyncResult(false, 0, 0, 0, "MANUAL", "El JSON no contiene partidos válidos.");

            var (matches, updated, teams) = await UpsertGamesAsync(games, week, league);
            return new SyncResult(true, 1, matches, teams, "MANUAL", null, MatchesUpdated: updated);
        }
        catch (Exception ex)
        {
            _logger.LogError("[ESPN Manual] Error al parsear JSON: {0}", ex.Message);
            return new SyncResult(false, 0, 0, 0, "MANUAL", $"Error al parsear JSON: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // MÉTODOS DE FALLBACK PRIVADOS
    // ═══════════════════════════════════════════════════════════════════════════

    private async Task<(List<ParsedWeek> weeks, string? error)> TryCalendarEndpointAsync(
        Season season, League league, CancellationToken ct)
    {
        try
        {
            var (sport, leagueCode) = ResolveEspnPath(league);

            // ESPN únicamente provee el endpoint /weeks para fútbol americano (NFL/NCAA) y basketball.
            // Para fútbol soccer (Liga MX, Premier League, etc.), ESPN no expone /weeks y organiza los partidos
            // directamente por fechas en el Scoreboard (fallback L2).
            if (sport == "soccer")
            {
                return (new List<ParsedWeek>(), "En fútbol soccer ESPN no expone endpoint /weeks; pasando directamente a Scoreboard L2.");
            }

            var url = $"{SecondaryBase}/{sport}/leagues/{leagueCode}/seasons/{season.Year}/types/{season.SeasonType}/weeks?limit=50";

            var (json, _, httpCode, latencyMs) = await FetchWithFallbackAsync(url, ct);
            if (json == null)
            {
                await TryLogFailureAsync(url, httpCode, latencyMs);
                return (new List<ParsedWeek>(), $"HTTP {httpCode}");
            }

            await LogHealthAsync(url, httpCode, true, null, latencyMs);
            var weeks = _parser.ParseCalendar(json);

            if (weeks.Count == 0)
            {
                // ESPN devuelve solo $ref por semana: se resuelve cada una para obtener sus fechas reales.
                foreach (var weekRef in _parser.ExtractCalendarRefs(json))
                {
                    var weekUrl = weekRef.Replace("http://", "https://");
                    var (weekJson, _, weekHttp, weekLatency) = await FetchWithFallbackAsync(weekUrl, ct);
                    if (weekJson == null)
                    {
                        await TryLogFailureAsync(weekUrl, weekHttp, weekLatency);
                        continue;
                    }

                    var week = _parser.ParseCalendarWeek(weekJson);
                    if (week == null) continue;
                    week.Label = $"Jornada {week.WeekNumber}";
                    weeks.Add(week);
                }
            }

            return (weeks, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (new List<ParsedWeek>(), ex.Message);
        }
    }

    private async Task<(List<ParsedWeek> weeks, string? error, bool irregular)> TryScoreboardDateRangeAsync(
        Season season, League league, CancellationToken ct)
    {
        try
        {
            var (sport, leagueCode) = ResolveEspnPath(league);
            // dates={year} trae todos los partidos del año (e.g. Clausura + Apertura de Liga MX).
            // Para el resto de ligas de fútbol se acota a la ventana real de la temporada que publica ESPN
            // (p. ej. Champions 2026-07 → 2027-07); con dates={year} se mezclaban dos temporadas.
            // (ESPN responde 400 a rangos "yyyyMMdd-yyyyMMdd", por eso se piden los años y se filtra en memoria.)
            var years = new List<int> { season.Year };
            (DateTime start, DateTime end)? window = null;
            var tournament = ResolveTournament(season, league);
            var usesWindow = (sport == "soccer" && tournament == null)
                          || sport == "hockey";
            if (usesWindow)
            {
                window = await ResolveSeasonWindowAsync(season, sport, leagueCode, ct);
                if (window.HasValue)
                    years = new[] { window.Value.start.Year, window.Value.end.Year }.Distinct().ToList();
            }

            var games = new List<ParsedGame>();
            var lastHttp = 0;
            foreach (var year in years)
            {
                var url = $"{PrimaryBase}/{sport}/{leagueCode}/scoreboard?dates={year}&limit=1000";
                var (json, _, httpCode, latencyMs) = await FetchWithFallbackAsync(url, ct);
                lastHttp = httpCode;
                if (json == null)
                {
                    await TryLogFailureAsync(url, httpCode, latencyMs);
                    continue;
                }

                await LogHealthAsync(url, httpCode, true, "Fallback L2 scoreboard date-range", latencyMs);
                var yearGames = _parser.ParseScoreboard(json);

                // ESPN no pagina: el tope duro es EspnEventLimit eventos. Si el año llega al tope, la respuesta está
                // truncada (y mezcla temporadas); se vuelve a pedir ese año mes por mes (dates=yyyyMM no se trunca).
                if (CountEvents(json) >= EspnEventLimit)
                {
                    _logger.LogWarning("[ESPN L2] dates={0} alcanzó el tope de {1} eventos; se pide mes por mes.", year, EspnEventLimit);
                    var monthly = new List<ParsedGame>();
                    for (var month = 1; month <= 12; month++)
                    {
                        var monthUrl = $"{PrimaryBase}/{sport}/{leagueCode}/scoreboard?dates={year}{month:00}&limit=1000";
                        var (monthJson, _, monthHttp, monthLatency) = await FetchWithFallbackAsync(monthUrl, ct);
                        if (monthJson == null)
                        {
                            await TryLogFailureAsync(monthUrl, monthHttp, monthLatency);
                            continue;
                        }

                        await LogHealthAsync(monthUrl, monthHttp, true, "Fallback L2 scoreboard por mes (año truncado)", monthLatency);
                        monthly.AddRange(_parser.ParseScoreboard(monthJson));
                    }

                    if (monthly.Count > 0)
                        yearGames = monthly.GroupBy(g => g.EspnGameId).Select(g => g.First()).ToList();
                }

                games.AddRange(yearGames);
            }

            if (window.HasValue)
            {
                var (ws, we) = window.Value;
                games = games
                    .Where(g => g.DateUtc >= ws && g.DateUtc < we.AddDays(1))
                    .GroupBy(g => g.EspnGameId).Select(g => g.First())
                    // Las eliminatorias (playoffs, octavos, final…) no son jornadas de temporada regular:
                    // se juegan con el módulo Pick'em, no con la quiniela por jornada.
                    .Where(g => !IsKnockoutPhase(g.SeasonSlug))
                    // La pretemporada tampoco cuenta para la quiniela por jornada.
                    .Where(g => !IsPreseason(g.SeasonSlug))
                    .ToList();
            }

            if (games.Count == 0)
                return (new List<ParsedWeek>(), lastHttp >= 400 || lastHttp == 0 ? $"HTTP {lastHttp}" : "Scoreboard vacío para el rango de fechas", false);

            // Filtrar por torneo (Clausura o Apertura)
            if (tournament == "clausura")
            {
                var filtered = games.Where(g => g.SeasonSlug == "torneo-clausura" || (g.DateUtc.Year == season.Year && g.DateUtc.Month < 7)).ToList();
                if (filtered.Count > 0) games = filtered;
            }
            else if (tournament == "apertura")
            {
                var filtered = games.Where(g => g.SeasonSlug == "torneo-apertura" || (g.DateUtc.Year == season.Year && g.DateUtc.Month >= 7)).ToList();
                if (filtered.Count > 0) games = filtered;
            }

            // SPEC-033 (R-7): en torneos de Liga MX, la liguilla (cuartos, semifinal, final) no es jornada.
            var isTournamentSeason = tournament != null;
            if (isTournamentSeason)
                games = games.Where(g => !IsKnockoutPhase(g.SeasonSlug)).ToList();

            // SPEC-033 (R-5, R-8): jornadas de Liga MX por ID conocido, jornada guardada o primera jornada libre.
            var irregular = false;
            if (isTournamentSeason && BroadcastChannelCatalog.IsLigaMx(league))
            {
                var knownWeeks = await BuildKnownLigaMxWeeksAsync(season, league);
                irregular = !EspnScoreboardParser.AssignLigaMxJornadas(games, knownWeeks);
            }

            var grouped = _parser.GroupByWeek(games);
            var weeks = grouped
                .OrderBy(kv => kv.Key)
                .Select(kv => new ParsedWeek
                {
                    WeekNumber = kv.Key,
                    StartDate  = kv.Value.Min(g => g.DateUtc).Date,
                    EndDate    = kv.Value.Max(g => g.DateUtc).Date.AddDays(1),
                    Label      = $"Jornada {kv.Key}",
                    Games      = kv.Value
                })
                .ToList();

            return (weeks, null, irregular);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (new List<ParsedWeek>(), ex.Message, false);
        }
    }

    /// <summary>
    /// SPEC-033: "clausura" | "apertura" | null. Manda el nombre de la temporada; como el nombre se puede editar
    /// al crearla, en Liga MX se usa SeasonType (1 = Clausura, 2 = Apertura) si el nombre no lo dice.
    /// </summary>
    private static string? ResolveTournament(Season season, League league)
    {
        var name = season.Name.ToLowerInvariant();
        if (name.Contains("clausura")) return "clausura";
        if (name.Contains("apertura")) return "apertura";
        if (!BroadcastChannelCatalog.IsLigaMx(league)) return null;
        return season.SeasonType switch { 1 => "clausura", 2 => "apertura", _ => null };
    }

    /// <summary>
    /// SPEC-033 (R-6): ID de partido ESPN → número de jornada, para los partidos ya guardados de la temporada.
    /// Solo cuenta jornadas 1..WeeksCount de la liga.
    /// </summary>
    private async Task<Dictionary<string, int>> BuildKnownLigaMxWeeksAsync(Season season, League league)
    {
        var weeks = (await _unitOfWork.Weeks.GetBySeasonIdAsync(season.Id)) ?? Enumerable.Empty<Week>();
        var weekNumberById = weeks
            .Where(w => w.WeekNumber <= league.WeeksCount)
            .GroupBy(w => w.Id)
            .ToDictionary(g => g.Key, g => g.First().WeekNumber);

        var matches = (await _unitOfWork.Matches.GetBySeasonIdAsync(season.Id)) ?? Enumerable.Empty<Match>();
        return matches
            .Where(m => !string.IsNullOrEmpty(m.EspnGameId) && weekNumberById.ContainsKey(m.WeekId))
            .GroupBy(m => m.EspnGameId)
            .ToDictionary(g => g.Key, g => weekNumberById[g.First().WeekId]);
    }

    /// <summary>True si el slug de fase de ESPN (season.slug) es de pretemporada ("preseason", "pre-season").</summary>
    private static bool IsPreseason(string? slug) =>
        !string.IsNullOrWhiteSpace(slug) && slug.Replace("-", "").Equals("preseason", StringComparison.OrdinalIgnoreCase);

    /// <summary>Cantidad de eventos del arreglo "events" de un scoreboard (0 si el JSON no lo trae).</summary>
    private static int CountEvents(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("events", out var ev) && ev.ValueKind == System.Text.Json.JsonValueKind.Array
            ? ev.GetArrayLength()
            : 0;
    }

    /// <summary>
    /// True si el slug de fase de ESPN (season.slug) corresponde a una fase eliminatoria o previa
    /// (p. ej. "knockout-round-playoffs", "round-of-16", "quarterfinals", "final"). "league-phase" y
    /// "regular-season" no lo son.
    /// </summary>
    public static bool IsKnockoutPhase(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return false;
        var s = slug.ToLowerInvariant();
        return s.Contains("knockout") || s.Contains("playoff") || s.Contains("play-off")
            || s.Contains("post-season") || s.Contains("postseason")
            || s.Contains("round-of") || s.Contains("quarter") || s.Contains("semi")
            || s.Contains("final") || s.Contains("preliminary") || s.Contains("qualif");
    }

    /// <summary>
    /// Ventana (inicio, fin) de la temporada vigente según ESPN (leagues[0].season del scoreboard sin fechas).
    /// Si la temporada aún no la tiene, la guarda en BD y la renombra cuando el nombre es el automático.
    /// Devuelve null si no se puede determinar (se usa entonces el año calendario).
    /// </summary>
    private async Task<(DateTime start, DateTime end)?> ResolveSeasonWindowAsync(
        Season season, string sport, string leagueCode, CancellationToken ct)
    {
        if (season.StartDate.HasValue && season.EndDate.HasValue)
            return (season.StartDate.Value.Date, season.EndDate.Value.Date);

        // Solo la temporada vigente puede tomar la ventana "actual" de ESPN.
        if (!season.IsCurrent) return null;

        try
        {
            var windowUrl = $"{PrimaryBase}/{sport}/{leagueCode}/scoreboard";
            var (json, _, windowHttp, windowLatency) = await FetchWithFallbackAsync(windowUrl, ct);
            if (json == null)
            {
                await TryLogFailureAsync(windowUrl, windowHttp, windowLatency);
                return null;
            }

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("leagues", out var leagues) || leagues.GetArrayLength() == 0) return null;
            if (!leagues[0].TryGetProperty("season", out var s)) return null;
            if (!s.TryGetProperty("startDate", out var sd) || !s.TryGetProperty("endDate", out var ed)) return null;

            var start = DateTime.Parse(sd.GetString()!, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
            var end = DateTime.Parse(ed.GetString()!, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
            if (end <= start) return null;

            var autoName = $"Temporada {season.Year}";
            season.StartDate = start;
            season.EndDate = end;
            if (season.Name == autoName && start.Year != end.Year)
                season.Name = $"Temporada {start.Year}-{end.Year % 100:00}";
            await _unitOfWork.Seasons.UpdateAsync(season);

            return (start.Date, end.Date);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[ESPN L2] No se pudo leer la ventana de temporada: {0}", ex.Message);
            return null;
        }
    }

    private static List<ParsedWeek> GenerateWeeksFromConfig(Season season, League league)
    {
        var weeks     = new List<ParsedWeek>();
        var startDate = season.StartDate ?? DateTime.UtcNow;

        for (var i = 1; i <= league.WeeksCount; i++)
        {
            var weekStart = startDate.AddDays((i - 1) * league.WeekDurationDays);
            weeks.Add(new ParsedWeek
            {
                WeekNumber = i,
                StartDate  = weekStart,
                EndDate    = weekStart.AddDays(league.WeekDurationDays),
                Label      = $"Jornada {i}"
            });
        }

        return weeks;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // FETCH MATCHES FOR A SINGLE WEEK
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Partidos de la jornada y si ESPN respondió bien a todas sus consultas (SPEC-035 R3: sin fallos HTTP ni de red).
    /// </summary>
    private async Task<(List<ParsedGame> Games, bool AllAnswered)> FetchGamesForWeekAsync(
        Week week, string sport, string leagueCode, CancellationToken ct)
    {
        if (sport == "football")
        {
            var url = $"{PrimaryBase}/football/{leagueCode}/scoreboard?week={week.WeekNumber}&seasontype=2";
            var (json, endpointUsed, httpCode, latencyMs) = await FetchWithFallbackAsync(url, ct);
            if (json != null)
            {
                await LogHealthAsync(endpointUsed, httpCode, true, null, latencyMs);
                return (_parser.ParseScoreboard(json), true);
            }
            await TryLogFailureAsync(url, httpCode, latencyMs);
            return (new List<ParsedGame>(), false);
        }

        // Para Soccer: consultar por mes(es) de la jornada (formato YYYYMM)
        var m1 = week.StartDate.ToString("yyyyMM");
        var m2 = week.EndDate.ToString("yyyyMM");
        var months = m1 == m2 ? new[] { m1 } : new[] { m1, m2 };

        var allGames = new List<ParsedGame>();
        var allAnswered = true;
        foreach (var m in months)
        {
            var url = $"{PrimaryBase}/{sport}/{leagueCode}/scoreboard?dates={m}&limit={EspnEventLimit}";
            var (json, endpointUsed, httpCode, latencyMs) = await FetchWithFallbackAsync(url, ct);
            if (json != null)
            {
                await LogHealthAsync(endpointUsed, httpCode, true, null, latencyMs);
                allGames.AddRange(_parser.ParseScoreboard(json));
            }
            else
            {
                allAnswered = false;
                await TryLogFailureAsync(url, httpCode, latencyMs);
            }
        }

        var minDate = week.StartDate.AddHours(-12);
        var maxDate = week.EndDate.AddHours(24);
        var games = allGames
            .Where(g => g.DateUtc >= minDate && g.DateUtc <= maxDate)
            .GroupBy(g => g.EspnGameId)
            .Select(g => g.First())
            .ToList();
        return (games, allAnswered);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // UPSERT HELPERS
    // ═══════════════════════════════════════════════════════════════════════════

    private async Task<SyncResult> UpsertWeeksAndSyncMatchesAsync(
        Season season, League league, List<ParsedWeek> parsedWeeks, string fallbackLevel, CancellationToken ct)
    {
        var totalWeeks   = 0;
        var totalMatches = 0;
        var totalUpdated = 0;
        var totalTeams   = 0;

        var existingWeeks = (await _unitOfWork.Weeks.GetBySeasonIdAsync(season.Id)).ToList();
        var (sport, leagueCode) = ResolveEspnPath(league);

        // Limpiar semanas sobrantes fuera del rango esperado (ej. semanas creadas previamente por ISO week)
        if (parsedWeeks.Count > 0)
        {
            var maxParsedWeek = parsedWeeks.Max(p => p.WeekNumber);
            var excessWeeks = existingWeeks.Where(w => w.WeekNumber > maxParsedWeek).ToList();
            foreach (var excess in excessWeeks)
            {
                await _unitOfWork.Weeks.DeleteAsync(excess.Id);
            }
        }

        foreach (var pw in parsedWeeks)
        {
            var existing = existingWeeks.FirstOrDefault(w => w.WeekNumber == pw.WeekNumber);
            Week week;

            if (existing == null)
            {
                week = new Week
                {
                    SeasonId    = season.Id,
                    WeekNumber  = pw.WeekNumber,
                    Name        = pw.Label,
                    StartDate   = pw.StartDate,
                    EndDate     = pw.EndDate,
                    Status      = "DRAFT",
                    Active      = true,
                    Created     = DateTime.UtcNow
                };
                await _unitOfWork.Weeks.InsertAsync(week);
                await _unitOfWork.Save(ct);
                totalWeeks++;
            }
            else
            {
                week = existing;
                var changed = false;
                if (existing.StartDate != pw.StartDate || existing.EndDate != pw.EndDate)
                {
                    existing.StartDate = pw.StartDate;
                    existing.EndDate   = pw.EndDate;
                    changed = true;
                }
                if (!string.IsNullOrEmpty(pw.Label) && pw.Label != existing.Name)
                {
                    existing.Name = pw.Label;
                    changed = true;
                }
                if (changed)
                {
                    await _unitOfWork.Weeks.UpdateAsync(existing);
                    await _unitOfWork.Save(ct);
                }
            }

            // Sync partidos de esta semana:
            // Si pw.Games ya tiene los partidos (vienen de L2 en memoria), usarlos directamente
            List<ParsedGame> games;
            if (pw.Games.Count > 0)
            {
                games = pw.Games;
            }
            else
            {
                (games, _) = await FetchGamesForWeekAsync(week, sport, leagueCode, ct);
            }

            if (games.Count > 0)
            {
                var (m, u, t) = await UpsertGamesAsync(games, week, league);
                totalMatches += m;
                totalUpdated += u;
                totalTeams   += t;
            }
        }

        return new SyncResult(true, totalWeeks, totalMatches, totalTeams, fallbackLevel, null, MatchesUpdated: totalUpdated);
    }

    private async Task<(int weeksSynced, int matchesUpserted, int teamsUpserted)> UpsertWeekStubsAsync(
        Season season, List<ParsedWeek> parsedWeeks, CancellationToken ct)
    {
        var total         = 0;
        var existingWeeks = (await _unitOfWork.Weeks.GetBySeasonIdAsync(season.Id)).ToList();

        foreach (var pw in parsedWeeks.Where(pw => !existingWeeks.Any(w => w.WeekNumber == pw.WeekNumber)))
        {
            await _unitOfWork.Weeks.InsertAsync(new Week
            {
                SeasonId   = season.Id,
                WeekNumber = pw.WeekNumber,
                Name       = pw.Label,
                StartDate  = pw.StartDate,
                EndDate    = pw.EndDate,
                Status     = "DRAFT",
                Active     = true,
                Created    = DateTime.UtcNow
            });
            total++;
        }

        await _unitOfWork.Save(ct);
        return (total, 0, 0);
    }

    /// <summary>
    /// Inserta o actualiza los partidos. Devuelve los nuevos, los que ya existían (SPEC-035: se cuentan como actualizados)
    /// y los equipos nuevos.
    /// </summary>
    private async Task<(int matchesUpserted, int matchesUpdated, int teamsUpserted)> UpsertGamesAsync(
        List<ParsedGame> games, Week week, League league)
    {
        var matchesUpserted = 0;
        var matchesUpdated  = 0;
        var teamsUpserted   = 0;
        var isLigaMx        = BroadcastChannelCatalog.IsLigaMx(league);

        foreach (var game in games)
        {
            var homeTeam = await UpsertTeamAsync(game.HomeTeam, league.Id);
            if (homeTeam == null) continue;
            if (homeTeam.Id == 0) teamsUpserted++;

            var awayTeam = await UpsertTeamAsync(game.AwayTeam, league.Id);
            if (awayTeam == null) continue;
            if (awayTeam.Id == 0) teamsUpserted++;

            await _unitOfWork.Save();

            var existing = await _unitOfWork.Matches.GetByEspnGameIdAsync(game.EspnGameId);

            if (existing == null)
            {
                await _unitOfWork.Matches.InsertAsync(new Match
                {
                    WeekId          = week.Id,
                    EspnGameId      = game.EspnGameId,
                    DateUtc         = game.DateUtc,
                    HomeTeamId      = homeTeam.Id,
                    AwayTeamId      = awayTeam.Id,
                    StatusState     = game.StatusState,
                    StatusDesc      = game.StatusDesc,
                    HomeScore       = game.HomeScore,
                    AwayScore       = game.AwayScore,
                    WinnerAbbr      = game.WinnerAbbr,
                    PostponedToDate = game.PostponedToDate,
                    Venue           = game.Venue,
                    City            = game.City,
                    LastSyncUtc     = DateTime.UtcNow,
                    // SPEC-015: canales por localía al crear el partido
                    Broadcasters       = isLigaMx ? DefaultBroadcastersFor(homeTeam) : null,
                    BroadcastersSource = isLigaMx ? BroadcastChannelCatalog.SourceRule : null,
                    Active          = true,
                    Created         = DateTime.UtcNow
                });
                matchesUpserted++;
            }
            else
            {
                // SPEC-033 (R-6): un partido de Liga MX ya guardado en otra jornada de la temporada conserva
                // esa jornada aunque ESPN lo reprograme; el resto de sus datos sí se actualiza.
                var keepWeek = false;
                if (isLigaMx && existing.WeekId != week.Id && game.EspnWeekNumber != week.WeekNumber)
                {
                    var currentWeek = await _unitOfWork.Weeks.GetAsync(existing.WeekId);
                    keepWeek = currentWeek != null && currentWeek.SeasonId == week.SeasonId;
                }
                if (!keepWeek)
                    existing.WeekId = week.Id;

                existing.DateUtc         = game.DateUtc;
                existing.StatusState     = game.StatusState;
                existing.StatusDesc      = game.StatusDesc;
                existing.PostponedToDate = game.PostponedToDate;
                existing.Venue           = game.Venue;
                existing.City            = game.City;
                existing.LastSyncUtc     = DateTime.UtcNow;

                // SPEC-015: completar canales faltantes sin pisar señales oficiales ni manuales
                if (isLigaMx && existing.Broadcasters == null)
                {
                    existing.Broadcasters       = DefaultBroadcastersFor(homeTeam);
                    existing.BroadcastersSource = BroadcastChannelCatalog.SourceRule;
                }

                // REGLA CRÍTICA: si está pospuesto no tocar scores ni WinnerAbbr
                if (game.StatusState != "postponed")
                {
                    existing.HomeScore  = game.HomeScore;
                    existing.AwayScore  = game.AwayScore;
                    existing.WinnerAbbr = game.WinnerAbbr;
                }

                await _unitOfWork.Matches.UpdateAsync(existing);
                matchesUpdated++;
            }
        }

        if (!week.FirstGameUtc.HasValue && games.Count > 0)
        {
            week.FirstGameUtc = games.Min(g => g.DateUtc);
            await _unitOfWork.Weeks.UpdateAsync(week);
        }

        await _unitOfWork.Save();
        return (matchesUpserted, matchesUpdated, teamsUpserted);
    }

    private string DefaultBroadcastersFor(Team homeTeam) =>
        BroadcastChannelCatalog.Serialize(_broadcastRules.Resolve(homeTeam.Abbreviation));

    private async Task<Team?> UpsertTeamAsync(ParsedTeam pt, int leagueId)
    {
        if (string.IsNullOrEmpty(pt.EspnTeamId)) return null;

        var existing = await _unitOfWork.Teams.GetByEspnIdAsync(leagueId, pt.EspnTeamId);
        if (existing != null)
        {
            if (existing.LogoUrl != pt.LogoUrl || existing.PrimaryColor != pt.PrimaryColor)
            {
                existing.LogoUrl      = pt.LogoUrl;
                existing.PrimaryColor = pt.PrimaryColor;
                await _unitOfWork.Teams.UpdateAsync(existing);
            }
            return existing;
        }

        var newTeam = new Team
        {
            LeagueId     = leagueId,
            EspnTeamId   = pt.EspnTeamId,
            Name         = pt.Name,
            Abbreviation = pt.Abbreviation,
            DisplayName  = pt.DisplayName,
            LogoUrl      = pt.LogoUrl,
            PrimaryColor = pt.PrimaryColor,
            Active       = true,
            Created      = DateTime.UtcNow
        };

        await _unitOfWork.Teams.InsertAsync(newTeam);
        return newTeam;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // HTTP CON FALLBACK  primario → secundario (solo ante 403)
    // ═══════════════════════════════════════════════════════════════════════════

    private async Task<(string? json, string endpoint, int httpCode, int latencyMs)> FetchWithFallbackAsync(
        string primaryUrl, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient("EspnClient");
        var sw     = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            var response = await client.GetAsync(primaryUrl, ct);
            sw.Stop();

            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(ct);
                return (json, primaryUrl, (int)response.StatusCode, (int)sw.ElapsedMilliseconds);
            }

            if ((int)response.StatusCode == 403)
            {
                _logger.LogWarning("[ESPN] Primario 403. Activando secundario para: {0}", primaryUrl);

                var secondaryUrl = primaryUrl
                    .Replace("https://site.web.api.espn.com/apis/site/v2/sports",
                             "https://site.api.espn.com/apis/site/v2/sports");

                sw.Restart();
                var secondaryResponse = await client.GetAsync(secondaryUrl, ct);
                sw.Stop();

                if (secondaryResponse.IsSuccessStatusCode)
                {
                    var json2 = await secondaryResponse.Content.ReadAsStringAsync(ct);
                    return (json2, secondaryUrl, (int)secondaryResponse.StatusCode, (int)sw.ElapsedMilliseconds);
                }

                return (null, secondaryUrl, (int)secondaryResponse.StatusCode, (int)sw.ElapsedMilliseconds);
            }

            return (null, primaryUrl, (int)response.StatusCode, (int)sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelación del llamador: no es un fallo de ESPN, se propaga tal cual.
            sw.Stop();
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogError("[ESPN] Error de red: {0}", ex.Message);
            return (null, primaryUrl, 0, (int)sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// SPEC-035 (R3): registra una respuesta fallida de ESPN (código 0 = sin respuesta). Un fallo al registrarlo
    /// no interrumpe la sincronización.
    /// </summary>
    private async Task TryLogFailureAsync(string endpoint, int httpCode, int latencyMs)
    {
        try
        {
            var message = httpCode == 0 ? "Sin respuesta de ESPN" : $"HTTP {httpCode}";
            await LogHealthAsync(endpoint, httpCode, false, message, latencyMs);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("[ESPN] No se pudo registrar el fallo de ESPN: {0}", ex.Message);
        }
    }

    private async Task LogHealthAsync(
        string endpoint, int httpCode, bool isSuccess, string? errorMessage, int latencyMs = 0)
    {
        var truncated = endpoint.Length > 250 ? endpoint[..250] : endpoint;
        await _unitOfWork.EspnHealthLogs.InsertAsync(new EspnHealthLog
        {
            EndpointTested  = truncated,
            HttpStatusCode  = httpCode,
            IsSuccess       = isSuccess,
            ErrorMessage    = errorMessage,
            LatencyMs       = latencyMs,
            CheckedAt       = DateTime.UtcNow,
            Active          = true
        });
        await _unitOfWork.Save();
    }
}
