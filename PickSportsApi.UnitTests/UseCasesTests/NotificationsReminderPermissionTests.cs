using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Notifications;
using Validator.Notifications;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// Detonar recordatorios avisa a todas las quinielas: solo lo puede hacer el ADMIN del sistema.
/// </summary>
public class NotificationsReminderPermissionTests
{
    private const int UserId = 7;

    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IUserRepository> _mockUsers = new();
    private readonly Mock<IQuinielaMemberRepository> _mockMembers = new();

    public NotificationsReminderPermissionTests()
    {
        _mockUow.Setup(u => u.Users).Returns(_mockUsers.Object);
        _mockUow.Setup(u => u.QuinielaMembers).Returns(_mockMembers.Object);
    }

    private NotificationsApplication CrearAplicacion() =>
        new(_mockUow.Object, new Mock<IWebPushNotificationService>().Object, new PushSubscriptionRequestValidator());

    [Fact]
    public async Task CanManageReminders_OwnerDeQuiniela_DevuelveFalse()
    {
        // Arrange
        _mockUsers.Setup(u => u.GetAsync(UserId)).ReturnsAsync(new User { Id = UserId, Role = "USER" });
        _mockMembers.Setup(m => m.GetByUserIdAsync(UserId)).ReturnsAsync(new List<QuinielaMember>
        {
            new() { Role = "OWNER", QuinielaId = 1, Quiniela = new Quiniela { Id = 1 } }
        });

        // Act
        var puede = await CrearAplicacion().CanManageRemindersAsync(UserId);

        // Assert
        puede.Should().BeFalse();
    }

    [Fact]
    public async Task CanManageReminders_AdminDeQuiniela_DevuelveFalse()
    {
        // Arrange
        _mockUsers.Setup(u => u.GetAsync(UserId)).ReturnsAsync(new User { Id = UserId, Role = "USER" });
        _mockMembers.Setup(m => m.GetByUserIdAsync(UserId)).ReturnsAsync(new List<QuinielaMember>
        {
            new() { Role = "ADMIN", QuinielaId = 1, Quiniela = new Quiniela { Id = 1 } }
        });

        // Act
        var puede = await CrearAplicacion().CanManageRemindersAsync(UserId);

        // Assert
        puede.Should().BeFalse();
    }

    [Fact]
    public async Task CanManageReminders_AdminDelSistema_DevuelveTrue()
    {
        // Arrange
        _mockUsers.Setup(u => u.GetAsync(UserId)).ReturnsAsync(new User { Id = UserId, Role = "ADMIN" });
        _mockMembers.Setup(m => m.GetByUserIdAsync(UserId)).ReturnsAsync(new List<QuinielaMember>());

        // Act
        var puede = await CrearAplicacion().CanManageRemindersAsync(UserId);

        // Assert
        puede.Should().BeTrue();
    }

    [Fact]
    public async Task CanManageReminders_UsuarioInexistente_DevuelveFalse()
    {
        // Arrange
        _mockUsers.Setup(u => u.GetAsync(UserId)).ReturnsAsync((User?)null);

        // Act
        var puede = await CrearAplicacion().CanManageRemindersAsync(UserId);

        // Assert
        puede.Should().BeFalse();
    }
}
