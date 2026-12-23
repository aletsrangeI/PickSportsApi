using System.Security.Claims;
using Common;
using Domain.Common;
using Domain.Entities;
using Interface.Persistence;
using Interface.UseCases;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using WebApi.Controllers;
using DbMatch = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.WebApiTests;

/// <summary>
/// SPEC-030: la publicación manual de jornada (POST /api/weeks/{id}/publish) notifica por
/// INotificationDispatcher con UN solo broadcast WeekOpen que agrupa todas las quinielas activas
/// de la liga, con la misma GroupKey que el recordatorio del lunes.
/// </summary>
public class WeeksControllerTests
{
    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IEspnSyncService> _mockEspnSync = new();
    private readonly Mock<IBroadcastService> _mockBroadcastService = new();
    private readonly Mock<INotificationDispatcher> _mockDispatcher = new();

    private readonly Mock<IWeekRepository> _mockWeeks = new();
    private readonly Mock<IMatchRepository> _mockMatches = new();
    private readonly Mock<ISeasonRepository> _mockSeasons = new();
    private readonly Mock<IQuinielaRepository> _mockQuinielas = new();

    public WeeksControllerTests()
    {
        _mockUow.Setup(u => u.Weeks).Returns(_mockWeeks.Object);
        _mockUow.Setup(u => u.Matches).Returns(_mockMatches.Object);
        _mockUow.Setup(u => u.Seasons).Returns(_mockSeasons.Object);
        _mockUow.Setup(u => u.Quinielas).Returns(_mockQuinielas.Object);

        _mockDispatcher
            .Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(2, 2, 0, 0, 2));
    }

    // SPEC-035: publicar exige ADMIN del sistema.
    private WeeksController CreateController()
    {
        const int adminId = 7;
        var seasonAdmin = new Mock<ISeasonAdminApplication>();
        seasonAdmin.Setup(s => s.IsGlobalAdminAsync(adminId)).ReturnsAsync(true);

        var identity = new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, adminId.ToString()) }, "Test");

        return new WeeksController(
            _mockUow.Object, _mockEspnSync.Object, _mockBroadcastService.Object, _mockDispatcher.Object, seasonAdmin.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            }
        };
    }

    [Fact]
    public async Task PublishWeek_NotificaConUnSoloBroadcastWeekOpenQueAgrupaLasQuinielasActivas()
    {
        // Arrange: jornada en DRAFT con dos quinielas activas en la liga y una inactiva que no cuenta.
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "DRAFT", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var quinielaA = new Quiniela { Id = 1, LeagueId = 10, IsActive = true };
        var quinielaB = new Quiniela { Id = 2, LeagueId = 10, IsActive = true };
        var inactiva = new Quiniela { Id = 3, LeagueId = 10, IsActive = false };

        _mockWeeks.Setup(w => w.GetAsync(100)).ReturnsAsync(week);
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch>());
        _mockSeasons.Setup(s => s.GetAsync(5)).ReturnsAsync(season);
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quinielaA, quinielaB, inactiva });

        var controller = CreateController();

        // Act
        var actionResult = await controller.PublishWeek(100, CancellationToken.None);

        // Assert
        var ok = Assert.IsType<OkObjectResult>(actionResult);
        Assert.NotNull(ok.Value);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 1, 2 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:w100"),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task PublishWeek_SinQuinielasActivas_NoDespachaBroadcast()
    {
        // Arrange
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "DRAFT", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };

        _mockWeeks.Setup(w => w.GetAsync(100)).ReturnsAsync(week);
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch>());
        _mockSeasons.Setup(s => s.GetAsync(5)).ReturnsAsync(season);
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela>());

        var controller = CreateController();

        // Act
        await controller.PublishWeek(100, CancellationToken.None);

        // Assert
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
