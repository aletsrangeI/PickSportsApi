using Common;
using Domain.Common;
using Domain.Entities;
using Domain.Gamification;
using DTO.Champions;
using DTO.Scoring;
using Interface.Persistence;
using Interface.UseCases;
using UseCases.Cards;
using UseCases.Duels;
using UseCases.Scoring;

namespace UseCases.Champions;

/// <summary>
/// SPEC-024: Salon de Campeones (podios y cartas), coronacion idempotente con push y edicion de la copa de la quiniela.
/// </summary>
public class ChampionApplication : IChampionApplication
{
    public const string DuelChampionKind = "DUEL_CHAMPION";
    public const string QuinielaChampionKind = "QUINIELA_CHAMPION";
    public const int MaxCupNameLength = 60;
    public const int MaxPunishmentLength = 200;
    private const string PushUrl = "/standings?tab=champions";

    private readonly IUnitOfWork _unitOfWork;
    private readonly ScoringEngine _scoringEngine;
    private readonly INotificationDispatcher _dispatcher;
    private readonly IAppLogger<ChampionApplication>? _logger;
    private readonly IAchievementApplication? _achievementApplication;

    public ChampionApplication(
        IUnitOfWork unitOfWork,
        ScoringEngine scoringEngine,
        INotificationDispatcher dispatcher,
        IAppLogger<ChampionApplication>? logger = null,
        IAchievementApplication? achievementApplication = null)
    {
        _unitOfWork = unitOfWork;
        _scoringEngine = scoringEngine;
        _dispatcher = dispatcher;
        _logger = logger;
        _achievementApplication = achievementApplication;
    }

    // ---------------------------------------------------------------- Salon de Campeones

    public async Task<Response<ChampionsHallDto>> GetChampionsHallAsync(int userId)
    {
        var response = new Response<ChampionsHallDto>();
        var ordered = new List<(Season Season, SeasonChampionsDto Dto)>();

        var quinielas = (await _unitOfWork.Quinielas.GetUserQuinielasAsync(userId) ?? Enumerable.Empty<Quiniela>()).ToList();
        foreach (var quiniela in quinielas)
        {
            var season = quiniela.SeasonId.HasValue
                ? await _unitOfWork.Seasons.GetAsync(quiniela.SeasonId.Value) ?? quiniela.Season
                : quiniela.Season;
            if (season == null) continue;

            var duelInfo = quiniela.GamificationEnabled ? await GetDuelSeasonInfoAsync(quiniela.Id) : null;
            var duelsClosed = quiniela.GamificationEnabled && duelInfo?.ClosedAt != null;
            if (!season.IsFinished && !duelsClosed) continue;

            var dto = new SeasonChampionsDto
            {
                QuinielaId = quiniela.Id,
                QuinielaName = quiniela.Name,
                SeasonId = season.Id,
                SeasonName = season.Name
            };

            if (quiniela.GamificationEnabled && duelInfo?.ClosedAt != null)
            {
                var duelData = await LoadDuelDataAsync(quiniela.Id);
                if (duelData != null)
                {
                    dto.DuelPodium = BuildDuelPodium(duelData);
                    var awards = await GetQuinielaAwardsAsync(quiniela.Id);
                    dto.DuelChampion = BuildDuelChampionCard(duelData, duelInfo, season, awards, userId);
                }
            }

            if (season.IsFinished)
            {
                var general = await LoadGeneralStandingsAsync(quiniela.Id, season.Id);
                var championStanding = general?.Standings.FirstOrDefault();
                if (general != null && championStanding != null && championStanding.Points > 0)
                {
                    dto.QuinielaPodium = BuildQuinielaPodium(general);
                    var cup = await GetChampionCupAsync(quiniela.Id, season.Id);
                    dto.QuinielaChampion = BuildQuinielaChampionCard(general, season, userId, cup?.CupName, cup?.PunishmentText);
                }
            }

            ordered.Add((season, dto));
        }

        response.isSuccess = true;
        response.Data = new ChampionsHallDto
        {
            Seasons = ordered
                .OrderByDescending(x => x.Season.EndDate ?? x.Season.Created)
                .ThenByDescending(x => x.Season.Id)
                .Select(x => x.Dto)
                .ToList()
        };
        return response;
    }

    // ---------------------------------------------------------------- Anuncios (idempotentes)

    public async Task AnnounceDuelChampionAsync(int quinielaId, int seasonId)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null || !quiniela.GamificationEnabled) return;
        if (quiniela.SeasonId.HasValue && quiniela.SeasonId.Value != seasonId) return;

        var info = await GetDuelSeasonInfoAsync(quinielaId);
        if (info == null || info.ClosedAt == null || info.ChampionMemberId == null) return;

        var members = await GetMembersAsync(quinielaId);
        var champion = members.FirstOrDefault(m => m.Id == info.ChampionMemberId.Value);
        if (champion == null) return;

        var announcement = await PrepareAnnouncementAsync(
            quinielaId, seasonId, DuelChampionKind, champion.Id);
        if (announcement == null) return;

        var cupName = NormalizeText(info.CupName) ?? "la corona";
        var generalContent = BuildContent(
            $"¡Ya hay campeón de los duelos! {champion.Alias} se lleva {cupName} en {quiniela.Name}.",
            DuelChampionKind, quinielaId, seasonId, champion.Id);
        var championContent = BuildContent(
            $"¡Ganaste los duelos de {quiniela.Name}! Define tu copa y el castigo.",
            DuelChampionKind, quinielaId, seasonId, champion.Id);

        await SendAnnouncementPushesAsync(announcement, champion, members, championContent, generalContent, quinielaId, seasonId);
    }

    public async Task AnnounceQuinielaChampionAsync(int quinielaId, int seasonId)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null) return;
        if (quiniela.SeasonId.HasValue && quiniela.SeasonId.Value != seasonId) return;

        var season = await _unitOfWork.Seasons.GetAsync(seasonId);
        if (season == null || !season.IsFinished) return;
        if (season.LeagueId != quiniela.LeagueId) return;

        var general = await LoadGeneralStandingsAsync(quinielaId, seasonId);
        var championStanding = general?.Standings.FirstOrDefault();
        if (general == null || championStanding == null || championStanding.Points == 0) return;

        var champion = general.Members.FirstOrDefault(m => m.Id == championStanding.MemberId);
        if (champion == null) return;

        // Antes del anuncio: PrepareAnnouncementAsync devuelve null si ya se anunció, y el trofeo aún podría faltar.
        await GrantQuinielaChampionTrophyAsync(quiniela, quinielaId, seasonId, champion);

        var announcement = await PrepareAnnouncementAsync(
            quinielaId, seasonId, QuinielaChampionKind, champion.Id);
        if (announcement == null) return;

        // SPEC-032, entrega 2: con puntos de cartas el aviso cuenta puntos; sin cartas, el texto de siempre.
        var championScore = championStanding.CardPoints != 0
            ? $"{championStanding.Points} puntos"
            : $"{championStanding.Hits} aciertos";
        var generalContent = BuildContent(
            $"¡Tenemos campeón de {quiniela.Name}! {champion.Alias} gana la temporada con {championScore}.",
            QuinielaChampionKind, quinielaId, seasonId, champion.Id);
        var championContent = BuildContent(
            $"¡Campeón de {quiniela.Name}! Tu carta ya está en el Salón de Campeones.",
            QuinielaChampionKind, quinielaId, seasonId, champion.Id);

        await SendAnnouncementPushesAsync(announcement, champion, general.Members, championContent, generalContent, quinielaId, seasonId);
    }

    /// <summary>SPEC-025 R-7: otorga Campeón de la Quiniela al usuario del primer lugar. Un fallo se registra y no impide el anuncio.</summary>
    private async Task GrantQuinielaChampionTrophyAsync(Quiniela quiniela, int quinielaId, int seasonId, QuinielaMember champion)
    {
        if (!quiniela.GamificationEnabled || _achievementApplication == null) return;

        try
        {
            var granted = await _achievementApplication.GrantAsync(
                champion.UserId, AchievementCatalog.CampeonDeQuiniela, quinielaId, seasonId);
            if (granted)
                await _unitOfWork.Save();
        }
        catch (Exception ex)
        {
            _logger?.LogError(
                "[Champions] Error al otorgar el trofeo Campeón de la Quiniela en la quiniela {0}, temporada {1} al usuario {2}: {3}",
                quinielaId, seasonId, champion.UserId, ex.Message);
        }
    }

    private async Task<ChampionAnnouncement?> PrepareAnnouncementAsync(int quinielaId, int seasonId, string kind, int championMemberId)
    {
        var repository = _unitOfWork.ChampionAnnouncements;
        if (repository == null) return null;

        var existing = await repository.GetAsync(quinielaId, seasonId, kind);
        if (existing != null && existing.ChampionMemberId == championMemberId) return null;

        if (existing == null)
        {
            var announcement = new ChampionAnnouncement
            {
                QuinielaId = quinielaId,
                SeasonId = seasonId,
                Kind = kind,
                ChampionMemberId = championMemberId,
                AnnouncedAt = DateTime.UtcNow,
                Recipients = 0,
                Active = true
            };
            await repository.InsertAsync(announcement);
            await _unitOfWork.Save();
            return announcement;
        }

        existing.ChampionMemberId = championMemberId;
        existing.AnnouncedAt = DateTime.UtcNow;
        existing.Recipients = 0;
        existing.Active = true;
        await repository.UpdateAsync(existing);
        await _unitOfWork.Save();
        return existing;
    }

    private async Task SendAnnouncementPushesAsync(
        ChampionAnnouncement announcement,
        QuinielaMember champion,
        IReadOnlyList<QuinielaMember> members,
        NotificationContent championContent,
        NotificationContent generalContent,
        int quinielaId,
        int seasonId)
    {
        var sent = 0;

        // Cada destinatario tiene su propio try: un fallo no corta el anuncio a los demás ni impide
        // guardar Recipients con lo entregado (y así el anuncio no queda sin reintento silencioso).
        sent += await DispatchAnnouncementToUserAsync(championContent, champion.UserId, announcement, quinielaId, seasonId);

        // Los demás miembros reciben el anuncio general; el campeón nunca recibe los dos.
        var otherUserIds = members
            .Where(m => m.Id != champion.Id && m.UserId > 0 && m.UserId != champion.UserId)
            .Select(m => m.UserId)
            .Distinct()
            .ToList();
        foreach (var otherUserId in otherUserIds)
        {
            sent += await DispatchAnnouncementToUserAsync(generalContent, otherUserId, announcement, quinielaId, seasonId);
        }

        try
        {
            announcement.Recipients = sent;
            await _unitOfWork.Save();
        }
        catch (Exception ex)
        {
            _logger?.LogError(
                "[Champions] Error al guardar el conteo del anuncio {0} de la quiniela {1}, temporada {2}: {3}",
                announcement.Kind, quinielaId, seasonId, ex.Message);
        }
    }

    /// <summary>Envía el aviso a un solo usuario; un error se registra y devuelve 0 entregas.</summary>
    private async Task<int> DispatchAnnouncementToUserAsync(
        NotificationContent content,
        int userId,
        ChampionAnnouncement announcement,
        int quinielaId,
        int seasonId)
    {
        try
        {
            var summary = await _dispatcher.DispatchToUserAsync(new NotificationRequest(userId, quinielaId, content));
            return summary.PushesDelivered;
        }
        catch (Exception ex)
        {
            _logger?.LogError(
                "[Champions] Error al enviar el anuncio {0} de la quiniela {1}, temporada {2} al usuario {3}: {4}",
                announcement.Kind, quinielaId, seasonId, userId, ex.Message);
            return 0;
        }
    }

    private static NotificationContent BuildContent(string message, string kind, int quinielaId, int seasonId, int championMemberId)
        => new(
            NotificationCategories.Standings,
            $"CHAMPION:{kind}:q{quinielaId}:s{seasonId}:m{championMemberId}",
            "Salón de Campeones",
            message,
            PushUrl,
            new { type = kind, quinielaId, seasonId });

    // ---------------------------------------------------------------- Copa del campeon de la quiniela

    public async Task<Response<ChampionCardDto>> UpdateQuinielaCupAsync(int quinielaId, int userId, UpdateQuinielaCupDto request)
    {
        var response = new Response<ChampionCardDto>();

        Response<ChampionCardDto> Fail(string message)
        {
            response.isSuccess = false;
            response.Message = message;
            return response;
        }

        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null) return Fail("La quiniela no existe.");
        if (request == null) return Fail("Temporada no encontrada.");

        var season = await _unitOfWork.Seasons.GetAsync(request.SeasonId);
        if (season == null || season.LeagueId != quiniela.LeagueId ||
            (quiniela.SeasonId.HasValue && quiniela.SeasonId.Value != season.Id))
        {
            return Fail("Temporada no encontrada.");
        }

        if (!season.IsFinished) return Fail("La temporada aún no ha finalizado.");

        var general = await LoadGeneralStandingsAsync(quinielaId, season.Id);
        var championStanding = general?.Standings.FirstOrDefault();
        var champion = general?.Members.FirstOrDefault(m => m.Id == championStanding?.MemberId);
        if (general == null || championStanding == null || championStanding.Points == 0 || champion == null || champion.UserId != userId)
            return Fail("Solo el campeón puede editar la copa.");

        var cupName = NormalizeText(request.CupName);
        var punishment = NormalizeText(request.PunishmentText);
        if (cupName != null && cupName.Length > MaxCupNameLength)
            return Fail("El nombre de la copa no puede pasar de 60 caracteres.");
        if (punishment != null && punishment.Length > MaxPunishmentLength)
            return Fail("El castigo no puede pasar de 200 caracteres.");

        var cupRepository = _unitOfWork.ChampionCups;
        if (cupRepository != null)
        {
            var cup = await cupRepository.GetAsync(quinielaId, season.Id);
            if (cup == null)
            {
                cup = new QuinielaChampionCup
                {
                    QuinielaId = quinielaId,
                    SeasonId = season.Id,
                    CupName = cupName,
                    PunishmentText = punishment,
                    Active = true
                };
                await cupRepository.InsertAsync(cup);
            }
            else
            {
                cup.CupName = cupName;
                cup.PunishmentText = punishment;
                await cupRepository.UpdateAsync(cup);
            }
            await _unitOfWork.Save();
        }

        response.isSuccess = true;
        response.Message = "Copa actualizada.";
        response.Data = BuildQuinielaChampionCard(general, season, userId, cupName, punishment);
        return response;
    }

    // ---------------------------------------------------------------- Construccion de datos

    private sealed record GeneralSeasonData(
        List<QuinielaMember> Members,
        List<Pick> AllPicks,
        List<WeeklyAward> Awards,
        List<MemberStandingDto> Standings);

    private sealed record DuelSeasonData(
        Dictionary<int, QuinielaMember> MembersById,
        List<DuelFixture> Fixtures,
        List<DuelApplication.DuelRow> Table);

    private async Task<List<QuinielaMember>> GetMembersAsync(int quinielaId)
        => (_unitOfWork.QuinielaMembers == null
            ? Enumerable.Empty<QuinielaMember>()
            : await _unitOfWork.QuinielaMembers.GetMembersAsync(quinielaId) ?? Enumerable.Empty<QuinielaMember>()).ToList();

    private async Task<List<WeeklyAward>> GetQuinielaAwardsAsync(int quinielaId)
        => (_unitOfWork.WeeklyAwards == null
            ? Enumerable.Empty<WeeklyAward>()
            : await _unitOfWork.WeeklyAwards.GetAllAwardsForQuinielaAsync(quinielaId) ?? Enumerable.Empty<WeeklyAward>()).ToList();

    private async Task<QuinielaDuelSeason?> GetDuelSeasonInfoAsync(int quinielaId)
        => _unitOfWork.Duels == null ? null : await _unitOfWork.Duels.GetSeasonInfoAsync(quinielaId);

    private async Task<QuinielaChampionCup?> GetChampionCupAsync(int quinielaId, int seasonId)
        => _unitOfWork.ChampionCups == null ? null : await _unitOfWork.ChampionCups.GetAsync(quinielaId, seasonId);

    private async Task<List<Week>> GetSeasonWeeksAsync(int seasonId)
        => (_unitOfWork.Weeks == null
            ? Enumerable.Empty<Week>()
            : await _unitOfWork.Weeks.GetBySeasonIdAsync(seasonId) ?? Enumerable.Empty<Week>()).ToList();

    private async Task<GeneralSeasonData?> LoadGeneralStandingsAsync(int quinielaId, int seasonId)
    {
        var members = await GetMembersAsync(quinielaId);
        if (members.Count == 0) return null;

        var allPicks = (_unitOfWork.Picks == null
            ? Enumerable.Empty<Pick>()
            : await _unitOfWork.Picks.GetAllPicksForQuinielaAsync(quinielaId) ?? Enumerable.Empty<Pick>()).ToList();
        var awards = await GetQuinielaAwardsAsync(quinielaId);
        var weeks = await GetSeasonWeeksAsync(seasonId);

        var uptoWeekNumber = weeks.Count > 0
            ? weeks.Max(w => w.WeekNumber)
            : allPicks
                .Where(p => p.Match?.Week?.SeasonId == seasonId)
                .Select(p => p.Match!.Week!.WeekNumber)
                .DefaultIfEmpty(0)
                .Max();

        // SPEC-032, entrega 2: los puntos de cartas cuentan para el campeón (Points = aciertos + cartas).
        var cardEntries = await CardPoints.LoadSeasonAsync(_unitOfWork, quinielaId, seasonId);
        var standings = _scoringEngine.CalculateGeneralStandingsWithTies(
            members, allPicks, seasonId, uptoWeekNumber, awards, cardPoints: cardEntries);
        return new GeneralSeasonData(members, allPicks, awards, standings);
    }

    private async Task<DuelSeasonData?> LoadDuelDataAsync(int quinielaId)
    {
        if (_unitOfWork.Duels == null) return null;
        var fixtures = (await _unitOfWork.Duels.GetFixturesAsync(quinielaId) ?? Enumerable.Empty<DuelFixture>()).ToList();
        var members = await GetMembersAsync(quinielaId);
        var membersById = DuelApplication.BuildMemberLookup(members, fixtures);
        var participantIds = fixtures
            .SelectMany(f => f.AwayMemberId.HasValue
                ? new[] { f.HomeMemberId, f.AwayMemberId.Value }
                : new[] { f.HomeMemberId })
            .Distinct();
        var table = DuelApplication.BuildTable(fixtures, participantIds, membersById);
        return new DuelSeasonData(membersById, fixtures, table);
    }

    // ---------------------------------------------------------------- Podios y cartas

    private static List<PodiumEntryDto> BuildQuinielaPodium(GeneralSeasonData data)
    {
        var byId = data.Members.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        var podium = new List<PodiumEntryDto>();
        foreach (var standing in data.Standings)
        {
            if (standing.Rank > 3) break;
            byId.TryGetValue(standing.MemberId, out var member);
            podium.Add(new PodiumEntryDto
            {
                Place = standing.Rank,
                MemberId = standing.MemberId,
                Alias = member?.Alias ?? standing.Alias,
                DisplayName = member?.User?.DisplayName,
                AvatarUrl = member?.User?.AvatarUrl,
                Points = standing.Points,
                Hits = standing.Hits
            });
        }
        return podium;
    }

    private static List<PodiumEntryDto> BuildDuelPodium(DuelSeasonData data)
    {
        var podium = new List<PodiumEntryDto>();
        var previousPlace = 0;
        for (var i = 0; i < data.Table.Count; i++)
        {
            var row = data.Table[i];
            var place = i > 0 && DuelApplication.IsAbsoluteTie(data.Table[i - 1], row) ? previousPlace : i + 1;
            previousPlace = place;
            if (place > 3) break;

            data.MembersById.TryGetValue(row.MemberId, out var member);
            podium.Add(new PodiumEntryDto
            {
                Place = place,
                MemberId = row.MemberId,
                Alias = member?.Alias ?? row.Alias,
                DisplayName = member?.User?.DisplayName,
                AvatarUrl = member?.User?.AvatarUrl,
                Points = row.Points,
                Hits = row.SeasonHits
            });
        }
        return podium;
    }

    private static ChampionCardDto? BuildQuinielaChampionCard(
        GeneralSeasonData data,
        Season season,
        int userId,
        string? cupName,
        string? punishmentText)
    {
        var champion = data.Standings.FirstOrDefault();
        if (champion == null) return null;
        var member = data.Members.FirstOrDefault(m => m.Id == champion.MemberId);
        var userIdValue = member?.UserId ?? champion.UserId;

        var seasonPicks = data.AllPicks
            .Where(p => p.IsHit.HasValue && p.Match?.Week != null && p.Match.Week.SeasonId == season.Id)
            .ToList();
        var championPicks = seasonPicks.Where(p => p.MemberId == champion.MemberId).ToList();
        var hitsByWeek = championPicks
            .Where(p => p.IsHit == true)
            .GroupBy(p => p.Match.Week.WeekNumber)
            .ToDictionary(g => g.Key, g => g.Count());
        var playedWeeks = championPicks.Select(p => p.Match.Week.WeekNumber).Distinct().ToList();

        int bestWeekHits = 0;
        int? bestWeekNumber = null;
        if (playedWeeks.Count > 0)
        {
            var bestWeek = playedWeeks
                .OrderByDescending(w => hitsByWeek.GetValueOrDefault(w))
                .ThenBy(w => w)
                .First();
            bestWeekHits = hitsByWeek.GetValueOrDefault(bestWeek);
            bestWeekNumber = bestWeek;
        }

        var weeklyWins = data.Awards.Count(a =>
            a.AwardType == "MVP" && a.Week?.SeasonId == season.Id && a.MemberId == champion.MemberId);
        var second = data.Standings.Count > 1 ? data.Standings[1] : null;
        var lead = second == null ? 0 : champion.Points - second.Points;

        return new ChampionCardDto
        {
            MemberId = champion.MemberId,
            UserId = userIdValue,
            Alias = member?.Alias ?? champion.Alias,
            DisplayName = member?.User?.DisplayName,
            AvatarUrl = member?.User?.AvatarUrl,
            Points = champion.Points,
            TotalHits = champion.Hits,
            TotalUpsets = champion.UpsetHits,
            WeeklyWins = weeklyWins,
            BestWeekHits = bestWeekHits,
            BestWeekNumber = bestWeekNumber,
            BestStreak = champion.BestStreak,
            LeadOverSecond = lead,
            Record = null,
            CupName = cupName,
            PunishmentText = punishmentText,
            CanEditCup = userId > 0 && userIdValue == userId
        };
    }

    private static ChampionCardDto? BuildDuelChampionCard(
        DuelSeasonData data,
        QuinielaDuelSeason info,
        Season season,
        List<WeeklyAward> awards,
        int userId)
    {
        if (info.ChampionMemberId == null) return null;
        var championId = info.ChampionMemberId.Value;
        var row = data.Table.FirstOrDefault(r => r.MemberId == championId);
        if (row == null) return null;

        data.MembersById.TryGetValue(championId, out var champion);
        var stats = DuelApplication.CalculateChampionStats(data.Fixtures, championId);
        var championIndex = data.Table.FindIndex(r => r.MemberId == championId);
        var secondRow = championIndex >= 0 && championIndex + 1 < data.Table.Count
            ? data.Table[championIndex + 1]
            : data.Table.FirstOrDefault(r => r.MemberId != championId);
        var lead = secondRow == null ? 0 : row.Points - secondRow.Points;
        var weeklyWins = awards.Count(a =>
            a.AwardType == "MVP" && a.Week?.SeasonId == season.Id && a.MemberId == championId);

        return new ChampionCardDto
        {
            MemberId = championId,
            UserId = champion?.UserId ?? 0,
            Alias = champion?.Alias ?? row.Alias,
            DisplayName = champion?.User?.DisplayName,
            AvatarUrl = champion?.User?.AvatarUrl,
            Points = row.Points,
            TotalHits = champion?.TotalHits ?? row.SeasonHits,
            TotalUpsets = champion?.TotalUpsets ?? 0,
            WeeklyWins = weeklyWins,
            BestWeekHits = stats.BestDuelHits,
            BestWeekNumber = stats.BestDuelWeekNumber,
            BestStreak = stats.BestWinStreak,
            LeadOverSecond = lead,
            Record = $"{row.Won}-{row.Drawn}-{row.Lost}",
            CupName = info.CupName,
            PunishmentText = info.PunishmentText,
            CanEditCup = userId > 0 && (champion?.UserId ?? 0) == userId
        };
    }

    private static string? NormalizeText(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
