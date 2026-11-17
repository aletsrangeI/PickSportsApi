using DTO.Providers;
using Interface.Providers;

namespace UseCases.Esports;

/// <summary>
/// Construye el grafo dirigido de una llave eliminatoria y calcula la profundidad máxima de cada nodo hacia la gran final.
/// </summary>
public class BracketGraphBuilder : IBracketGraphBuilder
{
    /// <inheritdoc />
    public BracketGraph Build(IReadOnlyList<ProviderMatchDto> bracketMatches)
    {
        if (bracketMatches is null || bracketMatches.Count == 0)
            return new BracketGraph(Array.Empty<BracketNode>());

        var matchIds = new HashSet<long>(bracketMatches.Count);
        foreach (var match in bracketMatches)
            matchIds.Add(match.Id);

        var successors = new Dictionary<long, List<long>>(bracketMatches.Count);
        var incomingByMatch = new Dictionary<long, IReadOnlyList<BracketEdge>>(bracketMatches.Count);

        foreach (var match in bracketMatches)
        {
            var prevList = match.PreviousMatches ?? Array.Empty<ProviderPrevMatchDto>();
            var edges = new List<BracketEdge>(prevList.Count);

            foreach (var prev in prevList)
            {
                edges.Add(new BracketEdge(prev.MatchId, prev.Type));

                // Solo las aristas cuyo origen existe en la llave cuentan para el cálculo de profundidad.
                if (matchIds.Contains(prev.MatchId))
                {
                    if (!successors.TryGetValue(prev.MatchId, out var nextIds))
                    {
                        nextIds = new List<long>();
                        successors[prev.MatchId] = nextIds;
                    }
                    nextIds.Add(match.Id);
                }
            }

            incomingByMatch[match.Id] = edges;
        }

        var depthMemo = new Dictionary<long, int>(bracketMatches.Count);
        var visiting = new HashSet<long>();

        int ComputeDepth(long matchId)
        {
            if (depthMemo.TryGetValue(matchId, out var cached))
                return cached;

            if (!successors.TryGetValue(matchId, out var nextIds) || nextIds.Count == 0)
            {
                depthMemo[matchId] = 0;
                return 0;
            }

            // Protección ante ciclos en datos sintéticos malformados.
            if (!visiting.Add(matchId))
                return 0;

            var maxNextDepth = 0;
            foreach (var nextId in nextIds)
            {
                var candidate = 1 + ComputeDepth(nextId);
                if (candidate > maxNextDepth)
                    maxNextDepth = candidate;
            }

            visiting.Remove(matchId);
            depthMemo[matchId] = maxNextDepth;
            return maxNextDepth;
        }

        var nodes = bracketMatches
            .Select(m => new BracketNode(
                ProviderMatchId: m.Id,
                Depth: ComputeDepth(m.Id),
                Label: BracketLabelFormatter.Format(m.Name),
                Incoming: incomingByMatch[m.Id]))
            .OrderByDescending(n => n.Depth)
            .ThenBy(n => n.ProviderMatchId)
            .ToList();

        return new BracketGraph(nodes);
    }
}
