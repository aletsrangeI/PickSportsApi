using Domain.Cards;
using Domain.Entities;
using FluentAssertions;
using UseCases.Cards;

namespace PickSportsApi.UnitTests.UseCasesTests.Cards;

/// <summary>SPEC-032, entrega 2: una prueba por fila de la tabla 5.1 y los límites de la sección 8.</summary>
public class CardScoringEngineTests
{
    private const string Home = "MEX";
    private const string Away = "USA";

    // Jornada de referencia: M1 gana local (2-1), M2 empate (1-1), M3 gana visitante y es sorpresa (0-2),
    // M4 sin empezar, M5 0-0 con empate.
    private static Match M(int id, string status, string? winner, int homeScore, int awayScore, bool upset = false) => new()
    {
        Id = id,
        StatusState = status,
        WinnerAbbr = winner,
        HomeScore = homeScore,
        AwayScore = awayScore,
        IsUpset = upset,
        HomeTeam = new Team { Abbreviation = Home, Name = "Local" },
        AwayTeam = new Team { Abbreviation = Away, Name = "Visita" }
    };

    private static List<Match> Matches() =>
    [
        M(1, "post", Home, 2, 1),
        M(2, "post", "EMPATE", 1, 1),
        M(3, "post", Away, 0, 2, upset: true),
        M(4, "pre", null, 0, 0),
        M(5, "post", "EMPATE", 0, 0)
    ];

    // Picks del miembro 1: aciertos en M1 y M5 (2 en total). M2 y M3 fallados, M4 sin jugar.
    private static Pick P(int matchId, string abbr, bool? hit, int memberId = 1, bool auto = false) => new()
    {
        MemberId = memberId,
        MatchId = matchId,
        PickAbbr = abbr,
        IsHit = hit,
        IsAutoFilled = auto
    };

    private static List<Pick> Picks() =>
    [
        P(1, Home, true),
        P(2, Home, false),
        P(3, Home, false),
        P(4, Away, null),
        P(5, "EMPATE", true)
    ];

    // Con 3 aciertos: M3 también acertada (visitante).
    private static List<Pick> PicksWithThreeHits()
    {
        var picks = Picks();
        picks[2] = P(3, Away, true);
        return picks;
    }

    private static CardUse Use(string effect, int id = 1, int memberId = 1, params (int MatchId, string? Pick)[] items) => new()
    {
        Id = id,
        MemberId = memberId,
        EffectKey = effect,
        SelectionJson = CardSelection.Serialize(items.Select(i => new CardSelection(i.MatchId, i.Pick)))
    };

    private static int Score(CardUse use, List<Pick> picks, List<Match>? matches = null, int? previousHits = null) =>
        CardScoringEngine.Score(use, picks, matches ?? Matches(), previousHits);

    // ---------------------------------------------------------------- var, enroque, refuerzo, ultimo, comodin

    [Fact]
    public void Var_SumaCuandoElegidoAciertaYPickGuardadoFalla()
    {
        var use = Use("var", items: (3, Away));

        Score(use, Picks()).Should().Be(1);
    }

    [Fact]
    public void Var_NoSumaCuandoElegidoNoAcierta()
    {
        var use = Use("var", items: (2, Away));

        Score(use, Picks()).Should().Be(0);
    }

    [Fact]
    public void Var_NoSumaEnPartidoSinTerminar()
    {
        var use = Use("var", items: (4, Home));

        Score(use, Picks()).Should().Be(0);
    }

    [Fact]
    public void Var_RestaUnoCuandoElPickGuardadoAcertoAunqueSeCambie()
    {
        var use = Use("var", items: (1, Away));

        Score(use, Picks()).Should().Be(-1);
    }

    [Fact]
    public void Var_EnJornadaAutollenadaValeCero()
    {
        var picks = Picks().Select(p => { p.IsAutoFilled = true; return p; }).ToList();

        Score(Use("var", items: (3, Away)), picks).Should().Be(0);
    }

    [Fact]
    public void Enroque_SumaPorCadaPartidoElegido()
    {
        // M3: elegido USA = ganador (+1). M2: elegido USA, empate (0), pick guardado no acertó (0).
        var use = Use("enroque", items: [(3, Away), (2, Away)]);

        Score(use, Picks()).Should().Be(1);
    }

    [Fact]
    public void Enroque_RestaCuandoUnPickGuardadoAcertoYSeCambia()
    {
        // M3: +1. M1: elegido USA no gana (0) y el pick guardado MEX sí acertó (-1).
        var use = Use("enroque", items: [(3, Away), (1, Away)]);

        Score(use, Picks()).Should().Be(0);
    }

    [Fact]
    public void Refuerzo_SumaCuandoElegidoAciertaEnPartidoTerminado()
    {
        Score(Use("refuerzo", items: (3, Away)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Ultimo_SobrePickAcertadoNoSuma()
    {
        // El elegido MEX gana (+1) pero el pick guardado ya acertó (-1).
        Score(Use("ultimo", items: (1, Home)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Comodin_SumaSiElPartidoElegidoAciertaYTerminó()
    {
        Score(Use("comodin", items: (3, Away)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Comodin_SinResultadoElegidoValeCero()
    {
        Score(Use("comodin", items: (3, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Comodin_SinPartidoTerminadoValeCero()
    {
        Score(Use("comodin", items: (4, Away)), Picks()).Should().Be(0);
    }

    // ---------------------------------------------------------------- empate

    [Fact]
    public void Empate_SumaCuandoTerminoEnEmpateYNoAcerto()
    {
        Score(Use("empate", items: (2, null)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Empate_NoSumaSiElPickAcerto()
    {
        Score(Use("empate", items: (5, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Empate_NoSumaSiNoHuboEmpate()
    {
        Score(Use("empate", items: (1, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Empate_NoSumaEnPartidoSinTerminar()
    {
        Score(Use("empate", items: (4, null)), Picks()).Should().Be(0);
    }

    // ---------------------------------------------------------------- doble, liguilla, tanda, sorpresa, combo

    [Fact]
    public void Doble_SumaSiAcierta()
    {
        Score(Use("doble", items: (1, null)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Doble_NoSumaSiFalla()
    {
        Score(Use("doble", items: (2, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Doble_NoSumaEnPartidoSinTerminar()
    {
        Score(Use("doble", items: (4, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Liguilla_SumaSiAciertaElPartidoEstelar()
    {
        Score(Use("liguilla", items: (5, null)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Tanda_SumaUnExtraSiAcierta()
    {
        // Tanda acierta: +1 extra (el acierto normal ya cuenta en Hits). Aquí se mide solo el extra.
        Score(Use("tanda", items: (1, null)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Tanda_RestaUnoSiFalla()
    {
        Score(Use("tanda", items: (2, null)), Picks()).Should().Be(-1);
    }

    [Fact]
    public void Tanda_NoPuntuaSinPickGuardado()
    {
        // M6 terminado pero sin pick del miembro.
        var matches = Matches();
        matches.Add(M(6, "post", Home, 1, 0));

        Score(Use("tanda", items: (6, null)), Picks(), matches).Should().Be(0);
    }

    [Fact]
    public void Sorpresa_SumaDosSiAciertaUnPartidoSorpresa()
    {
        var picks = PicksWithThreeHits();

        Score(Use("sorpresa", items: (3, null)), picks).Should().Be(2);
    }

    [Fact]
    public void Sorpresa_NoSumaSiAciertaPeroNoEsSorpresa()
    {
        Score(Use("sorpresa", items: (1, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Combo_SumaDosSiAciertaTodos()
    {
        var picks = PicksWithThreeHits();

        Score(Use("combo", items: [(1, null), (3, null), (5, null)]), picks).Should().Be(2);
    }

    [Fact]
    public void Combo_NoSumaSiUnoFalla()
    {
        var picks = PicksWithThreeHits();

        Score(Use("combo", items: [(1, null), (2, null), (5, null)]), picks).Should().Be(0);
    }

    [Fact]
    public void Combo_NoSumaSiUnPartidoNoTermino()
    {
        var picks = PicksWithThreeHits();

        Score(Use("combo", items: [(1, null), (3, null), (4, null)]), picks).Should().Be(0);
    }

    // ---------------------------------------------------------------- cero, dobleop, local, parejo, capitan, gafete

    [Fact]
    public void Cero_SumaSiTerminoCeroCero()
    {
        Score(Use("cero", items: (5, null)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Cero_NoSumaSiNoFueCeroCero()
    {
        Score(Use("cero", items: (1, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Cero_NoSumaSiNoTermino()
    {
        Score(Use("cero", items: (4, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Dobleop_SumaSiGanaElResultadoExtraYNoHuboAcierto()
    {
        Score(Use("dobleop", items: (3, Away)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Dobleop_NoSumaSiElPickGuardadoAcerto()
    {
        // Gana MEX (extra) y el pick guardado MEX también acertó: no suma.
        Score(Use("dobleop", items: (1, Home)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Dobleop_NoSumaSiGanaElPickGuardadoNoElExtra()
    {
        Score(Use("dobleop", items: (2, Away)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Local_SumaSiElPickEraLocalYTerminoEnEmpate()
    {
        Score(Use("local", items: (2, null)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Local_NoSumaSiElPickNoEraLocal()
    {
        Score(Use("local", items: (5, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Local_NoSumaSiNoHuboEmpate()
    {
        Score(Use("local", items: (1, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Parejo_SumaSiNoGanoElLocalYNoAcerto()
    {
        Score(Use("parejo", items: (3, null)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Parejo_RestaUnoSiGanoElLocalYAcerto()
    {
        // Gana el local (0) y el pick guardado acertó (-1).
        Score(Use("parejo", items: (1, null)), Picks()).Should().Be(-1);
    }

    [Fact]
    public void Parejo_NoPuntuaEnPartidoSinTerminar()
    {
        Score(Use("parejo", items: (4, null)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Capitan_SumaSiElPickEraEseEquipoYGano()
    {
        Score(Use("capitan", items: (1, Home)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Capitan_NoSumaSiElPickNoEraEseEquipo()
    {
        Score(Use("capitan", items: (3, Away)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Capitan_NoSumaSiEmpato()
    {
        Score(Use("capitan", items: (2, Home)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Gafete_SumaSiElPickRepiteSuMejorResultadoYAcerto()
    {
        Score(Use("gafete", items: (1, Home)), Picks()).Should().Be(1);
    }

    [Fact]
    public void Gafete_NoSumaSiNoAcerto()
    {
        Score(Use("gafete", items: (2, Home)), Picks()).Should().Be(0);
    }

    [Fact]
    public void Gafete_NoSumaSiElResultadoRepetidoNoEsElDelPick()
    {
        Score(Use("gafete", items: (1, Away)), Picks()).Should().Be(0);
    }

    // ---------------------------------------------------------------- paraguas

    [Fact]
    public void Paraguas_SumaCon2AciertosYJornadaCerrada()
    {
        var closed = Matches().Where(m => m.Id != 4).ToList();

        Score(Use("paraguas"), Picks(), closed).Should().Be(1);
    }

    [Fact]
    public void Paraguas_NoSumaCon3Aciertos()
    {
        var closed = Matches().Where(m => m.Id != 4).ToList();

        Score(Use("paraguas"), PicksWithThreeHits(), closed).Should().Be(0);
    }

    [Fact]
    public void Paraguas_NoSumaSiQuedaUnPartidoSinEmpezarOEnCurso()
    {
        // M4 está en "pre".
        Score(Use("paraguas"), Picks(), Matches()).Should().Be(0);
    }

    [Fact]
    public void Paraguas_CuentaPartidoPospuestoComoCerrado()
    {
        var matches = Matches();
        matches[3] = M(4, "postponed", null, 0, 0);

        Score(Use("paraguas"), Picks(), matches).Should().Be(1);
    }

    // ---------------------------------------------------------------- remontada

    [Fact]
    public void Remontada_SumaCuandoMejoraTresAciertosRespectoAlAnterior()
    {
        Score(Use("remontada"), PicksWithThreeHits(), previousHits: 0).Should().Be(1);
    }

    [Fact]
    public void Remontada_NoSumaCuandoMejoraSoloDos()
    {
        Score(Use("remontada"), PicksWithThreeHits(), previousHits: 1).Should().Be(0);
    }

    [Fact]
    public void Remontada_NoSumaConDosPorEncimaDelAnterior()
    {
        Score(Use("remontada"), Picks(), previousHits: 0).Should().Be(0);
    }

    [Fact]
    public void Remontada_ValeCeroSinJornadaAnterior()
    {
        Score(Use("remontada"), PicksWithThreeHits(), previousHits: null).Should().Be(0);
    }

    // ---------------------------------------------------------------- efectos sin puntos y casos generales

    [Theory]
    [InlineData("mvp")]
    [InlineData("chisme")]
    [InlineData("espia")]
    [InlineData("stats")]
    [InlineData("oraculo")]
    [InlineData("cambio")]
    [InlineData("medio")]
    public void EfectosSinPuntosValenCero(string effect)
    {
        Score(Use(effect, items: (3, Away)), PicksWithThreeHits()).Should().Be(0);
    }

    [Fact]
    public void SinPicksLaJornadaValeCero()
    {
        Score(Use("var", items: (3, Away)), new List<Pick>()).Should().Be(0);
    }

    [Fact]
    public void JornadaAutollenadaValeCeroAunqueElEfectoSeCumpla()
    {
        var picks = PicksWithThreeHits().Select(p => { p.IsAutoFilled = true; return p; }).ToList();

        Score(Use("remontada"), picks, previousHits: 0).Should().Be(0);
        Score(Use("combo", items: [(1, null), (3, null), (5, null)]), picks).Should().Be(0);
    }

    [Fact]
    public void UnaJornadaConUnSoloPickManualSiSePuntua()
    {
        // Basta un pick manual para que la jornada cuente.
        var picks = Picks();
        picks[0].IsAutoFilled = true;

        Score(Use("doble", items: (1, null)), picks).Should().Be(1);
    }

    // ---------------------------------------------------------------- ScoreWeek y PreviousHits

    [Fact]
    public void ScoreWeek_DevuelveUnResultadoPorUsoYEsRepetible()
    {
        var uses = new[]
        {
            Use("var", id: 7, items: (3, Away)),
            Use("remontada", id: 8, memberId: 2)
        };
        var picks = Picks();
        var previous = new Dictionary<int, int> { [1] = 0 };

        var first = CardScoringEngine.ScoreWeek(uses, picks, Matches(), previous);
        var second = CardScoringEngine.ScoreWeek(uses, picks, Matches(), previous);

        first.Should().BeEquivalentTo(new Dictionary<int, int> { [7] = 1, [8] = 0 });
        second.Should().BeEquivalentTo(first);
    }

    [Fact]
    public void ScoreWeek_UsaLaJornadaAnteriorDelMiembroCorrecto()
    {
        var uses = new[] { Use("remontada", id: 9, memberId: 1) };
        var picks = PicksWithThreeHits();

        var scores = CardScoringEngine.ScoreWeek(uses, picks, Matches(), new Dictionary<int, int> { [1] = 0 });

        scores[9].Should().Be(1);
    }

    [Fact]
    public void PreviousHits_TomaLaJornadaCalificadaMasRecienteAnterior()
    {
        var picks = new List<Pick>
        {
            Pk(1, 1, true), Pk(1, 1, true),      // jornada 1: 2 aciertos
            Pk(1, 2, true), Pk(1, 2, false),     // jornada 2: 1 acierto
            Pk(1, 3, null)                       // jornada 3 sin calificar
        };

        var result = CardScoringEngine.PreviousHits(picks, 1, weekNumber: 3);

        result.Should().BeEquivalentTo(new Dictionary<int, int> { [1] = 1 });
    }

    [Fact]
    public void PreviousHits_IgnoraJornadasIgualesOPosteriores()
    {
        var picks = new List<Pick>
        {
            Pk(1, 2, true),
            Pk(1, 3, true), Pk(1, 4, true)
        };

        var result = CardScoringEngine.PreviousHits(picks, 1, weekNumber: 3);

        result.Should().BeEquivalentTo(new Dictionary<int, int> { [1] = 1 });
    }

    [Fact]
    public void PreviousHits_NoIncluyeAMiembrosSinJornadaCalificadaAnterior()
    {
        var picks = new List<Pick> { Pk(2, 4, true), Pk(3, 2, false) };

        var result = CardScoringEngine.PreviousHits(picks, 1, weekNumber: 3);

        result.Should().ContainKey(3).And.NotContainKey(2);
        result[3].Should().Be(0);
    }

    [Fact]
    public void PreviousHits_IgnoraAciertosDeOtraTemporada()
    {
        // Temporada actual = 1, jornada 3. Los picks de la temporada 2 con jornada menor (2) y mayor (4) no cuentan.
        var picks = new List<Pick>
        {
            PkS(2, 1, 2, true), PkS(2, 1, 2, true), PkS(2, 1, 4, true), PkS(2, 1, 4, true), PkS(2, 1, 4, true),
            PkS(1, 1, 2, true)
        };

        var result = CardScoringEngine.PreviousHits(picks, seasonId: 1, weekNumber: 3);

        result.Should().BeEquivalentTo(new Dictionary<int, int> { [1] = 1 });
    }

    [Fact]
    public void PreviousHits_SinJornadasPreviasEnLaTemporadaNoAparece()
    {
        // El miembro 2 solo tiene una jornada anterior en la temporada 2: en la temporada 1 no existe.
        var picks = new List<Pick> { PkS(2, 2, 1, true) };

        var result = CardScoringEngine.PreviousHits(picks, seasonId: 1, weekNumber: 3);

        result.Should().BeEmpty();
    }

    private static Pick PkS(int seasonId, int memberId, int weekNumber, bool? hit) => new()
    {
        MemberId = memberId,
        MatchId = seasonId * 10000 + weekNumber * 100 + memberId,
        IsHit = hit,
        PickAbbr = Home,
        Match = new Match { Id = seasonId * 10000 + weekNumber * 100 + memberId, Week = new Week { WeekNumber = weekNumber, SeasonId = seasonId } }
    };

    private static Pick Pk(int memberId, int weekNumber, bool? hit) => PkS(1, memberId, weekNumber, hit);
}
