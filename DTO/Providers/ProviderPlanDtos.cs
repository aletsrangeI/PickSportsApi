namespace DTO.Providers;

/// <summary>
/// Planificación derivada de una jornada a partir de los partidos de una etapa.
/// </summary>
public record WeekPlan(
    int Order,
    string Label,
    DateTime StartUtc,
    DateTime EndUtc,
    IReadOnlyList<long> MatchIds);

/// <summary>
/// Grafo dirigido de una llave eliminatoria.
/// </summary>
public record BracketGraph(
    IReadOnlyList<BracketNode> Nodes);

/// <summary>
/// Nodo de una llave eliminatoria con su profundidad respecto a la gran final y aristas entrantes.
/// </summary>
public record BracketNode(
    long ProviderMatchId,
    int Depth,
    string Label,
    IReadOnlyList<BracketEdge> Incoming);

/// <summary>
/// Arista entrante en una llave eliminatoria (<c>winner</c> o <c>loser</c>).
/// </summary>
public record BracketEdge(
    long FromMatchId,
    string Kind);
