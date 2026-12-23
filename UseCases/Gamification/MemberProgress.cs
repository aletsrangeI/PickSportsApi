namespace UseCases.Gamification;

/// <summary>SPEC-025: valores de un miembro en la temporada, por familia de trofeos (claves de AchievementCatalog).</summary>
/// <param name="Values">Valor de cada familia. Trae siempre las 8 familias; 0 si no hay nada.</param>
/// <param name="PerfectWeek">Acerto todos los partidos reales de una jornada con 9 partidos o mas.</param>
public record MemberProgress(IReadOnlyDictionary<string, int> Values, bool PerfectWeek);
