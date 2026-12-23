using Common;
using Domain.Entities;
using DTO.Bulletin;
using DTO.Challenges;
using DTO.Scoring;
using Interface.Persistence;
using Interface.UseCases;
using UseCases.Cards;
using UseCases.Scoring;

namespace UseCases.Bulletin;

public class BulletinApplication : IBulletinApplication
{
    private const int AnnouncementMaxLength = 2000;

    private readonly IUnitOfWork _unitOfWork;
    private readonly ScoringEngine _scoringEngine;
    private readonly IBulletinNarrativeService _narrativeService;
    private readonly LeagueDerbyDetector _derbyDetector;
    private readonly StreakCalculatorService _streakCalculator;
    private readonly IChallengeApplication? _challengeApplication;

    public BulletinApplication(
        IUnitOfWork unitOfWork,
        ScoringEngine scoringEngine,
        IBulletinNarrativeService narrativeService,
        LeagueDerbyDetector derbyDetector,
        StreakCalculatorService streakCalculator,
        IChallengeApplication? challengeApplication = null)
    {
        _unitOfWork = unitOfWork;
        _scoringEngine = scoringEngine;
        _narrativeService = narrativeService;
        _derbyDetector = derbyDetector;
        _streakCalculator = streakCalculator;
        _challengeApplication = challengeApplication;
    }

    public async Task<Response<WeeklyBulletinDto>> GetBulletinAsync(int quinielaId, int? weekId)
    {
        var response = new Response<WeeklyBulletinDto>();

        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null)
        {
            response.isSuccess = false;
            response.Message = "Quiniela no encontrada.";
            return response;
        }

        if (!quiniela.LeagueId.HasValue)
        {
            response.isSuccess = false;
            response.Message = "El boletín no está disponible para quinielas sin liga deportiva.";
            return response;
        }

        Week? week;
        if (weekId.HasValue && weekId.Value > 0)
        {
            week = await _unitOfWork.Weeks.GetAsync(weekId.Value);
        }
        else
        {
            week = await ResolveLatestEditionWeekAsync(quiniela);
        }

        if (week == null)
        {
            response.isSuccess = false;
            response.Message = weekId.HasValue
                ? "Jornada no encontrada."
                : "Aún no hay ediciones oficiales publicadas para esta quiniela.";
            return response;
        }

        if (!string.Equals(week.Status, "SCORED", StringComparison.OrdinalIgnoreCase))
        {
            response.isSuccess = false;
            response.Message = "El boletín solo está disponible para jornadas concluidas y calificadas.";
            return response;
        }

        var members = (await _unitOfWork.QuinielaMembers.GetMembersAsync(quinielaId)).ToList();
        var matches = (await _unitOfWork.Matches.GetByWeekIdAsync(week.Id)).ToList();
        var weekPicks = (await _unitOfWork.Picks.GetAllPicksForWeekAsync(quinielaId, week.Id)).ToList();

        var allPicks = (await _unitOfWork.Picks.GetAllPicksForQuinielaAsync(quinielaId)).ToList();

        // SPEC-032, entrega 2: puntos de cartas ya calificados de la temporada (semanal = los de esta jornada).
        var cardEntries = await CardPoints.LoadSeasonAsync(_unitOfWork, quinielaId, week.SeasonId);
        var standings = _scoringEngine.CalculateWeeklyStandings(members, weekPicks, matches, cardPointsByMember: CardPoints.ForWeek(cardEntries, week.WeekNumber));
        var allAwards = await _unitOfWork.WeeklyAwards.GetAllAwardsForQuinielaAsync(quinielaId);
        var generalStandings = _scoringEngine.CalculateGeneralStandings(members, allPicks, week.SeasonId, week.WeekNumber, allAwards, cardPoints: cardEntries);
        var podium = BuildPodium(standings);
        var awards = BuildAwards(quinielaId, week.Id, standings, matches, weekPicks);
        var radar = BuildRadar(generalStandings, standings, week.WeekNumber > 1);
        var pulse = BuildPulse(matches, weekPicks);
        var challenges = await LoadWeekChallengesAsync(quinielaId, week.Id);
        var championNotices = await BuildChampionNoticesAsync(quinielaId, week, members, generalStandings);

        var bulletin = await _unitOfWork.WeeklyBulletins.GetByQuinielaAndWeekAsync(quinielaId, week.Id);
        bool isEsports = await IsEsportsAsync(quiniela);
        // Auto-publicación: en cuanto la jornada está calificada se emite la edición oficial
        if (bulletin == null)
        {
            var narrativeContext = await BuildNarrativeContextAsync(quinielaId, week, podium, awards, radar, pulse, matches, challenges, isEsports);
            var narrativeResult = await _narrativeService.GenerateChronicleAsync(narrativeContext);

            bulletin = new WeeklyBulletin
            {
                QuinielaId = quinielaId,
                WeekId = week.Id,
                AdminAnnouncement = null,
                Headline = narrativeResult.Headline,
                Chronicle = narrativeResult.Chronicle,
                GeneratedByAi = narrativeResult.GeneratedByAi,
                NarrativeModel = narrativeResult.NarrativeModel,
                PublishedAtUtc = week.ScoredAt ?? DateTime.UtcNow,
                IsPublished = true,
                Active = true
            };
            await _unitOfWork.WeeklyBulletins.InsertAsync(bulletin);
        }
        else if (string.IsNullOrWhiteSpace(bulletin.Chronicle))
        {
            var narrativeContext = await BuildNarrativeContextAsync(quinielaId, week, podium, awards, radar, pulse, matches, challenges, isEsports);
            var narrativeResult = await _narrativeService.GenerateChronicleAsync(narrativeContext);
            bulletin.Headline = narrativeResult.Headline;
            bulletin.Chronicle = narrativeResult.Chronicle;
            bulletin.GeneratedByAi = narrativeResult.GeneratedByAi;
            bulletin.NarrativeModel = narrativeResult.NarrativeModel;
            await _unitOfWork.WeeklyBulletins.UpdateAsync(bulletin);
        }

        var nextWeekInfo = await BuildNextWeekInfoAsync(week);

        response.isSuccess = true;
        response.Message = $"Edición oficial de {week.DisplayNameWithArticle}.";
        response.Data = new WeeklyBulletinDto
        {
            QuinielaId = quinielaId,
            WeekId = week.Id,
            WeekNumber = week.WeekNumber,
            WeekName = week.Name,
            WeekStatus = week.Status,
            IsOfficial = true,
            WeekEndDate = week.EndDate,
            PublishedAtUtc = bulletin?.IsPublished == true ? bulletin.PublishedAtUtc : null,
            AdminAnnouncement = bulletin?.AdminAnnouncement,
            Headline = bulletin?.Headline,
            Chronicle = bulletin?.Chronicle,
            GeneratedByAi = bulletin?.GeneratedByAi ?? false,
            NarrativeModel = bulletin?.NarrativeModel,
            Podium = podium,
            Awards = awards,
            Radar = radar,
            Pulse = pulse,
            NextWeekInfo = nextWeekInfo,
            Challenges = challenges,
            ChampionNotices = championNotices
        };

        return response;
    }

    public async Task<Response<WeeklyBulletinDto>> UpdateAnnouncementAsync(int quinielaId, int weekId, int userId, UpdateAnnouncementDto dto)
    {
        var response = new Response<WeeklyBulletinDto>();

        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null)
        {
            response.isSuccess = false;
            response.Message = "Quiniela no encontrada.";
            return response;
        }

        if (!quiniela.LeagueId.HasValue)
        {
            response.isSuccess = false;
            response.Message = "El boletín no está disponible para quinielas sin liga deportiva.";
            return response;
        }

        var membership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(quinielaId, userId);
        if (membership == null || (membership.Role != "ADMIN" && membership.Role != "OWNER"))
        {
            response.isSuccess = false;
            response.Message = "Solo los administradores u owners pueden publicar anuncios en el boletín.";
            return response;
        }

        var week = await _unitOfWork.Weeks.GetAsync(weekId);
        if (week == null)
        {
            response.isSuccess = false;
            response.Message = "Jornada no encontrada.";
            return response;
        }

        if (!string.Equals(week.Status, "SCORED", StringComparison.OrdinalIgnoreCase))
        {
            response.isSuccess = false;
            response.Message = "El boletín solo está disponible para jornadas concluidas y calificadas.";
            return response;
        }

        var announcement = dto?.Announcement?.Trim();
        if (announcement != null && announcement.Length > AnnouncementMaxLength)
        {
            response.isSuccess = false;
            response.Message = $"El anuncio excede el máximo de {AnnouncementMaxLength} caracteres.";
            return response;
        }

        if (string.IsNullOrWhiteSpace(announcement))
        {
            announcement = null;
        }

        var bulletin = await _unitOfWork.WeeklyBulletins.GetByQuinielaAndWeekAsync(quinielaId, weekId);
        if (bulletin == null)
        {
            bulletin = new WeeklyBulletin
            {
                QuinielaId = quinielaId,
                WeekId = weekId,
                AdminAnnouncement = announcement,
                PublishedAtUtc = DateTime.UtcNow,
                IsPublished = true,
                Active = true
            };
            await _unitOfWork.WeeklyBulletins.InsertAsync(bulletin);
        }
        else
        {
            bulletin.AdminAnnouncement = announcement;
            bulletin.IsPublished = true;
            if (bulletin.PublishedAtUtc == default)
            {
                bulletin.PublishedAtUtc = DateTime.UtcNow;
            }
            bulletin.LastModified = DateTime.UtcNow;
            await _unitOfWork.WeeklyBulletins.UpdateAsync(bulletin);
        }

        var bulletinResponse = await GetBulletinAsync(quinielaId, weekId);
        bulletinResponse.Message = bulletinResponse.isSuccess
            ? "Anuncio del administrador actualizado correctamente."
            : bulletinResponse.Message;

        return bulletinResponse;
    }

    public async Task<Response<WeeklyBulletinDto>> RegenerateChronicleAsync(int quinielaId, int weekId, int userId)
    {
        var response = new Response<WeeklyBulletinDto>();

        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null)
        {
            response.isSuccess = false;
            response.Message = "Quiniela no encontrada.";
            return response;
        }

        if (!quiniela.LeagueId.HasValue)
        {
            response.isSuccess = false;
            response.Message = "El boletín no está disponible para quinielas sin liga deportiva.";
            return response;
        }

        var membership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(quinielaId, userId);
        if (membership == null || (membership.Role != "ADMIN" && membership.Role != "OWNER"))
        {
            response.isSuccess = false;
            response.Message = "Solo los administradores u owners pueden regenerar la crónica.";
            return response;
        }

        var week = await _unitOfWork.Weeks.GetAsync(weekId);
        if (week == null)
        {
            response.isSuccess = false;
            response.Message = "Jornada no encontrada.";
            return response;
        }

        if (!string.Equals(week.Status, "SCORED", StringComparison.OrdinalIgnoreCase))
        {
            response.isSuccess = false;
            response.Message = "El boletín solo está disponible para jornadas concluidas y calificadas.";
            return response;
        }

        var members = (await _unitOfWork.QuinielaMembers.GetMembersAsync(quinielaId)).ToList();
        var matches = (await _unitOfWork.Matches.GetByWeekIdAsync(week.Id)).ToList();
        var weekPicks = (await _unitOfWork.Picks.GetAllPicksForWeekAsync(quinielaId, week.Id)).ToList();
        var allPicks = (await _unitOfWork.Picks.GetAllPicksForQuinielaAsync(quinielaId)).ToList();

        // SPEC-032, entrega 2: puntos de cartas ya calificados de la temporada (semanal = los de esta jornada).
        var cardEntries = await CardPoints.LoadSeasonAsync(_unitOfWork, quinielaId, week.SeasonId);
        var standings = _scoringEngine.CalculateWeeklyStandings(members, weekPicks, matches, cardPointsByMember: CardPoints.ForWeek(cardEntries, week.WeekNumber));
        var allAwards = await _unitOfWork.WeeklyAwards.GetAllAwardsForQuinielaAsync(quinielaId);
        var generalStandings = _scoringEngine.CalculateGeneralStandings(members, allPicks, week.SeasonId, week.WeekNumber, allAwards, cardPoints: cardEntries);
        var podium = BuildPodium(standings);
        var awards = BuildAwards(quinielaId, week.Id, standings, matches, weekPicks);
        var radar = BuildRadar(generalStandings, standings, week.WeekNumber > 1);
        var pulse = BuildPulse(matches, weekPicks);
        var challenges = await LoadWeekChallengesAsync(quinielaId, week.Id);

        var narrativeContext = await BuildNarrativeContextAsync(quinielaId, week, podium, awards, radar, pulse, matches, challenges, await IsEsportsAsync(quiniela));
        var narrativeResult = await _narrativeService.GenerateChronicleAsync(narrativeContext);

        var bulletin = await _unitOfWork.WeeklyBulletins.GetByQuinielaAndWeekAsync(quinielaId, week.Id);
        if (bulletin == null)
        {
            bulletin = new WeeklyBulletin
            {
                QuinielaId = quinielaId,
                WeekId = week.Id,
                Headline = narrativeResult.Headline,
                Chronicle = narrativeResult.Chronicle,
                GeneratedByAi = narrativeResult.GeneratedByAi,
                NarrativeModel = narrativeResult.NarrativeModel,
                PublishedAtUtc = week.ScoredAt ?? DateTime.UtcNow,
                IsPublished = true,
                Active = true
            };
            await _unitOfWork.WeeklyBulletins.InsertAsync(bulletin);
        }
        else
        {
            bulletin.Headline = narrativeResult.Headline;
            bulletin.Chronicle = narrativeResult.Chronicle;
            bulletin.GeneratedByAi = narrativeResult.GeneratedByAi;
            bulletin.NarrativeModel = narrativeResult.NarrativeModel;
            bulletin.LastModified = DateTime.UtcNow;
            await _unitOfWork.WeeklyBulletins.UpdateAsync(bulletin);
        }

        var bulletinResponse = await GetBulletinAsync(quinielaId, weekId);
        bulletinResponse.Message = bulletinResponse.isSuccess
            ? "Crónica regenerada exitosamente."
            : bulletinResponse.Message;

        return bulletinResponse;
    }

    public async Task<Response<WeeklyBulletinDto>> UpdateChronicleAsync(int quinielaId, int weekId, int userId, UpdateChronicleDto dto)
    {
        var response = new Response<WeeklyBulletinDto>();

        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null)
        {
            response.isSuccess = false;
            response.Message = "Quiniela no encontrada.";
            return response;
        }

        if (!quiniela.LeagueId.HasValue)
        {
            response.isSuccess = false;
            response.Message = "El boletín no está disponible para quinielas sin liga deportiva.";
            return response;
        }

        var membership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(quinielaId, userId);
        if (membership == null || (membership.Role != "ADMIN" && membership.Role != "OWNER"))
        {
            response.isSuccess = false;
            response.Message = "Solo los administradores u owners pueden editar la crónica.";
            return response;
        }

        var bulletin = await _unitOfWork.WeeklyBulletins.GetByQuinielaAndWeekAsync(quinielaId, weekId);
        if (bulletin == null)
        {
            response.isSuccess = false;
            response.Message = "Boletín no encontrado.";
            return response;
        }

        bulletin.Headline = dto.Headline?.Trim();
        bulletin.Chronicle = dto.Chronicle?.Trim();
        bulletin.GeneratedByAi = false;
        bulletin.NarrativeModel = "Manual-Edit";
        bulletin.LastModified = DateTime.UtcNow;

        await _unitOfWork.WeeklyBulletins.UpdateAsync(bulletin);

        var bulletinResponse = await GetBulletinAsync(quinielaId, weekId);
        bulletinResponse.Message = bulletinResponse.isSuccess
            ? "Crónica actualizada correctamente."
            : bulletinResponse.Message;

        return bulletinResponse;
    }

    private async Task<List<string>> BuildChampionNoticesAsync(
        int quinielaId,
        Week week,
        List<QuinielaMember> members,
        List<MemberStandingDto> generalStandings)
    {
        var notices = new List<string>();
        try
        {
            var repository = _unitOfWork.ChampionAnnouncements;
            if (repository == null) return notices;

            var quiniela = members.FirstOrDefault()?.Quiniela;
            if (quiniela == null) quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
            if (quiniela == null) return notices;

            var seasonWeeks = (_unitOfWork.Weeks == null
                ? Enumerable.Empty<Week>()
                : await _unitOfWork.Weeks.GetBySeasonIdAsync(week.SeasonId) ?? Enumerable.Empty<Week>()).ToList();

            var duel = await repository.GetAsync(quinielaId, week.SeasonId, "DUEL_CHAMPION");
            if (duel != null && IsLatestStartedWeek(week, seasonWeeks, duel.AnnouncedAt))
            {
                var champion = members.FirstOrDefault(m => m.Id == duel.ChampionMemberId);
                if (champion != null)
                {
                    string? cupName = null;
                    if (_unitOfWork.Duels != null)
                    {
                        var info = await _unitOfWork.Duels.GetSeasonInfoAsync(quinielaId);
                        cupName = string.IsNullOrWhiteSpace(info?.CupName) ? null : info!.CupName!.Trim();
                    }
                    notices.Add($"¡Ya hay campeón de los duelos! {champion.Alias} se lleva {cupName ?? "la corona"} en {quiniela.Name}.");
                }
            }

            var quinielaChampion = await repository.GetAsync(quinielaId, week.SeasonId, "QUINIELA_CHAMPION");
            if (quinielaChampion != null && IsLatestStartedWeek(week, seasonWeeks, quinielaChampion.AnnouncedAt))
            {
                var season = _unitOfWork.Seasons == null ? null : await _unitOfWork.Seasons.GetAsync(week.SeasonId);
                if (season != null && season.IsFinished)
                {
                    var champion = members.FirstOrDefault(m => m.Id == quinielaChampion.ChampionMemberId);
                    if (champion != null)
                    {
                        // SPEC-032, entrega 2: con puntos de cartas el aviso cuenta puntos; sin cartas, el texto de siempre.
                        var championStanding = generalStandings.FirstOrDefault(s => s.MemberId == champion.Id);
                        var championScore = (championStanding?.CardPoints ?? 0) != 0
                            ? $"{championStanding!.Points} puntos"
                            : $"{championStanding?.Hits ?? 0} aciertos";
                        notices.Add($"¡Tenemos campeón de {quiniela.Name}! {champion.Alias} gana la temporada con {championScore}.");
                    }
                }
            }
        }
        catch
        {
            // El aviso en el Boletin es accesorio: nunca debe impedir que se emita la edicion.
        }

        return notices;
    }

    private static bool IsLatestStartedWeek(Week week, IEnumerable<Week> seasonWeeks, DateTime announcedAt)
    {
        if (week.StartDate > announcedAt) return false;
        return !seasonWeeks.Any(w => w.StartDate > week.StartDate && w.StartDate <= announcedAt);
    }

    private async Task<List<ChallengeDto>> LoadWeekChallengesAsync(int quinielaId, int weekId)
    {
        try
        {
            if (_challengeApplication != null)
            {
                return await _challengeApplication.GetChallengesByWeekAsync(quinielaId, weekId, 0);
            }

            if (_unitOfWork.Challenges != null)
            {
                var fallbackChallengeApp = new UseCases.Challenges.ChallengeApplication(
                    _unitOfWork,
                    new UseCases.Challenges.ChallengeScoringEngine(),
                    _scoringEngine);
                return await fallbackChallengeApp.GetChallengesByWeekAsync(quinielaId, weekId, 0);
            }
        }
        catch
        {
            // No bloquear la emisión del boletín si el repositorio de retos no está inicializado en pruebas
        }

        return new List<ChallengeDto>();
    }

    private async Task<BulletinNarrativeContextDto> BuildNarrativeContextAsync(
        int quinielaId,
        Week week,
        List<PodiumMemberDto> podium,
        BulletinAwardsDto awards,
        BulletinRadarDto? radar,
        BulletinPulseDto? pulse,
        List<Match> weekMatches,
        List<ChallengeDto> challenges,
        bool isEsports = false)
    {
        var season = await _unitOfWork.Seasons.GetAsync(week.SeasonId);
        var derbies = _derbyDetector.DetectDerbies(weekMatches);

        var seasonMatches = (await _unitOfWork.Matches.GetBySeasonIdAsync(week.SeasonId)).ToList();
        var streaks = _streakCalculator.CalculateNotableStreaks(seasonMatches, weekMatches);

        var matchSummaries = weekMatches
            .Where(m => string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase))
            .Select(m => $"{m.HomeTeam?.DisplayName ?? m.HomeTeam?.Name ?? "Local"} {m.HomeScore} - {m.AwayScore} {m.AwayTeam?.DisplayName ?? m.AwayTeam?.Name ?? "Visita"}{(string.IsNullOrEmpty(m.WinnerAbbr) ? "" : $" (Gana {m.WinnerAbbr})")}{(string.IsNullOrEmpty(m.Venue) ? "" : $" [Estadio: {m.Venue}]")}")
            .ToList();

        var seasonWeeks = (await _unitOfWork.Weeks.GetBySeasonIdAsync(week.SeasonId)).ToList();
        var nextWeek = seasonWeeks.FirstOrDefault(w => w.WeekNumber == week.WeekNumber + 1);
        var nextWeekMatchSummaries = new List<string>();
        if (nextWeek != null)
        {
            var nextMatches = (await _unitOfWork.Matches.GetByWeekIdAsync(nextWeek.Id)).ToList();
            nextWeekMatchSummaries = nextMatches
                .Select(m => $"{m.HomeTeam?.DisplayName ?? m.HomeTeam?.Name ?? "Local"} vs {m.AwayTeam?.DisplayName ?? m.AwayTeam?.Name ?? "Visita"}{(string.IsNullOrEmpty(m.Venue) ? "" : $" [Estadio: {m.Venue}]")}")
                .ToList();
        }

        return new BulletinNarrativeContextDto
        {
            WeekNumber = week.WeekNumber,
            WeekLabel = week.DisplayName,
            NextWeekLabel = nextWeek?.DisplayName,
            IsEsports = isEsports,
            SeasonName = season?.Name ?? $"Temporada {week.SeasonId}",
            CommunityAccuracyPct = pulse?.CommunityAccuracyPct ?? 0,
            Podium = podium,
            Favorite = pulse?.Favorite,
            RompeQuinielas = awards.RompeQuinielas,
            SurpriseKing = awards.SurpriseKing,
            Humillado = awards.Humillado,
            Somnifero = awards.Somnifero,
            EmpateFallido = awards.EmpateFallido,
            Climber = radar?.Climber,
            Faller = radar?.Faller,
            Derbies = derbies,
            Streaks = streaks,
            FinishedMatchSummaries = matchSummaries,
            NextWeekNumber = nextWeek?.WeekNumber,
            NextWeekMatchSummaries = nextWeekMatchSummaries,
            Challenges = challenges
        };
    }

    /// <summary>True si la liga de la quiniela es de PandaScore (esports). Sin liga o sin repositorio => false.</summary>
    private async Task<bool> IsEsportsAsync(Quiniela quiniela)
    {
        if (!quiniela.LeagueId.HasValue || _unitOfWork.Leagues == null) return false;

        var league = await _unitOfWork.Leagues.GetAsync(quiniela.LeagueId.Value);
        return league?.UsesEspn == false;
    }

    private async Task<Week?> ResolveLatestEditionWeekAsync(Quiniela quiniela)
    {
        // SPEC-020: la temporada es la de la quiniela (SeasonId); con null, la vigente de la liga.
        var seasonId = await QuinielaSeasonResolver.ResolveSeasonIdAsync(_unitOfWork, quiniela);
        if (seasonId == null) return null;

        var weeks = (await _unitOfWork.Weeks.GetBySeasonIdAsync(seasonId.Value)).ToList();
        if (weeks.Count == 0) return null;

        return weeks
            .Where(w => string.Equals(w.Status, "SCORED", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(w => w.WeekNumber)
            .FirstOrDefault();
    }

    private static List<PodiumMemberDto> BuildPodium(List<MemberStandingDto> standings)
    {
        return standings
            .Take(3)
            .Select(s => new PodiumMemberDto
            {
                Position = s.Rank,
                MemberId = s.MemberId,
                UserId = s.UserId,
                Alias = s.Alias,
                DisplayName = s.DisplayName,
                AvatarUrl = s.AvatarUrl,
                Hits = s.Hits,
                CardPoints = s.CardPoints,
                TotalPicks = s.TotalPicks,
                AccuracyPct = s.AccuracyPct,
                UpsetHits = s.UpsetHits,
                Humillaciones = s.Humillaciones
            })
            .ToList();
    }

    private BulletinAwardsDto BuildAwards(
        int quinielaId,
        int weekId,
        List<MemberStandingDto> standings,
        List<Match> matches,
        List<Pick> weekPicks)
    {
        var awards = new BulletinAwardsDto();

        var computedAwards = _scoringEngine.CalculateAwards(quinielaId, weekId, standings, matches, weekPicks);
        var standingByMember = standings.ToDictionary(s => s.MemberId);

        List<BulletinWinnerDto> MapWinners(string awardType)
        {
            return computedAwards
                .Where(a => a.AwardType == awardType)
                .Select(a =>
                {
                    standingByMember.TryGetValue(a.MemberId, out var standing);
                    return new BulletinWinnerDto
                    {
                        MemberId = a.MemberId,
                        Alias = standing?.Alias ?? "Anónimo",
                        DisplayName = standing?.DisplayName,
                        AvatarUrl = standing?.AvatarUrl,
                        Value = a.AwardValue1,
                        SecondaryValue = a.AwardValue2,
                        Notes = a.Notes
                    };
                })
                .ToList();
        }

        awards.Mvp = MapWinners("MVP");
        awards.SurpriseKing = MapWinners("REY_SORPRESAS");
        awards.Humillado = MapWinners("HUMILLADO");
        awards.Somnifero = MapWinners("SOMNIFERO");
        awards.EmpateFallido = MapWinners("EMPATE_FALLIDO");
        awards.RompeQuinielas = BuildRompeQuinielas(matches, weekPicks);

        return awards;
    }

    private static BulletinMatchAwardDto? BuildRompeQuinielas(List<Match> matches, List<Pick> weekPicks)
    {
        var finishedMatches = matches
            .Where(m => string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(m.WinnerAbbr))
            .ToList();

        BulletinMatchAwardDto? hardest = null;

        foreach (var match in finishedMatches)
        {
            var matchPicks = weekPicks.Where(p => p.MatchId == match.Id).ToList();
            if (matchPicks.Count == 0) continue;

            var winner = match.WinnerAbbr!.Trim().ToUpperInvariant();
            int correct = matchPicks.Count(p => string.Equals(p.PickAbbr?.Trim(), winner, StringComparison.OrdinalIgnoreCase));
            decimal accuracy = Math.Round((decimal)correct / matchPicks.Count * 100m, 1);

            if (hardest == null || accuracy < hardest.AccuracyPct)
            {
                hardest = new BulletinMatchAwardDto
                {
                    MatchLabel = $"{match.HomeTeam?.Abbreviation ?? "LOC"} vs {match.AwayTeam?.Abbreviation ?? "VIS"}",
                    WinnerAbbr = winner,
                    AccuracyPct = accuracy,
                    CorrectPicks = correct,
                    TotalPicks = matchPicks.Count,
                    Notes = $"Ganador: {winner}. Solo {correct} de {matchPicks.Count} participantes acertaron ({accuracy}%)"
                };
            }
        }

        return hardest;
    }

    /// <summary>
    /// Radar de la Tabla: mayor subida (Trepa Cerros) y mayor caída (Caída Libre) en la Tabla General.
    /// Empates en el delta se resuelven por la posición en la Tabla Semanal (mejor para subida, peor para caída).
    /// </summary>
    private static BulletinRadarDto? BuildRadar(List<MemberStandingDto> generalStandings, List<MemberStandingDto> weeklyStandings, bool hasPreviousWeek)
    {
        var movers = generalStandings.Where(s => s.RankDelta.HasValue && s.PreviousRank.HasValue).ToList();
        // Sin jornadas anteriores no hay deltas (null), pero la forma del radar se conserva para jornadas > 1: sin movimientos, Climber y Faller quedan nulos.
        if (movers.Count == 0) return hasPreviousWeek ? new BulletinRadarDto() : null;

        var weeklyByMember = weeklyStandings.ToDictionary(s => s.MemberId);
        int WeeklyRank(MemberStandingDto s) => weeklyByMember.TryGetValue(s.MemberId, out var w) ? w.Rank : int.MaxValue;

        RadarMoverDto ToMover(MemberStandingDto s) => new()
        {
            MemberId = s.MemberId,
            Alias = s.Alias,
            DisplayName = s.DisplayName,
            AvatarUrl = s.AvatarUrl,
            PreviousRank = s.PreviousRank!.Value,
            CurrentRank = s.Rank,
            PositionsDelta = s.RankDelta!.Value,
            WeeklyHits = weeklyByMember.TryGetValue(s.MemberId, out var w) ? w.Hits : 0,
            TiedCount = movers.Count(m => m.MemberId != s.MemberId && m.RankDelta == s.RankDelta)
        };

        var climber = movers
            .Where(s => s.RankDelta > 0)
            .OrderByDescending(s => s.RankDelta)
            .ThenBy(WeeklyRank)
            .FirstOrDefault();

        var faller = movers
            .Where(s => s.RankDelta < 0)
            .OrderBy(s => s.RankDelta)
            .ThenByDescending(WeeklyRank)
            .FirstOrDefault();

        return new BulletinRadarDto
        {
            Climber = climber != null ? ToMover(climber) : null,
            Faller = faller != null ? ToMover(faller) : null
        };
    }

    /// <summary>
    /// Pulso de la Jornada: efectividad comunitaria y "El Consentido" (opción no-empate con mayor consenso en un partido).
    /// </summary>
    private static BulletinPulseDto? BuildPulse(List<Match> matches, List<Pick> weekPicks)
    {
        var finishedMatches = matches
            .Where(m => string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(m.WinnerAbbr))
            .OrderBy(m => m.DateUtc)
            .ToList();

        var finishedIds = finishedMatches.Select(m => m.Id).ToHashSet();
        var finishedPicks = weekPicks.Where(p => finishedIds.Contains(p.MatchId)).ToList();
        if (finishedPicks.Count == 0) return null;

        int totalHits = finishedPicks.Count(p => p.IsHit == true);

        BulletinFavoriteDto? favorite = null;
        foreach (var match in finishedMatches)
        {
            var matchPicks = finishedPicks.Where(p => p.MatchId == match.Id).ToList();
            if (matchPicks.Count == 0) continue;

            var top = matchPicks
                .Select(p => p.PickAbbr?.Trim().ToUpperInvariant() ?? string.Empty)
                .Where(abbr => abbr.Length > 0 && abbr != "EMPATE")
                .GroupBy(abbr => abbr)
                .Select(g => new { Abbr = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .FirstOrDefault();
            if (top == null) continue;

            decimal pct = Math.Round((decimal)top.Count / matchPicks.Count * 100m, 1);
            // Partidos ordenados por fecha: solo un porcentaje estrictamente mayor desplaza al actual
            if (favorite != null && pct <= favorite.PickPct) continue;

            var team = string.Equals(match.HomeTeam?.Abbreviation, top.Abbr, StringComparison.OrdinalIgnoreCase)
                ? match.HomeTeam
                : string.Equals(match.AwayTeam?.Abbreviation, top.Abbr, StringComparison.OrdinalIgnoreCase)
                    ? match.AwayTeam
                    : null;

            favorite = new BulletinFavoriteDto
            {
                TeamName = team?.DisplayName ?? team?.Name ?? top.Abbr,
                TeamAbbr = top.Abbr,
                TeamLogoUrl = team?.LogoUrl,
                MatchLabel = $"{match.HomeTeam?.Abbreviation ?? "LOC"} vs {match.AwayTeam?.Abbreviation ?? "VIS"}",
                PickPct = pct,
                PickCount = top.Count,
                TotalPicks = matchPicks.Count,
                Won = string.Equals(match.WinnerAbbr!.Trim(), top.Abbr, StringComparison.OrdinalIgnoreCase)
            };
        }

        return new BulletinPulseDto
        {
            CommunityAccuracyPct = Math.Round((decimal)totalHits / finishedPicks.Count * 100m, 1),
            TotalHits = totalHits,
            TotalPicks = finishedPicks.Count,
            Favorite = favorite
        };
    }

    private async Task<NextWeekInfoDto?> BuildNextWeekInfoAsync(Week currentWeek)
    {
        var seasonWeeks = (await _unitOfWork.Weeks.GetBySeasonIdAsync(currentWeek.SeasonId)).ToList();
        var nextWeek = seasonWeeks.FirstOrDefault(w => w.WeekNumber == currentWeek.WeekNumber + 1);
        if (nextWeek == null) return null;

        var firstGameUtc = nextWeek.FirstGameUtc;
        if (firstGameUtc == null)
        {
            var nextMatches = (await _unitOfWork.Matches.GetByWeekIdAsync(nextWeek.Id)).ToList();
            firstGameUtc = nextMatches
                .Where(m => m.DateUtc != default)
                .OrderBy(m => m.DateUtc)
                .Select(m => (DateTime?)m.DateUtc)
                .FirstOrDefault();
        }

        return new NextWeekInfoDto
        {
            WeekId = nextWeek.Id,
            WeekNumber = nextWeek.WeekNumber,
            WeekName = nextWeek.Name,
            Status = nextWeek.Status,
            FirstGameUtc = firstGameUtc
        };
    }
}
