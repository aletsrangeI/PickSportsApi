using Domain.Entities;
using DTO.Providers;

namespace Interface.UseCases.Knockout;

/// <summary>
/// Estrategia de eliminatoria cuya forma sale de un grafo (llave de un proveedor) y no de una tabla fija
/// (SPEC-028 Fase 2). Las rondas dependen de los nodos de la temporada: "D{profundidad}", donde la
/// profundidad es el camino mas largo hasta la gran final (la gran final es "D0").
/// Las estrategias de formato fijo (SPEC-027) no la implementan y siguen usando <see cref="IKnockoutFormatStrategy.Rounds"/>.
/// </summary>
public interface IGraphKnockoutStrategy : IKnockoutFormatStrategy
{
    /// <summary>Rondas pickables de la temporada, de la mas lejana a la final (D4, D3 ... D0). Vacio si aun no hay nodos.</summary>
    IReadOnlyList<KnockoutRound> RoundsFor(IReadOnlyList<LiguillaNode> nodes);

    /// <summary>Nodos raiz (sin aristas entrantes): su primer kickoff cierra los pronosticos.</summary>
    IReadOnlyList<LiguillaNode> FirstRoundNodesFor(IReadOnlyList<LiguillaNode> nodes);

    /// <summary>
    /// True cuando perder este cruce deja al equipo fuera del torneo. En doble eliminacion el perdedor de un cruce de la llave
    /// superior cae a la inferior (otro nodo tiene una arista <c>loser</c> desde este), asi que no esta eliminado.
    /// </summary>
    bool EliminatesLoser(LiguillaNode node, IReadOnlyList<LiguillaNode> nodes);

    /// <summary>Interpreta un partido del proveedor para un nodo. Nunca lanza: sin ganador firme devuelve IsResolved=false.</summary>
    NodeOutcome ResolveFromProvider(LiguillaNode node, ProviderMatchDto match);
}

/// <summary>Arista entrante serializada en <c>LiguillaNode.IncomingEdgesJson</c>: <c>[{"from":123,"kind":"winner"}]</c>.</summary>
public record KnockoutNodeEdge(long FromProviderMatchId, string Kind);

/// <summary>Helpers que permiten al contexto tratar igual a las estrategias de formato fijo y a las de grafo.</summary>
public static class KnockoutStrategyExtensions
{
    /// <summary>Rondas de la estrategia para estos nodos (de grafo o fijas).</summary>
    public static IReadOnlyList<KnockoutRound> RoundsOf(this IKnockoutFormatStrategy strategy, IReadOnlyList<LiguillaNode> nodes) =>
        strategy is IGraphKnockoutStrategy graph ? graph.RoundsFor(nodes) : strategy.Rounds;

    /// <summary>Nodos de la primera ronda pickable (los raiz en estrategias de grafo).</summary>
    public static IReadOnlyList<LiguillaNode> FirstRoundNodesOf(this IKnockoutFormatStrategy strategy, IReadOnlyList<LiguillaNode> nodes) =>
        strategy is IGraphKnockoutStrategy graph
            ? graph.FirstRoundNodesFor(nodes)
            : nodes.Where(n => string.Equals(n.Round, strategy.FirstPickableRoundCode, StringComparison.OrdinalIgnoreCase)).ToList();
}
