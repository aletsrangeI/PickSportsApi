using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Notifications;
using DTO.Scoring;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Interface.UseCases.Knockout;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using WebApi.BackgroundServices;
using Xunit;
using DbMatch = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>Reloj falso que se puede adelantar (SPEC-035 cadencia de sincronización).</summary>
internal sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now;

    public ManualClock(DateTimeOffset start) => _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now = _now.Add(by);
}

public class EspnWorkerSyncCadenceTests
{
    private static readonly DateTime T0 = new(2027, 1, 8, 15, 0, 0, DateTimeKind.Utc);
    private static readonly SyncResult Ok = new(true, 1, 0, 0, "L1_CALENDAR", null);
    private static readonly SyncResult Failed = new(false, 0, 0, 0, "ERROR", "HTTP 500");

    private readonly ManualClock _clock = new(new DateTimeOffset(T0));
    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IEspnSyncService> _mockEspnSync = new();
    private readonly Mock<INotificationDispatcher> _mockDispatcher = new();
    private readonly Mock<IScoringApplication> _mockScoringApp = new();
    private readonly Mock<IAppLogger<EspnLiveScoreBackgroundWorker>> _mockLogger = new();
    private readonly Mock<IServiceScopeFactory> _mockScopeFactory = new();
    private readonly Mock<ISeasonRepository> _mockSeasons = new();
    private readonly Mock<ILeagueRepository> _mockLeagues = new();
    private readonly Mock<IWeekRepository> _mockWeeks = new();
    private readonly Mock<IMatchRepository> _mockMatches = new();
    private readonly Mock<IQuinielaRepository> _mockQuinielas = new();
    private readonly Mock<ILiguillaRepository> _mockLiguilla = new();
    private readonly Mock<IPushNotificationLogRepository> _mockPushLogs = new();
    private readonly Mock<IEspnKnockoutSyncService> _mockKnockout = new();
    private readonly Mock<IServiceProvider> _mockServices = new();

    public EspnWorkerSyncCadenceTests()
    {
        _mockUow.Setup(u => u.Seasons).Returns(_mockSeasons.Object);
        _mockUow.Setup(u => u.Leagues).Returns(_mockLeagues.Object);
        _mockUow.Setup(u => u.Weeks).Returns(_mockWeeks.Object);
        _mockUow.Setup(u => u.Matches).Returns(_mockMatches.Object);
        _mockUow.Setup(u => u.Quinielas).Returns(_mockQuinielas.Object);
        _mockUow.Setup(u => u.Liguilla).Returns(_mockLiguilla.Object);
        _mockUow.Setup(u => u.PushNotificationLogs).Returns(_mockPushLogs.Object);

        _mockEspnSync.Setup(e => e.SyncWeekAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok);
        _mockEspnSync.Setup(e => e.SyncWeekLiveAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok);

        _mockDispatcher
            .Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        _mockDispatcher
            .Setup(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));

        _mockServices.Setup(s => s.GetService(typeof(IEspnKnockoutSyncService))).Returns(_mockKnockout.Object);
    }

    private EspnLiveScoreBackgroundWorker CreateWorker() =>
        new(_mockScopeFactory.Object, _mockLogger.Object, _clock);

    private Task<bool> Cycle(EspnLiveScoreBackgroundWorker worker) =>
        worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

    private static DbMatch MakeMatch(int id, string state, DateTime dateUtc, DateTime lastSyncUtc) => new()
    {
        Id = id,
        WeekId = 100,
        StatusState = state,
        DateUtc = dateUtc,
        LastSyncUtc = lastSyncUtc,
        Active = true
    };

    private static Quiniela MakeQuiniela(int id, bool isActive = true, DateTime? archivedAt = null) => new()
    {
        Id = id,
        LeagueId = 10,
        SeasonId = 1,
        IsActive = isActive,
        ArchivedAt = archivedAt,
        Active = true
    };

    /// <summary>Liga ESPN 10, temporada 1, jornada 100 (LOCKED, sin cruce de liguilla: WeeksCount 0).</summary>
    private void ArrangeWeek(List<DbMatch> matches, List<Quiniela> quinielas)
    {
        var league = new League
        {
            Id = 10,
            SportId = 1,
            Provider = ProviderCodes.Espn,
            Code = "mex.1",
            EspnApiPath = "sports/soccer/mex.1",
            WeeksCount = 0,
            Name = "Liga MX",
            Active = true
        };
        var season = new Season { Id = 1, LeagueId = 10, Name = "Clausura", Active = true };
        var week = new Week { Id = 100, SeasonId = 1, WeekNumber = 5, Status = "LOCKED", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(league);
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(() => matches);
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(() => quinielas);
    }

    // ---------- Publicación y bloqueo en el mismo ciclo ----------

    [Fact]
    public async Task JornadaPublicadaYBloqueadaEnElMismoCiclo_ConEfReal_QuedaBloqueadaYSincronizada()
    {
        // Arrange: jornada en borrador cuyo primer partido ya empezó; el repositorio de jornadas es el real, sobre EF
        ArrangeWeek(new List<DbMatch> { MakeMatch(1001, "pre", T0.AddHours(-1), T0.AddHours(-25)) }, new List<Quiniela>());
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        await using var context = new ApplicationDbContext(options, new AuditableEntitySaveChangesInterceptor());
        context.Weeks.Add(new Week { Id = 100, SeasonId = 1, WeekNumber = 1, Name = "Jornada 1", Status = "DRAFT", Active = true });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        _mockUow.Setup(u => u.Weeks).Returns(new WeekRepository(context));
        _mockUow.Setup(u => u.Sports).Returns(new Mock<ISportRepository>().Object);

        // Act
        await Cycle(CreateWorker());

        // Assert
        context.ChangeTracker.Clear();
        (await context.Weeks.SingleAsync()).Status.Should().Be("LOCKED");
        _mockLogger.Verify(l => l.LogError(It.IsAny<string>(), It.IsAny<object[]>()), Times.Never);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.AtLeast(2));
    }

    // ---------- Jornada: mantenimiento (R4) ----------

    [Fact]
    public async Task PartidoEstancado_VariosCiclosEnMenosDeSeisHoras_SoloUnaSyncWeekAsync()
    {
        // Arrange: partido que ESPN ya no devuelve; su LastSyncUtc nunca cambia (7 h de antigüedad)
        ArrangeWeek(new List<DbMatch> { MakeMatch(1001, "pre", T0.AddDays(1), T0.AddHours(-7)) }, new List<Quiniela> { MakeQuiniela(50) });
        var worker = CreateWorker();

        // Act
        await Cycle(worker);
        _clock.Advance(TimeSpan.FromMinutes(30));
        await Cycle(worker);
        _clock.Advance(TimeSpan.FromHours(1));
        await Cycle(worker);
        _clock.Advance(TimeSpan.FromHours(4));
        await Cycle(worker);

        // Assert: 5 h 30 min después sigue sin pedirse de nuevo
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PartidoEstancado_SeisHorasExactas_SegundaSync_UnSegundoAntes_Ninguna()
    {
        // Arrange
        ArrangeWeek(new List<DbMatch> { MakeMatch(1001, "pre", T0.AddDays(1), T0.AddHours(-7)) }, new List<Quiniela> { MakeQuiniela(50) });
        var worker = CreateWorker();
        await Cycle(worker);

        // Act + Assert: un segundo antes de las 6 h no
        _clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(1));

        // Y a las 6 h exactas sí
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task SyncFallido_SeReintentaALos30MinExactos_NoAntes()
    {
        // Arrange
        ArrangeWeek(new List<DbMatch> { MakeMatch(1001, "pre", T0.AddDays(1), T0.AddHours(-7)) }, new List<Quiniela> { MakeQuiniela(50) });
        _mockEspnSync.Setup(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>())).ReturnsAsync(Failed);
        var worker = CreateWorker();
        await Cycle(worker);

        // Act + Assert
        _clock.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(1));

        _clock.Advance(TimeSpan.FromSeconds(1));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task SyncConExcepcion_TambienSeReintentaALos30MinExactos()
    {
        // Arrange
        ArrangeWeek(new List<DbMatch> { MakeMatch(1001, "pre", T0.AddDays(1), T0.AddHours(-7)) }, new List<Quiniela> { MakeQuiniela(50) });
        _mockEspnSync.Setup(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("ESPN caído"));
        var worker = CreateWorker();
        await Cycle(worker);

        // Act + Assert
        _clock.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(1));

        _clock.Advance(TimeSpan.FromSeconds(1));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task JornadaSinPartidos_NoSePideEnCadaCiclo_SoloCadaSeisHoras()
    {
        // Arrange: jornada sin partidos (cuenta como vencida, pero no se repite en cada ciclo)
        ArrangeWeek(new List<DbMatch>(), new List<Quiniela> { MakeQuiniela(50) });
        var worker = CreateWorker();

        // Act
        await Cycle(worker);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Cycle(worker);
        _clock.Advance(TimeSpan.FromMinutes(4));
        await Cycle(worker);

        // Assert
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(1));

        _clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromMinutes(5));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // ---------- Jornada: ventana activa (R5) ----------

    [Fact]
    public async Task VentanaActivaConQuinielas_MantenimientoAlDia_SyncWeekLiveAsyncEnCadaCiclo_SinSyncWeekAsync()
    {
        // Arrange: partido en vivo sincronizado ahora mismo
        ArrangeWeek(new List<DbMatch> { MakeMatch(1001, "in", T0, T0) }, new List<Quiniela> { MakeQuiniela(50) });
        var worker = CreateWorker();

        // Act
        await Cycle(worker);
        _clock.Advance(TimeSpan.FromMinutes(2));
        await Cycle(worker);
        _clock.Advance(TimeSpan.FromMinutes(2));
        await Cycle(worker);

        // Assert
        _mockEspnSync.Verify(e => e.SyncWeekLiveAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(3));
        _mockEspnSync.Verify(e => e.SyncWeekAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task VentanaActivaConMantenimientoVencido_SyncWeekAsyncEnEseCiclo_LiveEnElSiguiente()
    {
        // Arrange: partido en vivo cuyo LastSyncUtc tiene 7 h (vencido y nunca renovado)
        ArrangeWeek(new List<DbMatch> { MakeMatch(1001, "in", T0, T0.AddHours(-7)) }, new List<Quiniela> { MakeQuiniela(50) });
        var worker = CreateWorker();

        // Act
        await Cycle(worker);
        _clock.Advance(TimeSpan.FromMinutes(2));
        await Cycle(worker);

        // Assert: el mantenimiento vencido gana en el primer ciclo; el siguiente vuelve al sondeo en vivo
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Once);
        _mockEspnSync.Verify(e => e.SyncWeekLiveAsync(100, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------- Liga sin quinielas activas (R7) ----------

    [Fact]
    public async Task SinQuinielasActivas_VentanaEnVivo_NuncaSondeaEnVivoNiSeConsideraActiva()
    {
        // Arrange: una quiniela inactiva y otra archivada (ninguna cuenta); partido en juego
        ArrangeWeek(
            new List<DbMatch> { MakeMatch(1001, "in", T0, T0) },
            new List<Quiniela> { MakeQuiniela(50, isActive: false), MakeQuiniela(60, archivedAt: T0.AddDays(-1)) });
        var worker = CreateWorker();

        // Act
        var hasActive = await Cycle(worker);
        _clock.Advance(TimeSpan.FromMinutes(2));
        await Cycle(worker);

        // Assert
        hasActive.Should().BeFalse();
        _mockEspnSync.Verify(e => e.SyncWeekLiveAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        worker.NextSuggestedDelay.Should().NotBe(TimeSpan.FromMinutes(2));
        worker.NextSuggestedDelay.Should().Be(TimeSpan.FromHours(3));
    }

    [Fact]
    public async Task SinQuinielasActivas_MantenimientoCada24Horas_NoCada6()
    {
        // Arrange: liga sin quiniela alguna; partido futuro con LastSyncUtc de hace 7 h
        ArrangeWeek(new List<DbMatch> { MakeMatch(1001, "pre", T0.AddDays(1), T0.AddHours(-25)) }, new List<Quiniela>());
        var worker = CreateWorker();

        // Act + Assert
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(1));

        _clock.Advance(TimeSpan.FromHours(6));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(1));

        _clock.Advance(TimeSpan.FromHours(18));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(2));
        _mockEspnSync.Verify(e => e.SyncWeekLiveAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- Eliminatorias (R6) ----------

    private void ArrangeKnockout(int leagueId, List<LiguillaNode> nodes, List<Quiniela> quinielas)
    {
        var league = new League { Id = leagueId, Name = "NHL", Code = "nhl", KnockoutFormatCode = "NHL_BEST_OF_7", Active = true };
        _mockLeagues.Setup(l => l.GetAllAsync()).ReturnsAsync(new List<League> { league });
        _mockSeasons.Setup(s => s.GetCurrentSeasonAsync(leagueId)).ReturnsAsync(new Season { Id = 70, LeagueId = leagueId, Active = true });
        _mockLiguilla.Setup(l => l.GetNodesBySeasonAsync(70, It.IsAny<CancellationToken>())).ReturnsAsync(() => nodes);
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(leagueId)).ReturnsAsync(() => quinielas);
    }

    private Task SyncKnockout(EspnLiveScoreBackgroundWorker worker) =>
        worker.SyncKnockoutLeaguesAsync(_mockServices.Object, _mockUow.Object, default);

    [Fact]
    public async Task Eliminatorias_SinCrucesProximos_NoRepiteA30Min_SiA6Horas()
    {
        // Arrange
        ArrangeKnockout(7, new List<LiguillaNode>(), new List<Quiniela> { MakeQuiniela(70) });
        var worker = CreateWorker();

        // Act + Assert
        await SyncKnockout(worker);
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Exactly(1));

        _clock.Advance(TimeSpan.FromMinutes(30));
        await SyncKnockout(worker);
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Exactly(1));

        _clock.Advance(TimeSpan.FromHours(5) + TimeSpan.FromMinutes(30));
        await SyncKnockout(worker);
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Eliminatorias_CruceAExactas48Horas_RepiteA30Min()
    {
        // Arrange: primer intento sin cruces; luego aparece un cruce a exactamente 48 h
        var nodes = new List<LiguillaNode>();
        ArrangeKnockout(7, nodes, new List<Quiniela> { MakeQuiniela(70) });
        var worker = CreateWorker();
        await SyncKnockout(worker);

        // Act
        _clock.Advance(TimeSpan.FromMinutes(30));
        nodes.Add(new LiguillaNode { SeasonId = 70, NodeNumber = 1, IsResolved = false, KickoffUtc = _clock.GetUtcNow().UtcDateTime.AddHours(48) });
        await SyncKnockout(worker);

        // Assert
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Eliminatorias_CruceA48HorasYUnSegundo_NoRepiteA30Min()
    {
        // Arrange
        var nodes = new List<LiguillaNode>();
        ArrangeKnockout(7, nodes, new List<Quiniela> { MakeQuiniela(70) });
        var worker = CreateWorker();
        await SyncKnockout(worker);

        // Act
        _clock.Advance(TimeSpan.FromMinutes(30));
        nodes.Add(new LiguillaNode { SeasonId = 70, NodeNumber = 1, IsResolved = false, KickoffUtc = _clock.GetUtcNow().UtcDateTime.AddHours(48).AddSeconds(1) });
        await SyncKnockout(worker);

        // Assert
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Exactly(1));
    }

    [Fact]
    public async Task Eliminatorias_NodoResuelto_NoCuentaComoCruceProximo()
    {
        // Arrange: el único cruce cercano ya está resuelto
        var nodes = new List<LiguillaNode>
        {
            new() { SeasonId = 70, NodeNumber = 1, IsResolved = true, KickoffUtc = T0.AddHours(1) }
        };
        ArrangeKnockout(7, nodes, new List<Quiniela> { MakeQuiniela(70) });
        var worker = CreateWorker();
        await SyncKnockout(worker);

        // Act
        _clock.Advance(TimeSpan.FromMinutes(30));
        await SyncKnockout(worker);

        // Assert: queda el intervalo de 6 h
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Exactly(1));
    }

    [Fact]
    public async Task Eliminatorias_LigaSinQuinielasActivas_NoSeSincroniza()
    {
        // Arrange
        ArrangeKnockout(7, new List<LiguillaNode>(), new List<Quiniela> { MakeQuiniela(70, isActive: false) });
        var worker = CreateWorker();

        // Act
        await SyncKnockout(worker);

        // Assert
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Eliminatorias_UnaLigaQueFalla_NoImpideLaSiguiente()
    {
        // Arrange: liga 7 falla al sincronizar; liga 8 debe sincronizarse igual
        _mockLeagues.Setup(l => l.GetAllAsync()).ReturnsAsync(new List<League>
        {
            new() { Id = 7, Name = "NHL", KnockoutFormatCode = "NHL_BEST_OF_7", Active = true },
            new() { Id = 8, Name = "NFL", KnockoutFormatCode = "NFL_RESEEDED_SINGLE_GAME", Active = true }
        });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(7)).ReturnsAsync(new List<Quiniela> { MakeQuiniela(70) });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(8)).ReturnsAsync(new List<Quiniela> { MakeQuiniela(80) });
        _mockKnockout.Setup(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("ESPN caído"));
        var worker = CreateWorker();

        // Act
        await SyncKnockout(worker);

        // Assert
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Once);
        _mockKnockout.Verify(k => k.SyncLeagueAsync(8, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------- Eliminatorias: cruces obsoletos (SPEC-035 R6) ----------

    [Fact]
    public async Task Eliminatorias_CruceSinResolverDe21DiasExactos_SigueSiendoProximo()
    {
        // Arrange: el cruce sin resolver empezó hace exactamente 21 días en el segundo intento (límite incluido).
        var nodes = new List<LiguillaNode>
        {
            new() { SeasonId = 70, NodeNumber = 1, IsResolved = false, KickoffUtc = T0.AddMinutes(30).AddDays(-21) }
        };
        ArrangeKnockout(7, nodes, new List<Quiniela> { MakeQuiniela(70) });
        var worker = CreateWorker();
        await SyncKnockout(worker);

        // Act
        _clock.Advance(TimeSpan.FromMinutes(30));
        await SyncKnockout(worker);

        // Assert: aún es próximo, así que se repite a los 30 min
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Eliminatorias_CruceSinResolverMasDe21Dias_YaNoEsProximo()
    {
        // Arrange: en el segundo intento el cruce sin resolver empezó hace 21 días y un segundo.
        var nodes = new List<LiguillaNode>
        {
            new() { SeasonId = 70, NodeNumber = 1, IsResolved = false, KickoffUtc = T0.AddMinutes(30).AddDays(-21).AddSeconds(-1) }
        };
        ArrangeKnockout(7, nodes, new List<Quiniela> { MakeQuiniela(70) });
        var worker = CreateWorker();
        await SyncKnockout(worker);

        // Act
        _clock.Advance(TimeSpan.FromMinutes(30));
        await SyncKnockout(worker);

        // Assert: ya no cuenta como próximo, queda el intervalo de 6 h
        _mockKnockout.Verify(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()), Times.Exactly(1));
    }

    // ---------- Eliminatorias: tope de sincronización (SPEC-035 R6) ----------

    /// <summary>Un ESPN que no responde: la llamada espera hasta que el token se cancele.</summary>
    private void ArrangeHangingKnockout(int leagueId) =>
        _mockKnockout
            .Setup(k => k.SyncLeagueAsync(leagueId, It.IsAny<CancellationToken>()))
            .Returns<int, CancellationToken>(async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return 0;
            });

    /// <summary>Un scope nuevo que da acceso al repositorio de EspnHealthLogs del mock.</summary>
    private Mock<IEspnHealthLogRepository> ArrangeScopedHealthLog()
    {
        var health = new Mock<IEspnHealthLogRepository>();
        health.Setup(h => h.InsertAsync(It.IsAny<EspnHealthLog>())).ReturnsAsync(true);
        _mockUow.Setup(u => u.EspnHealthLogs).Returns(health.Object);

        var scope = new Mock<IServiceScope>();
        scope.Setup(s => s.ServiceProvider).Returns(_mockServices.Object);
        _mockScopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);
        _mockServices.Setup(s => s.GetService(typeof(IUnitOfWork))).Returns(_mockUow.Object);
        return health;
    }

    [Fact]
    public async Task Eliminatorias_TopeVencido_RegistraFalloEnEspnHealthLogs()
    {
        // Arrange: ESPN no responde y el tope de la prueba es de 50 ms.
        ArrangeKnockout(7, new List<LiguillaNode>(), new List<Quiniela> { MakeQuiniela(70) });
        ArrangeHangingKnockout(7);
        var health = ArrangeScopedHealthLog();
        var worker = CreateWorker();
        worker.KnockoutSyncTimeout = TimeSpan.FromMilliseconds(50);

        // Act
        await SyncKnockout(worker);

        // Assert
        health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l =>
            l.EndpointTested == "eliminatorias:nhl" && l.HttpStatusCode == 0 && !l.IsSuccess
            && l.ErrorMessage == "Tiempo agotado al sincronizar eliminatorias" && l.Active)), Times.Once);
    }

    [Fact]
    public async Task Eliminatorias_Apagado_NoRegistraNada()
    {
        // Arrange: el apagado cancela la sincronización en curso; el tope no ha vencido.
        ArrangeKnockout(7, new List<LiguillaNode>(), new List<Quiniela> { MakeQuiniela(70) });
        using var cts = new CancellationTokenSource();
        _mockKnockout
            .Setup(k => k.SyncLeagueAsync(7, It.IsAny<CancellationToken>()))
            .Returns<int, CancellationToken>(async (_, token) =>
            {
                cts.Cancel();
                await Task.Delay(Timeout.Infinite, token);
                return 0;
            });
        var health = ArrangeScopedHealthLog();
        var worker = CreateWorker();
        worker.KnockoutSyncTimeout = TimeSpan.FromMinutes(5);

        // Act
        Func<Task> act = () => worker.SyncKnockoutLeaguesAsync(_mockServices.Object, _mockUow.Object, cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        health.Verify(h => h.InsertAsync(It.IsAny<EspnHealthLog>()), Times.Never);
    }

    [Fact]
    public async Task Eliminatorias_NoSePuedeRegistrarElTope_NoImpideLaSiguienteLiga()
    {
        // Arrange: la liga 7 agota el tope y registrar el fallo también falla; la liga 8 debe sincronizarse igual.
        _mockLeagues.Setup(l => l.GetAllAsync()).ReturnsAsync(new List<League>
        {
            new() { Id = 7, Name = "NHL", Code = "nhl", KnockoutFormatCode = "NHL_BEST_OF_7", Active = true },
            new() { Id = 8, Name = "NFL", KnockoutFormatCode = "NFL_RESEEDED_SINGLE_GAME", Active = true }
        });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(7)).ReturnsAsync(new List<Quiniela> { MakeQuiniela(70) });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(8)).ReturnsAsync(new List<Quiniela> { MakeQuiniela(80) });
        ArrangeHangingKnockout(7);
        _mockScopeFactory.Setup(f => f.CreateScope()).Throws(new InvalidOperationException("sin base de datos"));
        var worker = CreateWorker();
        worker.KnockoutSyncTimeout = TimeSpan.FromMilliseconds(50);

        // Act
        Func<Task> act = () => SyncKnockout(worker);

        // Assert
        await act.Should().NotThrowAsync();
        _mockKnockout.Verify(k => k.SyncLeagueAsync(8, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------- Jornada: resultado vacío con ESPN respondiendo (SPEC-035 R3/R4) ----------

    [Fact]
    public async Task SyncVacioConESPNRespondiendo_EsperaElMantenimientoDe6Horas_NoLos30Min()
    {
        // Arrange: ESPN responde bien, pero no hay partidos para la jornada.
        ArrangeWeek(new List<DbMatch> { MakeMatch(1001, "pre", T0.AddDays(1), T0.AddHours(-7)) }, new List<Quiniela> { MakeQuiniela(50) });
        _mockEspnSync.Setup(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(false, 0, 0, 0, "ERROR", "No se encontraron partidos para esta jornada en ESPN.", ProviderReturnedEmpty: true));
        var worker = CreateWorker();
        await Cycle(worker);

        // Act + Assert: a los 30 min todavía no
        _clock.Advance(TimeSpan.FromMinutes(30));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(1));

        // A 1 s de las 6 h no
        _clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(1));

        // A las 6 h exactas sí
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Cycle(worker);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(100, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }
}
