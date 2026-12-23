using System.Security.Claims;
using Common;
using Domain.Common;
using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using WebApi.Controllers;
using DbMatch = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.WebApiTests;

/// <summary>
/// SPEC-035 R1 (H1): permisos de sincronizar, importar y publicar una jornada.
/// Sin permiso, 403 con el texto exacto y ninguna lectura de escritura ni llamada a ESPN o al dispatcher.
/// </summary>
public class WeeksControllerPermissionTests
{
    private const int UserId = 42;
    private const int WeekId = 100;
    private const int SeasonId = 5;
    private const string SyncDenied = "No tienes permiso para sincronizar esta jornada.";
    private const string ImportDenied = "Solo un administrador puede importar resultados.";
    private const string PublishDenied = "Solo un administrador puede publicar una jornada.";
    private const string ValidJson = "{\"matches\":[]}";

    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IEspnSyncService> _mockEspnSync = new();
    private readonly Mock<IBroadcastService> _mockBroadcastService = new();
    private readonly Mock<INotificationDispatcher> _mockDispatcher = new();
    private readonly Mock<ISeasonAdminApplication> _mockSeasonAdmin = new();

    private readonly Mock<IWeekRepository> _mockWeeks = new();
    private readonly Mock<IMatchRepository> _mockMatches = new();
    private readonly Mock<ISeasonRepository> _mockSeasons = new();
    private readonly Mock<IQuinielaRepository> _mockQuinielas = new();

    public WeeksControllerPermissionTests()
    {
        _mockUow.Setup(u => u.Weeks).Returns(_mockWeeks.Object);
        _mockUow.Setup(u => u.Matches).Returns(_mockMatches.Object);
        _mockUow.Setup(u => u.Seasons).Returns(_mockSeasons.Object);
        _mockUow.Setup(u => u.Quinielas).Returns(_mockQuinielas.Object);
    }

    private WeeksController CreateController(params Claim[] claims)
    {
        var controller = new WeeksController(
            _mockUow.Object,
            _mockEspnSync.Object,
            _mockBroadcastService.Object,
            _mockDispatcher.Object,
            _mockSeasonAdmin.Object);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
        };
        return controller;
    }

    private static Claim[] IdClaims(int userId) =>
        new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) };

    private static void AssertForbidden(IActionResult result, string expectedMessage)
    {
        var objectResult = result.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(403);
        var body = objectResult.Value.Should().BeOfType<Response<string>>().Subject;
        body.isSuccess.Should().BeFalse();
        body.Message.Should().Be(expectedMessage);
    }

    private void SetupPublishableWeek()
    {
        var week = new Week { Id = WeekId, SeasonId = SeasonId, WeekNumber = 8, Status = "DRAFT", Active = true };
        _mockWeeks.Setup(w => w.GetAsync(WeekId)).ReturnsAsync(week);
        _mockMatches.Setup(m => m.GetByWeekIdAsync(WeekId)).ReturnsAsync(new List<DbMatch>());
        _mockSeasons.Setup(s => s.GetAsync(SeasonId)).ReturnsAsync(new Season { Id = SeasonId, LeagueId = 10, Active = true });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela>());
    }

    private void VerifyNoPublishWrites()
    {
        _mockWeeks.Verify(w => w.GetAsync(It.IsAny<int>()), Times.Never);
        _mockWeeks.Verify(w => w.UpdateAsync(It.IsAny<Week>()), Times.Never);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- Sincronizar jornada desde ESPN ----------

    [Fact]
    public async Task SyncFromEspn_SinPermiso_Responde403YNoSincroniza()
    {
        // Arrange
        _mockSeasonAdmin.Setup(s => s.CanSyncWeekAsync(WeekId, UserId)).ReturnsAsync(false);
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.SyncFromEspn(WeekId, CancellationToken.None);

        // Assert
        AssertForbidden(result, SyncDenied);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockWeeks.Verify(w => w.UpdateAsync(It.IsAny<Week>()), Times.Never);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SyncFromEspn_ConPermiso_SincronizaLaJornada()
    {
        // Arrange
        _mockSeasonAdmin.Setup(s => s.CanSyncWeekAsync(WeekId, UserId)).ReturnsAsync(true);
        _mockEspnSync.Setup(e => e.SyncWeekAsync(WeekId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(true, 1, 9, 0, "L1_CALENDAR", null));
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.SyncFromEspn(WeekId, CancellationToken.None);

        // Assert
        result.Should().BeOfType<OkObjectResult>();
        _mockEspnSync.Verify(e => e.SyncWeekAsync(WeekId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SyncFromEspn_ConPermiso_MensajeSeparaPartidosNuevosYActualizados()
    {
        // Arrange (SPEC-035 R1): 4 partidos nuevos y 5 que ya existían
        _mockSeasonAdmin.Setup(s => s.CanSyncWeekAsync(WeekId, UserId)).ReturnsAsync(true);
        _mockEspnSync.Setup(e => e.SyncWeekAsync(WeekId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(true, 1, 4, 0, "L1_CALENDAR", null, MatchesUpdated: 5));
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.SyncFromEspn(WeekId, CancellationToken.None);

        // Assert
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().BeOfType<Response<SyncResult>>()
            .Subject.Message.Should().Be("Jornada sincronizada. 4 partidos nuevos y 5 actualizados.");
    }

    [Fact]
    public async Task SyncFromEspn_SinClaimDeUsuario_Responde401SinConsultarPermiso()
    {
        // Arrange
        var controller = CreateController();

        // Act
        var result = await controller.SyncFromEspn(WeekId, CancellationToken.None);

        // Assert
        result.Should().BeOfType<UnauthorizedResult>();
        _mockSeasonAdmin.Verify(s => s.CanSyncWeekAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- Importar JSON ----------

    [Fact]
    public async Task ImportManualJson_SinPermisoDeAdmin_Responde403YNoImporta()
    {
        // Arrange
        _mockSeasonAdmin.Setup(s => s.IsGlobalAdminAsync(UserId)).ReturnsAsync(false);
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.ImportManualJson(WeekId, new ImportJsonRequest(ValidJson));

        // Assert
        AssertForbidden(result, ImportDenied);
        _mockEspnSync.Verify(e => e.ImportManualJsonAsync(It.IsAny<int>(), It.IsAny<string>()), Times.Never);
        _mockWeeks.Verify(w => w.UpdateAsync(It.IsAny<Week>()), Times.Never);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ImportManualJson_SinPermisoConCuerpoVacio_Responde403_NoResponde400()
    {
        // Arrange: el permiso se valida antes que el cuerpo
        _mockSeasonAdmin.Setup(s => s.IsGlobalAdminAsync(UserId)).ReturnsAsync(false);
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.ImportManualJson(WeekId, new ImportJsonRequest(string.Empty));

        // Assert
        AssertForbidden(result, ImportDenied);
        _mockEspnSync.Verify(e => e.ImportManualJsonAsync(It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ImportManualJson_OwnerQuePuedeSincronizar_NoPuedeImportar()
    {
        // Arrange: el dueño de una quiniela de la liga sí puede sincronizar, pero no importar
        _mockSeasonAdmin.Setup(s => s.IsGlobalAdminAsync(UserId)).ReturnsAsync(false);
        _mockSeasonAdmin.Setup(s => s.CanSyncWeekAsync(WeekId, UserId)).ReturnsAsync(true);
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.ImportManualJson(WeekId, new ImportJsonRequest(ValidJson));

        // Assert
        AssertForbidden(result, ImportDenied);
        _mockEspnSync.Verify(e => e.ImportManualJsonAsync(It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ImportManualJson_ConPermisoDeAdmin_Importa()
    {
        // Arrange
        _mockSeasonAdmin.Setup(s => s.IsGlobalAdminAsync(UserId)).ReturnsAsync(true);
        _mockEspnSync.Setup(e => e.ImportManualJsonAsync(WeekId, ValidJson))
            .ReturnsAsync(new SyncResult(true, 1, 9, 0, "MANUAL", null));
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.ImportManualJson(WeekId, new ImportJsonRequest(ValidJson));

        // Assert
        result.Should().BeOfType<OkObjectResult>();
        _mockEspnSync.Verify(e => e.ImportManualJsonAsync(WeekId, ValidJson), Times.Once);
    }

    [Fact]
    public async Task ImportManualJson_ConPermisoDeAdmin_MensajeSeparaPartidosNuevosYActualizados()
    {
        // Arrange (SPEC-035 R1): 2 partidos nuevos y 3 que ya existían
        _mockSeasonAdmin.Setup(s => s.IsGlobalAdminAsync(UserId)).ReturnsAsync(true);
        _mockEspnSync.Setup(e => e.ImportManualJsonAsync(WeekId, ValidJson))
            .ReturnsAsync(new SyncResult(true, 1, 2, 0, "MANUAL", null, MatchesUpdated: 3));
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.ImportManualJson(WeekId, new ImportJsonRequest(ValidJson));

        // Assert
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().BeOfType<Response<SyncResult>>()
            .Subject.Message.Should().Be("JSON importado. 2 partidos nuevos y 3 actualizados.");
    }

    [Fact]
    public async Task ImportManualJson_SinClaimDeUsuario_Responde401()
    {
        // Arrange
        var controller = CreateController();

        // Act
        var result = await controller.ImportManualJson(WeekId, new ImportJsonRequest(ValidJson));

        // Assert
        result.Should().BeOfType<UnauthorizedResult>();
        _mockSeasonAdmin.Verify(s => s.IsGlobalAdminAsync(It.IsAny<int>()), Times.Never);
        _mockEspnSync.Verify(e => e.ImportManualJsonAsync(It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    // ---------- Publicar jornada ----------

    [Fact]
    public async Task PublishWeek_SinPermisoDeAdmin_Responde403SinEscribirNiNotificar()
    {
        // Arrange
        _mockSeasonAdmin.Setup(s => s.IsGlobalAdminAsync(UserId)).ReturnsAsync(false);
        SetupPublishableWeek();
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.PublishWeek(WeekId, CancellationToken.None);

        // Assert
        AssertForbidden(result, PublishDenied);
        VerifyNoPublishWrites();
    }

    [Fact]
    public async Task PublishWeek_OwnerQuePuedeSincronizar_NoPublica()
    {
        // Arrange: el dueño de la liga puede sincronizar la jornada, pero no publicarla
        _mockSeasonAdmin.Setup(s => s.IsGlobalAdminAsync(UserId)).ReturnsAsync(false);
        _mockSeasonAdmin.Setup(s => s.CanSyncWeekAsync(WeekId, UserId)).ReturnsAsync(true);
        SetupPublishableWeek();
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.PublishWeek(WeekId, CancellationToken.None);

        // Assert
        AssertForbidden(result, PublishDenied);
        VerifyNoPublishWrites();
    }

    [Fact]
    public async Task PublishWeek_ConPermisoDeAdmin_PublicaLaJornada()
    {
        // Arrange
        _mockSeasonAdmin.Setup(s => s.IsGlobalAdminAsync(UserId)).ReturnsAsync(true);
        SetupPublishableWeek();
        _mockWeeks.Setup(w => w.UpdateAsync(It.IsAny<Week>())).ReturnsAsync(true);
        var controller = CreateController(IdClaims(UserId));

        // Act
        var result = await controller.PublishWeek(WeekId, CancellationToken.None);

        // Assert
        result.Should().BeOfType<OkObjectResult>();
        _mockWeeks.Verify(w => w.UpdateAsync(It.Is<Week>(x => x.Id == WeekId && x.Status == "PUBLISHED")), Times.Once);
    }

    [Fact]
    public async Task PublishWeek_SinClaimDeUsuario_Responde401SinConsultarPermiso()
    {
        // Arrange
        var controller = CreateController();

        // Act
        var result = await controller.PublishWeek(WeekId, CancellationToken.None);

        // Assert
        result.Should().BeOfType<UnauthorizedResult>();
        _mockSeasonAdmin.Verify(s => s.IsGlobalAdminAsync(It.IsAny<int>()), Times.Never);
        VerifyNoPublishWrites();
    }
}
