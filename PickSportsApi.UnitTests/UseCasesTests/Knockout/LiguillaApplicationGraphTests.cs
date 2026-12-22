using Domain.Common;
using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases.Knockout;
using Moq;
using UseCases.Liguilla;
using UseCases.Liguilla.Strategies;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests.Knockout;

/// <summary>
/// SPEC-028 Fase 2: el contexto de la Liguilla trata igual a las estrategias de grafo y a las de formato fijo.
/// Montaje copiado de <c>LiguillaApplicationTests</c>: <see cref="IUnitOfWork"/> con Moq.
/// </summary>
public class LiguillaApplicationGraphTests
{
    private const int QuinielaId = 1;
    private const int LeagueId = 10;
    private const int SeasonId = 20;
    private const int UserId = 50;

    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IKnockoutSimulationService> _mockSimulation = new();

    /// <summary>Estrategia de grafo de prueba: rondas "D1"/"D0", raíces = nodos sin aristas entrantes.</summary>
    private sealed class FakeGraphStrategy : IGraphKnockoutStrategy
    {
        public List<IReadOnlyList<LiguillaNode>> ValidatedNodeLists { get; } = new();
        public List<IReadOnlyDictionary<string, IReadOnlyList<int>>> ValidatedPicks { get; } = new();

        public string FormatCode => KnockoutFormatCodes.LolDoubleElim;

        // Igual que las estrategias de grafo reales: la tabla fija queda vacía y el contexto usa RoundsOf.
        public IReadOnlyList<KnockoutRound> Rounds => Array.Empty<KnockoutRound>();

        public int PerfectBonusPoints => 20;

        public string FirstPickableRoundCode => string.Empty;

        public IReadOnlyList<KnockoutRound> RoundsFor(IReadOnlyList<LiguillaNode> nodes) => new List<KnockoutRound>
        {
            new("D1", 1, 2, 40, 2),
            new("D0", 2, 1, 60, 1)
        };

        public IReadOnlyList<LiguillaNode> FirstRoundNodesFor(IReadOnlyList<LiguillaNode> nodes) =>
            nodes.Where(node => string.IsNullOrWhiteSpace(node.IncomingEdgesJson)).ToList();

        public bool IsFieldReady(IReadOnlyList<LiguillaNode> nodes, bool regularSeasonFinished)
        {
            var roots = FirstRoundNodesFor(nodes);
            return roots.Count > 0 && roots.All(node => node.TeamAId.HasValue && node.TeamBId.HasValue);
        }

        public IReadOnlyList<int> EligibleTeamIds(
            string roundCode,
            IReadOnlyList<LiguillaNode> nodes,
            IReadOnlyDictionary<string, IReadOnlyList<int>> previousPicks) => Array.Empty<int>();

        public void ValidatePicks(
            IReadOnlyList<LiguillaNode> nodes,
            IReadOnlyDictionary<string, IReadOnlyList<int>> picksByRound)
        {
            ValidatedNodeLists.Add(nodes);
            ValidatedPicks.Add(picksByRound);
        }

        public IReadOnlyList<LiguillaNode> AdvanceWinners(IReadOnlyList<LiguillaNode> allNodes) =>
            Array.Empty<LiguillaNode>();

        public NodeOutcome ResolveFromEspn(LiguillaNode node, EspnKnockoutTie tie) =>
            new(node.NodeNumber, false, null);

        public bool EliminatesLoser(LiguillaNode node, IReadOnlyList<LiguillaNode> nodes) => true;

        public NodeOutcome ResolveFromProvider(LiguillaNode node, DTO.Providers.ProviderMatchDto match) =>
            new(node.NodeNumber, false, null);
    }

    private static League GraphLeague() => new()
    {
        Id = LeagueId,
        Name = "LEC",
        KnockoutFormatCode = KnockoutFormatCodes.LolDoubleElim,
        WeeksCount = 0
    };

    private static League UefaLeague() => new()
    {
        Id = LeagueId,
        Name = "UEFA Champions League",
        KnockoutFormatCode = KnockoutFormatCodes.UefaTwoLeg,
        WeeksCount = 17
    };

    private static Quiniela QuinielaFor(League league) => new()
    {
        Id = QuinielaId,
        LeagueId = LeagueId,
        League = league,
        SeasonId = SeasonId,
        Name = "Quiniela LoL"
    };

    /// <summary>Llave mínima: 2 semifinales (D1) y la gran final (D0) alimentada por ganador y perdedor.</summary>
    private static List<LiguillaNode> GraphNodes() => new()
    {
        new()
        {
            Id = 1, SeasonId = SeasonId, Round = "D1", NodeNumber = 1,
            TeamAId = 11, TeamBId = 12,
            Label = "Semifinal superior", EspnEventGroupKey = "ps:1001",
            KickoffUtc = DateTime.UtcNow.AddDays(3)
        },
        new()
        {
            Id = 2, SeasonId = SeasonId, Round = "D1", NodeNumber = 2,
            TeamAId = 13, TeamBId = 14,
            Label = "Semifinal inferior", EspnEventGroupKey = "ps:1002",
            KickoffUtc = DateTime.UtcNow.AddDays(3)
        },
        new()
        {
            Id = 3, SeasonId = SeasonId, Round = "D0", NodeNumber = 3,
            Label = "Gran final", EspnEventGroupKey = "ps:1003",
            IncomingEdgesJson = "[{\"fromProviderMatchId\":1001,\"kind\":\"winner\"},{\"fromProviderMatchId\":1002,\"kind\":\"loser\"}]"
        }
    };

    private LiguillaApplication CreateSut(IKnockoutFormatStrategy strategy) =>
        new(_mockUow.Object, new KnockoutStrategyResolver(new[] { strategy }), _mockSimulation.Object);

    private void ArrangeOverview(League league, List<LiguillaNode> nodes)
    {
        _mockUow.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(QuinielaFor(league));
        _mockUow.Setup(u => u.Weeks.GetBySeasonIdAsync(SeasonId)).ReturnsAsync(new List<Week>());
        _mockUow.Setup(u => u.Liguilla.GetNodesBySeasonAsync(SeasonId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(nodes);
        _mockUow.Setup(u => u.Liguilla.GetBracketAsync(QuinielaId, UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((LiguillaBracket?)null);
    }

    [Fact]
    public async Task GetOverview_GraphStrategy_ReturnsRoundsFromGraphInsteadOfStaticOnesWithLabel()
    {
        // Arrange: la tabla fija de la estrategia está vacía; solo RoundsFor conoce D1 y D0
        ArrangeOverview(GraphLeague(), GraphNodes());

        // Act
        var result = await CreateSut(new FakeGraphStrategy()).GetOverviewAsync(QuinielaId, UserId, isAdmin: true);

        // Assert
        result.Rounds.Select(r => r.Code).Should().Equal("D1", "D0");
        result.Rounds.Select(r => r.PointsPerHit).Should().Equal(40, 60);
        result.Rounds.Select(r => r.Label)
            .Should().Equal("Semifinal superior / Semifinal inferior", "Gran final");
    }

    [Fact]
    public async Task GetOverview_GraphStrategy_MapsNodeLabelSideAndIncomingNodeNumbers()
    {
        // Arrange
        ArrangeOverview(GraphLeague(), GraphNodes());

        // Act
        var result = await CreateSut(new FakeGraphStrategy()).GetOverviewAsync(QuinielaId, UserId, isAdmin: true);

        // Assert
        result.Nodes.Should().HaveCount(3);

        var upper = result.Nodes.Single(n => n.NodeNumber == 1);
        upper.Label.Should().Be("Semifinal superior");
        upper.Side.Should().Be("upper");

        result.Nodes.Single(n => n.NodeNumber == 2).Side.Should().Be("lower");

        var final = result.Nodes.Single(n => n.NodeNumber == 3);
        final.Side.Should().BeNull("la final no pertenece a la llave superior ni a la inferior");
        final.Incoming.Select(edge => edge.FromNodeNumber).Should().Equal(1, 2);
        final.Incoming.Select(edge => edge.Kind).Should().Equal("winner", "loser");
    }

    [Fact]
    public async Task GetOverview_InvalidIncomingEdgesJson_ReturnsEmptyIncomingWithoutThrowing()
    {
        // Arrange: el JSON está corrupto y además el nodo 1 no trae aristas
        var nodes = GraphNodes();
        nodes[2].IncomingEdgesJson = "{esto-no-es-json";
        ArrangeOverview(GraphLeague(), nodes);

        // Act
        var result = await CreateSut(new FakeGraphStrategy()).GetOverviewAsync(QuinielaId, UserId, isAdmin: true);

        // Assert
        result.Nodes.Single(n => n.NodeNumber == 3).Incoming.Should().BeEmpty();
        result.Nodes.Single(n => n.NodeNumber == 1).Incoming.Should().BeEmpty();
    }

    [Fact]
    public async Task SubmitPicks_GraphStrategy_InvokesValidatePicksWithTheSeasonNodesAndPicks()
    {
        // Arrange
        var strategy = new FakeGraphStrategy();
        var nodes = GraphNodes();
        _mockUow.Setup(u => u.QuinielaMembers.GetMembershipAsync(QuinielaId, UserId))
            .ReturnsAsync(new QuinielaMember { QuinielaId = QuinielaId, UserId = UserId, Alias = "Alex", Active = true });
        _mockUow.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(QuinielaFor(GraphLeague()));
        _mockUow.Setup(u => u.Liguilla.GetNodesBySeasonAsync(SeasonId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(nodes);
        _mockUow.Setup(u => u.Liguilla.GetBracketAsync(QuinielaId, UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((LiguillaBracket?)null);
        _mockUow.Setup(u => u.Users.GetAsync(UserId)).ReturnsAsync(new User { Id = UserId, Username = "Alex" });

        var picks = new Dictionary<string, IReadOnlyList<int>>
        {
            ["D1"] = new[] { 11, 13 },
            ["D0"] = new[] { 11 }
        };

        // Act
        await CreateSut(strategy).SubmitPicksAsync(QuinielaId, UserId, picks);

        // Assert
        strategy.ValidatedNodeLists.Should().ContainSingle();
        strategy.ValidatedNodeLists[0].Select(node => node.NodeNumber).Should().Equal(1, 2, 3);
        strategy.ValidatedPicks[0]["D1"].Should().Equal(11, 13);
    }

    [Fact]
    public async Task GetOverview_FixedFormatStrategy_KeepsItsRoundsWithoutLabel()
    {
        // Arrange: aunque los nodos traigan etiqueta, un formato fijo no la publica
        var nodes = new List<LiguillaNode>
        {
            new()
            {
                Id = 1, SeasonId = SeasonId, Round = "R16", NodeNumber = 1,
                TeamAId = 11, TeamBId = 12, Label = "Octavos de final",
                KickoffUtc = DateTime.UtcNow.AddDays(3)
            }
        };
        ArrangeOverview(UefaLeague(), nodes);

        // Act
        var result = await CreateSut(new UefaTwoLegStrategy()).GetOverviewAsync(QuinielaId, UserId, isAdmin: true);

        // Assert
        result.Rounds.Select(r => r.Code).Should().Equal("R16", "QF", "SF", "FINAL");
        result.Rounds.Select(r => r.PointsPerHit).Should().Equal(10, 15, 25, 60);
        result.Rounds.Should().OnlyContain(round => round.Label == null);
    }

    private static List<LiguillaNode> ScorableGraphNodes() => new()
    {
        new() { SeasonId = SeasonId, Round = "D1", NodeNumber = 1, TeamAId = 11, TeamBId = 12, WinnerTeamId = 11, IsResolved = true },
        new() { SeasonId = SeasonId, Round = "D1", NodeNumber = 2, TeamAId = 13, TeamBId = 14, WinnerTeamId = 13, IsResolved = true },
        new() { SeasonId = SeasonId, Round = "D0", NodeNumber = 3, TeamAId = 11, TeamBId = 13, WinnerTeamId = 11, IsResolved = true }
    };

    [Fact]
    public void Evaluate_GraphStrategy_HitOnlyInFinalScoresSixtyPointsFromRoundsFor()
    {
        // Arrange: la única ronda acertada es la final (D0 = 60 puntos en la estrategia de grafo)
        var picks = new Dictionary<string, IReadOnlyList<int>>
        {
            ["D1"] = new[] { 90, 91 },
            ["D0"] = new[] { 11 }
        };

        // Act
        var score = UseCases.Liguilla.KnockoutScoringEngine.Evaluate(new FakeGraphStrategy(), picks, ScorableGraphNodes());

        // Assert
        score.PointsByRound["D0"].Should().Be(60);
        score.PointsByRound["D1"].Should().Be(0);
        score.BonusPoints.Should().Be(0);
        score.TotalPoints.Should().Be(60);
    }

    [Fact]
    public void Evaluate_GraphStrategy_AllHitsAddsPerfectBonusOnTopOfRoundsFor()
    {
        // Arrange: D1 acierta sus 2 cruces (2 x 40) y D0 su final (60)
        var picks = new Dictionary<string, IReadOnlyList<int>>
        {
            ["D1"] = new[] { 11, 13 },
            ["D0"] = new[] { 11 }
        };

        // Act
        var score = UseCases.Liguilla.KnockoutScoringEngine.Evaluate(new FakeGraphStrategy(), picks, ScorableGraphNodes());

        // Assert
        score.PointsByRound["D1"].Should().Be(80);
        score.PointsByRound["D0"].Should().Be(60);
        score.BonusPoints.Should().Be(20);
        score.TotalPoints.Should().Be(160);
    }
}
