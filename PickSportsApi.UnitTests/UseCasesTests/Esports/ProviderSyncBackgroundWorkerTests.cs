using Common;
using DTO.Providers;
using FluentAssertions;
using Interface.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using UseCases.Esports;
using WebApi.BackgroundServices;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

/// <summary>
/// Pruebas del worker que dispara la sincronización de PandaScore en segundo plano.
/// Patrón tomado de <c>EspnLiveScoreBackgroundWorkerTests</c>: se ejercita el ciclo público del worker.
/// </summary>
public class ProviderSyncBackgroundWorkerTests
{
    private readonly Mock<IServiceScopeFactory> _mockScopeFactory = new();
    private readonly Mock<IServiceScope> _mockScope = new();
    private readonly Mock<IServiceProvider> _mockServiceProvider = new();
    private readonly Mock<IProviderSyncService> _mockSyncService = new();
    private readonly Mock<IAppLogger<ProviderSyncBackgroundWorker>> _mockLogger = new();

    public ProviderSyncBackgroundWorkerTests()
    {
        _mockServiceProvider
            .Setup(p => p.GetService(typeof(IProviderSyncService)))
            .Returns(_mockSyncService.Object);
        _mockScope.Setup(s => s.ServiceProvider).Returns(_mockServiceProvider.Object);
        _mockScopeFactory.Setup(f => f.CreateScope()).Returns(_mockScope.Object);
    }

    // ── 10. Proveedor deshabilitado ───────────────────────────────────────────

    [Fact]
    public async Task RunCycleAsync_ConProveedorDeshabilitado_NoLlamaAlServicio()
    {
        // Arrange
        var worker = CreateWorker(enabled: false, token: "token-de-prueba");

        // Act
        var delay = await worker.RunCycleAsync();

        // Assert
        delay.Should().BeNull();
        _mockScopeFactory.Verify(f => f.CreateScope(), Times.Never);
        _mockSyncService.Verify(s => s.SyncDeltaAsync(It.IsAny<CancellationToken>()), Times.Never);
        _mockSyncService.Verify(s => s.DiscoverNewSeriesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RunCycleAsync_SinToken_NoLlamaAlServicio()
    {
        // Arrange
        var worker = CreateWorker(enabled: true, token: string.Empty);

        // Act
        var delay = await worker.RunCycleAsync();

        // Assert
        delay.Should().BeNull();
        _mockSyncService.Verify(s => s.SyncDeltaAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RunCycleAsync_ConPartidosProcesados_EsperaSesentaSegundos()
    {
        // Arrange
        var worker = CreateWorker(enabled: true);
        _mockSyncService
            .Setup(s => s.SyncDeltaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSyncResultDto(3, 1, 2, 0, 0, 0, 0, null, 4));

        // Act
        var delay = await worker.RunCycleAsync();

        // Assert
        delay.Should().Be(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task RunCycleAsync_SinPartidosProcesados_EsperaCincoMinutos()
    {
        // Arrange
        var worker = CreateWorker(enabled: true);
        _mockSyncService
            .Setup(s => s.SyncDeltaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSyncResultDto(0, 0, 0, 0, 0, 0, 0, null, 1));

        // Act
        var delay = await worker.RunCycleAsync();

        // Assert
        delay.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task RunCycleAsync_CuandoLaSincronizacionFalla_EsperaCincoMinutosYNoPropaga()
    {
        // Arrange
        var worker = CreateWorker(enabled: true);
        _mockSyncService
            .Setup(s => s.SyncDeltaAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("PandaScore no responde"));

        // Act
        var delay = await worker.RunCycleAsync();

        // Assert
        delay.Should().Be(TimeSpan.FromMinutes(5));
        _mockLogger.Verify(l => l.LogError(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task RunCycleAsync_AlArrancar_DescubreSeriesNuevasUnaSolaVez()
    {
        // Arrange
        var worker = CreateWorker(enabled: true);
        _mockSyncService
            .Setup(s => s.SyncDeltaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSyncResultDto(0, 0, 0, 0, 0, 0, 0, null, 1));
        _mockSyncService
            .Setup(s => s.DiscoverNewSeriesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(2);

        // Act
        await worker.RunCycleAsync();
        await worker.RunCycleAsync();

        // Assert
        _mockSyncService.Verify(s => s.DiscoverNewSeriesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private ProviderSyncBackgroundWorker CreateWorker(bool enabled, string token = "token-de-prueba") => new(
        _mockScopeFactory.Object,
        Options.Create(new PandaScoreOptions { Enabled = enabled, Token = token }),
        _mockLogger.Object);
}
