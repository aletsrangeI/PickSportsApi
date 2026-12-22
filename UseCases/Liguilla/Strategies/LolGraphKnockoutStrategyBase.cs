using System.Globalization;
using System.Text.Json;
using Domain.Entities;
using DTO.Providers;
using Interface.UseCases.Knockout;

namespace UseCases.Liguilla.Strategies;

/// <summary>
/// Base de las estrategias de llave de League of Legends (SPEC-028 Fase 2). La forma del árbol sale del grafo
/// persistido en los nodos (<c>Round</c> = "D{profundidad}", <c>IncomingEdgesJson</c>) y no de una tabla fija.
/// Los equipos y ganadores oficiales los siembra el proveedor, por eso <see cref="AdvanceWinners"/> no hace nada.
/// Patrón tomado de <see cref="FmfLiguillaStrategy"/>.
/// </summary>
public abstract class LolGraphKnockoutStrategyBase : IGraphKnockoutStrategy
{
    private const int PerfectBonus = 20;
    private const string RoundPrefix = "D";
    private const string FinishedStatus = "finished";
    private const string WinnerEdgeKind = "winner";
    private const string LoserEdgeKind = "loser";
    private const string ProviderIdPrefix = "ps:";

    private static readonly JsonSerializerOptions EdgeJsonOptions = new(JsonSerializerDefaults.Web);

    public abstract string FormatCode { get; }

    /// <summary>Las estrategias de grafo no tienen una tabla fija de rondas: ver <see cref="RoundsFor"/>.</summary>
    public IReadOnlyList<KnockoutRound> Rounds => Array.Empty<KnockoutRound>();

    public int PerfectBonusPoints => PerfectBonus;

    /// <summary>Sin ronda fija: las primeras rondas son las de los nodos raíz (<see cref="FirstRoundNodesFor"/>).</summary>
    public string FirstPickableRoundCode => string.Empty;

    public IReadOnlyList<KnockoutRound> RoundsFor(IReadOnlyList<LiguillaNode> nodes)
    {
        var levels = nodes
            .Where(n => DepthOf(n.Round) >= 0)
            .GroupBy(n => DepthOf(n.Round))
            .OrderByDescending(g => g.Key)
            .ToList();

        var rounds = new List<KnockoutRound>(levels.Count);
        var order = 1;
        foreach (var level in levels)
        {
            var nodeCount = level.Count();
            rounds.Add(new KnockoutRound(RoundCodeOf(level.Key), order, nodeCount, PointsForDepth(level.Key), nodeCount));
            order++;
        }

        return rounds;
    }

    public IReadOnlyList<LiguillaNode> FirstRoundNodesFor(IReadOnlyList<LiguillaNode> nodes) =>
        nodes
            .Where(n => ParseEdges(n.IncomingEdgesJson).Count == 0)
            .OrderBy(n => n.NodeNumber)
            .ToList();

    public bool IsFieldReady(IReadOnlyList<LiguillaNode> nodes, bool regularSeasonFinished)
    {
        // La llave la siembra el proveedor: no depende de que termine la fase regular.
        var roots = FirstRoundNodesFor(nodes);
        return roots.Count > 0 && roots.All(n => n.TeamAId.HasValue && n.TeamBId.HasValue);
    }

    public IReadOnlyList<int> EligibleTeamIds(
        string roundCode,
        IReadOnlyList<LiguillaNode> nodes,
        IReadOnlyDictionary<string, IReadOnlyList<int>> previousPicks)
    {
        var roundNodes = NodesOfRound(nodes, roundCode);
        if (roundNodes.Count == 0)
            return Array.Empty<int>();

        var resolver = new ParticipantResolver(nodes, previousPicks);
        var eligible = new List<int>();
        foreach (var node in roundNodes)
        {
            foreach (var teamId in resolver.ParticipantsOf(node))
            {
                if (!eligible.Contains(teamId))
                    eligible.Add(teamId);
            }
        }

        return eligible;
    }

    public void ValidatePicks(
        IReadOnlyList<LiguillaNode> nodes,
        IReadOnlyDictionary<string, IReadOnlyList<int>> picksByRound)
    {
        var rounds = RoundsFor(nodes);
        if (rounds.Count == 0)
            throw new ArgumentException("La llave aún no está disponible.");

        var resolver = new ParticipantResolver(nodes, picksByRound);

        foreach (var round in rounds)
        {
            var picks = resolver.PicksOfRound(round.Code);
            if (picks.Count != round.NodeCount || picks.Distinct().Count() != picks.Count)
                throw new ArgumentException($"Debes elegir {round.NodeCount} ganadores distintos en {round.Code}.");

            var roundNodes = NodesOfRound(nodes, round.Code);
            var roundParticipants = roundNodes.SelectMany(n => resolver.ParticipantsOf(n)).ToHashSet();

            // Un equipo que no puede estar en ningún cruce de la ronda (por ejemplo, el ganador de un cruce
            // superior elegido como si hubiera caído a la llave inferior) se rechaza con el mensaje más claro.
            if (picks.Any(teamId => !roundParticipants.Contains(teamId)))
                throw new ArgumentException($"Los equipos de {round.Code} deben haber sido elegidos en la ronda anterior.");

            foreach (var node in roundNodes)
            {
                var participants = resolver.ParticipantsOf(node);
                if (picks.Count(teamId => participants.Contains(teamId)) != 1)
                    throw new ArgumentException($"Debes elegir un ganador por cruce en {round.Code}.");
            }
        }
    }

    /// <inheritdoc />
    public bool EliminatesLoser(LiguillaNode node, IReadOnlyList<LiguillaNode> nodes)
    {
        var key = node.EspnEventGroupKey;
        if (string.IsNullOrEmpty(key) || !key.StartsWith(ProviderIdPrefix, StringComparison.Ordinal))
            return true;

        if (!long.TryParse(key.AsSpan(ProviderIdPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var providerId))
            return true;

        return !nodes.Any(other => ParseEdges(other.IncomingEdgesJson).Any(edge =>
            edge.FromProviderMatchId == providerId
            && string.Equals(edge.Kind, "loser", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>El proveedor siembra equipos y ganadores: aquí no hay nada que avanzar.</summary>
    public IReadOnlyList<LiguillaNode> AdvanceWinners(IReadOnlyList<LiguillaNode> allNodes) =>
        Array.Empty<LiguillaNode>();

    /// <summary>Las ligas de proveedor no se resuelven con ESPN.</summary>
    public NodeOutcome ResolveFromEspn(LiguillaNode node, EspnKnockoutTie tie) =>
        new(node.NodeNumber, false, null);

    public NodeOutcome ResolveFromProvider(LiguillaNode node, ProviderMatchDto match)
    {
        var unresolved = new NodeOutcome(node.NodeNumber, false, null);

        if (match is null
            || !string.Equals(match.Status, FinishedStatus, StringComparison.OrdinalIgnoreCase)
            || !match.WinnerTeamId.HasValue)
            return unresolved;

        var winnerKey = string.Create(CultureInfo.InvariantCulture, $"{ProviderIdPrefix}{match.WinnerTeamId.Value}");

        if (node.TeamAId.HasValue && string.Equals(node.TeamA?.EspnTeamId, winnerKey, StringComparison.Ordinal))
            return new NodeOutcome(node.NodeNumber, true, node.TeamAId);

        if (node.TeamBId.HasValue && string.Equals(node.TeamB?.EspnTeamId, winnerKey, StringComparison.Ordinal))
            return new NodeOutcome(node.NodeNumber, true, node.TeamBId);

        return unresolved;
    }

    /// <summary>
    /// Lee <c>LiguillaNode.IncomingEdgesJson</c> (camelCase). JSON nulo, vacío o inválido equivale a "sin aristas": nunca lanza.
    /// </summary>
    public static IReadOnlyList<KnockoutNodeEdge> ParseEdges(string? incomingEdgesJson)
    {
        if (string.IsNullOrWhiteSpace(incomingEdgesJson))
            return Array.Empty<KnockoutNodeEdge>();

        try
        {
            var edges = JsonSerializer.Deserialize<List<KnockoutNodeEdge>>(incomingEdgesJson, EdgeJsonOptions);
            if (edges is null)
                return Array.Empty<KnockoutNodeEdge>();

            return edges
                .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Kind))
                .ToList();
        }
        catch (JsonException)
        {
            return Array.Empty<KnockoutNodeEdge>();
        }
        catch (NotSupportedException)
        {
            return Array.Empty<KnockoutNodeEdge>();
        }
    }

    private static string RoundCodeOf(int depth) =>
        string.Create(CultureInfo.InvariantCulture, $"{RoundPrefix}{depth}");

    /// <summary>Profundidad de un código "D{n}"; -1 si el código no tiene esa forma.</summary>
    private static int DepthOf(string? roundCode)
    {
        if (string.IsNullOrWhiteSpace(roundCode)
            || !roundCode.StartsWith(RoundPrefix, StringComparison.OrdinalIgnoreCase))
            return -1;

        return int.TryParse(roundCode.AsSpan(RoundPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var depth)
            ? depth
            : -1;
    }

    /// <summary>Puntos por acierto según la profundidad: D0 = 60, D1 = 40, D2 = 25, D3 = 15, D4 o más = 10.</summary>
    private static int PointsForDepth(int depth) => depth switch
    {
        0 => 60,
        1 => 40,
        2 => 25,
        3 => 15,
        _ => 10
    };

    private static List<LiguillaNode> NodesOfRound(IReadOnlyList<LiguillaNode> nodes, string roundCode)
    {
        var depth = DepthOf(roundCode);
        if (depth < 0)
            return new List<LiguillaNode>();

        return nodes
            .Where(n => DepthOf(n.Round) == depth)
            .OrderBy(n => n.NodeNumber)
            .ToList();
    }

    /// <summary>
    /// Calcula los participantes hipotéticos de cada nodo a partir de los picks del usuario (ver "Reglas fijas" del plan de la Fase 2).
    /// Un resolvedor por llamada: memoriza los resultados porque cada nodo depende de los de rondas anteriores.
    /// </summary>
    private sealed class ParticipantResolver
    {
        private readonly Dictionary<long, LiguillaNode> _nodesByProviderMatchId = new();
        private readonly Dictionary<string, IReadOnlyList<int>> _picksByRound = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<LiguillaNode, List<int>> _memo = new();
        private readonly HashSet<LiguillaNode> _visiting = new();

        public ParticipantResolver(
            IReadOnlyList<LiguillaNode> nodes,
            IReadOnlyDictionary<string, IReadOnlyList<int>> picksByRound)
        {
            foreach (var node in nodes)
            {
                if (TryParseProviderMatchId(node.EspnEventGroupKey, out var matchId))
                    _nodesByProviderMatchId.TryAdd(matchId, node);
            }

            foreach (var pair in picksByRound)
                _picksByRound[pair.Key] = pair.Value;
        }

        public IReadOnlyList<int> PicksOfRound(string roundCode) =>
            _picksByRound.TryGetValue(roundCode, out var picks) ? picks : Array.Empty<int>();

        public IReadOnlyList<int> ParticipantsOf(LiguillaNode node)
        {
            if (_memo.TryGetValue(node, out var cached))
                return cached;

            // Protección ante ciclos en datos malformados: un nodo en curso no aporta participantes.
            if (!_visiting.Add(node))
                return Array.Empty<int>();

            var participants = new List<int>();
            var teamsFromEdges = new HashSet<int>();

            foreach (var edge in ParseEdges(node.IncomingEdgesJson))
            {
                if (!_nodesByProviderMatchId.TryGetValue(edge.FromProviderMatchId, out var source))
                    continue;

                var isWinnerEdge = string.Equals(edge.Kind, WinnerEdgeKind, StringComparison.OrdinalIgnoreCase);
                var isLoserEdge = string.Equals(edge.Kind, LoserEdgeKind, StringComparison.OrdinalIgnoreCase);
                if (!isWinnerEdge && !isLoserEdge)
                    continue;

                // El equipo oficial que ya viene de esta arista no es un equipo fijo del nodo.
                var officialTeamId = OfficialTeamOfEdge(source, isWinnerEdge);
                if (officialTeamId.HasValue)
                    teamsFromEdges.Add(officialTeamId.Value);

                var sourceParticipants = ParticipantsOf(source);
                var pickedInSource = PicksOfRound(source.Round)
                    .Where(teamId => sourceParticipants.Contains(teamId))
                    .ToList();

                if (isWinnerEdge)
                {
                    foreach (var teamId in pickedInSource)
                        AddDistinct(participants, teamId);
                }
                else if (pickedInSource.Count > 0)
                {
                    foreach (var teamId in sourceParticipants.Where(id => !pickedInSource.Contains(id)))
                        AddDistinct(participants, teamId);
                }
            }

            // Equipos fijos: los oficiales del nodo que no provienen de una arista ya resuelta (o todos, en un nodo raíz).
            foreach (var officialId in new[] { node.TeamAId, node.TeamBId })
            {
                if (officialId.HasValue && !teamsFromEdges.Contains(officialId.Value))
                    AddDistinct(participants, officialId.Value);
            }

            _visiting.Remove(node);
            _memo[node] = participants;
            return participants;
        }

        /// <summary>Ganador o perdedor oficial del nodo fuente; null mientras el fuente no esté resuelto.</summary>
        private static int? OfficialTeamOfEdge(LiguillaNode source, bool winnerEdge)
        {
            if (!source.IsResolved || !source.WinnerTeamId.HasValue)
                return null;

            var winnerId = source.WinnerTeamId.Value;
            if (winnerEdge)
                return winnerId;

            if (source.TeamAId.HasValue && source.TeamAId.Value != winnerId)
                return source.TeamAId;

            if (source.TeamBId.HasValue && source.TeamBId.Value != winnerId)
                return source.TeamBId;

            return null;
        }

        private static bool TryParseProviderMatchId(string? key, out long matchId)
        {
            matchId = 0;
            return !string.IsNullOrEmpty(key)
                && key.StartsWith(ProviderIdPrefix, StringComparison.Ordinal)
                && long.TryParse(key.AsSpan(ProviderIdPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out matchId);
        }

        private static void AddDistinct(List<int> list, int teamId)
        {
            if (!list.Contains(teamId))
                list.Add(teamId);
        }
    }
}
