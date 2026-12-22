using DTO.Providers;

namespace Interface.Providers;

/// <summary>
/// Clasifica una etapa de League of Legends en uno de los códigos de <see cref="Domain.Common.StageKinds"/>.
/// </summary>
public interface ILolStageClassifier
{
    /// <summary>
    /// Determina el código de etapa (<see cref="Domain.Common.StageKinds"/>) a partir del nombre del torneo,
    /// si posee llave eliminatoria y la lista de partidos.
    /// </summary>
    string Classify(string tournamentName, bool hasBracket, IReadOnlyList<ProviderMatchDto> matches);
}
