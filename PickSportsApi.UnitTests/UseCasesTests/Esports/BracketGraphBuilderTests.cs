using DTO.Providers;
using FluentAssertions;
using UseCases.Esports;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

public class BracketGraphBuilderTests
{
    private readonly BracketGraphBuilder _builder = new();

    [Fact]
    public void Build_LecSummerPlayoffs_ConstruyeOchoNodosYGranFinalEnProfundidadCero()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("bracket_lec_summer2026_playoffs_21813.json"));

        // Act
        var graph = _builder.Build(matches);

        // Assert
        graph.Nodes.Should().HaveCount(8);

        var grandFinal = graph.Nodes.Single(n => n.ProviderMatchId == 1661676);
        grandFinal.Depth.Should().Be(0);
        grandFinal.Label.Should().Be("Gran final");
        grandFinal.Incoming.Should().BeEquivalentTo(new[]
        {
            new BracketEdge(1661675, "winner"),
            new BracketEdge(1661677, "winner")
        });

        var upperSemi1 = graph.Nodes.Single(n => n.ProviderMatchId == 1661673);
        var upperSemi2 = graph.Nodes.Single(n => n.ProviderMatchId == 1661674);
        upperSemi1.Incoming.Should().BeEmpty();
        upperSemi2.Incoming.Should().BeEmpty();

        // Orden de salida: Depth descendente y luego ProviderMatchId ascendente
        var expectedOrder = graph.Nodes
            .OrderByDescending(n => n.Depth)
            .ThenBy(n => n.ProviderMatchId)
            .ToList();
        graph.Nodes.Should().Equal(expectedOrder);
    }

    [Fact]
    public void Build_LckPlayoffs_ConstruyeDiezNodos()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("bracket_lck_2026_playoffs_21722.json"));

        // Act
        var graph = _builder.Build(matches);

        // Assert
        graph.Nodes.Should().HaveCount(10);
        graph.Nodes.Single(n => n.ProviderMatchId == 1642158).Depth.Should().Be(0);
    }

    [Fact]
    public void Build_LcsSummerPlayoffs_ConstruyeDiezNodos()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("bracket_lcs_summer2026_playoffs_21816.json"));

        // Act
        var graph = _builder.Build(matches);

        // Assert
        graph.Nodes.Should().HaveCount(10);
        graph.Nodes.Single(n => n.ProviderMatchId == 1662466).Depth.Should().Be(0);
    }

    [Fact]
    public void Build_WorldsPlayoffs_ConstruyeSieteNodosSinAristasLoser()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("bracket_worlds2026_playoffs_22048.json"));

        // Act
        var graph = _builder.Build(matches);

        // Assert
        graph.Nodes.Should().HaveCount(7);
        graph.Nodes.SelectMany(n => n.Incoming)
            .Should().NotContain(e => string.Equals(e.Kind, "loser", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Build_EntradaVacia_DevuelveGrafoSinNodos()
    {
        // Arrange
        var matches = Array.Empty<ProviderMatchDto>();

        // Act
        var graph = _builder.Build(matches);

        // Assert
        graph.Nodes.Should().BeEmpty();
    }

    [Fact]
    public void Build_AristaHaciaPartidoFueraDeLaLista_SeConservaEnIncomingYNoAfectaProfundidad()
    {
        // Arrange
        var now = new DateTime(2026, 9, 20, 15, 0, 0, DateTimeKind.Utc);
        var matchA = CrearPartidoSintetico(100, "Semifinal 1: A vs B", Array.Empty<ProviderPrevMatchDto>(), now);
        var matchB = CrearPartidoSintetico(200, "Grand final: A vs C", new[]
        {
            new ProviderPrevMatchDto(100, "winner"),
            new ProviderPrevMatchDto(999, "winner") // Partido externo que no está en la lista
        }, now.AddDays(1));

        // Act
        var graph = _builder.Build(new[] { matchA, matchB });

        // Assert
        graph.Nodes.Should().HaveCount(2);
        var nodoA = graph.Nodes.Single(n => n.ProviderMatchId == 100);
        var nodoB = graph.Nodes.Single(n => n.ProviderMatchId == 200);
        nodoA.Depth.Should().Be(1);
        nodoB.Depth.Should().Be(0);
        nodoB.Incoming.Should().Contain(new BracketEdge(999, "winner"));
    }

    private static ProviderMatchDto CrearPartidoSintetico(
        long id,
        string name,
        IReadOnlyList<ProviderPrevMatchDto> previousMatches,
        DateTime scheduledAtUtc) =>
        new(
            Id: id,
            Name: name,
            ScheduledAtUtc: scheduledAtUtc,
            Status: "not_started",
            NumberOfGames: 5,
            TournamentId: 1,
            SerieId: 1,
            LeagueId: 1,
            Opponents: Array.Empty<ProviderOpponentDto>(),
            Results: Array.Empty<ProviderResultDto>(),
            WinnerTeamId: null,
            PreviousMatches: previousMatches,
            Forfeit: false,
            ModifiedAtUtc: scheduledAtUtc);
}
