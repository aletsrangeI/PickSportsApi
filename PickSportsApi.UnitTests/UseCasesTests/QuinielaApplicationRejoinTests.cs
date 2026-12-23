using Domain.Entities;
using DTO.Quiniela;
using FluentAssertions;
using Interface.Persistence;
using Moq;
using UseCases.Common.Mapping;
using UseCases.Quinielas;
using Validator.Quiniela;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-036: regreso con código de un integrante eliminado y bandera CanRemoveMembers del detalle.</summary>
public class QuinielaApplicationRejoinTests
{
    private const int QuinielaId = 4;
    private const int SeasonId = 30;
    private const int OwnerId = 1;
    private const int OtherUserId = 2;

    private readonly Mock<IUnitOfWork> _uow = new();

    private QuinielaApplication CreateApp() =>
        new(_uow.Object, new AppMapper(), new CreateQuinielaDtoValidator(), new JoinQuinielaDtoValidator());

    // ---------------- JoinAsync ----------------

    [Fact]
    public async Task JoinAsync_ConMembresiaDadaDeBaja_ReactivaLaMismaFilaSinInsertar()
    {
        // Arrange
        var removed = new QuinielaMember
        {
            Id = 77, QuinielaId = QuinielaId, UserId = OtherUserId, Alias = "Viejo", Role = "ADMIN",
            PaidFee = true, JoinedAt = new DateTime(2026, 1, 1), Active = false
        };
        SetupJoin(removed);
        _uow.Setup(u => u.QuinielaMembers.UpdateAsync(removed)).ReturnsAsync(true);
        var before = DateTime.UtcNow;

        // Act
        var result = await CreateApp().JoinAsync(OtherUserId, new JoinQuinielaDto { InviteCode = "MX-2026-X9", Alias = "  Nuevo  " });

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Te has unido exitosamente a la quiniela.");
        result.Data!.Id.Should().Be(77);
        removed.Active.Should().BeTrue();
        removed.Alias.Should().Be("Nuevo");
        removed.Role.Should().Be("MEMBER");
        removed.PaidFee.Should().BeFalse();
        removed.JoinedAt.Should().BeOnOrAfter(before);
        _uow.Verify(u => u.QuinielaMembers.UpdateAsync(removed), Times.Once);
        _uow.Verify(u => u.QuinielaMembers.InsertAsync(It.IsAny<QuinielaMember>()), Times.Never);
    }

    [Fact]
    public async Task JoinAsync_SiLaReactivacionNoSeGuarda_DevuelveElMensajeDeErrorDeSiempre()
    {
        // Arrange
        var removed = new QuinielaMember { Id = 77, QuinielaId = QuinielaId, UserId = OtherUserId, Alias = "Viejo" };
        SetupJoin(removed);
        _uow.Setup(u => u.QuinielaMembers.UpdateAsync(removed)).ReturnsAsync(false);

        // Act
        var result = await CreateApp().JoinAsync(OtherUserId, new JoinQuinielaDto { InviteCode = "MX-2026-X9", Alias = "Nuevo" });

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Error al unirse a la quiniela.");
    }

    private void SetupJoin(QuinielaMember inactive)
    {
        _uow.Setup(u => u.Quinielas.GetByInviteCodeAsync("MX-2026-X9"))
            .ReturnsAsync(new Quiniela { Id = QuinielaId, InviteCode = "MX-2026-X9", IsActive = true });
        _uow.Setup(u => u.QuinielaMembers.GetMembershipAsync(QuinielaId, OtherUserId)).ReturnsAsync((QuinielaMember?)null);
        _uow.Setup(u => u.QuinielaMembers.GetInactiveMembershipAsync(QuinielaId, OtherUserId)).ReturnsAsync(inactive);
        _uow.Setup(u => u.Users.GetAsync(OtherUserId))
            .ReturnsAsync(new User { Id = OtherUserId, Username = "o", DisplayName = "Omar", Active = true });
    }

    // ---------------- CanRemoveMembers ----------------

    [Fact]
    public async Task GetByIdAsync_DuenoDentroDeLaVentana_PuedeEliminar()
    {
        // Arrange
        SetupDetail(weekStatus: "PUBLISHED");

        // Act
        var result = await CreateApp().GetByIdAsync(QuinielaId, OwnerId);

        // Assert
        result.Data!.CanRemoveMembers.Should().BeTrue();
    }

    [Theory]
    [InlineData("LOCKED")]
    [InlineData("SCORED")]
    public async Task GetByIdAsync_DuenoFueraDeLaVentana_NoPuedeEliminar(string weekStatus)
    {
        // Arrange
        SetupDetail(weekStatus);

        // Act
        var result = await CreateApp().GetByIdAsync(QuinielaId, OwnerId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data!.CanRemoveMembers.Should().BeFalse();
    }

    [Fact]
    public async Task GetByIdAsync_AdminDeLaQuinielaQueNoEsDueno_NoPuedeEliminarNiConsultaJornadas()
    {
        // Arrange
        SetupDetail("PUBLISHED");

        // Act
        var result = await CreateApp().GetByIdAsync(QuinielaId, OtherUserId);

        // Assert
        result.Data!.UserRole.Should().Be("ADMIN");
        result.Data.CanRemoveMembers.Should().BeFalse();
        _uow.Verify(u => u.Weeks.GetBySeasonAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task GetByIdAsync_AdminDelSistemaQueNoEsDueno_NoPuedeEliminar()
    {
        // Arrange
        SetupDetail("PUBLISHED");
        _uow.Setup(u => u.Users.GetAsync(99))
            .ReturnsAsync(new User { Id = 99, Username = "root", Role = "ADMIN", Active = true });

        // Act
        var result = await CreateApp().GetByIdAsync(QuinielaId, 99);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data!.CanRemoveMembers.Should().BeFalse();
    }

    private void SetupDetail(string weekStatus)
    {
        var quiniela = new Quiniela
        {
            Id = QuinielaId,
            Name = "Liga MX",
            OwnerId = OwnerId,
            SeasonId = SeasonId,
            Season = new Season { Id = SeasonId, Name = "Clausura 2027" },
            IsActive = true,
            Members = new List<QuinielaMember>
            {
                new() { Id = 1, UserId = OwnerId, Alias = "Dueño", Role = "OWNER", Active = true },
                new() { Id = 2, UserId = OtherUserId, Alias = "Omar", Role = "ADMIN", Active = true }
            }
        };
        _uow.Setup(u => u.Quinielas.GetWithDetailsAsync(QuinielaId)).ReturnsAsync(quiniela);
        _uow.Setup(u => u.Weeks.GetBySeasonAsync(SeasonId)).ReturnsAsync(new List<Week>
        {
            new() { Id = 1, SeasonId = SeasonId, WeekNumber = 1, Status = weekStatus, FirstGameUtc = DateTime.UtcNow.AddDays(10) }
        });
    }
}
