using Domain.Common;
using Domain.Entities;
using DTO.Providers;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases.Knockout;
using Moq;
using PickSportsApi.UnitTests.UseCasesTests.Esports;
using UseCases.Esports;
using UseCases.Liguilla.Strategies;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests.Knockout;

/// <summary>
/// Estrategias de llave de League of Legends (SPEC-028 Fase 2) probadas con las llaves reales de PandaScore:
/// los nodos se construyen con <see cref="BracketGraphBuilder"/> y <see cref="LolBracketNodeSync"/> reales.
/// </summary>
public class LolGraphStrategyTests
{
    // Equipos de la llave de LEC Summer 2026 (id de PandaScore = id de base en estas pruebas).
    private const int Kc = 134078;
    private const int Gx = 134068;
    private const int Vit = 115;
    private const int G2 = 88;
    private const int Navi = 137057;
    private const int Mkoi = 126536;

    // Partidos de la llave de LEC: D4 = US1, US2; D3 = LQF1, LQF2; D2 = UF, LS; D1 = LF; D0 = GF.
    private const long LecUpperSemi1 = 1661673;
    private const long LecUpperSemi2 = 1661674;
    private const long LecLowerQuarter1 = 1661679;
    private const long LecLowerQuarter2 = 1661680;
    private const long LecUpperFinal = 1661675;
    private const long LecLowerSemi = 1661678;
    private const long LecLowerFinal = 1661677;
    private const long LecGrandFinal = 1661676;

    private const string LecFixture = "bracket_lec_summer2026_playoffs_21813.json";
    private const string LckFixture = "bracket_lck_2026_playoffs_21722.json";
    private const string WorldsFixture = "bracket_worlds2026_playoffs_22048.json";

    private readonly LolDoubleElimStrategy _doubleElim = new();
    private readonly LolSingleElimStrategy _singleElim = new();

    // ───────────────────────── Identidad de la estrategia ─────────────────────────

    [Fact]
    public void FormatCode_Estrategias_UsanLosCodigosCentralizados()
    {
        // Arrange / Act / Assert
        _doubleElim.FormatCode.Should().Be(KnockoutFormatCodes.LolDoubleElim);
        _singleElim.FormatCode.Should().Be(KnockoutFormatCodes.LolSingleElim);
    }

    [Fact]
    public void Propiedades_EstrategiaDeGrafo_NoTieneRondasFijasYBonoPerfectoDeVeinte()
    {
        // Arrange / Act / Assert
        _doubleElim.Rounds.Should().BeEmpty();
        _doubleElim.FirstPickableRoundCode.Should().BeEmpty();
        _doubleElim.PerfectBonusPoints.Should().Be(20);
    }

    [Fact]
    public async Task AdvanceWinners_NodosDeLlave_NoModificaNadaPorqueElProveedorSiembra()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);

        // Act
        var modified = _doubleElim.AdvanceWinners(nodes);

        // Assert
        modified.Should().BeEmpty();
    }

    [Fact]
    public void ResolveFromEspn_CruceConGanadorEspn_NuncaResuelve()
    {
        // Arrange
        var node = new LiguillaNode { NodeNumber = 3, TeamAId = 1, TeamBId = 2 };
        var tie = new EspnKnockoutTie { SeriesCompleted = true, WinnerEspnTeamId = "1" };

        // Act
        var outcome = _doubleElim.ResolveFromEspn(node, tie);

        // Assert
        outcome.Should().Be(new NodeOutcome(3, false, null));
    }

    // ───────────────────────── Eliminación y llave no publicada ─────────────────────────

    [Fact]
    public async Task EliminatesLoser_PerdedorDeLlaveSuperiorCaeALaInferior_NoQuedaEliminado()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);
        var upperSemi1 = nodes.Single(n => n.EspnEventGroupKey == $"ps:{LecUpperSemi1}");
        var upperFinal = nodes.Single(n => n.EspnEventGroupKey == $"ps:{LecUpperFinal}");

        // Act / Assert
        _doubleElim.EliminatesLoser(upperSemi1, nodes).Should().BeFalse();
        _doubleElim.EliminatesLoser(upperFinal, nodes).Should().BeFalse();
    }

    [Fact]
    public async Task EliminatesLoser_PerdedorDeLlaveInferiorOGranFinal_QuedaEliminado()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);
        var lowerFinal = nodes.Single(n => n.EspnEventGroupKey == $"ps:{LecLowerFinal}");
        var grandFinal = nodes.Single(n => n.EspnEventGroupKey == $"ps:{LecGrandFinal}");

        // Act / Assert
        _doubleElim.EliminatesLoser(lowerFinal, nodes).Should().BeTrue();
        _doubleElim.EliminatesLoser(grandFinal, nodes).Should().BeTrue();
    }

    [Fact]
    public async Task EliminatesLoser_EliminacionSimple_TodoPerdedorQuedaEliminado()
    {
        // Arrange
        var nodes = await BuildNodesAsync(WorldsFixture, KnockoutFormatCodes.LolSingleElim, StageKinds.SingleElim);

        // Act / Assert
        nodes.Should().OnlyContain(n => _singleElim.EliminatesLoser(n, nodes));
    }

    [Fact]
    public async Task Evaluate_PerdedorDeSemifinalSuperior_NoApareceEnEquiposEliminados()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);
        var upperSemi1 = nodes.Single(n => n.EspnEventGroupKey == $"ps:{LecUpperSemi1}");
        upperSemi1.TeamAId.Should().NotBeNull();
        upperSemi1.TeamBId.Should().NotBeNull();

        // La llave del fixture ya terminó: solo se deja resuelto el cruce que se prueba.
        foreach (var other in nodes.Where(n => n != upperSemi1))
        {
            other.IsResolved = false;
            other.WinnerTeamId = null;
        }

        upperSemi1.WinnerTeamId = upperSemi1.TeamAId;
        upperSemi1.IsResolved = true;
        var loserId = upperSemi1.TeamBId!.Value;
        var picks = new Dictionary<string, IReadOnlyList<int>> { ["D4"] = new List<int> { loserId } };

        // Act
        var score = UseCases.Liguilla.KnockoutScoringEngine.Evaluate(_doubleElim, picks, nodes);

        // Assert
        score.ShatteredTeamIds.Should().NotContain(loserId);
    }

    [Fact]
    public void ValidatePicks_LlaveSinNodosTodavia_Lanza()
    {
        // Arrange
        var picks = new Dictionary<string, IReadOnlyList<int>>();

        // Act
        var act = () => _doubleElim.ValidatePicks(new List<LiguillaNode>(), picks);

        // Assert
        act.Should().Throw<ArgumentException>().WithMessage("*llave aún no está disponible*");
    }

    // ───────────────────────── RoundsFor ─────────────────────────

    [Fact]
    public async Task RoundsFor_LlaveLec_CincoRondasConPuntosPorProfundidad()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);

        // Act
        var rounds = _doubleElim.RoundsFor(nodes);

        // Assert
        rounds.Select(r => r.Code).Should().Equal("D4", "D3", "D2", "D1", "D0");
        rounds.Select(r => r.Order).Should().Equal(1, 2, 3, 4, 5);
        rounds.Select(r => r.NodeCount).Should().Equal(2, 2, 2, 1, 1);
        rounds.Select(r => r.WinnersToPick).Should().Equal(2, 2, 2, 1, 1);
        rounds.Select(r => r.PointsPerHit).Should().Equal(10, 15, 25, 40, 60);
    }

    [Fact]
    public async Task RoundsFor_LlaveLck_SeisRondasYDiezNodos()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LckFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);

        // Act
        var rounds = _doubleElim.RoundsFor(nodes);

        // Assert
        nodes.Should().HaveCount(10);
        rounds.Select(r => r.Code).Should().Equal("D5", "D4", "D3", "D2", "D1", "D0");
        rounds.Select(r => r.NodeCount).Should().Equal(2, 1, 1, 3, 2, 1);
        rounds.Select(r => r.PointsPerHit).Should().Equal(10, 10, 15, 25, 40, 60);
    }

    [Fact]
    public async Task RoundsFor_LlaveWorlds_TresRondasSinAristasLoser()
    {
        // Arrange
        var nodes = await BuildNodesAsync(WorldsFixture, KnockoutFormatCodes.LolSingleElim, StageKinds.SingleElim);

        // Act
        var rounds = _singleElim.RoundsFor(nodes);

        // Assert
        nodes.Should().HaveCount(7);
        rounds.Select(r => r.Code).Should().Equal("D2", "D1", "D0");
        rounds.Select(r => r.NodeCount).Should().Equal(4, 2, 1);
        rounds.Select(r => r.PointsPerHit).Should().Equal(25, 40, 60);
    }

    [Fact]
    public void RoundsFor_SinNodos_DevuelveListaVacia()
    {
        // Arrange
        var nodes = new List<LiguillaNode>();

        // Act
        var rounds = _doubleElim.RoundsFor(nodes);

        // Assert
        rounds.Should().BeEmpty();
    }

    // ───────────────────────── Raíces e IsFieldReady ─────────────────────────

    [Fact]
    public async Task FirstRoundNodesFor_LlaveLec_SonLasDosSemifinalesSuperiores()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);

        // Act
        var roots = _doubleElim.FirstRoundNodesFor(nodes);

        // Assert
        roots.Select(n => n.EspnEventGroupKey).Should().Equal($"ps:{LecUpperSemi1}", $"ps:{LecUpperSemi2}");
    }

    [Fact]
    public async Task FirstRoundNodesFor_LlaveLck_SonLosCuatroNodosSinAristas()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LckFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);

        // Act
        var roots = _doubleElim.FirstRoundNodesFor(nodes);

        // Assert
        roots.Select(n => n.EspnEventGroupKey).Should().BeEquivalentTo(
            "ps:1642153", "ps:1642154", "ps:1642155", "ps:1642156");
    }

    [Fact]
    public async Task FirstRoundNodesFor_LlaveWorlds_SonLosCuatroCuartos()
    {
        // Arrange
        var nodes = await BuildNodesAsync(WorldsFixture, KnockoutFormatCodes.LolSingleElim, StageKinds.SingleElim);

        // Act
        var roots = _singleElim.FirstRoundNodesFor(nodes);

        // Assert
        roots.Select(n => n.EspnEventGroupKey).Should().BeEquivalentTo(
            "ps:1711013", "ps:1711016", "ps:1711017", "ps:1711018");
    }

    [Fact]
    public void FirstRoundNodesFor_JsonDeAristasNuloOInvalido_TrataElNodoComoRaizSinLanzar()
    {
        // Arrange
        var nodes = new List<LiguillaNode>
        {
            new() { NodeNumber = 1, Round = "D1", IncomingEdgesJson = null },
            new() { NodeNumber = 2, Round = "D1", IncomingEdgesJson = "{esto no es json" },
            new() { NodeNumber = 3, Round = "D0", IncomingEdgesJson = "[{\"fromProviderMatchId\":10,\"kind\":\"winner\"}]" }
        };

        // Act
        var roots = _doubleElim.FirstRoundNodesFor(nodes);

        // Assert
        roots.Select(n => n.NodeNumber).Should().Equal(1, 2);
    }

    [Fact]
    public void ParseEdges_JsonCamelCase_DevuelveLasAristas()
    {
        // Arrange
        const string json = "[{\"fromProviderMatchId\":123,\"kind\":\"winner\"},{\"fromProviderMatchId\":456,\"kind\":\"loser\"}]";

        // Act
        var edges = LolGraphKnockoutStrategyBase.ParseEdges(json);

        // Assert
        edges.Should().Equal(new KnockoutNodeEdge(123, "winner"), new KnockoutNodeEdge(456, "loser"));
    }

    [Fact]
    public async Task IsFieldReady_RaicesConAmbosEquipos_EsVerdaderoAunqueLaFaseRegularNoHayaTerminado()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);

        // Act
        var ready = _doubleElim.IsFieldReady(nodes, regularSeasonFinished: false);

        // Assert
        ready.Should().BeTrue();
    }

    [Fact]
    public async Task IsFieldReady_UnaRaizSinUnEquipo_EsFalso()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);
        Node(nodes, LecUpperSemi2).TeamBId = null;

        // Act
        var ready = _doubleElim.IsFieldReady(nodes, regularSeasonFinished: true);

        // Assert
        ready.Should().BeFalse();
    }

    [Fact]
    public async Task IsFieldReady_RaicesCompletasYRestoSinEquipos_EsVerdadero()
    {
        // Arrange
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));

        // Act
        var ready = _doubleElim.IsFieldReady(nodes, regularSeasonFinished: true);

        // Assert
        ready.Should().BeTrue();
    }

    [Fact]
    public void IsFieldReady_SinNodos_EsFalso()
    {
        // Arrange
        var nodes = new List<LiguillaNode>();

        // Act
        var ready = _doubleElim.IsFieldReady(nodes, regularSeasonFinished: true);

        // Assert
        ready.Should().BeFalse();
    }

    // ───────────────────────── EligibleTeamIds ─────────────────────────

    [Fact]
    public async Task EligibleTeamIds_RondaRaizSinPicks_SonLosEquiposOficialesDeLasRaices()
    {
        // Arrange
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));

        // Act
        var eligible = _doubleElim.EligibleTeamIds("D4", nodes, NoPicks());

        // Assert
        eligible.Should().BeEquivalentTo(new[] { Kc, Gx, Vit, G2 });
    }

    [Fact]
    public async Task EligibleTeamIds_RondaInferiorSinPicksPrevios_SoloTraeLosEquiposFijos()
    {
        // Arrange
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));

        // Act
        var eligible = _doubleElim.EligibleTeamIds("D3", nodes, NoPicks());

        // Assert
        eligible.Should().BeEquivalentTo(new[] { Navi, Mkoi });
    }

    [Fact]
    public async Task EligibleTeamIds_RondaInferiorConPicksSuperiores_IncluyeAlPerdedorYExcluyeAlGanadorElegido()
    {
        // Arrange
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));
        var previous = new Dictionary<string, IReadOnlyList<int>> { ["D4"] = new[] { Kc, G2 } };

        // Act
        var eligible = _doubleElim.EligibleTeamIds("D3", nodes, previous);

        // Assert
        eligible.Should().BeEquivalentTo(new[] { Navi, Mkoi, Gx, Vit });
        eligible.Should().NotContain(new[] { Kc, G2 });
    }

    [Fact]
    public async Task EligibleTeamIds_CambiarElPickSuperior_CambiaAlPerdedorElegible()
    {
        // Arrange
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));
        var previous = new Dictionary<string, IReadOnlyList<int>> { ["D4"] = new[] { Gx, Vit } };

        // Act
        var eligible = _doubleElim.EligibleTeamIds("D3", nodes, previous);

        // Assert
        eligible.Should().BeEquivalentTo(new[] { Navi, Mkoi, Kc, G2 });
    }

    [Fact]
    public async Task EligibleTeamIds_LlaveYaResueltaPeroPicksDistintosAlOficial_SigueLosPicksDelUsuario()
    {
        // Arrange
        var nodes = await BuildNodesAsync(WorldsFixture, KnockoutFormatCodes.LolSingleElim, StageKinds.SingleElim);
        const int dk = 132531; // Perdió oficialmente su cuarto, pero el usuario lo elige ganador.
        var previous = new Dictionary<string, IReadOnlyList<int>> { ["D2"] = new[] { dk, 126061, 2882, 411 } };

        // Act
        var eligible = _singleElim.EligibleTeamIds("D1", nodes, previous);

        // Assert
        eligible.Should().BeEquivalentTo(new[] { dk, 126061, 2882, 411 });
        eligible.Should().NotContain(1566);
    }

    [Fact]
    public async Task EligibleTeamIds_RondaInexistente_DevuelveListaVacia()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);

        // Act
        var eligible = _doubleElim.EligibleTeamIds("D9", nodes, NoPicks());

        // Assert
        eligible.Should().BeEmpty();
    }

    // ───────────────────────── ValidatePicks ─────────────────────────

    [Fact]
    public async Task ValidatePicks_PickCompletoCoherenteDeLec_NoLanza()
    {
        // Arrange
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, CoherentLecPicks());

        // Assert
        act.Should().NotThrow();
    }

    [Fact]
    public async Task ValidatePicks_PickCompletoCoherenteConLlaveYaResuelta_NoLanza()
    {
        // Arrange
        var nodes = await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, CoherentLecPicks());

        // Assert
        act.Should().NotThrow();
    }

    [Fact]
    public async Task ValidatePicks_RondaInferiorEligeAlGanadorDelCruceSuperior_Lanza()
    {
        // Arrange (criterio 7): según los picks, KC ganó US1 y por tanto no puede estar en la llave inferior.
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));
        var picks = CoherentLecPicks();
        picks["D3"] = new[] { Kc, Mkoi };

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, picks);

        // Assert
        act.Should().Throw<ArgumentException>()
            .WithMessage("Los equipos de D3 deben haber sido elegidos en la ronda anterior.");
    }

    [Fact]
    public async Task ValidatePicks_RondaInferiorEligeAlPerdedorDelCruceSuperior_EsValido()
    {
        // Arrange (criterio 7, caso válido): GX perdió US1 según los picks y puede ganar su cuarto inferior.
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));
        var picks = CoherentLecPicks();
        picks["D3"] = new[] { Gx, Mkoi };

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, picks);

        // Assert
        act.Should().NotThrow();
    }

    [Fact]
    public async Task ValidatePicks_DosGanadoresDelMismoCruce_LanzaUnGanadorPorCruce()
    {
        // Arrange: GX y Navi juegan el mismo cuarto inferior, y nadie elegido para el otro.
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));
        var picks = CoherentLecPicks();
        picks["D3"] = new[] { Gx, Navi };

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, picks);

        // Assert
        act.Should().Throw<ArgumentException>().WithMessage("Debes elegir un ganador por cruce en D3.");
    }

    [Fact]
    public async Task ValidatePicks_FinalistaInferiorQueGanoElCruceSuperior_Lanza()
    {
        // Arrange: G2 ganó la final superior (D2) y no puede aparecer en la final inferior (D1).
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));
        var picks = CoherentLecPicks();
        picks["D1"] = new[] { G2 };

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, picks);

        // Assert
        act.Should().Throw<ArgumentException>()
            .WithMessage("Los equipos de D1 deben haber sido elegidos en la ronda anterior.");
    }

    [Fact]
    public async Task ValidatePicks_FinalistaInferiorQueEsElPerdedorDeLaFinalSuperior_EsValido()
    {
        // Arrange: KC perdió la final superior según los picks y puede ganar la final inferior; la gran final sigue siendo coherente.
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));
        var picks = CoherentLecPicks();
        picks["D1"] = new[] { Kc };
        picks["D0"] = new[] { Kc };

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, picks);

        // Assert
        act.Should().NotThrow();
    }

    [Fact]
    public async Task ValidatePicks_FaltaUnaRonda_LanzaDebesElegirGanadores()
    {
        // Arrange
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));
        var picks = CoherentLecPicks();
        picks.Remove("D2");

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, picks);

        // Assert
        act.Should().Throw<ArgumentException>().WithMessage("Debes elegir 2 ganadores distintos en D2.");
    }

    [Fact]
    public async Task ValidatePicks_GanadoresRepetidosEnUnaRonda_Lanza()
    {
        // Arrange
        var nodes = ToPreTournamentLec(await BuildNodesAsync(LecFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim));
        var picks = CoherentLecPicks();
        picks["D4"] = new[] { Kc, Kc };

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, picks);

        // Assert
        act.Should().Throw<ArgumentException>().WithMessage("Debes elegir 2 ganadores distintos en D4.");
    }

    [Fact]
    public async Task ValidatePicks_PickCompletoCoherenteDeLck_NoLanza()
    {
        // Arrange: en LCK algunos equipos son participantes de dos cruces de la misma ronda (T1, HLE); cada cruce debe tener exactamente un pick.
        var nodes = await BuildNodesAsync(LckFixture, KnockoutFormatCodes.LolDoubleElim, StageKinds.DoubleElim);
        var picks = new Dictionary<string, IReadOnlyList<int>>
        {
            ["D5"] = new[] { 126061, 63 },
            ["D4"] = new[] { 132531 },
            ["D3"] = new[] { 132531 },
            ["D2"] = new[] { 2882, 2883, 132531 },
            ["D1"] = new[] { 2882, 132531 },
            ["D0"] = new[] { 2882 }
        };

        // Act
        var act = () => _doubleElim.ValidatePicks(nodes, picks);

        // Assert
        act.Should().NotThrow();
    }

    [Fact]
    public async Task ValidatePicks_PickCompletoCoherenteDeWorlds_NoLanzaYElPerdedorDelCuartoNoPuedeAvanzar()
    {
        // Arrange
        var nodes = await BuildNodesAsync(WorldsFixture, KnockoutFormatCodes.LolSingleElim, StageKinds.SingleElim);
        var valid = new Dictionary<string, IReadOnlyList<int>>
        {
            ["D2"] = new[] { 1566, 126061, 2882, 411 },
            ["D1"] = new[] { 1566, 2882 },
            ["D0"] = new[] { 1566 }
        };
        var invalid = new Dictionary<string, IReadOnlyList<int>>(valid)
        {
            ["D1"] = new[] { 1566, 132531 } // DK perdió su cuarto según los picks.
        };

        // Act
        var actValid = () => _singleElim.ValidatePicks(nodes, valid);
        var actInvalid = () => _singleElim.ValidatePicks(nodes, invalid);

        // Assert
        actValid.Should().NotThrow();
        actInvalid.Should().Throw<ArgumentException>()
            .WithMessage("Los equipos de D1 deben haber sido elegidos en la ronda anterior.");
    }

    // ───────────────────────── ResolveFromProvider ─────────────────────────

    [Fact]
    public void ResolveFromProvider_PartidoTerminadoConGanador_ResuelveConElIdDeBaseDelGanador()
    {
        // Arrange
        var node = NodeWithTeams(nodeNumber: 4, teamAId: 11, providerA: 100, teamBId: 22, providerB: 200);
        var match = Match("finished", winnerProviderId: 200);

        // Act
        var outcome = _doubleElim.ResolveFromProvider(node, match);

        // Assert
        outcome.Should().Be(new NodeOutcome(4, true, 22));
    }

    [Fact]
    public void ResolveFromProvider_GanadorEsElPrimerEquipo_ResuelveConElIdDelEquipoA()
    {
        // Arrange
        var node = NodeWithTeams(nodeNumber: 4, teamAId: 11, providerA: 100, teamBId: 22, providerB: 200);
        var match = Match("finished", winnerProviderId: 100);

        // Act
        var outcome = _doubleElim.ResolveFromProvider(node, match);

        // Assert
        outcome.Should().Be(new NodeOutcome(4, true, 11));
    }

    [Fact]
    public void ResolveFromProvider_PartidoEnCurso_NoResuelve()
    {
        // Arrange
        var node = NodeWithTeams(nodeNumber: 4, teamAId: 11, providerA: 100, teamBId: 22, providerB: 200);
        var match = Match("running", winnerProviderId: 200);

        // Act
        var outcome = _doubleElim.ResolveFromProvider(node, match);

        // Assert
        outcome.Should().Be(new NodeOutcome(4, false, null));
    }

    [Fact]
    public void ResolveFromProvider_PartidoTerminadoSinGanador_NoResuelve()
    {
        // Arrange
        var node = NodeWithTeams(nodeNumber: 4, teamAId: 11, providerA: 100, teamBId: 22, providerB: 200);
        var match = Match("finished", winnerProviderId: null);

        // Act
        var outcome = _doubleElim.ResolveFromProvider(node, match);

        // Assert
        outcome.Should().Be(new NodeOutcome(4, false, null));
    }

    [Fact]
    public void ResolveFromProvider_GanadorQueNoEsDeNingunEquipoDelNodo_NoResuelve()
    {
        // Arrange
        var node = NodeWithTeams(nodeNumber: 4, teamAId: 11, providerA: 100, teamBId: 22, providerB: 200);
        var match = Match("finished", winnerProviderId: 999);

        // Act
        var outcome = _doubleElim.ResolveFromProvider(node, match);

        // Assert
        outcome.Should().Be(new NodeOutcome(4, false, null));
    }

    // ───────────────────────── Ayudas ─────────────────────────

    private static Dictionary<string, IReadOnlyList<int>> NoPicks() => new();

    /// <summary>
    /// Picks coherentes de toda la llave de LEC: US1 = KC, US2 = G2; LQF1 = Navi, LQF2 = MKOI; UF = G2, LS = MKOI; LF = MKOI; GF = G2.
    /// </summary>
    private static Dictionary<string, IReadOnlyList<int>> CoherentLecPicks() => new()
    {
        ["D4"] = new[] { Kc, G2 },
        ["D3"] = new[] { Navi, Mkoi },
        ["D2"] = new[] { G2, Mkoi },
        ["D1"] = new[] { Mkoi },
        ["D0"] = new[] { G2 }
    };

    private static LiguillaNode Node(IEnumerable<LiguillaNode> nodes, long providerMatchId) =>
        nodes.Single(n => n.EspnEventGroupKey == $"ps:{providerMatchId}");

    /// <summary>
    /// Estado previo al torneo: nada resuelto, solo las raíces con equipos y los dos equipos fijos de la llave inferior
    /// (Navi en LQF1 y MKOI en LQF2); el rival que cae de la llave superior aún no se conoce.
    /// </summary>
    private static List<LiguillaNode> ToPreTournamentLec(List<LiguillaNode> nodes)
    {
        foreach (var node in nodes)
        {
            node.IsResolved = false;
            node.WinnerTeamId = null;
            node.ResolvedAtUtc = null;

            if (node.IncomingEdgesJson is not null)
            {
                node.TeamAId = null;
                node.TeamBId = null;
            }
        }

        Node(nodes, LecLowerQuarter1).TeamBId = Navi;
        Node(nodes, LecLowerQuarter2).TeamBId = Mkoi;
        return nodes;
    }

    private static LiguillaNode NodeWithTeams(int nodeNumber, int teamAId, long providerA, int teamBId, long providerB) => new()
    {
        NodeNumber = nodeNumber,
        TeamAId = teamAId,
        TeamBId = teamBId,
        TeamA = new Team { Id = teamAId, EspnTeamId = $"ps:{providerA}", Name = "A", Abbreviation = "A", DisplayName = "A" },
        TeamB = new Team { Id = teamBId, EspnTeamId = $"ps:{providerB}", Name = "B", Abbreviation = "B", DisplayName = "B" }
    };

    private static ProviderMatchDto Match(string status, long? winnerProviderId) => new(
        Id: 1,
        Name: "Partido de prueba",
        ScheduledAtUtc: null,
        Status: status,
        NumberOfGames: 5,
        TournamentId: 1,
        SerieId: 1,
        LeagueId: 1,
        Opponents: Array.Empty<ProviderOpponentDto>(),
        Results: Array.Empty<ProviderResultDto>(),
        WinnerTeamId: winnerProviderId,
        PreviousMatches: Array.Empty<ProviderPrevMatchDto>(),
        Forfeit: false,
        ModifiedAtUtc: DateTime.UtcNow);

    /// <summary>Construye los nodos oficiales de una llave real con el grafo y la sincronización reales (equipos con id = id del proveedor).</summary>
    private static async Task<List<LiguillaNode>> BuildNodesAsync(string fixtureName, string formatCode, string stageKind)
    {
        var matches = PandaScoreJsonMapper.ParseMatches(FixtureLoader.ReadAllText(fixtureName));
        var graph = new BracketGraphBuilder().Build(matches);
        var created = new List<LiguillaNode>();

        var teams = new Mock<ITeamRepository>();
        teams.Setup(t => t.GetByEspnTeamIdAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((int leagueId, string key) => new Team
            {
                Id = int.Parse(key["ps:".Length..]),
                LeagueId = leagueId,
                EspnTeamId = key,
                Name = key,
                Abbreviation = key,
                DisplayName = key
            });

        var liguilla = new Mock<ILiguillaRepository>();
        liguilla.Setup(l => l.GetNodesBySeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<LiguillaNode>());
        liguilla.Setup(l => l.AddNodeAsync(It.IsAny<LiguillaNode>(), It.IsAny<CancellationToken>()))
            .Callback<LiguillaNode, CancellationToken>((node, _) => created.Add(node))
            .Returns(Task.CompletedTask);

        var stages = new Mock<ICompetitionStageRepository>();
        stages.Setup(s => s.GetBySeasonAsync(It.IsAny<int>()))
            .ReturnsAsync(new List<CompetitionStage>());

        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.Teams).Returns(teams.Object);
        uow.Setup(u => u.Liguilla).Returns(liguilla.Object);
        uow.Setup(u => u.Stages).Returns(stages.Object);

        var sync = new LolBracketNodeSync(uow.Object);
        var league = new League { Id = 1, KnockoutFormatCode = formatCode };
        var season = new Season { Id = 1, LeagueId = 1 };
        var stage = new CompetitionStage { Id = 1, SeasonId = 1, Kind = stageKind, Order = 3, HasBracket = true };

        await sync.SyncAsync(league, season, stage, graph, matches);

        return created.OrderBy(n => n.NodeNumber).ToList();
    }
}
