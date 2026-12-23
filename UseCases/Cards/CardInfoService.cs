using Domain.Entities;
using Interface.Persistence;

namespace UseCases.Cards;

/// <summary>Datos de la jornada que necesitan los efectos de información. Lo llena <see cref="CardPlayApplication"/>.</summary>
/// <param name="MemberId">Quien usa la carta. Nunca se espía a sí mismo.</param>
/// <param name="LeaderMemberId">Primero de la tabla general; null si aún no hay jornadas calificadas.</param>
/// <param name="WeekPicks">Todos los picks de la jornada, de todos los miembros.</param>
public sealed record CardInfoContext(int MemberId, int? LeaderMemberId, string? LeaderAlias, IReadOnlyList<Pick> WeekPicks);

/// <summary>
/// SPEC-032, entrega 2 (§6.5): líneas de texto que revelan los efectos de información. Se calculan al usar la carta
/// y se guardan en <see cref="CardUse.InfoJson"/>.
/// </summary>
public class CardInfoService
{
    private const string Empate = "EMPATE";
    private const string SideLocal = "Local";
    private const string SideTie = "Empate";
    private const string SideAway = "Visitante";
    private const int FormMatches = 5;

    private static readonly string[] InfoEffects = { "chisme", "espia", "stats", "oraculo" };

    private readonly IUnitOfWork _unitOfWork;

    public CardInfoService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public static bool IsInfoEffect(string effectKey) => InfoEffects.Contains(effectKey);

    /// <summary>Líneas reveladas por el efecto para los partidos elegidos. Vacía si el efecto no es de información.</summary>
    public async Task<IReadOnlyList<string>> BuildAsync(
        string effectKey,
        IReadOnlyList<Match> targets,
        CardInfoContext context,
        CancellationToken ct = default)
    {
        var lines = new List<string>();
        foreach (var match in targets)
        {
            switch (effectKey)
            {
                case "chisme":
                    lines.AddRange(Gossip(match, context));
                    break;
                case "espia":
                    lines.AddRange(Spy(match, context));
                    break;
                case "stats":
                    lines.AddRange(await StatsAsync(match, ct));
                    break;
                case "oraculo":
                    lines.Add(await OracleAsync(match, ct));
                    break;
            }
        }
        return lines;
    }

    /// <summary>Cuántos miembros, sin contar al que usa la carta, eligieron local, empate o visitante.</summary>
    private static IEnumerable<string> Gossip(Match match, CardInfoContext context)
    {
        var counts = context.WeekPicks
            .Where(p => p.MatchId == match.Id && p.MemberId != context.MemberId)
            .GroupBy(p => SideOf(p.PickAbbr, match))
            .ToDictionary(g => g.Key, g => g.Count());

        yield return $"{match.HomeTeam.Name}: {CountOf(counts, SideLocal)}";
        yield return $"{SideTie}: {CountOf(counts, SideTie)}";
        yield return $"{match.AwayTeam.Name}: {CountOf(counts, SideAway)}";
    }

    /// <summary>Lo que eligió el líder de la general en ese partido. Nunca el propio usuario.</summary>
    private static IEnumerable<string> Spy(Match match, CardInfoContext context)
    {
        if (context.LeaderMemberId is not int leaderId || context.LeaderAlias is null) yield break;
        if (leaderId == context.MemberId) yield break;

        var pick = context.WeekPicks.FirstOrDefault(p => p.MemberId == leaderId && p.MatchId == match.Id);
        if (pick == null) yield break;

        yield return $"{context.LeaderAlias} eligió {SideOf(pick.PickAbbr, match)}.";
    }

    /// <summary>Últimos 5 partidos de cada equipo y el historial entre ambos.</summary>
    private async Task<List<string>> StatsAsync(Match match, CancellationToken ct)
    {
        var finished = await FinishedAsync(new[] { match.HomeTeamId, match.AwayTeamId }, match.DateUtc, ct);

        var lines = new List<string>
        {
            FormLine(match.HomeTeam.Name, match.HomeTeamId, finished),
            FormLine(match.AwayTeam.Name, match.AwayTeamId, finished)
        };

        var headToHead = finished
            .Where(x => (x.HomeTeamId == match.HomeTeamId && x.AwayTeamId == match.AwayTeamId)
                        || (x.HomeTeamId == match.AwayTeamId && x.AwayTeamId == match.HomeTeamId))
            .ToList();

        if (headToHead.Count == 0)
        {
            lines.Add("Entre ellos: sin partidos anteriores.");
        }
        else
        {
            var homeWins = headToHead.Count(x => WinnerId(x) == match.HomeTeamId);
            var awayWins = headToHead.Count(x => WinnerId(x) == match.AwayTeamId);
            var draws = headToHead.Count(IsDraw);
            lines.Add($"Entre ellos: {homeWins} de {match.HomeTeam.Name}, {draws} empates, {awayWins} de {match.AwayTeam.Name}.");
        }

        return lines;
    }

    /// <summary>Puntos de los últimos 5 de cada equipo (3 por ganar, 1 por empatar) y 2 al local.</summary>
    private async Task<string> OracleAsync(Match match, CancellationToken ct)
    {
        var finished = await FinishedAsync(new[] { match.HomeTeamId, match.AwayTeamId }, match.DateUtc, ct);

        var diff = Points(finished, match.HomeTeamId) + 2 - Points(finished, match.AwayTeamId);
        var suggestion = diff >= 3 ? SideLocal : diff <= -3 ? SideAway : SideTie;

        return $"{match.HomeTeam.Name} vs {match.AwayTeam.Name}: {suggestion}";
    }

    private async Task<IReadOnlyList<Match>> FinishedAsync(IReadOnlyCollection<int> teamIds, DateTime beforeUtc, CancellationToken ct)
    {
        var repository = _unitOfWork.CardUses;
        if (repository == null) return Array.Empty<Match>();

        return await repository.GetFinishedMatchesOfTeamsAsync(teamIds, beforeUtc, ct) ?? Array.Empty<Match>();
    }

    private static string FormLine(string teamName, int teamId, IReadOnlyList<Match> finished)
    {
        var last = finished
            .Where(x => x.HomeTeamId == teamId || x.AwayTeamId == teamId)
            .Take(FormMatches)
            .ToList();

        if (last.Count == 0) return $"{teamName}: sin partidos anteriores.";

        var letters = string.Join(" ", last.Select(x => IsDraw(x) ? "E" : WinnerId(x) == teamId ? "G" : "P"));
        var word = last.Count == 1 ? "partido" : "partidos";
        return $"{teamName}: {letters} en sus últimos {last.Count} {word}.";
    }

    private static int Points(IReadOnlyList<Match> finished, int teamId) =>
        finished
            .Where(x => x.HomeTeamId == teamId || x.AwayTeamId == teamId)
            .Take(FormMatches)
            .Sum(x => IsDraw(x) ? 1 : WinnerId(x) == teamId ? 3 : 0);

    private static bool IsDraw(Match match) =>
        string.Equals(match.WinnerAbbr?.Trim(), Empate, StringComparison.OrdinalIgnoreCase);

    /// <summary>Id del equipo ganador; null si empató o no hay ganador.</summary>
    private static int? WinnerId(Match match)
    {
        if (IsDraw(match) || string.IsNullOrWhiteSpace(match.WinnerAbbr)) return null;
        return string.Equals(match.WinnerAbbr.Trim(), match.HomeTeam.Abbreviation, StringComparison.OrdinalIgnoreCase)
            ? match.HomeTeamId
            : match.AwayTeamId;
    }

    /// <summary>«Local», «Empate» o «Visitante» según el pick guardado en el partido.</summary>
    private static string SideOf(string pick, Match match)
    {
        var value = pick.Trim();
        if (value.Equals(Empate, StringComparison.OrdinalIgnoreCase)) return SideTie;
        if (value.Equals(match.HomeTeam.Abbreviation, StringComparison.OrdinalIgnoreCase)) return SideLocal;
        return SideAway;
    }

    private static int CountOf(IReadOnlyDictionary<string, int> counts, string side) =>
        counts.TryGetValue(side, out var count) ? count : 0;
}
