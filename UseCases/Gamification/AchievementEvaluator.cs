using Domain.Entities;
using Domain.Gamification;
using UseCases.Scoring;

namespace UseCases.Gamification;

/// <summary>
/// SPEC-025: motor puro que mide el progreso de cada miembro con los picks de UNA temporada y decide que niveles cumple.
/// No toca repositorios. Los trofeos unicos (campeones y Coleccionista) los resuelve la aplicacion.
/// </summary>
public class AchievementEvaluator
{
    /// <summary>Miembros activos con pick calificado que exige una jornada (o un partido) para contar en las familias de ranking.</summary>
    private const int MinActiveMembers = 4;
    private const int PerfectWeekMinMatches = 9;
    private const int PodiumPlaces = 3;
    private const string MvpAward = "MVP";

    private readonly ScoringEngine _scoringEngine;

    public AchievementEvaluator(ScoringEngine? scoringEngine = null)
    {
        _scoringEngine = scoringEngine ?? new ScoringEngine();
    }

    /// <param name="members">Miembros activos de la quiniela.</param>
    /// <param name="seasonPicks">Picks de jornadas REGULARES de una sola temporada (con Match cargado).</param>
    /// <param name="seasonAwards">Galardones de la quiniela (se filtran por las jornadas de seasonPicks).</param>
    /// <param name="realMatchIdsByWeek">Partidos reales por jornada (sin pospuestos).</param>
    /// <returns>Progreso por MemberId; una entrada por cada miembro recibido.</returns>
    public Dictionary<int, MemberProgress> Measure(
        IReadOnlyList<QuinielaMember> members,
        IReadOnlyList<Pick> seasonPicks,
        IReadOnlyList<WeeklyAward> seasonAwards,
        IReadOnlyDictionary<int, HashSet<int>>? realMatchIdsByWeek = null)
    {
        // Los picks huerfanos (sin jornada) no cuentan para nada.
        var picks = seasonPicks.Where(p => WeekKey(p) != 0).ToList();
        var activeIds = members.Select(m => m.Id).ToHashSet();
        var picksByWeek = picks.GroupBy(WeekKey).ToDictionary(g => g.Key, g => g.ToList());

        // Jornada calificada: tiene al menos un pick con IsHit.
        var qualifiedWeeks = picksByWeek
            .Where(kv => kv.Value.Any(p => p.IsHit.HasValue))
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        // Jornada con ranking: al menos MinActiveMembers miembros activos con pick calificado.
        var rankedWeeks = qualifiedWeeks
            .Where(kv => kv.Value
                .Where(p => p.IsHit.HasValue && activeIds.Contains(p.MemberId))
                .Select(p => p.MemberId)
                .Distinct()
                .Count() >= MinActiveMembers)
            .Select(kv => kv.Key)
            .ToHashSet();

        // Partidos REALES de cada jornada. Sin ese dato se usan los partidos que tienen picks.
        HashSet<int> RealMatchIds(int weekKey) =>
            realMatchIdsByWeek != null && realMatchIdsByWeek.TryGetValue(weekKey, out var ids)
                ? ids
                : picksByWeek[weekKey].Select(p => p.MatchId).ToHashSet();

        // SOLO_YO_LO_VI: partido con >= MinActiveMembers miembros activos con pick calificado y exactamente 1 acierto.
        var soloYoLoVi = new Dictionary<int, int>();
        foreach (var matchGroup in picks
                     .Where(p => activeIds.Contains(p.MemberId) && p.IsHit.HasValue)
                     .GroupBy(p => p.MatchId))
        {
            if (matchGroup.Select(p => p.MemberId).Distinct().Count() < MinActiveMembers) continue;
            var hitters = matchGroup.Where(p => p.IsHit == true).Select(p => p.MemberId).Distinct().ToList();
            if (hitters.Count == 1)
            {
                soloYoLoVi[hitters[0]] = soloYoLoVi.GetValueOrDefault(hitters[0]) + 1;
            }
        }

        // EN_EL_PODIO: Top 3 (con al menos un acierto) de cada jornada con ranking.
        var podio = new Dictionary<int, int>();
        foreach (var weekKey in rankedWeeks)
        {
            var weekPicks = picksByWeek[weekKey];
            var matches = weekPicks
                .Select(p => p.Match)
                .Where(m => m != null)
                .GroupBy(m => m.Id)
                .Select(g => g.First())
                .ToList();
            var standings = _scoringEngine.CalculateWeeklyStandings(members, weekPicks, matches);
            // Ranking de competicion: el umbral son los aciertos de quien ocupa el puesto 3 (o el ultimo si hay menos);
            // los empatados en ese umbral tambien llegan al podio.
            var ordered = standings.OrderByDescending(s => s.Hits).ToList();
            if (ordered.Count == 0) continue;
            int threshold = ordered[Math.Min(PodiumPlaces, ordered.Count) - 1].Hits;
            foreach (var s in standings.Where(s => s.Hits >= threshold && s.Hits > 0))
            {
                podio[s.MemberId] = podio.GetValueOrDefault(s.MemberId) + 1;
            }
        }

        // REY_DE_LA_JORNADA: jornadas DISTINTAS con galardon MVP, solo jornadas con ranking.
        var mvpWeeks = seasonAwards
            .Where(a => a.AwardType == MvpAward && rankedWeeks.Contains(a.WeekId) && activeIds.Contains(a.MemberId))
            .GroupBy(a => a.MemberId)
            .ToDictionary(g => g.Key, g => g.Select(a => a.WeekId).Distinct().Count());

        var picksByMember = picks.GroupBy(p => p.MemberId).ToDictionary(g => g.Key, g => g.ToList());
        var result = new Dictionary<int, MemberProgress>();

        foreach (var member in members)
        {
            var mine = picksByMember.GetValueOrDefault(member.Id) ?? new List<Pick>();
            var graded = mine.Where(p => p.IsHit.HasValue).ToList();

            int racha = 0;
            int jornadaGrande = 0;
            int constancia = 0;
            bool perfectWeek = false;

            foreach (var group in mine.GroupBy(WeekKey))
            {
                var weekKey = group.Key;
                var weekPicks = group.ToList();

                // La racha se corta por un pick sin calificar o fallado, y nunca continua entre jornadas.
                racha = Math.Max(racha, MaxHitStreak(weekPicks));
                jornadaGrande = Math.Max(jornadaGrande, weekPicks.Count(p => p.IsHit == true));

                if (!qualifiedWeeks.ContainsKey(weekKey) || !weekPicks.Any(p => p.IsHit.HasValue)) continue;

                var realIds = RealMatchIds(weekKey);
                var pickedIds = weekPicks.Select(p => p.MatchId).ToHashSet();
                bool coversWeek = realIds.Count > 0 && realIds.All(pickedIds.Contains);

                // Solo cuentan los picks de partidos reales: un pospuesto autollenado no anula la jornada (R-5).
                if (coversWeek && weekPicks.Where(p => realIds.Contains(p.MatchId)).All(p => !p.IsAutoFilled))
                {
                    constancia++;
                }

                if (realIds.Count >= PerfectWeekMinMatches
                    && realIds.All(id => weekPicks.Any(p => p.MatchId == id && p.IsHit == true)))
                {
                    perfectWeek = true;
                }
            }

            var values = new Dictionary<string, int>
            {
                [AchievementCatalog.RachaDeFuego] = racha,
                [AchievementCatalog.CazadorDeSorpresas] = graded.Count(p => p.IsUpsetHit),
                [AchievementCatalog.Punteria] = graded.Count(p => p.IsHit == true),
                [AchievementCatalog.SoloYoLoVi] = soloYoLoVi.GetValueOrDefault(member.Id),
                [AchievementCatalog.ReyDeLaJornada] = mvpWeeks.GetValueOrDefault(member.Id),
                [AchievementCatalog.EnElPodio] = podio.GetValueOrDefault(member.Id),
                [AchievementCatalog.JornadaGrande] = jornadaGrande,
                [AchievementCatalog.Constancia] = constancia,
            };

            result[member.Id] = new MemberProgress(values, perfectWeek);
        }

        return result;
    }

    /// <summary>Codigos de nivel que cumple ese progreso (incluye los niveles inferiores).</summary>
    public static HashSet<string> CodesFor(MemberProgress progress)
    {
        var codes = new HashSet<string>();

        foreach (var family in AchievementCatalog.Families)
        {
            int value = progress.Values.TryGetValue(family.Key, out var v) ? v : 0;
            foreach (var level in AchievementCatalog.LevelsOf(family.Key))
            {
                // Jornada Perfecta (Platino de JORNADA_GRANDE) solo se da por jornada perfecta, nunca por valor.
                if (family.Key == AchievementCatalog.JornadaGrande && level.Tier == AchievementCatalog.Platinum)
                {
                    if (progress.PerfectWeek) codes.Add(level.Code);
                    continue;
                }

                if (level.Target is int target && value >= target)
                {
                    codes.Add(level.Code);
                }
            }

            if (family.Key == AchievementCatalog.JornadaGrande && progress.PerfectWeek)
            {
                codes.Add(AchievementCatalog.LevelCode(family.Key, AchievementCatalog.Bronze));
                codes.Add(AchievementCatalog.LevelCode(family.Key, AchievementCatalog.Silver));
                codes.Add(AchievementCatalog.LevelCode(family.Key, AchievementCatalog.Gold));
            }
        }

        return codes;
    }

    public static int WeekKey(Pick p) => p.Match?.WeekId is > 0 ? p.Match.WeekId : p.Match?.Week?.Id ?? 0;

    private static int MaxHitStreak(IEnumerable<Pick> weekPicks)
    {
        int best = 0, current = 0;
        foreach (var p in weekPicks.OrderBy(p => p.Match?.DateUtc ?? DateTime.MinValue).ThenBy(p => p.MatchId))
        {
            current = p.IsHit == true ? current + 1 : 0;
            if (current > best) best = current;
        }
        return best;
    }
}
