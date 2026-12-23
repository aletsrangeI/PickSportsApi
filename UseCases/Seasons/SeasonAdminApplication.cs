using Common;
using DTO.Espn;
using DTO.Season;
using Interface.Persistence;
using Interface.UseCases;

namespace UseCases.Seasons;

/// <summary>SPEC-033: administración de temporadas desde la app.</summary>
public class SeasonAdminApplication : ISeasonAdminApplication
{
    private const string NoAdminMessage = "Solo un administrador puede administrar las temporadas.";
    private const string NoSyncPermissionMessage = "No tienes permiso para sincronizar esta temporada.";
    private const string LeagueNotFoundMessage = "Liga no encontrada.";
    private const string OnlyLigaMxMessage = "Por ahora solo se pueden crear temporadas de Liga MX.";
    private const string InvalidDataMessage = "Datos de la temporada inválidos.";
    private const string DuplicateMessage = "Ya existe esa temporada.";
    private const string CreateFailedMessage = "No se pudo crear la temporada.";
    private const string SeasonNotFoundMessage = "Temporada no encontrada.";
    private const string NoMatchesMessage = "La temporada no tiene partidos cargados. Sincroniza el calendario antes de marcarla como vigente.";
    private const string EspnFailedWarning = "La temporada se creó, pero no se pudo cargar el calendario. Vuelve a sincronizar.";
    private const string L3Warning = "ESPN aún no publica partidos de esta temporada.";
    private const string IrregularWarning = "El calendario tiene jornadas incompletas. Revísalo antes de marcarla como vigente.";
    private const string SetCurrentFailedMessage = "No se pudo cambiar la temporada vigente.";
    private const int DefaultWeeksCount = 17;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IEspnSyncService _espnSync;
    private readonly IAppLogger<SeasonAdminApplication> _logger;

    public SeasonAdminApplication(IUnitOfWork unitOfWork, IEspnSyncService espnSync, IAppLogger<SeasonAdminApplication> logger)
    {
        _unitOfWork = unitOfWork;
        _espnSync = espnSync;
        _logger = logger;
    }

    public async Task<Response<IEnumerable<SeasonSummaryDto>>> GetSeasonsAsync(int? leagueId)
    {
        var leagues = (await _unitOfWork.Leagues.GetAllAsync()).ToDictionary(l => l.Id);
        var seasonsList = (await _unitOfWork.Seasons.GetAllAsync())
            .Where(s => s.Active && (!leagueId.HasValue || s.LeagueId == leagueId.Value))
            .ToList();

        var now = DateTime.UtcNow;
        var currentYear = now.Year;
        var isSecondHalfOfYear = now.Month >= 7; // Julio a Diciembre = Apertura

        var dtos = new List<SeasonSummaryDto>();
        foreach (var s in seasonsList)
        {
            leagues.TryGetValue(s.LeagueId, out var league);
            var isSplitTournament = league != null && (league.Code == "mex.1" || league.Country == "México");

            bool isCurrent;
            bool computedFinished;

            if (s.IsCurrent)
            {
                isCurrent = true;
                computedFinished = false;
            }
            else if (seasonsList.Any(x => x.LeagueId == s.LeagueId && x.IsCurrent))
            {
                // Si alguna otra temporada de la misma liga tiene IsCurrent explícito en DB, esta no es actual
                isCurrent = false;
                computedFinished = s.Year < currentYear || (s.EndDate.HasValue && s.EndDate.Value < now);
            }
            else if (isSplitTournament)
            {
                // Fallback heurístico por calendario sólo si ninguna temporada de la liga tiene IsCurrent en DB
                isCurrent = s.Year == currentYear &&
                    (isSecondHalfOfYear
                        ? s.Name.Contains("Apertura", StringComparison.OrdinalIgnoreCase)
                        : s.Name.Contains("Clausura", StringComparison.OrdinalIgnoreCase));
                computedFinished = !isCurrent && isSecondHalfOfYear && s.Name.Contains("Clausura", StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                computedFinished = s.Year < currentYear || (s.EndDate.HasValue && s.EndDate.Value < now);
                isCurrent = !computedFinished;
            }

            var isFinished = s.IsFinished || computedFinished;
            var weeksCount = await CountWeeksAsync(s.Id, league?.WeeksCount ?? DefaultWeeksCount, league == null || league.UsesEspn);
            dtos.Add(ToSummary(s, isCurrent, isFinished, weeksCount));
        }

        var ordered = dtos
            .OrderByDescending(s => s.Year)
            .ThenByDescending(s => s.IsCurrent)
            .ThenBy(s => s.IsFinished)
            .ToList();

        return new Response<IEnumerable<SeasonSummaryDto>>
        {
            isSuccess = true,
            Message = "Temporadas obtenidas.",
            Data = ordered
        };
    }

    public async Task<Response<NextSeasonSuggestionDto>> GetNextSuggestionAsync(int leagueId, int userId)
    {
        if (!await IsAdminAsync(userId))
            return Fail<NextSeasonSuggestionDto>(NoAdminMessage);

        var league = await _unitOfWork.Leagues.GetAsync(leagueId);
        if (league == null)
            return Fail<NextSeasonSuggestionDto>(LeagueNotFoundMessage);
        if (league.Code != "mex.1")
            return Fail<NextSeasonSuggestionDto>(OnlyLigaMxMessage);

        var last = (await _unitOfWork.Seasons.GetAllAsync())
            .Where(s => s.Active && s.LeagueId == leagueId)
            .OrderByDescending(s => s.Year)
            .ThenByDescending(s => s.SeasonType)
            .FirstOrDefault();

        NextSeasonSuggestionDto suggestion;
        if (last == null)
        {
            var built = SeasonProvisioner.BuildSeason(league, DateTime.UtcNow);
            suggestion = new NextSeasonSuggestionDto(league.Id, built.Name, built.Year, built.SeasonType);
        }
        else if (last.SeasonType == 2)
        {
            // Después de Apertura N viene Clausura N+1
            suggestion = new NextSeasonSuggestionDto(leagueId, $"Clausura {last.Year + 1}", last.Year + 1, 1);
        }
        else
        {
            // Después de Clausura N viene Apertura N
            suggestion = new NextSeasonSuggestionDto(leagueId, $"Apertura {last.Year}", last.Year, 2);
        }

        return new Response<NextSeasonSuggestionDto>
        {
            isSuccess = true,
            Message = "Siguiente temporada sugerida.",
            Data = suggestion
        };
    }

    public async Task<Response<SeasonAdminResultDto>> CreateAsync(CreateSeasonDto request, int userId, CancellationToken ct = default)
    {
        if (!await IsAdminAsync(userId))
            return Fail<SeasonAdminResultDto>(NoAdminMessage);

        if (request == null)
            return Fail<SeasonAdminResultDto>(InvalidDataMessage);

        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100
            || request.Year < 2026 || request.Year > 2100
            || request.SeasonType is not (1 or 2))
            return Fail<SeasonAdminResultDto>(InvalidDataMessage);

        var league = await _unitOfWork.Leagues.GetAsync(request.LeagueId);
        if (league == null)
            return Fail<SeasonAdminResultDto>(LeagueNotFoundMessage);
        if (league.Code != "mex.1")
            return Fail<SeasonAdminResultDto>(OnlyLigaMxMessage);

        var duplicated = (await _unitOfWork.Seasons.GetAllAsync()).Any(s =>
            s.LeagueId == request.LeagueId && s.Year == request.Year && s.SeasonType == request.SeasonType);
        if (duplicated)
            return Fail<SeasonAdminResultDto>(DuplicateMessage);

        // Sin StartDate/EndDate: EspnKnockoutSyncService los usa como ventana y descartaría la Liguilla.
        var season = new Domain.Entities.Season
        {
            LeagueId = request.LeagueId,
            Year = request.Year,
            SeasonType = request.SeasonType,
            Name = name,
            IsCurrent = false,
            Active = true,
            Created = DateTime.UtcNow
        };

        try
        {
            if (!await _unitOfWork.Seasons.InsertAsync(season))
                return Fail<SeasonAdminResultDto>(CreateFailedMessage);
        }
        catch (Exception ex) when (IsDbUpdateException(ex))
        {
            // Índice único en BD: una petición paralela ya insertó la misma temporada
            return Fail<SeasonAdminResultDto>(DuplicateMessage);
        }

        string? warning;
        try
        {
            var sync = await _espnSync.SyncFullSeasonAsync(season.Id, ct);
            warning = !sync.IsSuccess ? EspnFailedWarning
                : sync.FallbackLevel == "L3_CONFIG" ? L3Warning
                : sync.IrregularCalendar ? IrregularWarning
                : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("[SPEC-033] Excepción al sincronizar la temporada {0}: {1}", season.Id, ex.Message);
            warning = EspnFailedWarning;
        }

        var weeksCount = await CountWeeksAsync(season.Id, league.WeeksCount, league.UsesEspn);
        var matchesCount = (await _unitOfWork.Matches.GetBySeasonIdAsync(season.Id)).Count();

        return new Response<SeasonAdminResultDto>
        {
            isSuccess = true,
            Message = "Temporada creada.",
            Data = new SeasonAdminResultDto(ToSummary(season, false, false, weeksCount), weeksCount, matchesCount, warning)
        };
    }

    public async Task<Response<SyncResult>> SyncAsync(int seasonId, int userId, CancellationToken ct = default)
    {
        var season = await _unitOfWork.Seasons.GetAsync(seasonId);
        if (season == null)
            return Fail<SyncResult>(SeasonNotFoundMessage);

        if (!await CanSyncAsync(season.LeagueId, userId))
            return Fail<SyncResult>(NoSyncPermissionMessage);

        var result = await _espnSync.SyncFullSeasonAsync(seasonId, ct);

        if (!result.IsSuccess && result.FallbackLevel == "ERROR")
        {
            return new Response<SyncResult>
            {
                isSuccess = false,
                Message = result.ErrorMessage ?? "Error al sincronizar.",
                Data = result
            };
        }

        var message = result.FallbackLevel switch
        {
            "L1_CALENDAR" => $"Temporada sincronizada desde calendario ESPN. {result.WeeksSynced} jornadas, {result.MatchesUpserted + result.MatchesUpdated} partidos.",
            "L2_SCOREBOARD" => $"Temporada sincronizada via scoreboard (fallback L2). {result.WeeksSynced} jornadas, {result.MatchesUpserted + result.MatchesUpdated} partidos.",
            "L3_CONFIG" => $"Jornadas generadas por configuración (fallback L3). {result.WeeksSynced} semanas creadas sin partidos — sincroniza cada jornada manualmente.",
            _ => $"Temporada sincronizada. Nivel: {result.FallbackLevel}."
        };

        if (result.IrregularCalendar)
            message = $"{message} {IrregularWarning}";

        return new Response<SyncResult>
        {
            isSuccess = true,
            Message = message,
            Data = result
        };
    }

    public async Task<Response<SeasonSummaryDto>> SetCurrentAsync(int seasonId, int userId)
    {
        if (!await IsAdminAsync(userId))
            return Fail<SeasonSummaryDto>(NoAdminMessage);

        var season = await _unitOfWork.Seasons.GetAsync(seasonId);
        if (season == null || !season.Active)
            return Fail<SeasonSummaryDto>(SeasonNotFoundMessage);

        var matches = await _unitOfWork.Matches.GetBySeasonIdAsync(seasonId);
        if (!matches.Any())
            return Fail<SeasonSummaryDto>(NoMatchesMessage);

        var league = await _unitOfWork.Leagues.GetAsync(season.LeagueId);

        try
        {
            await _unitOfWork.BeginTransactionAsync();

            var otherCurrentIds = (await _unitOfWork.Seasons.GetAllAsync())
                .Where(s => s.LeagueId == season.LeagueId && s.Id != seasonId && s.IsCurrent)
                .Select(s => s.Id)
                .ToList();

            foreach (var id in otherCurrentIds)
            {
                // Se relee antes de modificar: UpdateAsync copia la fila entera
                var other = await _unitOfWork.Seasons.GetAsync(id);
                other.IsCurrent = false;
                await _unitOfWork.Seasons.UpdateAsync(other);
            }

            var target = await _unitOfWork.Seasons.GetAsync(seasonId);
            target.IsCurrent = true;
            await _unitOfWork.Seasons.UpdateAsync(target);

            await _unitOfWork.CommitTransactionAsync();
        }
        catch (Exception ex)
        {
            await _unitOfWork.RollbackTransactionAsync();
            _logger.LogError("[SPEC-033] No se pudo marcar vigente la temporada {0}: {1}", seasonId, ex.Message);
            return Fail<SeasonSummaryDto>(SetCurrentFailedMessage);
        }

        var weeksCount = await CountWeeksAsync(seasonId, league?.WeeksCount ?? DefaultWeeksCount, league == null || league.UsesEspn);

        return new Response<SeasonSummaryDto>
        {
            isSuccess = true,
            Message = "Temporada vigente actualizada.",
            Data = ToSummary(season, true, season.IsFinished, weeksCount)
        };
    }

    /// <summary>SPEC-035: true si el usuario está activo y es ADMIN del sistema.</summary>
    public Task<bool> IsGlobalAdminAsync(int userId) => IsAdminAsync(userId);

    /// <summary>
    /// SPEC-035: ADMIN del sistema, u OWNER/ADMIN de una quiniela de la liga de la jornada.
    /// Jornada o temporada inexistentes dan false. Para ADMIN no se lee la jornada.
    /// </summary>
    public async Task<bool> CanSyncWeekAsync(int weekId, int userId)
    {
        if (await IsAdminAsync(userId))
            return true;

        var week = await _unitOfWork.Weeks.GetAsync(weekId);
        if (week == null)
            return false;

        var season = await _unitOfWork.Seasons.GetAsync(week.SeasonId);
        if (season == null)
            return false;

        return await CanSyncAsync(season.LeagueId, userId);
    }

    private async Task<bool> IsAdminAsync(int userId)
    {
        var user = await _unitOfWork.Users.GetAsync(userId);
        return user is { Active: true } && user.Role == "ADMIN";
    }

    private async Task<bool> CanSyncAsync(int leagueId, int userId)
    {
        if (await IsAdminAsync(userId))
            return true;

        var managedQuinielaIds = (await _unitOfWork.QuinielaMembers.GetByUserIdAsync(userId))
            .Where(m => m.Active && (m.Role == "OWNER" || m.Role == "ADMIN"))
            .Select(m => m.QuinielaId)
            .ToHashSet();
        if (managedQuinielaIds.Count == 0)
            return false;

        return (await _unitOfWork.Quinielas.GetByLeagueIdAsync(leagueId))
            .Any(q => managedQuinielaIds.Contains(q.Id));
    }

    /// <summary>
    /// Cuenta las jornadas activas. Las ligas de proveedor sin jornadas fijas (SPEC-028, p. ej. PandaScore)
    /// no recortan por WeeksCount: su calendario no tiene tope regular numerado por ESPN.
    /// </summary>
    private async Task<int> CountWeeksAsync(int seasonId, int weeksLimit, bool usesEspn = true)
        => (await _unitOfWork.Weeks.GetBySeasonIdAsync(seasonId))
            .Count(w => w.Active && (!usesEspn || w.WeekNumber <= weeksLimit));

    private static SeasonSummaryDto ToSummary(Domain.Entities.Season season, bool isCurrent, bool isFinished, int weeksCount) => new()
    {
        Id = season.Id,
        LeagueId = season.LeagueId,
        Name = season.Name,
        Year = season.Year,
        IsCurrent = isCurrent,
        IsFinished = isFinished,
        IsClosed = season.IsFinished,
        FinishedSilently = season.FinishedSilently,
        Status = isFinished ? "FINISHED" : (season.StartDate.HasValue && season.StartDate.Value > DateTime.UtcNow ? "UPCOMING" : "ACTIVE"),
        StartDate = season.StartDate,
        EndDate = season.EndDate,
        WeeksCount = weeksCount
    };

    private static Response<T> Fail<T>(string message) => new()
    {
        isSuccess = false,
        Message = message
    };

    private static bool IsDbUpdateException(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if (e.GetType().Name == "DbUpdateException") return true;
        return false;
    }
}
