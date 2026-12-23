using Common;
using Domain.Entities;
using Domain.Enums;
using DTO.Duels;
using DTO.Quiniela;
using FluentAssertions;
using Interface.Mapping;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Common.Mapping;
using UseCases.Quinielas;
using Validator.Quiniela;

namespace PickSportsApi.UnitTests.UseCasesTests;

public class QuinielaApplicationGamificationTests
{
    private const int QuinielaId = 50;
    private const int OwnerId = 1;
    private const int LeagueId = 10;
    private const int OldSeasonId = 2;
    private const int NextSeasonId = 3;

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly IAppMapper _mapper = new AppMapper();

    private QuinielaApplication CreateApp() =>
        new(_uow.Object, _mapper, new CreateQuinielaDtoValidator(), new JoinQuinielaDtoValidator());

    private Quiniela Setup(Action<Quiniela>? tweak = null, string? memberRole = "OWNER")
    {
        var q = new Quiniela
        {
            Id = QuinielaId, Name = "Liga MX", QuinielaType = QuinielaType.Sports, LeagueId = LeagueId,
            SeasonId = OldSeasonId, OwnerId = OwnerId, InviteCode = "MX-AA", IsActive = true
        };
        tweak?.Invoke(q);
        _uow.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(q);
        _uow.Setup(u => u.QuinielaMembers.GetMembershipAsync(QuinielaId, OwnerId))
            .ReturnsAsync(memberRole == null ? null : new QuinielaMember { QuinielaId = QuinielaId, UserId = OwnerId, Role = memberRole, Active = true });
        _uow.Setup(u => u.Quinielas.UpdateAsync(It.IsAny<Quiniela>())).ReturnsAsync(true);
        return q;
    }

    [Fact]
    public async Task SetGamification_QuinielaNotFound_Fails()
    {
        _uow.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync((Quiniela?)null);

        var result = await CreateApp().SetGamificationAsync(QuinielaId, OwnerId, true);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("La quiniela no existe.");
        _uow.Verify(u => u.Quinielas.UpdateAsync(It.IsAny<Quiniela>()), Times.Never);
    }

    [Fact]
    public async Task SetGamification_CustomEvents_Fails()
    {
        Setup(q => q.QuinielaType = QuinielaType.CustomEvents);

        var result = await CreateApp().SetGamificationAsync(QuinielaId, OwnerId, true);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("La gamificación solo aplica a quinielas deportivas.");
    }

    [Fact]
    public async Task SetGamification_PlainMember_Fails()
    {
        Setup(memberRole: "MEMBER");
        _uow.Setup(u => u.Users.GetAsync(OwnerId)).ReturnsAsync(new User { Id = OwnerId, Role = "USER" });

        var result = await CreateApp().SetGamificationAsync(QuinielaId, OwnerId, true);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Solo el Owner o un Admin puede cambiar la gamificación.");
        _uow.Verify(u => u.Quinielas.UpdateAsync(It.IsAny<Quiniela>()), Times.Never);
    }

    [Fact]
    public async Task SetGamification_NoSeason_Fails()
    {
        Setup(q => q.SeasonId = null);

        var result = await CreateApp().SetGamificationAsync(QuinielaId, OwnerId, true);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("La quiniela no tiene temporada asignada.");
    }

    [Fact]
    public async Task SetGamification_Archived_Fails()
    {
        Setup(q => q.IsActive = false);

        var result = await CreateApp().SetGamificationAsync(QuinielaId, OwnerId, true);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("La quiniela está archivada.");
    }

    [Fact]
    public async Task SetGamification_SystemAdminWithoutMembership_Succeeds()
    {
        var q = Setup(memberRole: null);
        _uow.Setup(u => u.Users.GetAsync(OwnerId)).ReturnsAsync(new User { Id = OwnerId, Role = "ADMIN" });

        var result = await CreateApp().SetGamificationAsync(QuinielaId, OwnerId, true);

        result.isSuccess.Should().BeTrue();
        q.GamificationEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task SetGamification_Owner_EnablesAndPersists()
    {
        var q = Setup();

        var result = await CreateApp().SetGamificationAsync(QuinielaId, OwnerId, true);

        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Gamificación actualizada.");
        result.Data.GamificationEnabled.Should().BeTrue();
        result.Data.UserRole.Should().Be("OWNER");
        q.GamificationEnabled.Should().BeTrue();
        _uow.Verify(u => u.Quinielas.UpdateAsync(q), Times.Once);
    }

    [Fact]
    public async Task SetGamification_Disable_Works()
    {
        var q = Setup(x => x.GamificationEnabled = true);

        var result = await CreateApp().SetGamificationAsync(QuinielaId, OwnerId, false);

        result.isSuccess.Should().BeTrue();
        result.Data.GamificationEnabled.Should().BeFalse();
        q.GamificationEnabled.Should().BeFalse();
        _uow.Verify(u => u.Quinielas.UpdateAsync(q), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartNextSeason_CopiesGamificationEnabled(bool enabled)
    {
        // Arrange
        var quiniela = Setup(q => q.GamificationEnabled = enabled);
        _uow.Setup(u => u.Seasons.GetCurrentSeasonAsync(LeagueId))
            .ReturnsAsync(new Season { Id = NextSeasonId, LeagueId = LeagueId, Name = "Apertura 2026" });
        _uow.Setup(u => u.Quinielas.GetByLeagueIdAsync(LeagueId)).ReturnsAsync(new List<Quiniela> { quiniela });
        _uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(new League { Id = LeagueId, Code = "mex.1", Name = "Liga MX", Active = true });
        _uow.Setup(u => u.Quinielas.GetByInviteCodeAsync(It.IsAny<string>())).ReturnsAsync((Quiniela?)null);
        _uow.Setup(u => u.QuinielaMembers.GetMembersAsync(QuinielaId)).ReturnsAsync(new List<QuinielaMember>());
        Quiniela? inserted = null;
        _uow.Setup(u => u.Quinielas.InsertAsync(It.IsAny<Quiniela>()))
            .Callback<Quiniela>(q => { inserted = q; q.Id = 99; }).ReturnsAsync(true);
        _uow.Setup(u => u.Quinielas.GetWithDetailsAsync(99)).ReturnsAsync((Quiniela?)null);

        // Act
        var result = await CreateApp().StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto());

        // Assert
        result.isSuccess.Should().BeTrue();
        inserted.Should().NotBeNull();
        inserted!.GamificationEnabled.Should().Be(enabled);
    }

    // ---------------- SPEC-033: gamificación al abrir temporada y sorteo de duelos ----------------

    private Quiniela? _insertedNext;

    /// <summary>Escenario válido de "Nueva temporada" con la quiniela anterior en el valor indicado.</summary>
    private Quiniela SetupNextSeasonScenario(bool previousGamification)
    {
        var quiniela = Setup(q => q.GamificationEnabled = previousGamification);
        _uow.Setup(u => u.Seasons.GetCurrentSeasonAsync(LeagueId))
            .ReturnsAsync(new Season { Id = NextSeasonId, LeagueId = LeagueId, Name = "Clausura 2027", Year = 2027 });
        _uow.Setup(u => u.Quinielas.GetByLeagueIdAsync(LeagueId)).ReturnsAsync(new List<Quiniela> { quiniela });
        _uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(new League { Id = LeagueId, Code = "mex.1", Name = "Liga MX", Active = true });
        _uow.Setup(u => u.Quinielas.GetByInviteCodeAsync(It.IsAny<string>())).ReturnsAsync((Quiniela?)null);
        _uow.Setup(u => u.QuinielaMembers.GetMembersAsync(QuinielaId)).ReturnsAsync(new List<QuinielaMember>());
        _uow.Setup(u => u.Quinielas.InsertAsync(It.IsAny<Quiniela>()))
            .Callback<Quiniela>(q => { _insertedNext = q; q.Id = 99; }).ReturnsAsync(true);
        _uow.Setup(u => u.Quinielas.GetWithDetailsAsync(99)).ReturnsAsync((Quiniela?)null);
        return quiniela;
    }

    private QuinielaApplication CreateAppWithDuels(IDuelApplication duels) =>
        new(_uow.Object, _mapper, new CreateQuinielaDtoValidator(), new JoinQuinielaDtoValidator(), null, duels);

    private static Response<DuelScheduleDto> ScheduleResult(bool success, string? message = null) =>
        new() { isSuccess = success, Message = message ?? string.Empty };

    [Fact]
    public async Task StartNextSeason_NullRequest_InheritsEnabledAndSchedulesDuels()
    {
        // Arrange
        SetupNextSeasonScenario(previousGamification: true);
        var duels = new Mock<IDuelApplication>();
        duels.Setup(d => d.ScheduleAsync(99, OwnerId)).ReturnsAsync(ScheduleResult(true));

        // Act
        var result = await CreateAppWithDuels(duels.Object).StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto());

        // Assert
        result.isSuccess.Should().BeTrue();
        _insertedNext!.GamificationEnabled.Should().BeTrue();
        duels.Verify(d => d.ScheduleAsync(99, OwnerId), Times.Once);
    }

    [Fact]
    public async Task StartNextSeason_NullRequest_InheritsDisabledAndDoesNotSchedule()
    {
        // Arrange
        SetupNextSeasonScenario(previousGamification: false);
        var duels = new Mock<IDuelApplication>();

        // Act
        var result = await CreateAppWithDuels(duels.Object).StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto());

        // Assert
        result.isSuccess.Should().BeTrue();
        _insertedNext!.GamificationEnabled.Should().BeFalse();
        duels.Verify(d => d.ScheduleAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task StartNextSeason_TrueRequest_EnablesGamificationAndSchedulesDuels()
    {
        // Arrange: la anterior tiene la gamificación apagada (como la Apertura).
        SetupNextSeasonScenario(previousGamification: false);
        var duels = new Mock<IDuelApplication>();
        duels.Setup(d => d.ScheduleAsync(99, OwnerId)).ReturnsAsync(ScheduleResult(true));

        // Act
        var result = await CreateAppWithDuels(duels.Object)
            .StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto { GamificationEnabled = true });

        // Assert
        result.isSuccess.Should().BeTrue();
        _insertedNext!.GamificationEnabled.Should().BeTrue();
        duels.Verify(d => d.ScheduleAsync(99, OwnerId), Times.Once);
    }

    [Fact]
    public async Task StartNextSeason_FalseRequest_DisablesEvenIfPreviousEnabledAndDoesNotSchedule()
    {
        // Arrange: la anterior la tiene encendida.
        var previous = SetupNextSeasonScenario(previousGamification: true);
        var duels = new Mock<IDuelApplication>();

        // Act
        var result = await CreateAppWithDuels(duels.Object)
            .StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto { GamificationEnabled = false });

        // Assert
        result.isSuccess.Should().BeTrue();
        _insertedNext!.GamificationEnabled.Should().BeFalse();
        duels.Verify(d => d.ScheduleAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        previous.GamificationEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task StartNextSeason_WithRequest_KeepsPreviousQuinielaGamificationUnchanged()
    {
        // Arrange
        var previous = SetupNextSeasonScenario(previousGamification: false);
        var duels = new Mock<IDuelApplication>();
        duels.Setup(d => d.ScheduleAsync(99, OwnerId)).ReturnsAsync(ScheduleResult(true));

        // Act
        await CreateAppWithDuels(duels.Object)
            .StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto { GamificationEnabled = true });

        // Assert
        previous.GamificationEnabled.Should().BeFalse();
        previous.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task StartNextSeason_WhenDuelScheduleReturnsFailure_SucceedsWithWarningAndNoRollback()
    {
        // Arrange
        SetupNextSeasonScenario(previousGamification: false);
        var duels = new Mock<IDuelApplication>();
        duels.Setup(d => d.ScheduleAsync(99, OwnerId)).ReturnsAsync(ScheduleResult(false, "sin jugadores"));

        // Act
        var result = await CreateAppWithDuels(duels.Object)
            .StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto { GamificationEnabled = true });

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Nueva temporada creada, pero no se pudieron sortear los duelos. Genéralos desde la pestaña Duelos.");
        _uow.Verify(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartNextSeason_WhenDuelScheduleThrows_SucceedsWithWarningAndNoRollback()
    {
        // Arrange
        SetupNextSeasonScenario(previousGamification: false);
        var duels = new Mock<IDuelApplication>();
        duels.Setup(d => d.ScheduleAsync(99, OwnerId)).ThrowsAsync(new InvalidOperationException("boom"));

        // Act
        var result = await CreateAppWithDuels(duels.Object)
            .StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto { GamificationEnabled = true });

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Nueva temporada creada, pero no se pudieron sortear los duelos. Genéralos desde la pestaña Duelos.");
        _uow.Verify(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartNextSeason_WhenDuelScheduleSucceeds_ReturnsStandardMessage()
    {
        // Arrange
        SetupNextSeasonScenario(previousGamification: false);
        var duels = new Mock<IDuelApplication>();
        duels.Setup(d => d.ScheduleAsync(99, OwnerId)).ReturnsAsync(ScheduleResult(true));

        // Act
        var result = await CreateAppWithDuels(duels.Object)
            .StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto { GamificationEnabled = true });

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Nueva temporada creada exitosamente.");
    }

    [Fact]
    public async Task StartNextSeason_DuelScheduleRunsAfterCommit()
    {
        // Arrange
        SetupNextSeasonScenario(previousGamification: false);
        var calls = new List<string>();
        _uow.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        _uow.Setup(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("commit")).Returns(Task.CompletedTask);
        var duels = new Mock<IDuelApplication>();
        duels.Setup(d => d.ScheduleAsync(99, OwnerId))
            .Callback(() => calls.Add("schedule"))
            .ReturnsAsync(ScheduleResult(true));

        // Act
        await CreateAppWithDuels(duels.Object)
            .StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto { GamificationEnabled = true });

        // Assert
        calls.Should().Equal("commit", "schedule");
    }

    [Fact]
    public async Task StartNextSeason_WithoutDuelApplication_StillSucceedsWhenGamificationEnabled()
    {
        // Arrange: el constructor sin IDuelApplication (parametro opcional) no debe romper la creacion.
        SetupNextSeasonScenario(previousGamification: false);

        // Act
        var result = await CreateApp().StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto { GamificationEnabled = true });

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Nueva temporada creada exitosamente.");
        _insertedNext!.GamificationEnabled.Should().BeTrue();
    }

    // ---------------- SPEC-032: las cartas se heredan al abrir temporada ----------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartNextSeason_CopiesCardsEnabled(bool cardsEnabled)
    {
        // Arrange: la quiniela anterior tiene las cartas encendidas o apagadas.
        var previous = SetupNextSeasonScenario(previousGamification: false);
        previous.CardsEnabled = cardsEnabled;

        // Act
        var result = await CreateApp().StartNextSeasonAsync(QuinielaId, OwnerId, new StartNextSeasonDto());

        // Assert
        result.isSuccess.Should().BeTrue();
        _insertedNext!.CardsEnabled.Should().Be(cardsEnabled);
        previous.CardsEnabled.Should().Be(cardsEnabled);
    }
}
