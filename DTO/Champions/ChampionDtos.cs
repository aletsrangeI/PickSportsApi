namespace DTO.Champions;

public class ChampionsHallDto
{
    public List<SeasonChampionsDto> Seasons { get; set; } = new();
}

public class SeasonChampionsDto
{
    public int QuinielaId { get; set; }
    public string QuinielaName { get; set; } = string.Empty;
    public int SeasonId { get; set; }
    public string SeasonName { get; set; } = string.Empty;
    public List<PodiumEntryDto> DuelPodium { get; set; } = new();
    public List<PodiumEntryDto> QuinielaPodium { get; set; } = new();
    public ChampionCardDto? DuelChampion { get; set; }
    public ChampionCardDto? QuinielaChampion { get; set; }
}

public class PodiumEntryDto
{
    public int Place { get; set; }
    public int MemberId { get; set; }
    public string Alias { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
    public int Points { get; set; }
    public int Hits { get; set; }
}

public class ChampionCardDto
{
    public int MemberId { get; set; }
    public int UserId { get; set; }
    public string Alias { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
    public int Points { get; set; }
    public int TotalHits { get; set; }
    public int TotalUpsets { get; set; }
    public int WeeklyWins { get; set; }
    public int BestWeekHits { get; set; }
    public int? BestWeekNumber { get; set; }
    public int BestStreak { get; set; }
    public int LeadOverSecond { get; set; }
    public string? Record { get; set; }
    public string? CupName { get; set; }
    public string? PunishmentText { get; set; }
    public bool CanEditCup { get; set; }
}

public class UpdateQuinielaCupDto
{
    public int SeasonId { get; set; }
    public string? CupName { get; set; }
    public string? PunishmentText { get; set; }
}
