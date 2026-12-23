using Domain.Common;
using Domain.Entities;
using Domain.Gamification;
using DTO.Gamification;
using FluentAssertions;
using Interface.Persistence;
using Moq;
using UseCases.Gamification;
using UseCases.Scoring;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-025: niveles por familia, Coleccionista, vitrina por familias y codigos fuera de catalogo.</summary>
public class AchievementApplicationTests
{
    private const int QuinielaId = 10;

    private const string Racha = AchievementCatalog.RachaDeFuego;
    private const string Sorpresa = AchievementCatalog.CazadorDeSorpresas;
    private const string Punteria = AchievementCatalog.Punteria;
    private const string Solo = AchievementCatalog.SoloYoLoVi;
    private const string Rey = AchievementCatalog.ReyDeLaJornada;
    private const string Podio = AchievementCatalog.EnElPodio;
    private const string Jornada = AchievementCatalog.JornadaGrande;
    private const string Constancia = AchievementCatalog.Constancia;

    private const string Bronze = AchievementCatalog.Bronze;
    private const string Silver = AchievementCatalog.Silver;
    private const string Gold = AchievementCatalog.Gold;
    private const string Platinum = AchievementCatalog.Platinum;

    private static string Code(string family, string tier) => AchievementCatalog.LevelCode(family, tier);

    /// <summary>Contexto con un "almacen" en memoria de trofeos para que ExistsAsync/InsertAsync sean coherentes.</summary>
    private sealed class Ctx
    {
        public Mock<IUnitOfWork> Uow { get; } = new() { DefaultValue = DefaultValue.Mock };
        public List<UserAchievement> Store { get; } = new();
        public List<Week> Weeks { get; } = new();
        public List<Pick> Picks { get; } = new();
        public List<QuinielaMember> Members { get; } = new();
        public List<WeeklyAward> Awards { get; } = new();
        public List<Quiniela> UserQuinielas { get; } = new();
        /// <summary>Partidos reales por jornada; si no se define, se toman los partidos de los picks.</summary>
        public Dictionary<int, List<Domain.Entities.Match>> RealMatches { get; } = new();

        public Ctx()
        {
            Uow.Setup(u => u.Matches.GetBySeasonIdAsync(It.IsAny<int>())).ReturnsAsync((int season) => SeasonMatches(season));
            Uow.Setup(u => u.Achievements.ExistsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()))
                .ReturnsAsync((int user, string code, int season) => Store.Any(a => a.UserId == user && a.Code == code && a.SeasonId == season));
            Uow.Setup(u => u.Achievements.InsertAsync(It.IsAny<UserAchievement>()))
                .Callback<UserAchievement>(a => Store.Add(a))
                .ReturnsAsync(true);
            Uow.Setup(u => u.Achievements.GetByUserAsync(It.IsAny<int>(), It.IsAny<int?>()))
                .ReturnsAsync((int user, int? season) => Store.Where(a => a.UserId == user).ToList());
            Uow.Setup(u => u.Weeks.GetAsync(It.IsAny<int>())).ReturnsAsync((int id) => Weeks.First(w => w.Id == id));
            Uow.Setup(u => u.Picks.GetAllPicksForQuinielaAsync(It.IsAny<int>())).ReturnsAsync(() => Picks.ToList());
            Uow.Setup(u => u.QuinielaMembers.GetMembersAsync(It.IsAny<int>())).ReturnsAsync(() => Members.ToList());
            Uow.Setup(u => u.WeeklyAwards.GetAllAwardsForQuinielaAsync(It.IsAny<int>())).ReturnsAsync(() => Awards.ToList());
            Uow.Setup(u => u.Quinielas.GetAsync(It.IsAny<int>())).ReturnsAsync((int id) => new Quiniela { Id = id, LeagueId = 1, GamificationEnabled = true });
            Uow.Setup(u => u.Quinielas.GetUserQuinielasAsync(It.IsAny<int>())).ReturnsAsync(() => UserQuinielas.ToList());
            Uow.Setup(u => u.Leagues.GetAsync(It.IsAny<int>())).ReturnsAsync((int id) => new League { Id = id, WeeksCount = 17 });
        }

        /// <summary>Partidos de la temporada: los reales declarados por jornada o, si no, los de los picks.</summary>
        private List<Domain.Entities.Match> SeasonMatches(int season)
        {
            var weekIds = RealMatches.Keys.Concat(Picks.Select(p => p.Match.WeekId)).Distinct();
            var result = new List<Domain.Entities.Match>();
            foreach (var weekId in weekIds)
            {
                var matches = RealMatches.TryGetValue(weekId, out var real)
                    ? real
                    : Picks.Select(p => p.Match).Where(m => m.WeekId == weekId).GroupBy(m => m.Id).Select(g => g.First()).ToList();
                result.AddRange(matches.Where(m => m.Week.SeasonId == season));
            }
            return result;
        }

        public AchievementApplication Build() => new(Uow.Object, new ScoringEngine());
        public IEnumerable<string> CodesOf(int userId, int? seasonId = null) =>
            Store.Where(a => a.UserId == userId && (seasonId == null || a.SeasonId == seasonId)).Select(a => a.Code);
    }

    private static Ctx MemberCtx(int memberId = 1, int userId = 101)
    {
        var ctx = new Ctx();
        ctx.Members.Add(new QuinielaMember { Id = memberId, UserId = userId, QuinielaId = QuinielaId, Alias = $"M{memberId}" });
        return ctx;
    }

    private static void AddWeek(Ctx ctx, int weekId, int seasonId = 1)
    {
        if (ctx.Weeks.All(w => w.Id != weekId))
        {
            ctx.Weeks.Add(new Week { Id = weekId, SeasonId = seasonId, WeekNumber = weekId });
        }
    }

    /// <summary>Agrega <paramref name="count"/> picks del miembro en una jornada, todos con el mismo resultado.</summary>
    private static void AddPicks(Ctx ctx, int weekId, int count, bool hit, bool upset = false, int seasonId = 1, int memberId = 1)
    {
        AddWeek(ctx, weekId, seasonId);
        for (int i = 0; i < count; i++)
        {
            var match = TrophyScenario.Match(weekId * 100 + i, weekId, seasonId, day: i, upset: upset);
            ctx.Picks.Add(TrophyScenario.Pick(memberId, match, hit, upsetHit: upset && hit));
        }
    }

    /// <summary>Jornada con partidos reales (opcionalmente pospuestos) y pronosticados los primeros <paramref name="pickedCount"/>.</summary>
    private static void AddRealWeek(Ctx ctx, int weekId, int matchCount, int pickedCount, bool hit = true, int postponed = 0, int seasonId = 1)
    {
        var real = TrophyScenario.WeekMatches(weekId, matchCount, seasonId);
        AddWeek(ctx, weekId, seasonId);
        var all = real.ToList();
        for (int i = 0; i < postponed; i++)
        {
            var match = TrophyScenario.Match(weekId * 100 + 50 + i, weekId, seasonId, day: i);
            match.StatusState = "postponed";
            all.Add(match);
        }
        ctx.RealMatches[weekId] = all;
        foreach (var match in real.Take(pickedCount))
        {
            ctx.Picks.Add(TrophyScenario.Pick(1, match, hit));
        }
    }

    private static void Give(Ctx ctx, string code, int seasonId, int userId = 101)
    {
        ctx.Store.Add(new UserAchievement { UserId = userId, Code = code, SeasonId = seasonId, QuinielaId = QuinielaId, UnlockedAt = DateTime.UtcNow });
    }

    // ---- EvaluateWeekAsync ----
    [Fact]
    public async Task EvaluateWeek_OtorgaAlUserIdDelMiembroConLosDatosDelTrofeo()
    {
        // Arrange: 4 sorpresas aciertos en la jornada 3 de la temporada 7 = Cazador de Sorpresas Bronce.
        var ctx = MemberCtx();
        AddPicks(ctx, 3, count: 4, hit: true, upset: true, seasonId: 7);

        // Act
        await ctx.Build().EvaluateWeekAsync(QuinielaId, 3);

        // Assert
        var granted = ctx.Store.Should().ContainSingle(a => a.Code == Code(Sorpresa, Bronze)).Subject;
        granted.UserId.Should().Be(101);
        granted.SeasonId.Should().Be(7);
        granted.QuinielaId.Should().Be(QuinielaId);
        granted.IsSeen.Should().BeFalse();
        ctx.Uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task EvaluateWeek_ReevaluarLaMismaJornada_NoDuplica()
    {
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 7, hit: true, upset: true);
        var sut = ctx.Build();

        await sut.EvaluateWeekAsync(QuinielaId, 1);
        int afterFirst = ctx.Store.Count;
        await sut.EvaluateWeekAsync(QuinielaId, 1);

        afterFirst.Should().BeGreaterThan(0);
        ctx.Store.Should().HaveCount(afterFirst);
        ctx.Store.GroupBy(a => (a.UserId, a.Code, a.SeasonId)).Should().OnlyContain(g => g.Count() == 1);
    }

    [Fact]
    public async Task EvaluateWeek_ElMismoTrofeoSeOtorgaDeNuevoEnOtraTemporada()
    {
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 4, hit: true, upset: true, seasonId: 1);
        var sut = ctx.Build();
        await sut.EvaluateWeekAsync(QuinielaId, 1);

        AddPicks(ctx, 2, 4, hit: true, upset: true, seasonId: 2);
        await sut.EvaluateWeekAsync(QuinielaId, 2);

        ctx.Store.Where(a => a.Code == Code(Sorpresa, Bronze))
            .Select(a => a.SeasonId).Should().BeEquivalentTo(new[] { 1, 2 });
    }

    [Fact]
    public async Task EvaluateWeek_PicksDeOtraTemporada_NoCuentan()
    {
        // Arrange: los aciertos sorpresa son de la temporada 1; se califica una jornada de la temporada 2 sin aciertos.
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 4, hit: true, upset: true, seasonId: 1);
        AddPicks(ctx, 2, 1, hit: false, seasonId: 2);

        // Act
        await ctx.Build().EvaluateWeekAsync(QuinielaId, 2);

        // Assert
        ctx.Store.Should().BeEmpty();
    }

    [Fact]
    public async Task EvaluateWeek_MiembrosSinPicksCalificados_NoReciben()
    {
        var ctx = MemberCtx();
        ctx.Members.Add(new QuinielaMember { Id = 2, UserId = 102, QuinielaId = QuinielaId, Alias = "M2" });
        AddPicks(ctx, 1, 4, hit: true, upset: true, memberId: 1);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.CodesOf(102).Should().BeEmpty();
        ctx.CodesOf(101).Should().Contain(Code(Sorpresa, Bronze));
    }

    // ---- Partidos reales de la jornada (Jornada Grande, Constancia) ----
    [Fact]
    public async Task EvaluateWeek_PronosticarTodosLosPartidosReales_DaJornadaGrandePlatino()
    {
        var ctx = MemberCtx();
        AddRealWeek(ctx, 1, matchCount: 9, pickedCount: 9);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.CodesOf(101).Should().Contain(new[] { Code(Jornada, Platinum), Code(Jornada, Gold), Code(Jornada, Bronze) });
    }

    [Fact]
    public async Task EvaluateWeek_LosPartidosPospuestosNoCuentanComoPartidosReales()
    {
        // 9 reales y 2 pospuestos: los 9 pronosticados y acertados bastan para la Jornada Perfecta.
        var ctx = MemberCtx();
        AddRealWeek(ctx, 1, matchCount: 9, pickedCount: 9, postponed: 2);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.CodesOf(101).Should().Contain(Code(Jornada, Platinum));
    }

    [Fact]
    public async Task EvaluateWeek_CincoJornadasCompletasConUnPospuesto_DaConstanciaBronce()
    {
        var ctx = MemberCtx();
        for (int w = 1; w <= 5; w++)
        {
            AddRealWeek(ctx, w, matchCount: 2, pickedCount: 2, postponed: 1);
        }

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 5);

        ctx.CodesOf(101).Should().Contain(Code(Constancia, Bronze));
    }

    [Fact]
    public async Task EvaluateWeek_UnPartidoRealSinPronosticarRompeConstancia()
    {
        var ctx = MemberCtx();
        for (int w = 1; w <= 5; w++)
        {
            AddRealWeek(ctx, w, matchCount: 2, pickedCount: 1);
        }

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 5);

        ctx.CodesOf(101).Should().NotContain(Code(Constancia, Bronze));
    }

    [Fact]
    public async Task EvaluateWeek_LeeLosPartidosDeLaTemporadaEnUnaSolaConsulta()
    {
        var ctx = MemberCtx();
        AddRealWeek(ctx, 1, matchCount: 2, pickedCount: 2);
        AddRealWeek(ctx, 2, matchCount: 2, pickedCount: 2);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 2);

        ctx.Uow.Verify(u => u.Matches.GetBySeasonIdAsync(1), Times.Once);
    }

    // ---- Niveles en cascada y progreso ----
    [Fact]
    public async Task EvaluateWeek_SeisSorpresasDaBronceYSieteDaPlata_ConservaElBronce()
    {
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 6, hit: true, upset: true);
        var sut = ctx.Build();
        await sut.EvaluateWeekAsync(QuinielaId, 1);
        ctx.CodesOf(101).Should().NotContain(Code(Sorpresa, Silver));

        AddPicks(ctx, 2, 1, hit: true, upset: true);
        await sut.EvaluateWeekAsync(QuinielaId, 2);

        ctx.CodesOf(101).Should().Contain(new[] { Code(Sorpresa, Silver), Code(Sorpresa, Bronze) });
        ctx.Store.Count(a => a.Code == Code(Sorpresa, Bronze)).Should().Be(1);
    }

    [Fact]
    public async Task EvaluateWeek_RachaDeSieteDaBroncePlataYOroEnEseOrden()
    {
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 7, hit: true);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.Store.Where(a => a.Code.StartsWith(Racha + "_")).Select(a => a.Code)
            .Should().Equal(Code(Racha, Bronze), Code(Racha, Silver), Code(Racha, Gold));
    }

    [Fact]
    public async Task EvaluateWeek_Recalificar_NoDuplicaNiQuitaElTrofeo()
    {
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 5, hit: true);
        var sut = ctx.Build();
        await sut.EvaluateWeekAsync(QuinielaId, 1);
        int before = ctx.Store.Count;

        // La jornada se corrige y ya no se cumple la condicion.
        foreach (var pick in ctx.Picks) pick.IsHit = false;
        await sut.EvaluateWeekAsync(QuinielaId, 1);

        ctx.Store.Should().HaveCount(before);
        ctx.Store.Should().ContainSingle(a => a.Code == Code(Racha, Bronze));
    }

    [Fact]
    public async Task EvaluateWeek_PicksDeLiguillaNoSumanNiEnLaEntrega()
    {
        // Jornada regular: 4 sorpresas. Liguilla (jornada 18 > 17): 3 sorpresas mas que no deben contar.
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 4, hit: true, upset: true);
        AddPicks(ctx, 18, 3, hit: true, upset: true);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 18);

        ctx.CodesOf(101).Should().BeEquivalentTo(new[] { Code(Sorpresa, Bronze) });
    }

    [Fact]
    public async Task EvaluateWeek_TresMiembrosNoAvanzanEnPodioReyNiSolo()
    {
        var ctx = MemberCtx(1, 101);
        ctx.Members.Add(new QuinielaMember { Id = 2, UserId = 102, QuinielaId = QuinielaId, Alias = "M2" });
        ctx.Members.Add(new QuinielaMember { Id = 3, UserId = 103, QuinielaId = QuinielaId, Alias = "M3" });
        AddPicks(ctx, 1, 9, hit: true, memberId: 1);
        AddPicks(ctx, 1, 9, hit: false, memberId: 2);
        AddPicks(ctx, 1, 9, hit: false, memberId: 3);
        ctx.Awards.Add(new WeeklyAward { QuinielaId = QuinielaId, WeekId = 1, MemberId = 1, AwardType = "MVP", AwardValue1 = "x" });

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.Store.Should().NotContain(a => a.Code.StartsWith(Solo + "_") || a.Code.StartsWith(Rey + "_") || a.Code.StartsWith(Podio + "_"));
    }

    // ---- Constancia con pospuestos autollenados (R-5) ----
    [Fact]
    public async Task EvaluateWeek_PospuestoAutollenadoNoAnulaLaConstancia()
    {
        var ctx = MemberCtx();
        for (int w = 1; w <= 5; w++)
        {
            AddRealWeek(ctx, w, matchCount: 8, pickedCount: 8, postponed: 1);
            var postponed = ctx.RealMatches[w].Single(m => m.StatusState == "postponed");
            ctx.Picks.Add(TrophyScenario.Pick(1, postponed, null, auto: true));
        }

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 5);

        ctx.CodesOf(101).Should().Contain(Code(Constancia, Bronze));
    }

    [Fact]
    public async Task EvaluateWeek_PartidoRealAutollenadoSigueSinContarParaConstancia()
    {
        var ctx = MemberCtx();
        for (int w = 1; w <= 5; w++)
        {
            AddRealWeek(ctx, w, matchCount: 9, pickedCount: 8);
            ctx.Picks.Add(TrophyScenario.Pick(1, ctx.RealMatches[w][8], true, auto: true));
        }

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 5);

        ctx.CodesOf(101).Should().NotContain(Code(Constancia, Bronze));
    }

    // ---- Ligas de proveedor: eliminatorias fuera de la temporada regular (R-3) ----
    private static void SetStage(Ctx ctx, int weekId, int stageId)
    {
        foreach (var pick in ctx.Picks.Where(p => p.Match.WeekId == weekId))
        {
            pick.Match.Week.StageId = stageId;
        }
        foreach (var week in ctx.Weeks.Where(w => w.Id == weekId))
        {
            week.StageId = stageId;
        }
    }

    private static void UseProviderLeague(Ctx ctx, IReadOnlyList<CompetitionStage>? stages)
    {
        ctx.Uow.Setup(u => u.Leagues.GetAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => new League { Id = id, Provider = ProviderCodes.PandaScore, WeeksCount = 0 });
        ctx.Uow.Setup(u => u.Stages.GetBySeasonAsync(It.IsAny<int>())).ReturnsAsync(stages!);
    }

    private static CompetitionStage Stage(int id, string kind) => new() { Id = id, Kind = kind, Name = $"Etapa {id}" };

    [Fact]
    public async Task LigaDeProveedor_EliminatoriaNoSumaEnLaEntrega()
    {
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 4, hit: true, upset: true);
        AddPicks(ctx, 2, 3, hit: true, upset: true);
        SetStage(ctx, 2, 5);
        UseProviderLeague(ctx, new[] { Stage(5, StageKinds.SingleElim) });

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 2);

        ctx.CodesOf(101).Should().BeEquivalentTo(new[] { Code(Sorpresa, Bronze) });
    }

    [Fact]
    public async Task LigaDeProveedor_EliminatoriaNoCuentaEnElProgreso()
    {
        var ctx = ShowcaseCtx();
        Give(ctx, Code(Sorpresa, Bronze), 1);
        AddPicks(ctx, 1, 4, hit: true, upset: true);
        AddPicks(ctx, 2, 3, hit: true, upset: true);
        SetStage(ctx, 2, 5);
        UseProviderLeague(ctx, new[] { Stage(5, StageKinds.SingleElim) });
        ctx.UserQuinielas.Add(new Quiniela { Id = QuinielaId, SeasonId = 1, GamificationEnabled = true });

        var sorpresa = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!.Families.Single(f => f.Key == Sorpresa);

        sorpresa.Current.Should().Be(4);
    }

    [Fact]
    public async Task LigaDeProveedor_EtapaDeLigaSiSuma()
    {
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 4, hit: true, upset: true);
        AddPicks(ctx, 2, 3, hit: true, upset: true);
        SetStage(ctx, 2, 6);
        UseProviderLeague(ctx, new[] { Stage(6, StageKinds.RoundRobin) });

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 2);

        ctx.CodesOf(101).Should().Contain(Code(Sorpresa, Silver));
    }

    [Fact]
    public async Task LigaDeProveedor_SinEtapas_NoFalla()
    {
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 4, hit: true, upset: true);
        UseProviderLeague(ctx, null);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.CodesOf(101).Should().Contain(Code(Sorpresa, Bronze));
    }

    [Fact]
    public async Task LigaEspn_NuncaConsultaEtapas()
    {
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 4, hit: true, upset: true);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.Uow.Verify(u => u.Stages.GetBySeasonAsync(It.IsAny<int>()), Times.Never);
    }

    // ---- Vitrina: el progreso es el del usuario, no el del primer miembro ----
    [Fact]
    public async Task Showcase_ProgresoEsDelUsuarioAunqueNoSeaElPrimerMiembro()
    {
        var ctx = ShowcaseCtx();
        ctx.Members.Clear();
        ctx.Members.Add(new QuinielaMember { Id = 1, UserId = 102, QuinielaId = QuinielaId, Alias = "Otro" });
        ctx.Members.Add(new QuinielaMember { Id = 2, UserId = 101, QuinielaId = QuinielaId, Alias = "Yo" });
        Give(ctx, Code(Sorpresa, Bronze), 1);
        AddPicks(ctx, 1, 9, hit: true, upset: true, memberId: 1);
        AddPicks(ctx, 1, 4, hit: true, upset: true, memberId: 2);
        ctx.UserQuinielas.Add(new Quiniela { Id = QuinielaId, SeasonId = 1, GamificationEnabled = true });

        var sorpresa = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!.Families.Single(f => f.Key == Sorpresa);

        sorpresa.Current.Should().Be(4);
    }

    // ---- Coleccionista (R-6) ----
    [Fact]
    public async Task Coleccionista_ConParteGanadaAntesYParteAhora_SeOtorga()
    {
        var ctx = MemberCtx();
        foreach (var requirement in AchievementCatalog.CollectorRequirements.Where(r => r.Code != Code(Sorpresa, Bronze)))
        {
            Give(ctx, requirement.Code, seasonId: 1);
        }
        AddPicks(ctx, 1, 4, hit: true, upset: true);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.CodesOf(101).Should().Contain(Code(Sorpresa, Bronze));
        ctx.CodesOf(101).Should().Contain(AchievementCatalog.Coleccionista);
    }

    [Fact]
    public async Task Coleccionista_FaltaUnaPlata_NoSeOtorga()
    {
        var ctx = MemberCtx();
        foreach (var requirement in AchievementCatalog.CollectorRequirements.Where(r => r.Code != Code(Sorpresa, Silver)))
        {
            Give(ctx, requirement.Code, seasonId: 1);
        }
        AddPicks(ctx, 1, 4, hit: true, upset: true);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.CodesOf(101).Should().NotContain(AchievementCatalog.Coleccionista);
    }

    [Fact]
    public async Task Coleccionista_SeEvaluaAunqueElMiembroNoGaneNadaNuevo()
    {
        var ctx = MemberCtx();
        foreach (var requirement in AchievementCatalog.CollectorRequirements)
        {
            Give(ctx, requirement.Code, seasonId: 1);
        }
        AddPicks(ctx, 1, 1, hit: false);

        await ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        ctx.CodesOf(101).Should().Contain(AchievementCatalog.Coleccionista);
    }

    // ---- Concurrencia ----
    [Fact]
    public async Task EvaluateWeek_SiUnInsertPierdeLaCarrera_SigueConLosDemasTrofeos()
    {
        // Arrange: otra calificacion inserta Cazador Bronce justo antes; el indice unico hace fallar nuestro insert.
        var ctx = MemberCtx();
        AddPicks(ctx, 1, 5, hit: true, upset: true);
        ctx.Uow.Setup(u => u.Achievements.InsertAsync(It.IsAny<UserAchievement>()))
            .Returns((UserAchievement a) =>
            {
                if (a.Code == Code(Sorpresa, Bronze))
                {
                    ctx.Store.Add(new UserAchievement { UserId = a.UserId, Code = a.Code, SeasonId = a.SeasonId });
                    throw new InvalidOperationException("duplicate key");
                }
                ctx.Store.Add(a);
                return Task.FromResult(true);
            });

        // Act
        var act = () => ctx.Build().EvaluateWeekAsync(QuinielaId, 1);

        // Assert
        await act.Should().NotThrowAsync();
        ctx.CodesOf(101).Should().Contain(new[] { Code(Racha, Bronze), Code(Sorpresa, Bronze) });
        ctx.Store.Count(a => a.Code == Code(Sorpresa, Bronze)).Should().Be(1);
    }

    [Fact]
    public async Task Grant_SiElInsertFallaYElTrofeoNoExiste_PropagaElError()
    {
        var ctx = new Ctx();
        ctx.Uow.Setup(u => u.Achievements.InsertAsync(It.IsAny<UserAchievement>())).ThrowsAsync(new InvalidOperationException("db caida"));

        var act = () => ctx.Build().GrantAsync(101, Code(Podio, Bronze), QuinielaId, 1);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // ---- GrantAsync ----
    [Fact]
    public async Task Grant_CreaElTrofeoYDevuelveTrue()
    {
        var ctx = new Ctx();

        var result = await ctx.Build().GrantAsync(101, AchievementCatalog.CampeonDeQuiniela, QuinielaId, 4);

        result.Should().BeTrue();
        var saved = ctx.Store.Should().ContainSingle().Subject;
        saved.Code.Should().Be(AchievementCatalog.CampeonDeQuiniela);
        saved.SeasonId.Should().Be(4);
        saved.QuinielaId.Should().Be(QuinielaId);
        saved.UserId.Should().Be(101);
    }

    [Fact]
    public async Task Grant_SiYaLoTieneEnLaTemporada_DevuelveFalseYNoDuplica()
    {
        var ctx = new Ctx();
        var sut = ctx.Build();
        await sut.GrantAsync(101, Code(Podio, Bronze), QuinielaId, 4);

        var second = await sut.GrantAsync(101, Code(Podio, Bronze), QuinielaId, 4);

        second.Should().BeFalse();
        ctx.Store.Should().HaveCount(1);
    }

    [Fact]
    public async Task Grant_CodigoInexistenteEnElCatalogo_DevuelveFalse()
    {
        var ctx = new Ctx();

        var result = await ctx.Build().GrantAsync(101, "NO_EXISTE", QuinielaId, 4);

        result.Should().BeFalse();
        ctx.Store.Should().BeEmpty();
    }

    // ---- Unseen / Acknowledge ----
    [Fact]
    public async Task GetUnseen_MapeaConDatosDelCatalogo()
    {
        var ctx = new Ctx();
        ctx.Uow.Setup(u => u.Achievements.GetUnseenAsync(101)).ReturnsAsync(new List<UserAchievement>
        {
            new() { Id = 5, UserId = 101, Code = Code(Podio, Gold), SeasonId = 2, UnlockedAt = DateTime.UtcNow }
        });

        var result = await ctx.Build().GetUnseenAsync(101);

        result.isSuccess.Should().BeTrue();
        var dto = result.Data!.Should().ContainSingle().Subject;
        dto.Id.Should().Be(5);
        dto.Name.Should().Be("En el Podio");
        dto.Tier.Should().Be(Gold);
        dto.Gamerscore.Should().Be(60);
        dto.TitleName.Should().Be("Habitual del Podio");
        dto.Family.Should().Be(Podio);
        dto.IsSeen.Should().BeFalse();
    }

    [Fact]
    public async Task GetUnseen_ExcluyeCodigosQueYaNoExisten()
    {
        var ctx = new Ctx();
        ctx.Uow.Setup(u => u.Achievements.GetUnseenAsync(101)).ReturnsAsync(new List<UserAchievement>
        {
            new() { Id = 4, UserId = 101, Code = "PRIMERA_SANGRE", SeasonId = 1, UnlockedAt = DateTime.UtcNow },
            new() { Id = 5, UserId = 101, Code = Code(Podio, Bronze), SeasonId = 1, UnlockedAt = DateTime.UtcNow }
        });

        var result = await ctx.Build().GetUnseenAsync(101);

        var dto = result.Data!.Should().ContainSingle().Subject;
        dto.Code.Should().Be(Code(Podio, Bronze));
    }

    [Fact]
    public async Task Acknowledge_MarcaComoVistoYPersiste()
    {
        var ctx = new Ctx();
        var achievement = new UserAchievement { Id = 5, UserId = 101, Code = Code(Sorpresa, Bronze), SeasonId = 1 };
        ctx.Uow.Setup(u => u.Achievements.GetByIdAsync(5)).ReturnsAsync(achievement);

        var result = await ctx.Build().AcknowledgeAsync(101, 5);

        result.isSuccess.Should().BeTrue();
        achievement.IsSeen.Should().BeTrue();
        achievement.SeenAt.Should().NotBeNull();
        ctx.Uow.Verify(u => u.Achievements.UpdateAsync(achievement), Times.Once);
    }

    [Fact]
    public async Task Acknowledge_YaVisto_EsIdempotenteSinError()
    {
        var ctx = new Ctx();
        var seenAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        var achievement = new UserAchievement { Id = 5, UserId = 101, Code = Code(Sorpresa, Bronze), SeasonId = 1, IsSeen = true, SeenAt = seenAt };
        ctx.Uow.Setup(u => u.Achievements.GetByIdAsync(5)).ReturnsAsync(achievement);

        var result = await ctx.Build().AcknowledgeAsync(101, 5);

        result.isSuccess.Should().BeTrue();
        achievement.SeenAt.Should().Be(seenAt);
    }

    [Fact]
    public async Task Acknowledge_TrofeoDeOtroUsuario_Rechaza()
    {
        var ctx = new Ctx();
        var achievement = new UserAchievement { Id = 5, UserId = 999, Code = Code(Sorpresa, Bronze), SeasonId = 1 };
        ctx.Uow.Setup(u => u.Achievements.GetByIdAsync(5)).ReturnsAsync(achievement);

        var result = await ctx.Build().AcknowledgeAsync(101, 5);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Trofeo no encontrado.");
        achievement.IsSeen.Should().BeFalse();
        ctx.Uow.Verify(u => u.Achievements.UpdateAsync(It.IsAny<UserAchievement>()), Times.Never);
    }

    [Fact]
    public async Task Acknowledge_TrofeoInexistente_Rechaza()
    {
        var ctx = new Ctx();
        ctx.Uow.Setup(u => u.Achievements.GetByIdAsync(5)).ReturnsAsync((UserAchievement?)null);

        var result = await ctx.Build().AcknowledgeAsync(101, 5);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Trofeo no encontrado.");
    }

    // ---- Vitrina ----
    private static Ctx ShowcaseCtx(User? user = null)
    {
        var ctx = MemberCtx();
        ctx.Uow.Setup(u => u.Users.GetAsync(101)).ReturnsAsync(user ?? new User { Id = 101 });
        ctx.Uow.Setup(u => u.Seasons.GetAsync(1)).ReturnsAsync(new Season { Id = 1, Year = 2026, Name = "Apertura 2026" });
        ctx.Uow.Setup(u => u.Seasons.GetAsync(2)).ReturnsAsync(new Season { Id = 2, Year = 2027, Name = "Clausura 2027" });
        return ctx;
    }

    [Fact]
    public async Task Showcase_GamerscoreYNivelSonPorTemporada()
    {
        // Temporada 1: Podio Oro 60 + Sorpresa Plata 25 + Racha Bronce 10 = 95. Temporada 2: Racha Plata 25.
        var ctx = ShowcaseCtx();
        Give(ctx, Code(Podio, Gold), 1);
        Give(ctx, Code(Sorpresa, Silver), 1);
        Give(ctx, Code(Racha, Bronze), 1);
        Give(ctx, Code(Racha, Silver), 2);

        var current = (await ctx.Build().GetShowcaseAsync(101, 2)).Data!;
        var previous = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!;

        current.Gamerscore.Should().Be(25);
        current.Level.Should().Be("Novato");
        current.NextLevelAt.Should().Be(50);
        current.SeasonName.Should().Be("Clausura 2027");
        previous.Gamerscore.Should().Be(95);
        previous.Level.Should().Be("Aprendiz");
        previous.NextLevelAt.Should().Be(150);
        current.AvailableSeasons.Should().BeEquivalentTo(new[]
        {
            new SeasonScoreDto { SeasonId = 1, SeasonName = "Apertura 2026", Gamerscore = 95 },
            new SeasonScoreDto { SeasonId = 2, SeasonName = "Clausura 2027", Gamerscore = 25 }
        });
    }

    [Theory]
    [InlineData(2027, 2026, new[] { 1, 2 })]   // Id 1 = 2027, Id 2 = 2026: ordenar por Id descendente daria [2, 1]
    [InlineData(2026, 2027, new[] { 2, 1 })]   // Ids y anos crecientes: ordenar por Id ascendente daria [1, 2]
    public async Task Showcase_AvailableSeasonsSeOrdenaPorYearDescendente(int year1, int year2, int[] expectedOrder)
    {
        var ctx = ShowcaseCtx();
        Give(ctx, Code(Racha, Bronze), 1);
        Give(ctx, Code(Racha, Bronze), 2);
        ctx.Uow.Setup(u => u.Seasons.GetAsync(1)).ReturnsAsync(new Season { Id = 1, Year = year1, Name = "S1" });
        ctx.Uow.Setup(u => u.Seasons.GetAsync(2)).ReturnsAsync(new Season { Id = 2, Year = year2, Name = "S2" });

        var data = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!;

        data.AvailableSeasons.Select(s => s.SeasonId).Should().Equal(expectedOrder);
    }

    [Fact]
    public async Task Showcase_SeparaDesbloqueadosYBloqueados()
    {
        var ctx = ShowcaseCtx();
        Give(ctx, Code(Sorpresa, Bronze), 1);
        Give(ctx, Code(Sorpresa, Bronze), 2);

        var data = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!;

        data.Unlocked.Should().ContainSingle(a => a.Code == Code(Sorpresa, Bronze));
        data.Locked.Should().HaveCount(AchievementCatalog.All.Count - 1);
        data.Locked.Should().NotContain(l => l.Code == Code(Sorpresa, Bronze));
        data.Locked.Should().Contain(l => l.Code == Code(Sorpresa, Silver) && l.Family == Sorpresa && l.Target == 7);
    }

    [Fact]
    public async Task Showcase_SinTemporada_UsaLaMasRecienteConGamificacionActiva()
    {
        // La temporada 1 (2027) gana a la 2 (2026); la 3 (2030) pertenece a una quiniela sin gamificacion y se ignora.
        var ctx = ShowcaseCtx();
        ctx.Uow.Setup(u => u.Seasons.GetAsync(1)).ReturnsAsync(new Season { Id = 1, Year = 2027, Name = "Clausura 2027" });
        ctx.Uow.Setup(u => u.Seasons.GetAsync(2)).ReturnsAsync(new Season { Id = 2, Year = 2026, Name = "Apertura 2026" });
        ctx.Uow.Setup(u => u.Seasons.GetAsync(3)).ReturnsAsync(new Season { Id = 3, Year = 2030, Name = "Futura 2030" });
        Give(ctx, Code(Sorpresa, Bronze), 1);
        Give(ctx, Code(Podio, Bronze), 2);
        ctx.UserQuinielas.Add(new Quiniela { Id = 1, SeasonId = 1, GamificationEnabled = true });
        ctx.UserQuinielas.Add(new Quiniela { Id = 2, SeasonId = 2, GamificationEnabled = true });
        ctx.UserQuinielas.Add(new Quiniela { Id = 3, SeasonId = 3, GamificationEnabled = false });

        var data = (await ctx.Build().GetShowcaseAsync(101, null)).Data!;

        data.SeasonId.Should().Be(1);
        data.Gamerscore.Should().Be(10);
    }

    [Fact]
    public async Task Showcase_SinQuinielasConGamificacion_DevuelveVitrinaVacia()
    {
        var ctx = ShowcaseCtx();
        ctx.UserQuinielas.Add(new Quiniela { Id = 1, SeasonId = 1, GamificationEnabled = false });

        var data = (await ctx.Build().GetShowcaseAsync(101, null)).Data!;

        data.SeasonId.Should().BeNull();
        data.Gamerscore.Should().Be(0);
        data.Level.Should().Be("Novato");
        data.Unlocked.Should().BeEmpty();
        data.Locked.Should().HaveCount(AchievementCatalog.All.Count);
        data.Families.Should().OnlyContain(f => f.Current == 0);
    }

    [Fact]
    public async Task Showcase_IncluyeElTituloEquipado()
    {
        var ctx = ShowcaseCtx(new User { Id = 101, EquippedTitleCode = Code(Solo, Gold) });

        var data = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!;

        data.EquippedTitleCode.Should().Be(Code(Solo, Gold));
        data.EquippedTitle.Should().Be("Ojo de Halcón");
    }

    [Fact]
    public async Task Showcase_FamiliasTraeLas8EnElOrdenDelCatalogo()
    {
        var ctx = ShowcaseCtx();

        var data = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!;

        data.Families.Should().HaveCount(8);
        data.Families.Select(f => f.Key).Should().Equal(Racha, Sorpresa, Punteria, Solo, Rey, Podio, Jornada, Constancia);
        data.Families[0].Name.Should().Be("Racha de Fuego");
    }

    [Fact]
    public async Task Showcase_ProgresoSeisDeSieteDaSiguienteNivelPlata()
    {
        var ctx = ShowcaseCtx();
        Give(ctx, Code(Sorpresa, Bronze), 1);
        AddPicks(ctx, 1, 6, hit: true, upset: true);
        ctx.UserQuinielas.Add(new Quiniela { Id = QuinielaId, SeasonId = 1, GamificationEnabled = true });

        var sorpresa = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!.Families.Single(f => f.Key == Sorpresa);

        sorpresa.Current.Should().Be(6);
        sorpresa.NextTarget.Should().Be(7);
        sorpresa.NextTier.Should().Be(Silver);
    }

    [Fact]
    public async Task Showcase_ElProgresoNuncaAlcanzaLaMetaGanadaPorTope()
    {
        // 9 sorpresas medidas, pero la Plata no esta ganada: se muestra "6 de 7", nunca "7 de 7".
        var ctx = ShowcaseCtx();
        Give(ctx, Code(Sorpresa, Bronze), 1);
        AddPicks(ctx, 1, 9, hit: true, upset: true);
        ctx.UserQuinielas.Add(new Quiniela { Id = QuinielaId, SeasonId = 1, GamificationEnabled = true });

        var sorpresa = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!.Families.Single(f => f.Key == Sorpresa);

        sorpresa.Current.Should().Be(6);
        sorpresa.NextTarget.Should().Be(7);
    }

    [Fact]
    public async Task Showcase_FamiliaCompletaNoTieneSiguienteNivel()
    {
        var ctx = ShowcaseCtx();
        foreach (var level in AchievementCatalog.LevelsOf(Punteria))
        {
            Give(ctx, level.Code, 1);
        }

        var punteria = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!.Families.Single(f => f.Key == Punteria);

        punteria.NextTarget.Should().BeNull();
        punteria.NextTier.Should().BeNull();
    }

    [Fact]
    public async Task Showcase_DosQuinielasToman_ElMaximoYNoLaSuma()
    {
        // Quiniela 10: 4 sorpresas. Quiniela 11: 3 sorpresas. Maximo 4 (la suma daria 7, y el tope mostraria 6).
        var ctx = ShowcaseCtx();
        Give(ctx, Code(Sorpresa, Bronze), 1);
        AddPicks(ctx, 1, 4, hit: true, upset: true);
        var eleven = ctx.Picks.Take(3).Select(p => TrophyScenario.Pick(5, p.Match, true, upsetHit: true)).ToList();
        ctx.Uow.Setup(u => u.Picks.GetAllPicksForQuinielaAsync(11)).ReturnsAsync(eleven);
        ctx.Uow.Setup(u => u.QuinielaMembers.GetMembersAsync(11))
            .ReturnsAsync(new List<QuinielaMember> { new() { Id = 5, UserId = 101, QuinielaId = 11, Alias = "X" } });
        ctx.UserQuinielas.Add(new Quiniela { Id = QuinielaId, SeasonId = 1, GamificationEnabled = true });
        ctx.UserQuinielas.Add(new Quiniela { Id = 11, SeasonId = 1, GamificationEnabled = true });

        var sorpresa = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!.Families.Single(f => f.Key == Sorpresa);

        sorpresa.Current.Should().Be(4);
    }

    [Fact]
    public async Task Showcase_QuinielaSinGamificacionNoCuenta()
    {
        var ctx = ShowcaseCtx();
        AddPicks(ctx, 1, 6, hit: true, upset: true);
        ctx.UserQuinielas.Add(new Quiniela { Id = QuinielaId, SeasonId = 1, GamificationEnabled = false });

        var sorpresa = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!.Families.Single(f => f.Key == Sorpresa);

        sorpresa.Current.Should().Be(0);
    }

    [Fact]
    public async Task Showcase_PicksDeLiguillaNoSumanEnElProgreso()
    {
        // Regular: 4 sorpresas (con Bronce ganado, siguiente meta 7). Liguilla: 3 sorpresas que no deben contar.
        var ctx = ShowcaseCtx();
        Give(ctx, Code(Sorpresa, Bronze), 1);
        AddPicks(ctx, 1, 4, hit: true, upset: true);
        AddPicks(ctx, 18, 3, hit: true, upset: true);
        ctx.UserQuinielas.Add(new Quiniela { Id = QuinielaId, SeasonId = 1, GamificationEnabled = true });

        var sorpresa = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!.Families.Single(f => f.Key == Sorpresa);

        sorpresa.Current.Should().Be(4);
    }

    [Fact]
    public async Task Showcase_CodigoDeCatalogoAnteriorNoSeMuestraNiSuma()
    {
        var ctx = ShowcaseCtx();
        Give(ctx, "PRIMERA_SANGRE", 1);
        Give(ctx, Code(Sorpresa, Bronze), 1);
        Give(ctx, "PRIMERA_SANGRE", 3);

        var data = (await ctx.Build().GetShowcaseAsync(101, 1)).Data!;

        data.Gamerscore.Should().Be(10);
        data.Unlocked.Should().ContainSingle().Which.Code.Should().Be(Code(Sorpresa, Bronze));
        data.Locked.Should().HaveCount(AchievementCatalog.All.Count - 1);
        data.AvailableSeasons.Select(s => s.SeasonId).Should().Equal(1);
    }

    // ---- EquipTitle ----
    [Fact]
    public async Task EquipTitle_AceptaUnTituloGanadoEnOtraTemporada()
    {
        var user = new User { Id = 101 };
        var ctx = ShowcaseCtx(user);
        Give(ctx, Code(Solo, Gold), 1);

        var result = await ctx.Build().EquipTitleAsync(101, Code(Solo, Gold));

        result.isSuccess.Should().BeTrue();
        user.EquippedTitleCode.Should().Be(Code(Solo, Gold));
        ctx.Uow.Verify(u => u.Users.UpdateAsync(user), Times.Once);
        result.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task EquipTitle_TituloNoDesbloqueado_Rechaza()
    {
        var user = new User { Id = 101 };
        var ctx = ShowcaseCtx(user);
        Give(ctx, Code(Sorpresa, Bronze), 1);

        var result = await ctx.Build().EquipTitleAsync(101, Code(Solo, Gold));

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("No has desbloqueado ese título.");
        user.EquippedTitleCode.Should().BeNull();
        ctx.Uow.Verify(u => u.Users.UpdateAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task EquipTitle_TrofeoDesbloqueadoPeroSinTitulo_Rechaza()
    {
        var user = new User { Id = 101 };
        var ctx = ShowcaseCtx(user);
        Give(ctx, Code(Sorpresa, Bronze), 1);

        var result = await ctx.Build().EquipTitleAsync(101, Code(Sorpresa, Bronze));

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("No has desbloqueado ese título.");
        user.EquippedTitleCode.Should().BeNull();
    }

    [Fact]
    public async Task EquipTitle_CodigoInexistente_Rechaza()
    {
        var user = new User { Id = 101 };
        var ctx = ShowcaseCtx(user);
        Give(ctx, Code(Sorpresa, Bronze), 1);

        var result = await ctx.Build().EquipTitleAsync(101, "NO_EXISTE");

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("No has desbloqueado ese título.");
    }

    [Fact]
    public async Task EquipTitle_CodigoNulo_Desequipa()
    {
        var user = new User { Id = 101, EquippedTitleCode = Code(Solo, Gold) };
        var ctx = ShowcaseCtx(user);
        Give(ctx, Code(Solo, Gold), 1);

        var result = await ctx.Build().EquipTitleAsync(101, null);

        result.isSuccess.Should().BeTrue();
        user.EquippedTitleCode.Should().BeNull();
        ctx.Uow.Verify(u => u.Users.UpdateAsync(user), Times.Once);
    }
}
