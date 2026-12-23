using Domain.Entities;
using M = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>Constructores de escenarios compartidos por las pruebas de trofeos (SPEC-013).</summary>
internal static class TrophyScenario
{
    public static M Match(int id, int weekId, int seasonId = 1, int day = 0, bool upset = false) => new()
    {
        Id = id,
        WeekId = weekId,
        Week = new Week { Id = weekId, SeasonId = seasonId, WeekNumber = weekId },
        StatusState = "post",
        WinnerAbbr = "A",
        IsUpset = upset,
        DateUtc = new DateTime(2026, 8, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day)
    };

    public static Pick Pick(int memberId, M match, bool? hit, bool upsetHit = false, bool auto = false) => new()
    {
        MemberId = memberId,
        MatchId = match.Id,
        Match = match,
        IsHit = hit,
        IsUpsetHit = upsetHit,
        IsAutoFilled = auto,
        PickAbbr = hit == true ? "A" : "B"
    };

    public static List<QuinielaMember> Members(int count) =>
        Enumerable.Range(1, count).Select(i => new QuinielaMember { Id = i, UserId = 100 + i, Alias = $"M{i}" }).ToList();

    /// <summary>Una jornada con <paramref name="count"/> partidos; devuelve los partidos.</summary>
    public static List<M> WeekMatches(int weekId, int count, int seasonId = 1, int firstMatchId = 0)
    {
        int start = firstMatchId > 0 ? firstMatchId : weekId * 100;
        return Enumerable.Range(0, count).Select(i => Match(start + i, weekId, seasonId, day: weekId * 10 + i)).ToList();
    }
}
