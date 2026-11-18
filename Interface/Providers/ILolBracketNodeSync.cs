using Domain.Entities;
using DTO.Providers;

namespace Interface.Providers;

/// <summary>
/// Convierte la llave de playoffs de un proveedor en nodos de Liguilla (<c>LiguillaNode</c>) de la temporada,
/// y los mantiene al dia (equipos, ganadores) con cada sincronizacion. SPEC-028 Fase 2.
/// </summary>
public interface ILolBracketNodeSync
{
    /// <summary>
    /// Crea o actualiza los nodos de la llave. Solo actua si la liga tiene <c>KnockoutFormatCode</c> de grafo y la etapa
    /// es la ultima eliminatoria de la temporada (no Play-In). Devuelve cuantos nodos creo o modifico. Nunca lanza por datos incompletos.
    /// </summary>
    Task<int> SyncAsync(
        League league,
        Season season,
        CompetitionStage stage,
        BracketGraph graph,
        IReadOnlyList<ProviderMatchDto> bracketMatches,
        CancellationToken ct = default);
}
