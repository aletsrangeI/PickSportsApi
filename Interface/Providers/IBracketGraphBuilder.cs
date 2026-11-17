using DTO.Providers;

namespace Interface.Providers;

/// <summary>
/// Construye el grafo dirigido de una llave eliminatoria a partir de los partidos del proveedor.
/// </summary>
public interface IBracketGraphBuilder
{
    /// <summary>
    /// Genera nodos, aristas entrantes, lado y profundidad respecto a la gran final.
    /// </summary>
    BracketGraph Build(IReadOnlyList<ProviderMatchDto> bracketMatches);
}
