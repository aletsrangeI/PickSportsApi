using Domain.Entities;
using DTO.Providers;
using FluentAssertions;
using Interface.Persistence;
using Interface.Providers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Moq;
using WebApi.Controllers;

namespace PickSportsApi.UnitTests.WebApiTests;

/// <summary>
/// Pruebas unitarias de <see cref="AdminProviderSyncController"/> (SPEC-028).
/// Patrón AAA y Moq sobre <see cref="IProviderSyncService"/>, <see cref="IUnitOfWork"/> y <see cref="IEsportsProviderClient"/>.
/// </summary>
public class AdminProviderSyncControllerTests
{
    private const string PandaScoreProvider = "PANDASCORE";

    private readonly Mock<IProviderSyncService> _mockSyncService = new();
    private readonly Mock<IUnitOfWork> _mockUnitOfWork = new();
    private readonly Mock<IProviderSyncStateRepository> _mockStates = new();
    private readonly Mock<IEsportsProviderClient> _mockClient = new();

    public AdminProviderSyncControllerTests()
    {
        _mockUnitOfWork.Setup(u => u.ProviderSyncStates).Returns(_mockStates.Object);
    }

    [Fact]
    public void Controlador_TieneAuthorizeConRolAdmin()
    {
        // Arrange
        var controllerType = typeof(AdminProviderSyncController);

        // Act
        var authorizeAttribute = controllerType
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false)
            .Cast<AuthorizeAttribute>()
            .SingleOrDefault();

        // Assert
        authorizeAttribute.Should().NotBeNull();
        authorizeAttribute!.Roles.Should().Be("ADMIN");
    }

    [Fact]
    public async Task Run_CuandoSincroniza_DevuelveOkConResumen()
    {
        // Arrange
        var cutoff = new DateTime(2026, 7, 24, 18, 0, 0, DateTimeKind.Utc);
        var expected = new ProviderSyncResultDto(5, 2, 3, 1, 1, 4, 0, cutoff, 7);
        _mockSyncService
            .Setup(s => s.SyncDeltaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var controller = CreateController();

        // Act
        var actionResult = await controller.Run(CancellationToken.None);

        // Assert
        var ok = actionResult.Result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().Be(expected);
        _mockSyncService.Verify(s => s.SyncDeltaAsync(CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Discover_CuandoDescubreSeries_DevuelveOkConCantidadCreada()
    {
        // Arrange
        _mockSyncService
            .Setup(s => s.DiscoverNewSeriesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(3);

        var controller = CreateController();

        // Act
        var result = await controller.Discover(CancellationToken.None);

        // Assert
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().NotBeNull();
        GetPropertyValue(ok.Value!, "seasonsCreated").Should().Be(3);
        _mockSyncService.Verify(s => s.DiscoverNewSeriesAsync(CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task GetStatus_ConEstadoRegistrado_DevuelveOkConDatosYCuota()
    {
        // Arrange
        var cutoff = new DateTime(2026, 7, 24, 17, 58, 0, DateTimeKind.Utc);
        var lastRun = new DateTime(2026, 7, 24, 18, 0, 0, DateTimeKind.Utc);
        var state = new ProviderSyncState
        {
            Id = 1,
            Provider = PandaScoreProvider,
            LastModifiedCutoffUtc = cutoff,
            LastRunUtc = lastRun,
            LastError = "Error previo",
            Active = true
        };

        _mockStates.Setup(s => s.GetAsync(PandaScoreProvider)).ReturnsAsync(state);
        _mockClient.Setup(c => c.RateLimitRemaining).Returns(740);

        var controller = CreateController();

        // Act
        var result = await controller.GetStatus();

        // Assert
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().NotBeNull();
        GetPropertyValue(ok.Value!, "lastModifiedCutoffUtc").Should().Be(cutoff);
        GetPropertyValue(ok.Value!, "lastRunUtc").Should().Be(lastRun);
        GetPropertyValue(ok.Value!, "lastError").Should().Be("Error previo");
        GetPropertyValue(ok.Value!, "rateLimitRemaining").Should().Be(740);
    }

    [Fact]
    public async Task GetStatus_SinFilaDeEstado_DevuelveOkConValoresNulos()
    {
        // Arrange
        _mockStates.Setup(s => s.GetAsync(PandaScoreProvider)).ReturnsAsync((ProviderSyncState?)null);
        _mockClient.Setup(c => c.RateLimitRemaining).Returns((int?)null);

        var controller = CreateController();

        // Act
        var result = await controller.GetStatus();

        // Assert
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().NotBeNull();
        GetPropertyValue(ok.Value!, "lastModifiedCutoffUtc").Should().BeNull();
        GetPropertyValue(ok.Value!, "lastRunUtc").Should().BeNull();
        GetPropertyValue(ok.Value!, "lastError").Should().BeNull();
        GetPropertyValue(ok.Value!, "rateLimitRemaining").Should().BeNull();
    }

    private AdminProviderSyncController CreateController() => new(
        _mockSyncService.Object,
        _mockUnitOfWork.Object,
        _mockClient.Object);

    private static object? GetPropertyValue(object target, string propertyName)
    {
        var property = target.GetType().GetProperty(propertyName);
        property.Should().NotBeNull($"la respuesta debe incluir la propiedad '{propertyName}'");
        return property!.GetValue(target);
    }
}
