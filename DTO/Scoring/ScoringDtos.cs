namespace DTO.Scoring;

public class MemberStandingDto
{
    public int Rank { get; set; }
    public int? PreviousRank { get; set; }
    public int? RankDelta { get; set; }
    public int MemberId { get; set; }
    public int UserId { get; set; }
    public string Alias { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
    public int Hits { get; set; }
    /// <summary>SPEC-032: puntos ganados o perdidos con cartas. Solo se suman en la tabla general y la de la jornada.</summary>
    public int CardPoints { get; set; }
    /// <summary>Aciertos más puntos de cartas: es lo que ordena la tabla.</summary>
    public int Points => Hits + CardPoints;
    public int TotalPicks { get; set; }
    public decimal AccuracyPct { get; set; }
    public int UpsetHits { get; set; }
    public int Humillaciones { get; set; }
    public int Somniferos { get; set; }
    public int EmpatesFallidos { get; set; }
    public int CurrentStreak { get; set; }
    public int BestStreak { get; set; }
    /// <summary>SPEC-013: "FIRE" (>= 4 aciertos seguidos al final de la jornada), "ICE" (>= 4 fallos seguidos) o null.</summary>
    public string? Heat { get; set; }
    /// <summary>SPEC-013: titulo honorifico equipado (solo tabla semanal de quinielas con gamificacion).</summary>
    public string? EquippedTitle { get; set; }
}

public class QuinielaStandingsResponseDto
{
    public int QuinielaId { get; set; }
    public int WeekId { get; set; }
    public int WeekNumber { get; set; }
    public string WeekName { get; set; } = string.Empty;
    public string WeekStatus { get; set; } = string.Empty; // DRAFT, PUBLISHED, LOCKED, SCORED
    public int FinishedMatchesCount { get; set; }
    public int TotalMatchesCount { get; set; }
    public List<MemberStandingDto> WeeklyStandings { get; set; } = new();
    public List<MemberStandingDto> GeneralStandings { get; set; } = new();
}

public class AwardMatchDetailDto
{
    public int MatchId { get; set; }
    public string MatchTitle { get; set; } = string.Empty;
    public string TeamsAbbr { get; set; } = string.Empty;
    public string Score { get; set; } = string.Empty;
    public string PickAbbr { get; set; } = string.Empty;
    public string DetailText { get; set; } = string.Empty;
    public string ContextText { get; set; } = string.Empty;
}

public class WeeklyAwardDto
{
    public int Id { get; set; }
    public int QuinielaId { get; set; }
    public int WeekId { get; set; }
    public int MemberId { get; set; }
    public string MemberAlias { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
    public string AwardType { get; set; } = string.Empty; // MVP, REY_SORPRESAS, HUMILLADO, SOMNIFERO, EMPATE_FALLIDO, PARTIDO_DIFICIL
    public string AwardValue1 { get; set; } = string.Empty;
    public string? AwardValue2 { get; set; }
    public string? Notes { get; set; }
    public List<AwardMatchDetailDto> MatchDetails { get; set; } = new();
}

public class ScoreWeekResultDto
{
    public int QuinielaId { get; set; }
    public int WeekId { get; set; }
    public int ScoredMatchesCount { get; set; }
    public int PicksEvaluatedCount { get; set; }
    public int AwardsGeneratedCount { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class WhatsAppTextReportDto
{
    public string ReportType { get; set; } = string.Empty; // REMINDER, SUMMARY, PRIZE_POOL, PLAYER
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}
