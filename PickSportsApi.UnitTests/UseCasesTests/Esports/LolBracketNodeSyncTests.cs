using System.Text.Json;
using Domain.Common;
using Domain.Entities;
using DTO.Providers;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases.Knockout;
using Microsoft.EntityFrameworkCore;
using Moq;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using UseCases.Esports;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

/// <summary>Sincronización de la llave de LoL hacia <see cref="LiguillaNode"/> (SPEC-028 Fase 2) con las llaves reales de PandaScore.</summary>
public class LolBracketNodeSyncTests
{
    private const string LecFixture = "bracket_lec_summer2026_playoffs_21813.json";
    private const string WorldsFixture = "bracket_worlds2026_playoffs_22048.json";

    private const long LecUpperSemi1 = 1661673;
    private const long LecLowerQuarter1 = 1661679;
    private const long LecGrandFinal = 1661676;
    private const long LecLowerFinal = 1661677;
    private const int Mkoi = 126536;

    private static readonly CancellationToken Ct = CancellationToken.None;

    // ───────────────────────── Creación ─────────────────────────

    [Fact]
    public async Task SyncAsync_LlaveLecSinNodos_CreaLosOchoNodosConSuOrdenYSusDatos()
    {
        // Arrange
        var harness = new Harness();
        var matches = LoadMatches(LecFixture);

        // Act
        var changed = await harness.SyncAsync(matches);

        // Assert
        changed.Should().Be(8);
        harness.Liguilla.Verify(l => l.AddNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()), Times.Exactly(8));
        harness.Liguilla.Verify(l => l.UpdateNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()), Times.Never);
        harness.Store.Select(n => (n.NodeNumber, n.Round, n.EspnEventGroupKey)).Should().Equal(
            (1, "D4", "ps:1661673"),
            (2, "D4", "ps:1661674"),
            (3, "D3", "ps:1661679"),
            (4, "D3", "ps:1661680"),
            (5, "D2", "ps:1661675"),
            (6, "D2", "ps:1661678"),
            (7, "D1", "ps:1661677"),
            (8, "D0", "ps:1661676"));
        harness.Store.Should().OnlyContain(n => n.Active && n.SeasonId == Harness.SeasonId);
    }

    [Fact]
    public async Task SyncAsync_LlaveLec_GuardaEtiquetasYAristasDeCadaNodo()
    {
        // Arrange
        var harness = new Harness();

        // Act
        await harness.SyncAsync(LoadMatches(LecFixture));

        // Assert
        var upperSemi1 = harness.NodeOf(LecUpperSemi1);
        upperSemi1.Label.Should().Be("Semifinal superior");
        upperSemi1.IncomingEdgesJson.Should().BeNull();

        var lowerQuarter1 = harness.NodeOf(LecLowerQuarter1);
        lowerQuarter1.Label.Should().Be("Cuartos de final inferior");
        lowerQuarter1.IncomingEdgesJson.Should().Be("[{\"fromProviderMatchId\":1661673,\"kind\":\"loser\"}]");

        var grandFinal = harness.NodeOf(LecGrandFinal);
        grandFinal.Label.Should().Be("Gran final");
        var edges = JsonSerializer.Deserialize<KnockoutNodeEdge[]>(
            grandFinal.IncomingEdgesJson!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        edges.Should().BeEquivalentTo(new[]
        {
            new KnockoutNodeEdge(1661675, "winner"),
            new KnockoutNodeEdge(1661677, "winner")
        });
    }

    [Fact]
    public async Task SyncAsync_PartidosTerminados_AsignaEquiposHorarioYGanador()
    {
        // Arrange
        var harness = new Harness();

        // Act
        await harness.SyncAsync(LoadMatches(LecFixture));

        // Assert
        var upperSemi1 = harness.NodeOf(LecUpperSemi1);
        upperSemi1.TeamAId.Should().Be(134078);
        upperSemi1.TeamBId.Should().Be(134068);
        upperSemi1.KickoffUtc.Should().Be(new DateTime(2026, 9, 5, 13, 15, 0, DateTimeKind.Utc));
        upperSemi1.IsResolved.Should().BeTrue();
        upperSemi1.WinnerTeamId.Should().Be(134078);
        upperSemi1.ResolvedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task SyncAsync_LlaveWorlds_CreaSieteNodosEnRondasD2D1D0()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var changed = await harness.SyncAsync(
            LoadMatches(WorldsFixture),
            league: Harness.LeagueOf(KnockoutFormatCodes.LolSingleElim),
            stage: Harness.StageOf(StageKinds.SingleElim));

        // Assert
        changed.Should().Be(7);
        harness.Store.Select(n => n.Round).Should().Equal("D2", "D2", "D2", "D2", "D1", "D1", "D0");
        harness.Store.Select(n => n.NodeNumber).Should().Equal(1, 2, 3, 4, 5, 6, 7);
    }

    // ───────────────────────── Idempotencia y actualización ─────────────────────────

    [Fact]
    public async Task SyncAsync_SegundaLlamadaConLosMismosDatos_NoCreaNiActualizaNada()
    {
        // Arrange
        var harness = new Harness();
        var matches = LoadMatches(LecFixture);
        await harness.SyncAsync(matches);

        // Act
        var changed = await harness.SyncAsync(matches);

        // Assert
        changed.Should().Be(0);
        harness.Store.Should().HaveCount(8);
        harness.Liguilla.Verify(l => l.AddNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()), Times.Exactly(8));
        harness.Liguilla.Verify(l => l.UpdateNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SyncAsync_NodoNoResueltoSinCambiosEnElProveedor_NoLlamaAUpdate()
    {
        // Arrange: la gran final sigue en curso, así que su nodo nunca se resuelve y se vuelve a evaluar en cada ciclo.
        var harness = new Harness();
        var matches = LoadMatches(LecFixture)
            .Select(m => m.Id == LecGrandFinal ? m with { Status = "running", WinnerTeamId = null } : m)
            .ToList();
        await harness.SyncAsync(matches);

        // Act
        var changed = await harness.SyncAsync(matches);

        // Assert
        changed.Should().Be(0);
        harness.Liguilla.Verify(l => l.UpdateNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SyncAsync_PartidoEnCursoQueLuegoTermina_ResuelveElNodoConUnSoloUpdate()
    {
        // Arrange
        var harness = new Harness();
        var running = LoadMatches(LecFixture)
            .Select(m => m.Id == LecGrandFinal ? m with { Status = "running", WinnerTeamId = null } : m)
            .ToList();
        await harness.SyncAsync(running);
        var finished = LoadMatches(LecFixture);

        // Act
        var changed = await harness.SyncAsync(finished);

        // Assert
        changed.Should().Be(1);
        var grandFinal = harness.NodeOf(LecGrandFinal);
        harness.Liguilla.Verify(l => l.UpdateNodeAsync(grandFinal, It.IsAny<CancellationToken>()), Times.Once);
        grandFinal.IsResolved.Should().BeTrue();
        grandFinal.WinnerTeamId.Should().Be(88);
    }

    [Fact]
    public async Task SyncAsync_NodoNoResueltoConDatosDesactualizados_ActualizaEquiposHorarioYGanadorUnaVez()
    {
        // Arrange
        var harness = new Harness();
        var matches = LoadMatches(LecFixture);
        await harness.SyncAsync(matches);
        var node = harness.NodeOf(LecUpperSemi1);
        node.IsResolved = false;
        node.WinnerTeamId = null;
        node.ResolvedAtUtc = null;
        node.TeamAId = null;
        node.KickoffUtc = null;

        // Act
        var changed = await harness.SyncAsync(matches);

        // Assert
        changed.Should().Be(1);
        harness.Liguilla.Verify(l => l.UpdateNodeAsync(node, It.IsAny<CancellationToken>()), Times.Once);
        node.TeamAId.Should().Be(134078);
        node.KickoffUtc.Should().Be(new DateTime(2026, 9, 5, 13, 15, 0, DateTimeKind.Utc));
        node.IsResolved.Should().BeTrue();
        node.WinnerTeamId.Should().Be(134078);
    }

    [Fact]
    public async Task SyncAsync_NodoYaResuelto_NoCambiaDeEquiposNiDeGanador()
    {
        // Arrange
        var harness = new Harness();
        var matches = LoadMatches(LecFixture);
        await harness.SyncAsync(matches);
        var node = harness.NodeOf(LecUpperSemi1);
        node.TeamAId = 1;
        node.TeamBId = 2;
        node.WinnerTeamId = 999;
        node.KickoffUtc = null;

        // Act
        var changed = await harness.SyncAsync(matches);

        // Assert
        changed.Should().Be(0);
        harness.Liguilla.Verify(l => l.UpdateNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()), Times.Never);
        node.TeamAId.Should().Be(1);
        node.TeamBId.Should().Be(2);
        node.WinnerTeamId.Should().Be(999);
        node.KickoffUtc.Should().BeNull();
    }

    // ───────────────────────── Cuándo no actúa ─────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData(KnockoutFormatCodes.FmfLiguilla)]
    [InlineData(KnockoutFormatCodes.UefaTwoLeg)]
    public async Task SyncAsync_LigaSinCodigoDeGrafo_NoHaceNada(string? formatCode)
    {
        // Arrange
        var harness = new Harness();

        // Act
        var changed = await harness.SyncAsync(LoadMatches(LecFixture), league: Harness.LeagueOf(formatCode));

        // Assert
        changed.Should().Be(0);
        harness.Store.Should().BeEmpty();
        harness.Liguilla.Verify(l => l.GetNodesBySeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        harness.Liguilla.Verify(l => l.AddNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(StageKinds.PlayIn)]
    [InlineData(StageKinds.Swiss)]
    [InlineData(StageKinds.RoundRobin)]
    public async Task SyncAsync_EtapaQueNoEsDeLlaveDeGrafo_NoHaceNada(string stageKind)
    {
        // Arrange
        var harness = new Harness();

        // Act
        var changed = await harness.SyncAsync(LoadMatches(LecFixture), stage: Harness.StageOf(stageKind));

        // Assert
        changed.Should().Be(0);
        harness.Store.Should().BeEmpty();
        harness.Liguilla.Verify(l => l.AddNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SyncAsync_ExisteUnaEtapaEliminatoriaPosterior_NoHaceNada()
    {
        // Arrange
        var harness = new Harness();
        harness.StagesInSeason = new List<CompetitionStage>
        {
            Harness.StageOf(StageKinds.DoubleElim),
            new() { Id = 2, SeasonId = Harness.SeasonId, ProviderTournamentId = 777, Kind = StageKinds.SingleElim, Order = 5 }
        };

        // Act
        var changed = await harness.SyncAsync(LoadMatches(LecFixture));

        // Assert
        changed.Should().Be(0);
        harness.Store.Should().BeEmpty();
    }

    [Fact]
    public async Task SyncAsync_EtapaPosteriorQueEsPlayIn_NoImpideCrearLosNodos()
    {
        // Arrange
        var harness = new Harness();
        harness.StagesInSeason = new List<CompetitionStage>
        {
            Harness.StageOf(StageKinds.DoubleElim),
            new() { Id = 2, SeasonId = Harness.SeasonId, ProviderTournamentId = 777, Kind = StageKinds.PlayIn, Order = 9 }
        };

        // Act
        var changed = await harness.SyncAsync(LoadMatches(LecFixture));

        // Assert
        changed.Should().Be(8);
    }

    [Fact]
    public async Task SyncAsync_GrafoVacio_NoHaceNada()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var changed = await harness.SyncAsync(Array.Empty<ProviderMatchDto>());

        // Assert
        changed.Should().Be(0);
        harness.Store.Should().BeEmpty();
    }

    // ───────────────────────── Datos incompletos ─────────────────────────

    [Fact]
    public async Task SyncAsync_EquipoQueNoExisteEnLaBase_DejaElSlotNuloYNoResuelveSinLanzar()
    {
        // Arrange
        var harness = new Harness { TeamIdOf = providerId => providerId == Mkoi ? null : (int)providerId };

        // Act
        var act = () => harness.SyncAsync(LoadMatches(LecFixture));

        // Assert
        await act.Should().NotThrowAsync();
        harness.Store.Should().HaveCount(8);

        var lowerFinal = harness.NodeOf(LecLowerFinal); // KC vs MKOI, ganó MKOI
        lowerFinal.TeamAId.Should().Be(134078);
        lowerFinal.TeamBId.Should().BeNull();
        lowerFinal.IsResolved.Should().BeFalse();
        lowerFinal.WinnerTeamId.Should().BeNull();

        var grandFinal = harness.NodeOf(LecGrandFinal); // G2 vs MKOI, ganó G2
        grandFinal.TeamAId.Should().Be(88);
        grandFinal.TeamBId.Should().BeNull();
        grandFinal.IsResolved.Should().BeTrue();
        grandFinal.WinnerTeamId.Should().Be(88);
    }

    [Fact]
    public async Task SyncAsync_PartidoEnCurso_NoResuelveElNodoPeroGuardaLosEquipos()
    {
        // Arrange
        var harness = new Harness();
        var matches = LoadMatches(LecFixture)
            .Select(m => m.Id == LecGrandFinal ? m with { Status = "running", WinnerTeamId = null } : m)
            .ToList();

        // Act
        await harness.SyncAsync(matches);

        // Assert
        var grandFinal = harness.NodeOf(LecGrandFinal);
        grandFinal.IsResolved.Should().BeFalse();
        grandFinal.WinnerTeamId.Should().BeNull();
        grandFinal.TeamAId.Should().Be(88);
        grandFinal.TeamBId.Should().Be(Mkoi);
    }

    [Fact]
    public async Task SyncAsync_GanadorQueNoEsDeNingunEquipoDelNodo_NoResuelve()
    {
        // Arrange
        var harness = new Harness();
        var matches = LoadMatches(LecFixture)
            .Select(m => m.Id == LecGrandFinal ? m with { WinnerTeamId = 424242 } : m)
            .ToList();

        // Act
        await harness.SyncAsync(matches);

        // Assert
        var grandFinal = harness.NodeOf(LecGrandFinal);
        grandFinal.IsResolved.Should().BeFalse();
        grandFinal.WinnerTeamId.Should().BeNull();
    }

    [Fact]
    public async Task SyncAsync_PartidoSinOponentesAunNoDefinidos_CreaElNodoConSlotsNulos()
    {
        // Arrange
        var harness = new Harness();
        var matches = LoadMatches(LecFixture)
            .Select(m => m.Id == LecGrandFinal
                ? m with { Opponents = Array.Empty<ProviderOpponentDto>(), Status = "not_started", WinnerTeamId = null }
                : m)
            .ToList();

        // Act
        await harness.SyncAsync(matches);

        // Assert
        var grandFinal = harness.NodeOf(LecGrandFinal);
        grandFinal.TeamAId.Should().BeNull();
        grandFinal.TeamBId.Should().BeNull();
        grandFinal.IsResolved.Should().BeFalse();
    }

    // ───────────────────────── Ayudas ─────────────────────────

    private static IReadOnlyList<ProviderMatchDto> LoadMatches(string fixtureName) =>
        PandaScoreJsonMapper.ParseMatches(FixtureLoader.ReadAllText(fixtureName));

    /// <summary>Entorno de la sincronización con repositorios simulados que guardan los nodos en una lista.</summary>
    private sealed class Harness
    {
        public const int SeasonId = 5;
        public const long TournamentId = 21813;

        public Harness()
        {
            Teams = new Mock<ITeamRepository>();
            Teams.Setup(t => t.GetByEspnTeamIdAsync(It.IsAny<int>(), It.IsAny<string>()))
                .ReturnsAsync((int leagueId, string key) =>
                {
                    var id = TeamIdOf(long.Parse(key["ps:".Length..]));
                    return id.HasValue
                        ? new Team { Id = id.Value, LeagueId = leagueId, EspnTeamId = key, Name = key, Abbreviation = key, DisplayName = key }
                        : null;
                });

            Liguilla = new Mock<ILiguillaRepository>();
            Liguilla.Setup(l => l.GetNodesBySeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Store.ToList());
            Liguilla.Setup(l => l.AddNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()))
                .Callback<LiguillaNode, CancellationToken>((node, _) => Store.Add(node))
                .Returns(Task.CompletedTask);
            Liguilla.Setup(l => l.UpdateNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var stages = new Mock<ICompetitionStageRepository>();
            stages.Setup(s => s.GetBySeasonAsync(It.IsAny<int>()))
                .ReturnsAsync(() => StagesInSeason);

            var uow = new Mock<IUnitOfWork>();
            uow.Setup(u => u.Teams).Returns(Teams.Object);
            uow.Setup(u => u.Liguilla).Returns(Liguilla.Object);
            uow.Setup(u => u.Stages).Returns(stages.Object);

            Sync = new LolBracketNodeSync(uow.Object);
        }

        public Mock<ITeamRepository> Teams { get; }
        public Mock<ILiguillaRepository> Liguilla { get; }
        public List<LiguillaNode> Store { get; } = new();
        public LolBracketNodeSync Sync { get; }

        /// <summary>Id de base del equipo del proveedor; null simula un equipo que aún no existe en la base.</summary>
        public Func<long, int?> TeamIdOf { get; set; } = providerId => (int)providerId;

        public IReadOnlyList<CompetitionStage> StagesInSeason { get; set; } = new List<CompetitionStage>();

        public static League LeagueOf(string? formatCode) => new() { Id = 1, KnockoutFormatCode = formatCode };

        public static CompetitionStage StageOf(string kind) => new()
        {
            Id = 1,
            SeasonId = SeasonId,
            ProviderTournamentId = TournamentId,
            Kind = kind,
            Order = 3,
            HasBracket = true
        };

        public Task<int> SyncAsync(
            IReadOnlyList<ProviderMatchDto> matches,
            League? league = null,
            CompetitionStage? stage = null)
        {
            var graph = new BracketGraphBuilder().Build(matches);
            return Sync.SyncAsync(
                league ?? LeagueOf(KnockoutFormatCodes.LolDoubleElim),
                new Season { Id = SeasonId, LeagueId = 1 },
                stage ?? StageOf(StageKinds.DoubleElim),
                graph,
                matches,
                Ct);
        }

        public LiguillaNode NodeOf(long providerMatchId) =>
            Store.Single(n => n.EspnEventGroupKey == $"ps:{providerMatchId}");
    }
}

/// <summary>Integra <see cref="LolBracketNodeSync"/> con <c>LiguillaRepository</c> y <c>TeamRepository</c> reales sobre EF InMemory.</summary>
public class LolBracketNodeSyncPersistenceTests : IDisposable
{
    private const int LeagueId = 1;
    private const int SeasonId = 5;
    private const long UpperSemi1 = 1661673;

    private readonly ApplicationDbContext _context;
    private readonly LolBracketNodeSync _sync;
    private readonly IReadOnlyList<ProviderMatchDto> _matches;

    public LolBracketNodeSyncPersistenceTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new ApplicationDbContext(options, new AuditableEntitySaveChangesInterceptor());

        _matches = PandaScoreJsonMapper.ParseMatches(FixtureLoader.ReadAllText("bracket_lec_summer2026_playoffs_21813.json"));

        // Los equipos EXISTEN en la base y el repositorio los devuelve desconectados (AsNoTracking).
        var providerTeamIds = _matches.SelectMany(m => m.Opponents).Select(o => o.TeamId).Distinct().ToList();
        _context.Teams.AddRange(providerTeamIds.Select(id => new Team
        {
            LeagueId = LeagueId,
            EspnTeamId = $"ps:{id}",
            Name = $"Equipo {id}",
            Abbreviation = "EQ",
            DisplayName = $"Equipo {id}",
            Active = true
        }));
        _context.SaveChanges();
        _context.ChangeTracker.Clear();

        var stages = new Mock<ICompetitionStageRepository>();
        stages.Setup(s => s.GetBySeasonAsync(It.IsAny<int>()))
            .ReturnsAsync(new List<CompetitionStage>());

        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.Teams).Returns(new TeamRepository(_context));
        uow.Setup(u => u.Liguilla).Returns(new LiguillaRepository(_context));
        uow.Setup(u => u.Stages).Returns(stages.Object);
        _sync = new LolBracketNodeSync(uow.Object);
    }

    public void Dispose() => _context.Dispose();

    private async Task<int> RunCycleAsync()
    {
        // Un ciclo de sincronización: sincroniza, guarda una vez y libera el contexto como lo haría una petición nueva.
        var graph = new BracketGraphBuilder().Build(_matches);
        var changed = await _sync.SyncAsync(
            new League { Id = LeagueId, KnockoutFormatCode = KnockoutFormatCodes.LolDoubleElim },
            new Season { Id = SeasonId, LeagueId = LeagueId },
            new CompetitionStage { Id = 1, SeasonId = SeasonId, ProviderTournamentId = 21813, Kind = StageKinds.DoubleElim, Order = 3 },
            graph,
            _matches);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
        return changed;
    }

    private Task<List<LiguillaNode>> ReadNodesAsync() =>
        new LiguillaRepository(_context).GetNodesBySeasonAsync(SeasonId);

    [Fact]
    public async Task SyncAsync_PrimerCiclo_LosNodosSeLeenDespuesConEquiposYGanadorDeLaBase()
    {
        // Act
        var changed = await RunCycleAsync();

        // Assert
        changed.Should().Be(8);
        var nodes = await ReadNodesAsync();
        nodes.Should().HaveCount(8);
        nodes.Select(n => n.NodeNumber).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);

        var upperSemi1 = nodes.Single(n => n.EspnEventGroupKey == $"ps:{UpperSemi1}");
        upperSemi1.Round.Should().Be("D4");
        upperSemi1.TeamA!.EspnTeamId.Should().Be("ps:134078");
        upperSemi1.TeamB!.EspnTeamId.Should().Be("ps:134068");
        upperSemi1.IsResolved.Should().BeTrue();
        upperSemi1.WinnerTeam!.EspnTeamId.Should().Be("ps:134078");
    }

    [Fact]
    public async Task SyncAsync_SegundoCicloSinCambios_NoModificaNiDuplicaNodos()
    {
        // Arrange
        await RunCycleAsync();

        // Act
        var changed = await RunCycleAsync();

        // Assert
        changed.Should().Be(0);
        (await _context.LiguillaNodes.CountAsync()).Should().Be(8);
    }

    [Fact]
    public async Task SyncAsync_NodoNoResueltoEnLaBase_SeCompletaEnElSiguienteCiclo()
    {
        // Arrange
        await RunCycleAsync();
        var stale = await _context.LiguillaNodes.SingleAsync(n => n.EspnEventGroupKey == $"ps:{UpperSemi1}");
        stale.IsResolved = false;
        stale.WinnerTeamId = null;
        stale.TeamAId = null;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        // Act
        var changed = await RunCycleAsync();

        // Assert
        changed.Should().Be(1);
        var fixedNode = (await ReadNodesAsync()).Single(n => n.EspnEventGroupKey == $"ps:{UpperSemi1}");
        fixedNode.TeamA!.EspnTeamId.Should().Be("ps:134078");
        fixedNode.IsResolved.Should().BeTrue();
        fixedNode.WinnerTeam!.EspnTeamId.Should().Be("ps:134078");
        (await _context.LiguillaNodes.CountAsync()).Should().Be(8);
    }
}
