using Domain.Entities;
using Domain.Gamification;
using FluentAssertions;
using UseCases.Gamification;
using UseCases.Scoring;
using M = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-025: pruebas del motor de niveles (medicion y umbrales exactos).</summary>
public class AchievementEvaluatorTests
{
    private static readonly AchievementEvaluator Sut = new(new ScoringEngine());

    private static readonly string[] Tiers =
    {
        AchievementCatalog.Bronze, AchievementCatalog.Silver, AchievementCatalog.Gold, AchievementCatalog.Platinum
    };

    // ---- Ayudantes ----

    private static Dictionary<int, MemberProgress> MedirCon(
        IReadOnlyList<QuinielaMember> members,
        IReadOnlyList<Pick> picks,
        IReadOnlyList<WeeklyAward>? awards = null,
        IReadOnlyDictionary<int, HashSet<int>>? realMatchIds = null)
        => Sut.Measure(members, picks, awards ?? new List<WeeklyAward>(), realMatchIds);

    private static MemberProgress Progreso(int memberId, IReadOnlyList<QuinielaMember> members, IReadOnlyList<Pick> picks,
        IReadOnlyList<WeeklyAward>? awards = null, IReadOnlyDictionary<int, HashSet<int>>? realMatchIds = null)
        => MedirCon(members, picks, awards, realMatchIds)[memberId];

    private static int Valor(MemberProgress progreso, string familia) => progreso.Values[familia];

    /// <summary>Picks de un miembro sobre la lista de partidos compartida: los primeros <paramref name="aciertos"/> son aciertos.</summary>
    private static List<Pick> PicksDe(int memberId, IReadOnlyList<M> partidos, int aciertos, bool auto = false) =>
        partidos.Select((m, i) => TrophyScenario.Pick(memberId, m, i < aciertos, auto: auto)).ToList();

    private static HashSet<string> CodigosCon(string familia, int valor, bool perfecta = false) =>
        AchievementEvaluator.CodesFor(new MemberProgress(new Dictionary<string, int> { [familia] = valor }, perfecta));

    private static WeeklyAward Mvp(int memberId, int weekId) => new()
    {
        QuinielaId = 1,
        MemberId = memberId,
        WeekId = weekId,
        AwardType = "MVP",
        AwardValue1 = "x"
    };

    // ---- Umbrales exactos: Target - 1 no da el nivel; Target sí, junto con los inferiores ----

    [Theory]
    [InlineData(AchievementCatalog.RachaDeFuego, 0, 5)]
    [InlineData(AchievementCatalog.RachaDeFuego, 1, 6)]
    [InlineData(AchievementCatalog.RachaDeFuego, 2, 7)]
    [InlineData(AchievementCatalog.RachaDeFuego, 3, 8)]
    [InlineData(AchievementCatalog.CazadorDeSorpresas, 0, 4)]
    [InlineData(AchievementCatalog.CazadorDeSorpresas, 1, 7)]
    [InlineData(AchievementCatalog.CazadorDeSorpresas, 2, 10)]
    [InlineData(AchievementCatalog.CazadorDeSorpresas, 3, 13)]
    [InlineData(AchievementCatalog.Punteria, 0, 55)]
    [InlineData(AchievementCatalog.Punteria, 1, 65)]
    [InlineData(AchievementCatalog.Punteria, 2, 75)]
    [InlineData(AchievementCatalog.Punteria, 3, 80)]
    [InlineData(AchievementCatalog.SoloYoLoVi, 0, 1)]
    [InlineData(AchievementCatalog.SoloYoLoVi, 1, 3)]
    [InlineData(AchievementCatalog.SoloYoLoVi, 2, 5)]
    [InlineData(AchievementCatalog.SoloYoLoVi, 3, 7)]
    [InlineData(AchievementCatalog.ReyDeLaJornada, 0, 1)]
    [InlineData(AchievementCatalog.ReyDeLaJornada, 1, 3)]
    [InlineData(AchievementCatalog.ReyDeLaJornada, 2, 5)]
    [InlineData(AchievementCatalog.ReyDeLaJornada, 3, 6)]
    [InlineData(AchievementCatalog.EnElPodio, 0, 5)]
    [InlineData(AchievementCatalog.EnElPodio, 1, 8)]
    [InlineData(AchievementCatalog.EnElPodio, 2, 11)]
    [InlineData(AchievementCatalog.EnElPodio, 3, 13)]
    [InlineData(AchievementCatalog.JornadaGrande, 0, 6)]
    [InlineData(AchievementCatalog.JornadaGrande, 1, 7)]
    [InlineData(AchievementCatalog.JornadaGrande, 2, 8)]
    [InlineData(AchievementCatalog.Constancia, 0, 5)]
    [InlineData(AchievementCatalog.Constancia, 1, 10)]
    [InlineData(AchievementCatalog.Constancia, 2, 17)]
    public void NivelSeDaExactamenteEnSuUmbral(string familia, int indiceNivel, int umbral)
    {
        string codigo = AchievementCatalog.LevelCode(familia, Tiers[indiceNivel]);

        CodigosCon(familia, umbral - 1).Should().NotContain(codigo);
        var enUmbral = CodigosCon(familia, umbral);
        enUmbral.Should().Contain(codigo);
        for (int i = 0; i < indiceNivel; i++)
        {
            enUmbral.Should().Contain(AchievementCatalog.LevelCode(familia, Tiers[i]));
        }
    }

    [Theory]
    [InlineData(AchievementCatalog.RachaDeFuego, 8)]
    [InlineData(AchievementCatalog.CazadorDeSorpresas, 13)]
    [InlineData(AchievementCatalog.Punteria, 80)]
    [InlineData(AchievementCatalog.SoloYoLoVi, 7)]
    [InlineData(AchievementCatalog.ReyDeLaJornada, 6)]
    [InlineData(AchievementCatalog.EnElPodio, 13)]
    public void PlatinoDeFamiliasNormalesSeDaEnSuUmbral(string familia, int umbral)
    {
        CodigosCon(familia, umbral).Should().Contain(AchievementCatalog.LevelCode(familia, AchievementCatalog.Platinum));
        CodigosCon(familia, umbral - 1).Should().NotContain(AchievementCatalog.LevelCode(familia, AchievementCatalog.Platinum));
    }

    [Fact]
    public void JornadaGrandeNueveAciertosSinJornadaPerfectaNoDaPlatino()
    {
        var codigos = CodigosCon(AchievementCatalog.JornadaGrande, 9, perfecta: false);

        codigos.Should().NotContain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Platinum));
        codigos.Should().Contain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Gold));
    }

    [Fact]
    public void JornadaGrandeConJornadaPerfectaDaPlatinoConLosInferiores()
    {
        var codigos = CodigosCon(AchievementCatalog.JornadaGrande, 9, perfecta: true);

        codigos.Should().Contain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Platinum));
        codigos.Should().Contain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Bronze));
        codigos.Should().Contain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Silver));
        codigos.Should().Contain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Gold));
    }

    [Fact]
    public void JornadaGrandeConJornadaPerfectaSinValorDaLosTresInferiores()
    {
        var codigos = CodigosCon(AchievementCatalog.JornadaGrande, 0, perfecta: true);

        codigos.Should().Contain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Bronze));
        codigos.Should().Contain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Silver));
        codigos.Should().Contain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Gold));
        codigos.Should().Contain(AchievementCatalog.LevelCode(AchievementCatalog.JornadaGrande, AchievementCatalog.Platinum));
    }

    [Fact]
    public void CodesForNuncaDaTrofeosUnicos()
    {
        var todos = new MemberProgress(new Dictionary<string, int>
        {
            [AchievementCatalog.RachaDeFuego] = 100,
            [AchievementCatalog.Punteria] = 100,
            [AchievementCatalog.Constancia] = 100,
        }, PerfectWeek: true);

        var codigos = AchievementEvaluator.CodesFor(todos);

        codigos.Should().NotContain(AchievementCatalog.CampeonDeQuiniela);
        codigos.Should().NotContain(AchievementCatalog.CampeonDeDuelos);
        codigos.Should().NotContain(AchievementCatalog.Coleccionista);
    }

    // ---- Measure: racha de fuego ----

    [Fact]
    public void RachaDeFuego_SieteAciertosSeguidosEnUnaJornada_CuentaSiete()
    {
        var ms = TrophyScenario.WeekMatches(1, 7);
        var members = TrophyScenario.Members(4);

        var progreso = Progreso(1, members, PicksDe(1, ms, 7));

        Valor(progreso, AchievementCatalog.RachaDeFuego).Should().Be(7);
    }

    [Fact]
    public void RachaDeFuego_UnFalloCortaLaRacha_CuentaLaMejorSerie()
    {
        var ms = TrophyScenario.WeekMatches(1, 9);
        var picks = new List<Pick>
        {
            TrophyScenario.Pick(1, ms[0], true), TrophyScenario.Pick(1, ms[1], true), TrophyScenario.Pick(1, ms[2], true),
            TrophyScenario.Pick(1, ms[3], false),
            TrophyScenario.Pick(1, ms[4], true), TrophyScenario.Pick(1, ms[5], true), TrophyScenario.Pick(1, ms[6], true),
            TrophyScenario.Pick(1, ms[7], true), TrophyScenario.Pick(1, ms[8], true),
        };

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.RachaDeFuego).Should().Be(5);
    }

    [Fact]
    public void RachaDeFuego_PickSinCalificarCortaLaRacha()
    {
        var ms = TrophyScenario.WeekMatches(1, 6);
        var picks = new List<Pick>
        {
            TrophyScenario.Pick(1, ms[0], true), TrophyScenario.Pick(1, ms[1], true),
            TrophyScenario.Pick(1, ms[2], null),
            TrophyScenario.Pick(1, ms[3], true), TrophyScenario.Pick(1, ms[4], true), TrophyScenario.Pick(1, ms[5], true),
        };

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.RachaDeFuego).Should().Be(3);
    }

    [Fact]
    public void RachaDeFuego_NoContinuaEntreJornadas()
    {
        var semana1 = TrophyScenario.WeekMatches(1, 3);
        var semana2 = TrophyScenario.WeekMatches(2, 3);
        var picks = PicksDe(1, semana1, 3).Concat(PicksDe(1, semana2, 3)).ToList();

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.RachaDeFuego).Should().Be(3);
    }

    // ---- Measure: sorpresas, punteria, jornada grande ----

    [Fact]
    public void CazadorDeSorpresas_CuentaSoloSorpresasCalificadas()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var picks = new List<Pick>
        {
            TrophyScenario.Pick(1, ms[0], true, upsetHit: true),
            TrophyScenario.Pick(1, ms[1], true, upsetHit: true),
            TrophyScenario.Pick(1, ms[2], false, upsetHit: false),
            TrophyScenario.Pick(1, ms[3], null, upsetHit: true),
        };

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.CazadorDeSorpresas).Should().Be(2);
    }

    [Fact]
    public void Punteria_CuentaSoloAciertos()
    {
        var ms = TrophyScenario.WeekMatches(1, 6);
        var picks = new List<Pick>
        {
            TrophyScenario.Pick(1, ms[0], true), TrophyScenario.Pick(1, ms[1], true), TrophyScenario.Pick(1, ms[2], true),
            TrophyScenario.Pick(1, ms[3], false), TrophyScenario.Pick(1, ms[4], false),
            TrophyScenario.Pick(1, ms[5], null),
        };

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.Punteria).Should().Be(3);
    }

    [Fact]
    public void JornadaGrande_TomaElMaximoDeAciertosDeUnaSolaJornada()
    {
        var semana1 = TrophyScenario.WeekMatches(1, 8);
        var semana2 = TrophyScenario.WeekMatches(2, 8);
        var picks = PicksDe(1, semana1, 5).Concat(PicksDe(1, semana2, 7)).ToList();

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.JornadaGrande).Should().Be(7);
    }

    [Fact]
    public void JornadaGrande_NueveAciertosSinJornadaPerfecta_NoActivaPerfectWeek()
    {
        var ms = TrophyScenario.WeekMatches(1, 9);
        var picks = new List<Pick>(PicksDe(1, ms, 8)) { TrophyScenario.Pick(1, ms[8], false) };

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.JornadaGrande).Should().Be(8);
        progreso.PerfectWeek.Should().BeFalse();
    }

    [Fact]
    public void PerfectWeek_NueveDeNueveAcertadosConPickEnTodos_SeActiva()
    {
        var ms = TrophyScenario.WeekMatches(1, 9);

        var progreso = Progreso(1, TrophyScenario.Members(4), PicksDe(1, ms, 9));

        progreso.PerfectWeek.Should().BeTrue();
    }

    [Fact]
    public void PerfectWeek_JornadaDeOchoPartidosPerfecta_NoSeActiva()
    {
        var ms = TrophyScenario.WeekMatches(1, 8);

        var progreso = Progreso(1, TrophyScenario.Members(4), PicksDe(1, ms, 8));

        progreso.PerfectWeek.Should().BeFalse();
        Valor(progreso, AchievementCatalog.JornadaGrande).Should().Be(8);
    }

    [Fact]
    public void PerfectWeek_PartidoRealSinPronosticoNoCuentaComoPerfecto()
    {
        var ms = TrophyScenario.WeekMatches(1, 9);
        var reales = new Dictionary<int, HashSet<int>> { [1] = ms.Select(m => m.Id).ToHashSet() };
        var picks = PicksDe(1, ms, 8).Take(8).ToList();

        var progreso = Progreso(1, TrophyScenario.Members(4), picks, realMatchIds: reales);

        progreso.PerfectWeek.Should().BeFalse();
    }

    [Fact]
    public void PerfectWeek_PosponidoFueraDeLosReales_NoImpideLaPerfecta()
    {
        var ms = TrophyScenario.WeekMatches(1, 10);
        var reales = new Dictionary<int, HashSet<int>> { [1] = ms.Take(9).Select(m => m.Id).ToHashSet() };
        var picks = PicksDe(1, ms.Take(9).ToList(), 9);
        picks.Add(TrophyScenario.Pick(1, ms[9], null));

        var progreso = Progreso(1, TrophyScenario.Members(4), picks, realMatchIds: reales);

        progreso.PerfectWeek.Should().BeTrue();
    }

    // ---- Measure: solo yo lo vi y rey de la jornada ----

    [Fact]
    public void SoloYoLoVi_UnicoAciertoConCuatroMiembros_SumaAlQueAcerto()
    {
        var ms = TrophyScenario.WeekMatches(1, 1);
        var picks = new List<Pick>
        {
            TrophyScenario.Pick(1, ms[0], true),
            TrophyScenario.Pick(2, ms[0], false),
            TrophyScenario.Pick(3, ms[0], false),
            TrophyScenario.Pick(4, ms[0], false),
        };

        var resultado = MedirCon(TrophyScenario.Members(4), picks);

        Valor(resultado[1], AchievementCatalog.SoloYoLoVi).Should().Be(1);
        Valor(resultado[2], AchievementCatalog.SoloYoLoVi).Should().Be(0);
    }

    [Fact]
    public void SoloYoLoVi_CuatroMiembrosPeroUnoSinCalificar_NoCuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 1);
        var picks = new List<Pick>
        {
            TrophyScenario.Pick(1, ms[0], true),
            TrophyScenario.Pick(2, ms[0], false),
            TrophyScenario.Pick(3, ms[0], false),
            TrophyScenario.Pick(4, ms[0], null),
        };

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.SoloYoLoVi).Should().Be(0);
    }

    [Fact]
    public void SoloYoLoVi_TresMiembros_NoCuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 1);
        var picks = new List<Pick>
        {
            TrophyScenario.Pick(1, ms[0], true),
            TrophyScenario.Pick(2, ms[0], false),
            TrophyScenario.Pick(3, ms[0], false),
        };

        var progreso = Progreso(1, TrophyScenario.Members(3), picks);

        Valor(progreso, AchievementCatalog.SoloYoLoVi).Should().Be(0);
    }

    [Fact]
    public void ReyDeLaJornada_MvpEnJornadaConCuatroMiembros_Cuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 1);
        var picks = Enumerable.Range(1, 4).Select(id => TrophyScenario.Pick(id, ms[0], id == 1)).ToList();

        var progreso = Progreso(1, TrophyScenario.Members(4), picks, new List<WeeklyAward> { Mvp(1, 1) });

        Valor(progreso, AchievementCatalog.ReyDeLaJornada).Should().Be(1);
    }

    [Fact]
    public void ReyDeLaJornada_TresMiembros_NoCuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 1);
        var picks = Enumerable.Range(1, 3).Select(id => TrophyScenario.Pick(id, ms[0], id == 1)).ToList();

        var progreso = Progreso(1, TrophyScenario.Members(3), picks, new List<WeeklyAward> { Mvp(1, 1) });

        Valor(progreso, AchievementCatalog.ReyDeLaJornada).Should().Be(0);
    }

    [Fact]
    public void ReyDeLaJornada_MvpDuplicadoEnLaMismaJornada_CuentaUno()
    {
        var ms = TrophyScenario.WeekMatches(1, 1);
        var picks = Enumerable.Range(1, 4).Select(id => TrophyScenario.Pick(id, ms[0], id == 1)).ToList();
        var awards = new List<WeeklyAward> { Mvp(1, 1), Mvp(1, 1) };

        var progreso = Progreso(1, TrophyScenario.Members(4), picks, awards);

        Valor(progreso, AchievementCatalog.ReyDeLaJornada).Should().Be(1);
    }

    [Fact]
    public void ReyDeLaJornada_MvpDeJornadaQueNoEstaEnLosPicks_NoCuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 1);
        var picks = Enumerable.Range(1, 4).Select(id => TrophyScenario.Pick(id, ms[0], id == 1)).ToList();

        var progreso = Progreso(1, TrophyScenario.Members(4), picks, new List<WeeklyAward> { Mvp(1, 9) });

        Valor(progreso, AchievementCatalog.ReyDeLaJornada).Should().Be(0);
    }

    // ---- Measure: en el podio ----

    [Fact]
    public void EnElPodio_TresPrimerosDeCuatro_EntranSoloLosDelPodio()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var picks = PicksDe(1, ms, 3).Concat(PicksDe(2, ms, 2)).Concat(PicksDe(3, ms, 1)).Concat(PicksDe(4, ms, 0)).ToList();

        var resultado = MedirCon(TrophyScenario.Members(4), picks);

        Valor(resultado[1], AchievementCatalog.EnElPodio).Should().Be(1);
        Valor(resultado[2], AchievementCatalog.EnElPodio).Should().Be(1);
        Valor(resultado[3], AchievementCatalog.EnElPodio).Should().Be(1);
        Valor(resultado[4], AchievementCatalog.EnElPodio).Should().Be(0);
    }

    [Fact]
    public void EnElPodio_EmpateEnElUmbral_EntranTodosLosEmpatados()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var picks = PicksDe(1, ms, 3).Concat(PicksDe(2, ms, 2)).Concat(PicksDe(3, ms, 2)).Concat(PicksDe(4, ms, 2)).ToList();

        var resultado = MedirCon(TrophyScenario.Members(4), picks);

        for (int id = 1; id <= 4; id++)
        {
            Valor(resultado[id], AchievementCatalog.EnElPodio).Should().Be(1);
        }
    }

    [Fact]
    public void EnElPodio_SinAciertosNoEntraAlPodio()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var picks = PicksDe(1, ms, 2).Concat(PicksDe(2, ms, 0)).Concat(PicksDe(3, ms, 0)).Concat(PicksDe(4, ms, 0)).ToList();

        var resultado = MedirCon(TrophyScenario.Members(4), picks);

        Valor(resultado[1], AchievementCatalog.EnElPodio).Should().Be(1);
        Valor(resultado[2], AchievementCatalog.EnElPodio).Should().Be(0);
        Valor(resultado[3], AchievementCatalog.EnElPodio).Should().Be(0);
        Valor(resultado[4], AchievementCatalog.EnElPodio).Should().Be(0);
    }

    [Fact]
    public void EnElPodio_TresMiembros_NoCuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var picks = PicksDe(1, ms, 3).Concat(PicksDe(2, ms, 2)).Concat(PicksDe(3, ms, 1)).ToList();

        var resultado = MedirCon(TrophyScenario.Members(3), picks);

        Valor(resultado[1], AchievementCatalog.EnElPodio).Should().Be(0);
        Valor(resultado[2], AchievementCatalog.EnElPodio).Should().Be(0);
        Valor(resultado[3], AchievementCatalog.EnElPodio).Should().Be(0);
    }

    // ---- Measure: constancia ----

    [Fact]
    public void Constancia_JornadaCompletaPronosticadaAMano_Cuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);

        var progreso = Progreso(1, TrophyScenario.Members(4), PicksDe(1, ms, 2));

        Valor(progreso, AchievementCatalog.Constancia).Should().Be(1);
    }

    [Fact]
    public void Constancia_UnPickAutollenado_NoCuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var picks = PicksDe(1, ms, 2);
        picks[3] = TrophyScenario.Pick(1, ms[3], true, auto: true);

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.Constancia).Should().Be(0);
    }

    [Fact]
    public void Constancia_PartidoRealSinPronosticoNoCuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var reales = new Dictionary<int, HashSet<int>> { [1] = ms.Select(m => m.Id).ToHashSet() };
        var picks = PicksDe(1, ms.Take(3).ToList(), 3);

        var progreso = Progreso(1, TrophyScenario.Members(4), picks, realMatchIds: reales);

        Valor(progreso, AchievementCatalog.Constancia).Should().Be(0);
    }

    [Fact]
    public void Constancia_JornadaSinCalificarNoCuenta()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var picks = ms.Select(m => TrophyScenario.Pick(1, m, null)).ToList();

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.Constancia).Should().Be(0);
    }

    [Fact]
    public void Constancia_PospuestoAutollenadoNoAnulaLaJornada()
    {
        // 8 partidos reales pronosticados a mano; el pospuesto (fuera de realIds) va autollenado y no debe anular la jornada.
        var ms = TrophyScenario.WeekMatches(1, 9);
        var reales = new Dictionary<int, HashSet<int>> { [1] = ms.Take(8).Select(m => m.Id).ToHashSet() };
        var picks = PicksDe(1, ms.Take(8).ToList(), 8);
        picks.Add(TrophyScenario.Pick(1, ms[8], null, auto: true));

        var progreso = Progreso(1, TrophyScenario.Members(4), picks, realMatchIds: reales);

        Valor(progreso, AchievementCatalog.Constancia).Should().Be(1);
    }

    [Fact]
    public void Constancia_PartidoRealAutollenadoSigueSinContar()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var reales = new Dictionary<int, HashSet<int>> { [1] = ms.Select(m => m.Id).ToHashSet() };
        var picks = PicksDe(1, ms.Take(3).ToList(), 3);
        picks.Add(TrophyScenario.Pick(1, ms[3], true, auto: true));

        var progreso = Progreso(1, TrophyScenario.Members(4), picks, realMatchIds: reales);

        Valor(progreso, AchievementCatalog.Constancia).Should().Be(0);
    }

    [Fact]
    public void RachaDeFuego_EntregadosEnDesorden_SeOrdenanPorFecha()
    {
        // 7 partidos; falla el 4.º por fecha. Se entregan con el fallo al final: la racha real es 3, no 6.
        var ms = TrophyScenario.WeekMatches(1, 7);
        var picks = new List<Pick>();
        foreach (var i in new[] { 0, 1, 2, 4, 5, 6, 3 })
        {
            picks.Add(TrophyScenario.Pick(1, ms[i], i != 3));
        }

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.RachaDeFuego).Should().Be(3);
    }

    [Fact]
    public void RachaDeFuego_IdFueraDeOrdenCronologico_MandaLaFecha()
    {
        // El partido fallado tiene el 4.º id pero se juega al final: por fecha la racha es 6; por id sería 3.
        var ms = TrophyScenario.WeekMatches(1, 7);
        ms[3].DateUtc = ms[6].DateUtc.AddDays(1);
        var picks = new List<Pick>();
        foreach (var i in new[] { 0, 3, 1, 2, 4, 5, 6 })
        {
            picks.Add(TrophyScenario.Pick(1, ms[i], i != 3));
        }

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.RachaDeFuego).Should().Be(6);
    }

    // ---- Measure: casos generales ----

    [Fact]
    public void MiembroSinPicks_DaCerosYUnaEntradaPorMiembro()
    {
        var ms = TrophyScenario.WeekMatches(1, 4);
        var members = TrophyScenario.Members(2);

        var resultado = MedirCon(members, PicksDe(1, ms, 4));

        resultado.Should().HaveCount(2);
        resultado[2].PerfectWeek.Should().BeFalse();
        resultado[2].Values.Should().HaveCount(8);
        resultado[2].Values.Values.Should().OnlyContain(v => v == 0);
    }

    [Fact]
    public void MedirDevuelveLasOchoFamiliasSiempre()
    {
        var progreso = Progreso(1, TrophyScenario.Members(1), new List<Pick>());

        progreso.Values.Keys.Should().BeEquivalentTo(AchievementCatalog.Families.Select(f => f.Key));
    }

    [Fact]
    public void PickHuerfano_SinJornada_NoCuentaParaNada()
    {
        var huerfano = TrophyScenario.Match(99, weekId: 0);
        var picks = new List<Pick> { TrophyScenario.Pick(1, huerfano, true, upsetHit: true) };

        var progreso = Progreso(1, TrophyScenario.Members(4), picks);

        Valor(progreso, AchievementCatalog.Punteria).Should().Be(0);
        Valor(progreso, AchievementCatalog.CazadorDeSorpresas).Should().Be(0);
        Valor(progreso, AchievementCatalog.RachaDeFuego).Should().Be(0);
    }
}
