using Domain.Common;
using Domain.Entities;
using DTO.Providers;
using FluentAssertions;
using Interface.Persistence;
using Interface.Providers;
using Microsoft.Extensions.Options;
using Moq;
using UseCases.Esports;
using UseCases.Providers;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-035 (R8): estado de ESPN y PandaScore. Reloj fijo, sin llamadas a proveedores.</summary>
public class ProviderStatusApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private const string EspnCode = "ESPN";
    private const string PandaCode = "PANDASCORE";
    private const string ErrorText = "HTTP 503";

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IEspnHealthLogRepository> _espnLogs = new();
    private readonly Mock<IProviderSyncStateRepository> _states = new();
    private readonly Mock<IEsportsProviderClient> _client = new();

    public ProviderStatusApplicationTests()
    {
        _uow.SetupGet(u => u.EspnHealthLogs).Returns(_espnLogs.Object);
        _uow.SetupGet(u => u.ProviderSyncStates).Returns(_states.Object);
        _espnLogs.Setup(e => e.GetSummarySinceAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EspnHealthSummary(0, 0, null, null, null));
        _states.Setup(s => s.GetAsync(PandaCode)).ReturnsAsync((ProviderSyncState?)null);
        _client.SetupGet(c => c.RateLimitRemaining).Returns((int?)null);
    }

    private ProviderStatusApplication CreateSut(bool enabled = true, string token = "token") =>
        new(_uow.Object, _client.Object, Options.Create(new PandaScoreOptions { Enabled = enabled, Token = token }), new FixedClock(Now));

    private static ProviderSyncState PandaState(DateTime? lastRunUtc, string? lastError = null) => new()
    {
        Provider = PandaCode,
        LastRunUtc = lastRunUtc,
        LastError = lastError,
        Active = true
    };

    private static ProviderStatusDto Espn(IReadOnlyList<ProviderStatusDto> list) => list.Single(p => p.Provider == EspnCode);

    private static ProviderStatusDto Panda(IReadOnlyList<ProviderStatusDto> list) => list.Single(p => p.Provider == PandaCode);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // ---------- ESPN ----------

    [Fact]
    public async Task GetAllAsync_DevuelveEspnYPandaScoreEnOrdenFijo()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        var result = await sut.GetAllAsync();

        // Assert
        result.Select(p => p.Provider).Should().Equal(EspnCode, PandaCode);
    }

    [Fact]
    public async Task GetAllAsync_EspnSinConsultasEn24Horas_EstaIdle()
    {
        // Arrange: el resumen se pide desde exactamente 24 h antes del reloj
        var sut = CreateSut();

        // Act
        var result = await sut.GetAllAsync();

        // Assert
        var espn = Espn(result);
        espn.Status.Should().Be("IDLE");
        espn.Enabled.Should().BeTrue();
        espn.Calls24h.Should().Be(0);
        espn.Failures24h.Should().Be(0);
        espn.QuotaRemaining.Should().BeNull();
        _espnLogs.Verify(e => e.GetSummarySinceAsync(Now.UtcDateTime.AddHours(-24), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetAllAsync_EspnConExitosasSinFallos_EstaOkSinError()
    {
        // Arrange
        var lastCheck = Now.UtcDateTime.AddHours(-1);
        _espnLogs.Setup(e => e.GetSummarySinceAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EspnHealthSummary(12, 0, lastCheck, null, null));
        var sut = CreateSut();

        // Act
        var espn = Espn(await sut.GetAllAsync());

        // Assert
        espn.Status.Should().Be("OK");
        espn.LastRunUtc.Should().Be(lastCheck);
        espn.LastError.Should().BeNull();
    }

    [Fact]
    public async Task GetAllAsync_EspnConFalloComoUltimaConsulta_EstaError()
    {
        // Arrange: el último fallo coincide con la última consulta
        var lastCheck = Now.UtcDateTime.AddMinutes(-5);
        _espnLogs.Setup(e => e.GetSummarySinceAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EspnHealthSummary(12, 2, lastCheck, lastCheck, ErrorText));
        var sut = CreateSut();

        // Act
        var espn = Espn(await sut.GetAllAsync());

        // Assert
        espn.Status.Should().Be("ERROR");
        espn.Calls24h.Should().Be(12);
        espn.Failures24h.Should().Be(2);
        espn.LastError.Should().Be(ErrorText);
    }

    [Fact]
    public async Task GetAllAsync_EspnConFalloAnteriorAUnaConsultaBuena_EstaOkPeroMuestraElUltimoError()
    {
        // Arrange: hubo un fallo hace horas y después una lectura buena
        var lastCheck = Now.UtcDateTime.AddMinutes(-5);
        var lastFailure = Now.UtcDateTime.AddHours(-3);
        _espnLogs.Setup(e => e.GetSummarySinceAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EspnHealthSummary(12, 1, lastCheck, lastFailure, ErrorText));
        var sut = CreateSut();

        // Act
        var espn = Espn(await sut.GetAllAsync());

        // Assert
        espn.Status.Should().Be("OK");
        espn.LastError.Should().Be(ErrorText);
    }

    // ---------- PandaScore ----------

    [Fact]
    public async Task GetAllAsync_PandaScoreConEnabledFalse_EstaDisabled()
    {
        // Arrange
        _states.Setup(s => s.GetAsync(PandaCode)).ReturnsAsync(PandaState(Now.UtcDateTime));
        var sut = CreateSut(enabled: false);

        // Act
        var panda = Panda(await sut.GetAllAsync());

        // Assert
        panda.Status.Should().Be("DISABLED");
        panda.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task GetAllAsync_PandaScoreConEnabledTrueYTokenVacio_EstaDisabled()
    {
        // Arrange
        _states.Setup(s => s.GetAsync(PandaCode)).ReturnsAsync(PandaState(Now.UtcDateTime));
        var sut = CreateSut(enabled: true, token: "   ");

        // Act
        var panda = Panda(await sut.GetAllAsync());

        // Assert
        panda.Status.Should().Be("DISABLED");
        panda.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task GetAllAsync_PandaScoreConErrorRegistrado_EstaError()
    {
        // Arrange
        _states.Setup(s => s.GetAsync(PandaCode)).ReturnsAsync(PandaState(Now.UtcDateTime.AddMinutes(-10), ErrorText));
        var sut = CreateSut();

        // Act
        var panda = Panda(await sut.GetAllAsync());

        // Assert
        panda.Status.Should().Be("ERROR");
        panda.LastError.Should().Be(ErrorText);
        panda.Calls24h.Should().BeNull();
        panda.Failures24h.Should().BeNull();
    }

    [Fact]
    public async Task GetAllAsync_PandaScoreSinEstado_EstaIdle()
    {
        // Arrange: no hay fila de ProviderSyncStates (GetAsync devuelve null)
        var sut = CreateSut();

        // Act
        var panda = Panda(await sut.GetAllAsync());

        // Assert
        panda.Status.Should().Be("IDLE");
        panda.LastRunUtc.Should().BeNull();
    }

    [Theory]
    [InlineData(0, "OK")]
    [InlineData(-1, "OK")]
    [InlineData(-24 * 60 * 60, "OK")]
    public async Task GetAllAsync_PandaScoreConUltimaEjecucionReciente_Ok(int offsetSeconds, string expected)
    {
        // Arrange: 24 h exactas (y menos) siguen contando como recientes
        _states.Setup(s => s.GetAsync(PandaCode)).ReturnsAsync(PandaState(Now.UtcDateTime.AddSeconds(offsetSeconds)));
        var sut = CreateSut();

        // Act
        var panda = Panda(await sut.GetAllAsync());

        // Assert
        panda.Status.Should().Be(expected);
    }

    [Fact]
    public async Task GetAllAsync_PandaScoreHaceMasDe24Horas_EstaIdle()
    {
        // Arrange: 24 h + 1 s
        _states.Setup(s => s.GetAsync(PandaCode)).ReturnsAsync(PandaState(Now.UtcDateTime.AddHours(-24).AddSeconds(-1)));
        var sut = CreateSut();

        // Act
        var panda = Panda(await sut.GetAllAsync());

        // Assert
        panda.Status.Should().Be("IDLE");
    }

    [Fact]
    public async Task GetAllAsync_PandaScoreConCuotaYFechasUtc_ExponeCuotaYKindUtc()
    {
        // Arrange: fecha sin Kind; el DTO la devuelve como UTC para que el JSON lleve "Z"
        var lastRun = DateTime.SpecifyKind(Now.UtcDateTime.AddMinutes(-30), DateTimeKind.Unspecified);
        _states.Setup(s => s.GetAsync(PandaCode)).ReturnsAsync(PandaState(lastRun));
        _client.SetupGet(c => c.RateLimitRemaining).Returns(740);
        var sut = CreateSut();

        // Act
        var panda = Panda(await sut.GetAllAsync());

        // Assert
        panda.QuotaRemaining.Should().Be(740);
        panda.LastRunUtc.Should().NotBeNull();
        panda.LastRunUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
        panda.LastRunUtc.Value.Should().Be(DateTime.SpecifyKind(lastRun, DateTimeKind.Utc));
    }
}
