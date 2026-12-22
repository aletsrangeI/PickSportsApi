using System.Globalization;
using System.Text.Json;
using Domain.Common;
using Domain.Entities;
using DTO.Providers;
using Interface.Persistence;
using Interface.Providers;
using Interface.UseCases.Knockout;

namespace UseCases.Esports;

/// <summary>
/// Convierte la llave de playoffs de PandaScore en <see cref="LiguillaNode"/> de la temporada y los mantiene al día
/// (equipos, horario y ganador) en cada sincronización. SPEC-028 Fase 2.
/// No guarda: el llamador (<c>ProviderSyncService</c>) hace un único <see cref="IUnitOfWork.Save"/> por ciclo.
/// Patrón tomado de <c>UseCases/Esports/ProviderSyncService.cs</c> (repositorios vía <see cref="IUnitOfWork"/>).
/// </summary>
public class LolBracketNodeSync : ILolBracketNodeSync
{
    /// <summary>Prefijo de los identificadores del proveedor (equipos y llave).</summary>
    private const string ProviderIdPrefix = "ps:";

    private const string RoundPrefix = "D";
    private const string FinishedStatus = "finished";

    private static readonly JsonSerializerOptions EdgeJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IUnitOfWork _unitOfWork;

    public LolBracketNodeSync(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    /// <inheritdoc />
    public async Task<int> SyncAsync(
        League league,
        Season season,
        CompetitionStage stage,
        BracketGraph graph,
        IReadOnlyList<ProviderMatchDto> bracketMatches,
        CancellationToken ct = default)
    {
        if (!IsGraphFormat(league.KnockoutFormatCode) || graph is null || graph.Nodes.Count == 0)
            return 0;

        if (!await IsLastKnockoutStageAsync(stage, season.Id))
            return 0;

        var matchesById = new Dictionary<long, ProviderMatchDto>();
        foreach (var match in bracketMatches ?? Array.Empty<ProviderMatchDto>())
            matchesById.TryAdd(match.Id, match);

        var existingNodes = await _unitOfWork.Liguilla.GetNodesBySeasonAsync(season.Id, ct);
        var existingByKey = new Dictionary<string, LiguillaNode>(StringComparer.Ordinal);
        foreach (var node in existingNodes)
        {
            if (!string.IsNullOrEmpty(node.EspnEventGroupKey))
                existingByKey.TryAdd(node.EspnEventGroupKey, node);
        }

        var usedNodeNumbers = existingNodes.Select(n => n.NodeNumber).ToHashSet();
        var teamIdCache = new Dictionary<long, int?>();
        var orderedGraphNodes = graph.Nodes
            .OrderByDescending(n => n.Depth)
            .ThenBy(n => n.ProviderMatchId)
            .ToList();

        var changed = 0;
        for (var index = 0; index < orderedGraphNodes.Count; index++)
        {
            var graphNode = orderedGraphNodes[index];
            var key = BuildKey(graphNode.ProviderMatchId);
            matchesById.TryGetValue(graphNode.ProviderMatchId, out var match);
            var slots = await ResolveSlotsAsync(league.Id, match, teamIdCache);

            if (existingByKey.TryGetValue(key, out var existing))
            {
                if (await UpdateExistingAsync(existing, graphNode, match, slots, ct))
                    changed++;

                continue;
            }

            var nodeNumber = index + 1;
            if (usedNodeNumbers.Contains(nodeNumber))
                nodeNumber = usedNodeNumbers.Max() + 1;
            usedNodeNumbers.Add(nodeNumber);

            var created = new LiguillaNode
            {
                SeasonId = season.Id,
                Round = RoundCodeOf(graphNode.Depth),
                NodeNumber = nodeNumber,
                EspnEventGroupKey = key,
                Label = NormalizeLabel(graphNode.Label),
                IncomingEdgesJson = SerializeEdges(graphNode.Incoming),
                TeamAId = slots.TeamA.TeamId,
                TeamBId = slots.TeamB.TeamId,
                KickoffUtc = match?.ScheduledAtUtc,
                Active = true
            };
            ApplyWinner(created, match, slots);

            await _unitOfWork.Liguilla.AddNodeAsync(created, ct);
            changed++;
        }

        return changed;
    }

    /// <summary>Actualiza un nodo existente no resuelto. Devuelve true si algo cambió y llamó a <c>UpdateNodeAsync</c>.</summary>
    private async Task<bool> UpdateExistingAsync(
        LiguillaNode node,
        BracketNode graphNode,
        ProviderMatchDto? match,
        NodeSlots slots,
        CancellationToken ct)
    {
        // Un nodo resuelto nunca se reescribe: ni equipos, ni horario, ni ganador.
        if (node.IsResolved)
            return false;

        var modified = false;

        var round = RoundCodeOf(graphNode.Depth);
        if (!string.Equals(node.Round, round, StringComparison.Ordinal))
        {
            node.Round = round;
            modified = true;
        }

        var label = NormalizeLabel(graphNode.Label);
        if (!string.Equals(node.Label, label, StringComparison.Ordinal))
        {
            node.Label = label;
            modified = true;
        }

        var edgesJson = SerializeEdges(graphNode.Incoming);
        if (!string.Equals(node.IncomingEdgesJson, edgesJson, StringComparison.Ordinal))
        {
            node.IncomingEdgesJson = edgesJson;
            modified = true;
        }

        if (match is not null)
        {
            // Si el proveedor ya muestra un equipo pero aún no existe en la base, se conserva el valor actual
            // en vez de vaciar el slot.
            var teamAId = slots.TeamA.IsMissingInDatabase ? node.TeamAId : slots.TeamA.TeamId;
            var teamBId = slots.TeamB.IsMissingInDatabase ? node.TeamBId : slots.TeamB.TeamId;

            if (node.TeamAId != teamAId)
            {
                node.TeamAId = teamAId;
                modified = true;
            }

            if (node.TeamBId != teamBId)
            {
                node.TeamBId = teamBId;
                modified = true;
            }

            if (match.ScheduledAtUtc.HasValue && node.KickoffUtc != match.ScheduledAtUtc)
            {
                node.KickoffUtc = match.ScheduledAtUtc;
                modified = true;
            }

            var wasResolved = node.IsResolved;
            ApplyWinner(node, match, slots with
            {
                TeamA = slots.TeamA with { TeamId = node.TeamAId },
                TeamB = slots.TeamB with { TeamId = node.TeamBId }
            });
            if (node.IsResolved != wasResolved)
                modified = true;
        }

        if (modified)
            await _unitOfWork.Liguilla.UpdateNodeAsync(node, ct);

        return modified;
    }

    /// <summary>
    /// Resuelve el ganador solo si el partido terminó y su ganador es uno de los dos equipos del nodo
    /// (con id de base conocido). Si no, no toca el nodo.
    /// </summary>
    private static void ApplyWinner(LiguillaNode node, ProviderMatchDto? match, NodeSlots slots)
    {
        if (match is null
            || !string.Equals(match.Status, FinishedStatus, StringComparison.OrdinalIgnoreCase)
            || !match.WinnerTeamId.HasValue)
            return;

        var winnerProviderId = match.WinnerTeamId.Value;
        int? winnerTeamId = null;

        if (slots.TeamA.ProviderTeamId == winnerProviderId)
            winnerTeamId = slots.TeamA.TeamId;
        else if (slots.TeamB.ProviderTeamId == winnerProviderId)
            winnerTeamId = slots.TeamB.TeamId;

        if (!winnerTeamId.HasValue)
            return;

        node.IsResolved = true;
        node.WinnerTeamId = winnerTeamId;
        node.ResolvedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Equipos del nodo en el orden de <c>Opponents</c>; un oponente ausente deja el slot vacío.</summary>
    private async Task<NodeSlots> ResolveSlotsAsync(int leagueId, ProviderMatchDto? match, Dictionary<long, int?> cache)
    {
        var opponents = match?.Opponents ?? Array.Empty<ProviderOpponentDto>();
        var slotA = opponents.Count > 0 ? await ResolveSlotAsync(leagueId, opponents[0].TeamId, cache) : TeamSlot.Empty;
        var slotB = opponents.Count > 1 ? await ResolveSlotAsync(leagueId, opponents[1].TeamId, cache) : TeamSlot.Empty;
        return new NodeSlots(slotA, slotB);
    }

    private async Task<TeamSlot> ResolveSlotAsync(int leagueId, long providerTeamId, Dictionary<long, int?> cache)
    {
        if (!cache.TryGetValue(providerTeamId, out var teamId))
        {
            var team = await _unitOfWork.Teams.GetByEspnTeamIdAsync(
                leagueId,
                string.Create(CultureInfo.InvariantCulture, $"{ProviderIdPrefix}{providerTeamId}"));
            teamId = team?.Id;
            cache[providerTeamId] = teamId;
        }

        return new TeamSlot(providerTeamId, teamId);
    }

    /// <summary>Solo la última etapa eliminatoria de la temporada (por <c>Order</c>) con llave de grafo; el Play-In nunca.</summary>
    private async Task<bool> IsLastKnockoutStageAsync(CompetitionStage stage, int seasonId)
    {
        if (!IsGraphStageKind(stage.Kind))
            return false;

        var stages = await _unitOfWork.Stages.GetBySeasonAsync(seasonId);
        if (stages is null)
            return true;

        return !stages.Any(s =>
            s.ProviderTournamentId != stage.ProviderTournamentId
            && IsGraphStageKind(s.Kind)
            && s.Order > stage.Order);
    }

    private static bool IsGraphFormat(string? formatCode) =>
        string.Equals(formatCode, KnockoutFormatCodes.LolDoubleElim, StringComparison.Ordinal)
        || string.Equals(formatCode, KnockoutFormatCodes.LolSingleElim, StringComparison.Ordinal);

    private static bool IsGraphStageKind(string? kind) =>
        string.Equals(kind, StageKinds.DoubleElim, StringComparison.OrdinalIgnoreCase)
        || string.Equals(kind, StageKinds.SingleElim, StringComparison.OrdinalIgnoreCase);

    private static string BuildKey(long providerMatchId) =>
        string.Create(CultureInfo.InvariantCulture, $"{ProviderIdPrefix}{providerMatchId}");

    private static string RoundCodeOf(int depth) =>
        string.Create(CultureInfo.InvariantCulture, $"{RoundPrefix}{depth}");

    private static string? NormalizeLabel(string? label) =>
        string.IsNullOrWhiteSpace(label) ? null : label;

    /// <summary>JSON camelCase de las aristas entrantes (<c>[{"fromProviderMatchId":123,"kind":"winner"}]</c>); null si no hay.</summary>
    private static string? SerializeEdges(IReadOnlyList<BracketEdge> incoming)
    {
        if (incoming is null || incoming.Count == 0)
            return null;

        var edges = incoming.Select(e => new KnockoutNodeEdge(e.FromMatchId, e.Kind)).ToArray();
        return JsonSerializer.Serialize(edges, EdgeJsonOptions);
    }

    /// <summary>Equipo de un slot: id del proveedor (si el partido trae oponente) e id de base (si existe).</summary>
    private sealed record TeamSlot(long? ProviderTeamId, int? TeamId)
    {
        public static TeamSlot Empty { get; } = new(null, null);

        /// <summary>El proveedor muestra un equipo que todavía no existe en la base.</summary>
        public bool IsMissingInDatabase => ProviderTeamId.HasValue && !TeamId.HasValue;
    }

    private sealed record NodeSlots(TeamSlot TeamA, TeamSlot TeamB);
}
