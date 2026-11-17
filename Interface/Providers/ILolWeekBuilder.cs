using DTO.Providers;

namespace Interface.Providers;

/// <summary>
/// Agrupa los partidos de una etapa de League of Legends en jornadas planificadas.
/// </summary>
public interface ILolWeekBuilder
{
    /// <summary>
    /// Construye el plan ordenado de jornadas para una etapa según su tipo (<see cref="Domain.Common.StageKinds"/>),
    /// sus partidos y la llave eliminatoria opcional.
    /// </summary>
    IReadOnlyList<WeekPlan> Build(string kind, IReadOnlyList<ProviderMatchDto> matches, IReadOnlyList<ProviderMatchDto>? bracket);
}
