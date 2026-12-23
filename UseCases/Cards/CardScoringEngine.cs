using Domain.Cards;
using Domain.Entities;

namespace UseCases.Cards;

/// <summary>
/// SPEC-032, entrega 2: puntos que cada uso de carta suma o resta en su jornada.
/// Puro y sin estado: no lee ni escribe nada. Los picks llegan ya evaluados y con la penalización de autollenado
/// aplicada. Nunca modifica un Pick: la tabla ordena por Hits + puntos de cartas.
/// </summary>
public static class CardScoringEngine
{
    private static readonly Pick[] NoPicks = Array.Empty<Pick>();
    private static readonly Match[] NoMatches = Array.Empty<Match>();

    /// <summary>
    /// Puntos de un uso. memberWeekPicks son los picks del miembro en la jornada; weekMatches, los partidos de la jornada.
    /// previousHits son los aciertos de su jornada calificada anterior (null si no tiene ninguna).
    /// Cero si no tiene picks o todos son autollenados.
    /// </summary>
    public static int Score(CardUse use, IReadOnlyCollection<Pick> memberWeekPicks, IReadOnlyCollection<Match> weekMatches, int? previousHits)
    {
        var picks = (memberWeekPicks ?? NoPicks).ToList();
        if (picks.Count == 0 || picks.All(p => p.IsAutoFilled)) return 0;

        var matches = (weekMatches ?? NoMatches).ToList();
        var matchesById = matches.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        var picksByMatch = picks.GroupBy(p => p.MatchId).ToDictionary(g => g.Key, g => g.First());
        var selection = CardSelection.Parse(use.SelectionJson);
        var first = selection.FirstOrDefault();
        int weekHits = picks.Count(p => p.IsHit == true);

        Match? MatchOf(int id) => matchesById.TryGetValue(id, out var m) ? m : null;
        Pick? PickOf(int id) => picksByMatch.TryGetValue(id, out var p) ? p : null;
        // Partido terminado (post con ganador) o null.
        Match? Done(int id)
        {
            var m = MatchOf(id);
            return Finished(m) ? m : null;
        }

        switch (use.EffectKey)
        {
            case "var":
            case "enroque":
            case "refuerzo":
            case "ultimo":
            case "comodin":
            {
                // Suma por partido elegido: acierta el elegido (+1) y se resta si acertó el pick guardado (-1).
                int total = 0;
                foreach (var item in selection)
                {
                    var m = Done(item.MatchId);
                    if (m == null || string.IsNullOrWhiteSpace(item.PickAbbr)) continue;
                    total += (SameAbbr(item.PickAbbr, m.WinnerAbbr) ? 1 : 0) - (Hit(PickOf(item.MatchId)) ? 1 : 0);
                }
                return total;
            }

            case "empate":
            {
                if (first == null) return 0;
                var m = Done(first.MatchId);
                var p = PickOf(first.MatchId);
                return m != null && p != null && Norm(m.WinnerAbbr) == "EMPATE" && !Hit(p) ? 1 : 0;
            }

            case "doble":
            case "liguilla":
            {
                if (first == null) return 0;
                return Hit(PickOf(first.MatchId)) && Done(first.MatchId) != null ? 1 : 0;
            }

            case "tanda":
            {
                if (first == null) return 0;
                var m = Done(first.MatchId);
                var p = PickOf(first.MatchId);
                if (m == null || p == null) return 0;
                return Hit(p) ? 1 : -1;
            }

            case "sorpresa":
            {
                if (first == null) return 0;
                var m = Done(first.MatchId);
                return m != null && m.IsUpset && Hit(PickOf(first.MatchId)) ? 2 : 0;
            }

            case "combo":
            {
                if (selection.Count == 0) return 0;
                foreach (var item in selection)
                {
                    if (Done(item.MatchId) == null || !Hit(PickOf(item.MatchId))) return 0;
                }
                return 2;
            }

            case "cero":
            {
                // Terminó 0-0; no depende del pick elegido.
                if (first == null) return 0;
                var m = Done(first.MatchId);
                return m != null && m.HomeScore == 0 && m.AwayScore == 0 ? 1 : 0;
            }

            case "dobleop":
            {
                // Gana el resultado extra y el pick guardado no acertó.
                if (first == null) return 0;
                var m = Done(first.MatchId);
                var p = PickOf(first.MatchId);
                return m != null && p != null && !Hit(p) && SameAbbr(first.PickAbbr, m.WinnerAbbr) ? 1 : 0;
            }

            case "local":
            {
                if (first == null) return 0;
                var m = Done(first.MatchId);
                var p = PickOf(first.MatchId);
                return m != null && p != null && Norm(m.WinnerAbbr) == "EMPATE" && SameAbbr(p.PickAbbr, m.HomeTeam?.Abbreviation) ? 1 : 0;
            }

            case "parejo":
            {
                if (first == null) return 0;
                var m = Done(first.MatchId);
                var p = PickOf(first.MatchId);
                if (m == null || p == null) return 0;
                int noGanaLocal = SameAbbr(m.WinnerAbbr, m.HomeTeam?.Abbreviation) ? 0 : 1;
                return noGanaLocal - (Hit(p) ? 1 : 0);
            }

            case "capitan":
            {
                // El pick guardado es el equipo elegido y ese equipo ganó.
                if (first == null) return 0;
                var m = Done(first.MatchId);
                var p = PickOf(first.MatchId);
                return m != null && p != null
                       && SameAbbr(first.PickAbbr, p.PickAbbr)
                       && SameAbbr(first.PickAbbr, m.WinnerAbbr) ? 1 : 0;
            }

            case "gafete":
            {
                // El pick guardado sigue siendo el que se repite en la selección y acertó.
                if (first == null) return 0;
                var m = Done(first.MatchId);
                var p = PickOf(first.MatchId);
                return m != null && p != null && Hit(p) && SameAbbr(p.PickAbbr, first.PickAbbr) ? 1 : 0;
            }

            case "paraguas":
            {
                bool allClosed = matches.All(m =>
                    string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(m.StatusState, "postponed", StringComparison.OrdinalIgnoreCase));
                return weekHits <= 2 && allClosed ? 1 : 0;
            }

            case "remontada":
            {
                return previousHits.HasValue && weekHits >= previousHits.Value + 3 ? 1 : 0;
            }

            default:
                // mvp, chisme, espia, stats, oraculo, cambio y medio no suman ni restan.
                return 0;
        }
    }

    /// <summary>
    /// Puntos de todos los usos de una jornada, clave = Id del uso. Calificar de nuevo produce el mismo resultado.
    /// </summary>
    public static Dictionary<int, int> ScoreWeek(
        IEnumerable<CardUse> uses,
        IEnumerable<Pick> weekPicks,
        IEnumerable<Match> weekMatches,
        IReadOnlyDictionary<int, int> previousHitsByMember)
    {
        var matches = (weekMatches ?? Enumerable.Empty<Match>()).ToList();
        var picksByMember = (weekPicks ?? Enumerable.Empty<Pick>())
            .GroupBy(p => p.MemberId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var result = new Dictionary<int, int>();

        foreach (var use in uses ?? Enumerable.Empty<CardUse>())
        {
            var memberPicks = picksByMember.TryGetValue(use.MemberId, out var list) ? list : NoPicks.ToList();
            int? previousHits = previousHitsByMember != null && previousHitsByMember.TryGetValue(use.MemberId, out var h)
                ? h
                : null;
            result[use.Id] = Score(use, memberPicks, matches, previousHits);
        }

        return result;
    }

    /// <summary>
    /// Aciertos de cada miembro en su jornada calificada más reciente anterior a weekNumber, solo de la temporada seasonId.
    /// Quien no tiene ninguna jornada calificada en esa temporada no aparece.
    /// </summary>
    public static Dictionary<int, int> PreviousHits(IEnumerable<Pick> picks, int seasonId, int weekNumber)
    {
        var rows = (picks ?? Enumerable.Empty<Pick>())
            .Where(p => p.IsHit.HasValue
                        && p.Match?.Week != null
                        && p.Match.Week.SeasonId == seasonId
                        && p.Match.Week.WeekNumber < weekNumber)
            .GroupBy(p => (p.MemberId, Week: p.Match.Week.WeekNumber))
            .Select(g => (g.Key.MemberId, g.Key.Week, Hits: g.Count(x => x.IsHit == true)));

        var result = new Dictionary<int, int>();
        foreach (var byMember in rows.GroupBy(r => r.MemberId))
        {
            result[byMember.Key] = byMember.OrderByDescending(r => r.Week).First().Hits;
        }

        return result;
    }

    private static bool Finished(Match? m) =>
        m != null && string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase)
                  && !string.IsNullOrWhiteSpace(m.WinnerAbbr);

    private static bool Hit(Pick? p) => p?.IsHit == true;

    private static string Norm(string? abbr) => (abbr ?? string.Empty).Trim().ToUpperInvariant();

    private static bool SameAbbr(string? a, string? b) => Norm(a).Length > 0 && Norm(a) == Norm(b);
}
