using Common;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using WebApi.BackgroundServices;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// SPEC-030 (T37): NotificationDigestBackgroundWorker. Fija:
/// - el ciclo llama INotificationDispatcher.FlushDigestsAsync(nowUtc);
/// - la retención de bandeja corre UNA vez al día (primera corrida del día UTC) con corte
///   a now - 30 días y su Save (una excepción reintenta en el ciclo siguiente);
/// - una excepción en FlushDigests NO tumba el ciclo: se registra y la retención sigue.
/// Patrón de EspnLiveScoreBackgroundWorkerTests: se prueba el ciclo público RunCycleAsync con Moq.
/// </summary>
public class NotificationDigestBackgroundWorkerTests
{
    private static readonly DateTime NowUtc = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<INotificationDispatcher> _mockDispatcher = new();
    private readonly Mock<INotificationInboxRepository> _mockInbox = new();
    private readonly Mock<IAppLogger<NotificationDigestBackgroundWorker>> _mockLogger = new();

    public NotificationDigestBackgroundWorkerTests()
    {
        _mockUow.Setup(u => u.NotificationInbox).Returns(_mockInbox.Object);
        _mockUow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _mockDispatcher
            .Setup(d => d.FlushDigestsAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        _mockInbox
            .Setup(i => i.DeleteOlderThanAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
    }

    private NotificationDigestBackgroundWorker CreateWorker() =>
        new(new Mock<IServiceScopeFactory>().Object, _mockLogger.Object);

    // ---------------------------------------------------------------- Intervalo

    [Fact]
    public void CycleInterval_DebeSerCincoMinutos()
    {
        // Arrange & Act & Assert: spec 3.6, el worker corre cada 5 minutos.
        NotificationDigestBackgroundWorker.CycleInterval.Should().Be(TimeSpan.FromMinutes(5));
    }

    // ---------------------------------------------------------------- Flush de resúmenes

    [Fact]
    public async Task RunCycle_LlamaFlushDigestsConElNowUtcDelCiclo()
    {
        // Arrange
        var worker = CreateWorker();

        // Act
        await worker.RunCycleAsync(_mockUow.Object, _mockDispatcher.Object, NowUtc, CancellationToken.None);

        // Assert
        _mockDispatcher.Verify(d => d.FlushDigestsAsync(NowUtc, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RunCycle_ExcepcionEnFlushDigests_NoTumbaElCiclo()
    {
        // Arrange: el dispatcher revienta; el worker debe registrar y seguir con la retención.
        var worker = CreateWorker();
        _mockDispatcher
            .Setup(d => d.FlushDigestsAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("BD caída"));

        // Act: no debe lanzar
        Func<Task> act = () => worker.RunCycleAsync(_mockUow.Object, _mockDispatcher.Object, NowUtc, CancellationToken.None);
        await act.Should().NotThrowAsync();

        // Assert: el error se registró y la retención del día corrió igual.
        _mockLogger.Verify(l => l.LogError(
            It.Is<string>(m => m.Contains("Error enviando resúmenes")), It.IsAny<object[]>()), Times.Once);
        _mockInbox.Verify(i => i.DeleteOlderThanAsync(NowUtc.AddDays(-30), It.IsAny<CancellationToken>()), Times.Once);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------------------------------------------------------------- Retención de 30 días

    [Fact]
    public async Task RunCycle_PrimeraCorridaDelDia_AplicaRetencionDe30DiasConSave()
    {
        // Arrange
        var worker = CreateWorker();

        // Act
        await worker.RunCycleAsync(_mockUow.Object, _mockDispatcher.Object, NowUtc, CancellationToken.None);

        // Assert: corte exacto a 30 días y un solo Save.
        _mockInbox.Verify(i => i.DeleteOlderThanAsync(NowUtc.AddDays(-30), It.IsAny<CancellationToken>()), Times.Once);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RunCycle_SegundaCorridaDelMismoDiaUtc_NoRepiteRetencionPeroSiFlush()
    {
        // Arrange
        var worker = CreateWorker();

        // Act: dos ciclos del mismo día UTC (5 minutos de separación)
        await worker.RunCycleAsync(_mockUow.Object, _mockDispatcher.Object, NowUtc, CancellationToken.None);
        await worker.RunCycleAsync(_mockUow.Object, _mockDispatcher.Object, NowUtc.AddMinutes(5), CancellationToken.None);

        // Assert: la retención es diaria; el flush corre en cada ciclo.
        _mockInbox.Verify(i => i.DeleteOlderThanAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
        _mockDispatcher.Verify(d => d.FlushDigestsAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task RunCycle_PrimeraCorridaDelDiaSiguiente_RepiteRetencion()
    {
        // Arrange: última corrida del día 17 a las 23:55 UTC y primera del día 18 a las 00:05 UTC.
        var worker = CreateWorker();
        var lateDay17 = new DateTime(2026, 11, 17, 23, 55, 0, DateTimeKind.Utc);
        var earlyDay18 = lateDay17.AddMinutes(10);

        // Act
        await worker.RunCycleAsync(_mockUow.Object, _mockDispatcher.Object, lateDay17, CancellationToken.None);
        await worker.RunCycleAsync(_mockUow.Object, _mockDispatcher.Object, earlyDay18, CancellationToken.None);

        // Assert: un borrado por día, cada uno con su propio corte de 30 días.
        _mockInbox.Verify(i => i.DeleteOlderThanAsync(lateDay17.AddDays(-30), It.IsAny<CancellationToken>()), Times.Once);
        _mockInbox.Verify(i => i.DeleteOlderThanAsync(earlyDay18.AddDays(-30), It.IsAny<CancellationToken>()), Times.Once);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task RunCycle_ExcepcionEnRetencion_NoTumbaElCicloYReintentaEnElCicloSiguiente()
    {
        // Arrange: el borrado falla el día no debe marcarse como hecho, así el ciclo siguiente reintenta.
        var worker = CreateWorker();
        _mockInbox
            .SetupSequence(i => i.DeleteOlderThanAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Timeout de BD"))
            .ReturnsAsync(5);

        // Act: no debe lanzar en ningún ciclo
        Func<Task> firstCycle = () => worker.RunCycleAsync(_mockUow.Object, _mockDispatcher.Object, NowUtc, CancellationToken.None);
        await firstCycle.Should().NotThrowAsync();
        Func<Task> secondCycle = () => worker.RunCycleAsync(_mockUow.Object, _mockDispatcher.Object, NowUtc.AddMinutes(5), CancellationToken.None);
        await secondCycle.Should().NotThrowAsync();

        // Assert: el fallo se registró y la retención se reintentó (dos intentos, el segundo exitoso).
        _mockLogger.Verify(l => l.LogError(
            It.Is<string>(m => m.Contains("retención de bandeja")), It.IsAny<object[]>()), Times.Once);
        _mockInbox.Verify(i => i.DeleteOlderThanAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }
}
