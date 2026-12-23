using Common;
using Domain.Entities;
using DTO.Season;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Seasons;
using Xunit;
using Match = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-033: permisos, reglas de temporada y textos de error de la administración de temporadas.</summary>
public class SeasonAdminApplicationTests
{
    private const int AdminId = 1;
    private const int MemberUserId = 2;
    private const int OwnerUserId = 3;
    private const int MxLeagueId = 1;
    private const int OtherLeagueId = 2;

    private const string NoAdminMessage = "Solo un administrador puede administrar las temporadas.";
    private const string NoSyncPermissionMessage = "No tienes permiso para sincronizar esta temporada.";
    private const string InvalidDataMessage = "Datos de la temporada inválidos.";
    private const string DuplicateMessage = "Ya existe esa temporada.";
    private const string SeasonNotFoundMessage = "Temporada no encontrada.";
    private const string NoMatchesMessage = "La temporada no tiene partidos cargados. Sincroniza el calendario antes de marcarla como vigente.";
    private const string EspnFailedWarning = "La temporada se creó, pero no se pudo cargar el calendario. Vuelve a sincronizar.";
    private const string L3Warning = "ESPN aún no publica partidos de esta temporada.";
    private const string IrregularWarning = "El calendario tiene jornadas incompletas. Revísalo antes de marcarla como vigente.";
    private const string IrregularSuffix = " El calendario tiene jornadas incompletas. Revísalo antes de marcarla como vigente.";

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<ILeagueRepository> _leagues = new();
    private readonly Mock<ISeasonRepository> _seasons = new();
    private readonly Mock<IWeekRepository> _weeks = new();
    private readonly Mock<IMatchRepository> _matches = new();
    private readonly Mock<IQuinielaRepository> _quinielas = new();
    private readonly Mock<IQuinielaMemberRepository> _members = new();
    private readonly Mock<IEspnSyncService> _espn = new();
    private readonly Mock<IAppLogger<SeasonAdminApplication>> _logger = new();

    public SeasonAdminApplicationTests()
    {
        _uow.SetupGet(u => u.Users).Returns(_users.Object);
        _uow.SetupGet(u => u.Leagues).Returns(_leagues.Object);
        _uow.SetupGet(u => u.Seasons).Returns(_seasons.Object);
        _uow.SetupGet(u => u.Weeks).Returns(_weeks.Object);
        _uow.SetupGet(u => u.Matches).Returns(_matches.Object);
        _uow.SetupGet(u => u.Quinielas).Returns(_quinielas.Object);
        _uow.SetupGet(u => u.QuinielaMembers).Returns(_members.Object);
        _uow.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        _uow.Setup(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        _uow.Setup(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        _users.Setup(u => u.GetAsync(It.IsAny<int>())).ReturnsAsync((User?)null);
        _leagues.Setup(l => l.GetAllAsync()).ReturnsAsync(new List<League> { MxLeague(), OtherLeague() });
        _leagues.Setup(l => l.GetAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => new[] { MxLeague(), OtherLeague() }.FirstOrDefault(l => l.Id == id));
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>());
        _weeks.Setup(w => w.GetBySeasonIdAsync(It.IsAny<int>())).ReturnsAsync(new List<Week>());
        _matches.Setup(m => m.GetBySeasonIdAsync(It.IsAny<int>())).ReturnsAsync(new List<Match>());
        _members.Setup(m => m.GetByUserIdAsync(It.IsAny<int>())).ReturnsAsync(new List<QuinielaMember>());
        _quinielas.Setup(q => q.GetByLeagueIdAsync(It.IsAny<int>())).ReturnsAsync(new List<Quiniela>());
        _espn.Setup(e => e.SyncFullSeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(true, 17, 153, 18, "L1_CALENDAR", null));
    }

    private SeasonAdminApplication CreateSut() => new(_uow.Object, _espn.Object, _logger.Object);

    // ---------- Fixtures ----------

    private static League MxLeague() => new() { Id = MxLeagueId, Code = "mex.1", Name = "Liga MX", Country = "México", WeeksCount = 17, Active = true };

    private static League OtherLeague() => new() { Id = OtherLeagueId, Code = "uefa.champions", Name = "Champions", WeeksCount = 8, Active = true };

    private static Season MakeSeason(int id, int leagueId, int year, int type, string name, bool current = false, bool finished = false) => new()
    {
        Id = id,
        LeagueId = leagueId,
        Year = year,
        SeasonType = type,
        Name = name,
        IsCurrent = current,
        IsFinished = finished,
        Active = true
    };

    private static List<Week> MakeWeeks(int seasonId, int count) => Enumerable.Range(1, count)
        .Select(i => new Week { Id = seasonId * 100 + i, SeasonId = seasonId, WeekNumber = i, Active = true })
        .ToList();

    private static List<Match> MakeMatches(int count) => Enumerable.Range(1, count)
        .Select(i => new Match { Id = i, Active = true })
        .ToList();

    private void SetupUser(int id, string role) =>
        _users.Setup(u => u.GetAsync(id)).ReturnsAsync(new User { Id = id, Role = role, Active = true });

    private void SetupMembership(int userId, int quinielaId, string role) =>
        _members.Setup(m => m.GetByUserIdAsync(userId)).ReturnsAsync(new List<QuinielaMember>
        {
            new() { UserId = userId, QuinielaId = quinielaId, Role = role, Active = true }
        });

    private void SetupQuinielaInLeague(int leagueId, int quinielaId) =>
        _quinielas.Setup(q => q.GetByLeagueIdAsync(leagueId)).ReturnsAsync(new List<Quiniela>
        {
            new() { Id = quinielaId, LeagueId = leagueId, Active = true }
        });

    private void VerifyNoWrites()
    {
        _seasons.Verify(s => s.InsertAsync(It.IsAny<Season>()), Times.Never);
        _seasons.Verify(s => s.UpdateAsync(It.IsAny<Season>()), Times.Never);
        _espn.Verify(e => e.SyncFullSeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>Excepción con el mismo nombre que la de EF Core; UseCases la detecta por nombre de tipo.</summary>
    private sealed class DbUpdateException : Exception
    {
        public DbUpdateException(string message) : base(message) { }
    }

    // ---------- Sugerencia de la siguiente temporada (R-2) ----------

    [Fact]
    public async Task GetNextSuggestionAsync_AfterApertura2026_SuggestsClausura2027()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>
        {
            MakeSeason(1, MxLeagueId, 2025, 2, "Apertura 2025"),
            MakeSeason(2, MxLeagueId, 2026, 1, "Clausura 2026"),
            MakeSeason(3, MxLeagueId, 2026, 2, "Apertura 2026")
        });

        // Act
        var result = await CreateSut().GetNextSuggestionAsync(MxLeagueId, AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.Should().BeEquivalentTo(new NextSeasonSuggestionDto(MxLeagueId, "Clausura 2027", 2027, 1));
    }

    [Fact]
    public async Task GetNextSuggestionAsync_AfterClausura2027_SuggestsApertura2027()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>
        {
            MakeSeason(3, MxLeagueId, 2026, 2, "Apertura 2026"),
            MakeSeason(4, MxLeagueId, 2027, 1, "Clausura 2027")
        });

        // Act
        var result = await CreateSut().GetNextSuggestionAsync(MxLeagueId, AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data!.Name.Should().Be("Apertura 2027");
        result.Data.Year.Should().Be(2027);
        result.Data.SeasonType.Should().Be(2);
    }

    [Fact]
    public async Task GetNextSuggestionAsync_SameYearClausuraAndApertura_UsesApertura2026AsLast()
    {
        // Arrange: el tipo 2 (Apertura) va después del 1 (Clausura) en el mismo año
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>
        {
            MakeSeason(1, MxLeagueId, 2026, 1, "Clausura 2026"),
            MakeSeason(2, MxLeagueId, 2026, 2, "Apertura 2026")
        });

        // Act
        var result = await CreateSut().GetNextSuggestionAsync(MxLeagueId, AdminId);

        // Assert
        result.Data!.Name.Should().Be("Clausura 2027");
    }

    [Fact]
    public async Task GetNextSuggestionAsync_Member_IsDeniedWithoutReadingSeasons()
    {
        // Arrange
        SetupUser(MemberUserId, "USER");

        // Act
        var result = await CreateSut().GetNextSuggestionAsync(MxLeagueId, MemberUserId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(NoAdminMessage);
        _seasons.Verify(s => s.GetAllAsync(), Times.Never);
    }

    [Fact]
    public async Task GetNextSuggestionAsync_OwnerOfTheLeague_IsDenied()
    {
        // Arrange: crear y marcar vigente son solo de ADMIN, aunque sea OWNER de la liga
        SetupUser(OwnerUserId, "USER");
        SetupMembership(OwnerUserId, 10, "OWNER");
        SetupQuinielaInLeague(MxLeagueId, 10);

        // Act
        var result = await CreateSut().GetNextSuggestionAsync(MxLeagueId, OwnerUserId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(NoAdminMessage);
    }

    [Fact]
    public async Task GetNextSuggestionAsync_LeagueNotFound_ReturnsMessage()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().GetNextSuggestionAsync(99, AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Liga no encontrada.");
    }

    [Fact]
    public async Task GetNextSuggestionAsync_NotLigaMx_ReturnsMessage()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().GetNextSuggestionAsync(OtherLeagueId, AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Por ahora solo se pueden crear temporadas de Liga MX.");
    }

    // ---------- Crear temporada (R-1, R-2, R-3) ----------

    [Fact]
    public async Task CreateAsync_Admin_InsertsInactiveSeasonWithoutDatesAndSyncsCalendar()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        Season? inserted = null;
        _seasons.Setup(s => s.InsertAsync(It.IsAny<Season>()))
            .Callback<Season>(s => { s.Id = 90; inserted = s; })
            .ReturnsAsync(true);
        _weeks.Setup(w => w.GetBySeasonIdAsync(90)).ReturnsAsync(MakeWeeks(90, 17));
        _matches.Setup(m => m.GetBySeasonIdAsync(90)).ReturnsAsync(MakeMatches(153));

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "  Clausura 2027  ", 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Temporada creada.");
        inserted.Should().NotBeNull();
        inserted!.Name.Should().Be("Clausura 2027");
        inserted.LeagueId.Should().Be(MxLeagueId);
        inserted.Year.Should().Be(2027);
        inserted.SeasonType.Should().Be(1);
        inserted.IsCurrent.Should().BeFalse();
        inserted.Active.Should().BeTrue();
        inserted.StartDate.Should().BeNull();
        inserted.EndDate.Should().BeNull();
        result.Data!.Season.IsCurrent.Should().BeFalse();
        result.Data.WeeksCount.Should().Be(17);
        result.Data.MatchesCount.Should().Be(153);
        result.Data.Warning.Should().BeNull();
        _espn.Verify(e => e.SyncFullSeasonAsync(90, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_Member_IsDeniedAndWritesNothing()
    {
        // Arrange
        SetupUser(MemberUserId, "USER");

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027", 2027, 1), MemberUserId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(NoAdminMessage);
        VerifyNoWrites();
    }

    [Fact]
    public async Task CreateAsync_OwnerOfTheLeague_IsDeniedAndWritesNothing()
    {
        // Arrange
        SetupUser(OwnerUserId, "USER");
        SetupMembership(OwnerUserId, 10, "OWNER");
        SetupQuinielaInLeague(MxLeagueId, 10);

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027", 2027, 1), OwnerUserId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(NoAdminMessage);
        VerifyNoWrites();
    }

    [Theory]
    [InlineData("", 2027, 1)]
    [InlineData("   ", 2027, 1)]
    [InlineData("Clausura", 2025, 1)]
    [InlineData("Clausura", 2101, 1)]
    [InlineData("Clausura", 2027, 0)]
    [InlineData("Clausura", 2027, 3)]
    public async Task CreateAsync_InvalidData_ReturnsValidationMessageAndWritesNothing(string name, int year, int type)
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, name, year, type), AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(InvalidDataMessage);
        VerifyNoWrites();
    }

    [Fact]
    public async Task CreateAsync_NameLongerThan100Characters_ReturnsValidationMessage()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, new string('a', 101), 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(InvalidDataMessage);
        VerifyNoWrites();
    }

    [Fact]
    public async Task CreateAsync_NullRequest_ReturnsValidationMessage()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().CreateAsync(null!, AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(InvalidDataMessage);
    }

    [Fact]
    public async Task CreateAsync_LeagueNotFound_ReturnsMessage()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(99, "Clausura 2027", 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Liga no encontrada.");
        VerifyNoWrites();
    }

    [Fact]
    public async Task CreateAsync_NotLigaMx_ReturnsMessage()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(OtherLeagueId, "Temporada 2027", 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Por ahora solo se pueden crear temporadas de Liga MX.");
        VerifyNoWrites();
    }

    [Fact]
    public async Task CreateAsync_SameLeagueYearAndType_ReturnsDuplicate()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>
        {
            MakeSeason(5, MxLeagueId, 2027, 1, "Clausura 2027")
        });

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027 bis", 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(DuplicateMessage);
        VerifyNoWrites();
    }

    [Fact]
    public async Task CreateAsync_UniqueIndexViolationOnInsert_ReturnsDuplicate()
    {
        // Arrange: una petición paralela ganó la carrera y el índice único lo rechazó
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.InsertAsync(It.IsAny<Season>()))
            .ThrowsAsync(new InvalidOperationException("save failed", new DbUpdateException("duplicate key")));

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027", 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(DuplicateMessage);
        _espn.Verify(e => e.SyncFullSeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_OtherInsertException_IsRethrown()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.InsertAsync(It.IsAny<Season>())).ThrowsAsync(new InvalidOperationException("conexión perdida"));

        // Act
        var act = () => CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027", 2027, 1), AdminId);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task CreateAsync_EspnThrows_SeasonStaysCreatedWithWarning()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.InsertAsync(It.IsAny<Season>()))
            .Callback<Season>(s => s.Id = 90)
            .ReturnsAsync(true);
        _espn.Setup(e => e.SyncFullSeasonAsync(90, It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("timeout"));

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027", 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data!.Warning.Should().Be(EspnFailedWarning);
        _seasons.Verify(s => s.InsertAsync(It.IsAny<Season>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_EspnFailsWithoutException_WarnsAndKeepsSeason()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.InsertAsync(It.IsAny<Season>())).Callback<Season>(s => s.Id = 90).ReturnsAsync(true);
        _espn.Setup(e => e.SyncFullSeasonAsync(90, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(false, 0, 0, 0, "ERROR", "ESPN 503"));

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027", 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data!.Warning.Should().Be(EspnFailedWarning);
    }

    [Fact]
    public async Task CreateAsync_L3Fallback_WarnsNoMatchesPublished()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.InsertAsync(It.IsAny<Season>())).Callback<Season>(s => s.Id = 90).ReturnsAsync(true);
        _espn.Setup(e => e.SyncFullSeasonAsync(90, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(true, 17, 0, 0, "L3_CONFIG", null));

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027", 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data!.Warning.Should().Be(L3Warning);
    }

    [Fact]
    public async Task CreateAsync_IrregularCalendar_WarnsIrregular()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.InsertAsync(It.IsAny<Season>())).Callback<Season>(s => s.Id = 90).ReturnsAsync(true);
        _espn.Setup(e => e.SyncFullSeasonAsync(90, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(true, 19, 153, 18, "L1_CALENDAR", null, IrregularCalendar: true));

        // Act
        var result = await CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027", 2027, 1), AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data!.Warning.Should().Be(IrregularWarning);
    }

    [Fact]
    public async Task CreateAsync_CancelledRequest_RethrowsCancellation()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.InsertAsync(It.IsAny<Season>())).Callback<Season>(s => s.Id = 90).ReturnsAsync(true);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _espn.Setup(e => e.SyncFullSeasonAsync(90, cts.Token)).ThrowsAsync(new OperationCanceledException(cts.Token));

        // Act
        var act = () => CreateSut().CreateAsync(new CreateSeasonDto(MxLeagueId, "Clausura 2027", 2027, 1), AdminId, cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ---------- Volver a sincronizar (R-1) ----------

    [Fact]
    public async Task SyncAsync_SeasonNotFound_ReturnsMessage()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().SyncAsync(404, AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(SeasonNotFoundMessage);
    }

    [Fact]
    public async Task SyncAsync_Member_IsDeniedAndDoesNotSync()
    {
        // Arrange
        _seasons.Setup(s => s.GetAsync(7)).ReturnsAsync(MakeSeason(7, MxLeagueId, 2027, 1, "Clausura 2027"));
        SetupUser(MemberUserId, "USER");
        SetupMembership(MemberUserId, 10, "MEMBER");
        SetupQuinielaInLeague(MxLeagueId, 10);

        // Act
        var result = await CreateSut().SyncAsync(7, MemberUserId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(NoSyncPermissionMessage);
        _espn.Verify(e => e.SyncFullSeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SyncAsync_OwnerOfOtherLeague_IsDenied()
    {
        // Arrange
        _seasons.Setup(s => s.GetAsync(7)).ReturnsAsync(MakeSeason(7, MxLeagueId, 2027, 1, "Clausura 2027"));
        SetupUser(OwnerUserId, "USER");
        SetupMembership(OwnerUserId, 20, "OWNER");
        SetupQuinielaInLeague(OtherLeagueId, 20);
        SetupQuinielaInLeague(MxLeagueId, 10);

        // Act
        var result = await CreateSut().SyncAsync(7, OwnerUserId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(NoSyncPermissionMessage);
        _espn.Verify(e => e.SyncFullSeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SyncAsync_OwnerOfTheLeague_IsAllowed()
    {
        // Arrange
        _seasons.Setup(s => s.GetAsync(7)).ReturnsAsync(MakeSeason(7, MxLeagueId, 2027, 1, "Clausura 2027"));
        SetupUser(OwnerUserId, "USER");
        SetupMembership(OwnerUserId, 10, "OWNER");
        SetupQuinielaInLeague(MxLeagueId, 10);

        // Act
        var result = await CreateSut().SyncAsync(7, OwnerUserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        _espn.Verify(e => e.SyncFullSeasonAsync(7, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SyncAsync_Admin_IsAllowedWithoutMembershipLookup()
    {
        // Arrange
        _seasons.Setup(s => s.GetAsync(7)).ReturnsAsync(MakeSeason(7, MxLeagueId, 2027, 1, "Clausura 2027"));
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().SyncAsync(7, AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Temporada sincronizada desde calendario ESPN. 17 jornadas, 153 partidos.");
        _members.Verify(m => m.GetByUserIdAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task SyncAsync_L1_CuentaPartidosNuevosMasActualizados()
    {
        // Arrange (SPEC-035 R2): 153 nuevos y 10 actualizados se muestran como 163 partidos.
        _seasons.Setup(s => s.GetAsync(7)).ReturnsAsync(MakeSeason(7, MxLeagueId, 2027, 1, "Clausura 2027"));
        SetupUser(AdminId, "ADMIN");
        _espn.Setup(e => e.SyncFullSeasonAsync(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(true, 17, 153, 18, "L1_CALENDAR", null, MatchesUpdated: 10));

        // Act
        var result = await CreateSut().SyncAsync(7, AdminId);

        // Assert
        result.Message.Should().Be("Temporada sincronizada desde calendario ESPN. 17 jornadas, 163 partidos.");
    }

    [Fact]
    public async Task SyncAsync_IrregularCalendar_AppendsWarningToMessage()
    {
        // Arrange
        _seasons.Setup(s => s.GetAsync(7)).ReturnsAsync(MakeSeason(7, MxLeagueId, 2027, 1, "Clausura 2027"));
        SetupUser(AdminId, "ADMIN");
        _espn.Setup(e => e.SyncFullSeasonAsync(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(true, 19, 153, 18, "L1_CALENDAR", null, IrregularCalendar: true));

        // Act
        var result = await CreateSut().SyncAsync(7, AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().EndWith(IrregularSuffix);
    }

    [Fact]
    public async Task SyncAsync_ErrorFallback_ReturnsFailureWithEspnMessage()
    {
        // Arrange
        _seasons.Setup(s => s.GetAsync(7)).ReturnsAsync(MakeSeason(7, MxLeagueId, 2027, 1, "Clausura 2027"));
        SetupUser(AdminId, "ADMIN");
        _espn.Setup(e => e.SyncFullSeasonAsync(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(false, 0, 0, 0, "ERROR", "ESPN 503"));

        // Act
        var result = await CreateSut().SyncAsync(7, AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("ESPN 503");
        result.Data.Should().NotBeNull();
    }

    // ---------- Marcar vigente (R-4) ----------

    [Fact]
    public async Task SetCurrentAsync_Member_IsDeniedAndWritesNothing()
    {
        // Arrange
        SetupUser(MemberUserId, "USER");

        // Act
        var result = await CreateSut().SetCurrentAsync(2, MemberUserId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(NoAdminMessage);
        _uow.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        _seasons.Verify(s => s.UpdateAsync(It.IsAny<Season>()), Times.Never);
    }

    [Fact]
    public async Task SetCurrentAsync_OwnerOfTheLeague_IsDeniedAndWritesNothing()
    {
        // Arrange
        SetupUser(OwnerUserId, "USER");
        SetupMembership(OwnerUserId, 10, "OWNER");
        SetupQuinielaInLeague(MxLeagueId, 10);

        // Act
        var result = await CreateSut().SetCurrentAsync(2, OwnerUserId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(NoAdminMessage);
        _seasons.Verify(s => s.UpdateAsync(It.IsAny<Season>()), Times.Never);
    }

    [Fact]
    public async Task SetCurrentAsync_SeasonInactiveOrMissing_ReturnsNotFound()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        var inactive = MakeSeason(2, MxLeagueId, 2027, 1, "Clausura 2027");
        inactive.Active = false;
        _seasons.Setup(s => s.GetAsync(2)).ReturnsAsync(inactive);

        // Act
        var inactiveResult = await CreateSut().SetCurrentAsync(2, AdminId);
        var missingResult = await CreateSut().SetCurrentAsync(404, AdminId);

        // Assert
        inactiveResult.Message.Should().Be(SeasonNotFoundMessage);
        missingResult.Message.Should().Be(SeasonNotFoundMessage);
        _seasons.Verify(s => s.UpdateAsync(It.IsAny<Season>()), Times.Never);
    }

    [Fact]
    public async Task SetCurrentAsync_SeasonWithoutMatches_ReturnsMessageAndWritesNothing()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        _seasons.Setup(s => s.GetAsync(2)).ReturnsAsync(MakeSeason(2, MxLeagueId, 2027, 1, "Clausura 2027"));
        _matches.Setup(m => m.GetBySeasonIdAsync(2)).ReturnsAsync(new List<Match>());

        // Act
        var result = await CreateSut().SetCurrentAsync(2, AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(NoMatchesMessage);
        _seasons.Verify(s => s.UpdateAsync(It.IsAny<Season>()), Times.Never);
        _uow.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetCurrentAsync_Admin_ClearsOtherCurrentInLeagueOnlyAndMarksTarget()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        var apertura = MakeSeason(1, MxLeagueId, 2026, 2, "Apertura 2026", current: true);
        var clausura = MakeSeason(2, MxLeagueId, 2027, 1, "Clausura 2027");
        var championsCurrent = MakeSeason(3, OtherLeagueId, 2026, 1, "Champions 2026", current: true);
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { apertura, clausura, championsCurrent });
        _seasons.Setup(s => s.GetAsync(1)).ReturnsAsync(apertura);
        _seasons.Setup(s => s.GetAsync(2)).ReturnsAsync(clausura);
        _matches.Setup(m => m.GetBySeasonIdAsync(2)).ReturnsAsync(MakeMatches(153));
        _seasons.Setup(s => s.UpdateAsync(It.IsAny<Season>())).ReturnsAsync(true);

        // Act
        var result = await CreateSut().SetCurrentAsync(2, AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Temporada vigente actualizada.");
        result.Data!.IsCurrent.Should().BeTrue();
        apertura.IsCurrent.Should().BeFalse();
        clausura.IsCurrent.Should().BeTrue();
        championsCurrent.IsCurrent.Should().BeTrue();
        _seasons.Verify(s => s.UpdateAsync(It.Is<Season>(x => x.Id == 3)), Times.Never);
        _uow.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _uow.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _uow.Verify(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetCurrentAsync_UpdateFailsMidway_RollsBackAndReportsFailure()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");
        var apertura = MakeSeason(1, MxLeagueId, 2026, 2, "Apertura 2026", current: true);
        var clausura = MakeSeason(2, MxLeagueId, 2027, 1, "Clausura 2027");
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { apertura, clausura });
        _seasons.Setup(s => s.GetAsync(1)).ReturnsAsync(apertura);
        _seasons.Setup(s => s.GetAsync(2)).ReturnsAsync(clausura);
        _matches.Setup(m => m.GetBySeasonIdAsync(2)).ReturnsAsync(MakeMatches(153));
        _seasons.Setup(s => s.UpdateAsync(It.Is<Season>(x => x.Id == 2))).ThrowsAsync(new InvalidOperationException("db caída"));

        // Act
        var result = await CreateSut().SetCurrentAsync(2, AdminId);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("No se pudo cambiar la temporada vigente.");
        _uow.Verify(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _uow.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- Listado (H-D) ----------

    [Fact]
    public async Task GetSeasonsAsync_CurrentAndFinished_ReportsFinishedAndCountsWeeksUpToLeagueLimit()
    {
        // Arrange
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>
        {
            MakeSeason(1, MxLeagueId, 2026, 2, "Apertura 2026", current: true, finished: true)
        });
        _weeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(MakeWeeks(1, 18));

        // Act
        var result = await CreateSut().GetSeasonsAsync(MxLeagueId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().Be("Temporadas obtenidas.");
        var dto = result.Data!.Single();
        dto.IsCurrent.Should().BeTrue();
        dto.IsFinished.Should().BeTrue();
        dto.Status.Should().Be("FINISHED");
        dto.WeeksCount.Should().Be(17);
    }

    [Fact]
    public async Task GetSeasonsAsync_LigaDeProveedorSinJornadasFijas_CuentaTodasLasJornadas()
    {
        // Arrange: liga PANDASCORE con WeeksCount 17 y 20 jornadas cargadas; no se recorta por WeeksCount (SPEC-028)
        const int pandaLeagueId = 90;
        var pandaLeague = new League { Id = pandaLeagueId, Code = "lck", Name = "LCK", WeeksCount = 17, Provider = "PANDASCORE", Active = true };
        _leagues.Setup(l => l.GetAllAsync()).ReturnsAsync(new List<League> { pandaLeague });
        _leagues.Setup(l => l.GetAsync(pandaLeagueId)).ReturnsAsync(pandaLeague);
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>
        {
            MakeSeason(90, pandaLeagueId, 2026, 2, "LCK Summer 2026", current: true)
        });
        _weeks.Setup(w => w.GetBySeasonIdAsync(90)).ReturnsAsync(MakeWeeks(90, 20));

        // Act
        var result = await CreateSut().GetSeasonsAsync(pandaLeagueId);

        // Assert
        result.Data!.Single().WeeksCount.Should().Be(20);
    }

    [Fact]
    public async Task GetSeasonsAsync_LigaEspnConMasJornadasQueSuTope_RecortaAlWeeksCount()
    {
        // Arrange: liga ESPN con WeeksCount 17 y 20 jornadas cargadas: el tope regular sigue aplicando
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>
        {
            MakeSeason(91, MxLeagueId, 2026, 2, "Apertura 2026", current: true)
        });
        _weeks.Setup(w => w.GetBySeasonIdAsync(91)).ReturnsAsync(MakeWeeks(91, 20));

        // Act
        var result = await CreateSut().GetSeasonsAsync(MxLeagueId);

        // Assert
        result.Data!.Single().WeeksCount.Should().Be(17);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetSeasonsAsync_PastSeason_IsClosedOnlyWhenAnAdminFinishedIt(bool closed)
    {
        // Arrange: ya pasó por año y otra es la vigente, así que IsFinished es true en ambos casos
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>
        {
            MakeSeason(1, MxLeagueId, 2020, 2, "Apertura 2020", finished: closed),
            MakeSeason(2, MxLeagueId, 2021, 1, "Clausura 2021", current: true)
        });

        // Act
        var result = await CreateSut().GetSeasonsAsync(MxLeagueId);

        // Assert
        var past = result.Data!.Single(s => s.Id == 1);
        past.IsFinished.Should().BeTrue();
        past.IsClosed.Should().Be(closed);
    }

    [Fact]
    public async Task GetSeasonsAsync_FinishedSilently_ExposesFlag()
    {
        // Arrange
        var season = MakeSeason(1, MxLeagueId, 2026, 2, "Apertura 2026", finished: true);
        season.FinishedSilently = true;
        _seasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });

        // Act
        var result = await CreateSut().GetSeasonsAsync(MxLeagueId);

        // Assert
        var dto = result.Data!.Single();
        dto.FinishedSilently.Should().BeTrue();
        dto.IsFinished.Should().BeTrue();
    }

    // ---------- Permisos SPEC-035: IsGlobalAdminAsync y CanSyncWeekAsync (R1) ----------

    private void SetupWeek(int weekId, int seasonId, int seasonLeagueId)
    {
        _weeks.Setup(w => w.GetAsync(weekId)).ReturnsAsync(new Week { Id = weekId, SeasonId = seasonId, WeekNumber = 3, Active = true });
        _seasons.Setup(s => s.GetAsync(seasonId)).ReturnsAsync(MakeSeason(seasonId, seasonLeagueId, 2027, 1, "Clausura 2027"));
    }

    [Fact]
    public async Task IsGlobalAdminAsync_ActiveAdmin_ReturnsTrue()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().IsGlobalAdminAsync(AdminId);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task IsGlobalAdminAsync_OwnerOfQuiniela_ReturnsFalse()
    {
        // Arrange
        SetupUser(OwnerUserId, "USER");
        SetupMembership(OwnerUserId, 10, "OWNER");
        SetupQuinielaInLeague(MxLeagueId, 10);

        // Act
        var result = await CreateSut().IsGlobalAdminAsync(OwnerUserId);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task IsGlobalAdminAsync_InactiveAdmin_ReturnsFalse()
    {
        // Arrange
        _users.Setup(u => u.GetAsync(AdminId)).ReturnsAsync(new User { Id = AdminId, Role = "ADMIN", Active = false });

        // Act
        var result = await CreateSut().IsGlobalAdminAsync(AdminId);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanSyncWeekAsync_OwnerOfQuinielaInLeague_ReturnsTrue()
    {
        // Arrange
        SetupUser(OwnerUserId, "USER");
        SetupMembership(OwnerUserId, 10, "OWNER");
        SetupQuinielaInLeague(MxLeagueId, 10);
        SetupWeek(300, 3, MxLeagueId);

        // Act
        var result = await CreateSut().CanSyncWeekAsync(300, OwnerUserId);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task CanSyncWeekAsync_AdminOfQuinielaInLeague_ReturnsTrue()
    {
        // Arrange
        SetupUser(OwnerUserId, "USER");
        _members.Setup(m => m.GetByUserIdAsync(OwnerUserId)).ReturnsAsync(new List<QuinielaMember>
        {
            new() { UserId = OwnerUserId, QuinielaId = 10, Role = "ADMIN", Active = true }
        });
        SetupQuinielaInLeague(MxLeagueId, 10);
        SetupWeek(300, 3, MxLeagueId);

        // Act
        var result = await CreateSut().CanSyncWeekAsync(300, OwnerUserId);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task CanSyncWeekAsync_OwnerOfOtherLeague_ReturnsFalse()
    {
        // Arrange: la jornada es de Liga MX; el dueño solo tiene quiniela de la otra liga
        SetupUser(OwnerUserId, "USER");
        SetupMembership(OwnerUserId, 20, "OWNER");
        SetupQuinielaInLeague(OtherLeagueId, 20);
        SetupWeek(300, 3, MxLeagueId);

        // Act
        var result = await CreateSut().CanSyncWeekAsync(300, OwnerUserId);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanSyncWeekAsync_CommonMember_ReturnsFalse()
    {
        // Arrange
        SetupUser(MemberUserId, "USER");
        SetupMembership(MemberUserId, 10, "MEMBER");
        SetupQuinielaInLeague(MxLeagueId, 10);
        SetupWeek(300, 3, MxLeagueId);

        // Act
        var result = await CreateSut().CanSyncWeekAsync(300, MemberUserId);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanSyncWeekAsync_InactiveMembership_ReturnsFalse()
    {
        // Arrange: el dueño tiene la membresía dada de baja
        SetupUser(OwnerUserId, "USER");
        _members.Setup(m => m.GetByUserIdAsync(OwnerUserId)).ReturnsAsync(new List<QuinielaMember>
        {
            new() { UserId = OwnerUserId, QuinielaId = 10, Role = "OWNER", Active = false }
        });
        SetupQuinielaInLeague(MxLeagueId, 10);
        SetupWeek(300, 3, MxLeagueId);

        // Act
        var result = await CreateSut().CanSyncWeekAsync(300, OwnerUserId);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanSyncWeekAsync_InactiveGlobalAdmin_ReturnsFalse()
    {
        // Arrange: ADMIN inactivo sin quinielas propias
        _users.Setup(u => u.GetAsync(AdminId)).ReturnsAsync(new User { Id = AdminId, Role = "ADMIN", Active = false });
        SetupWeek(300, 3, MxLeagueId);

        // Act
        var result = await CreateSut().CanSyncWeekAsync(300, AdminId);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanSyncWeekAsync_WeekNotFound_ReturnsFalse()
    {
        // Arrange: el dueño existe, pero la jornada no
        SetupUser(OwnerUserId, "USER");
        SetupMembership(OwnerUserId, 10, "OWNER");
        SetupQuinielaInLeague(MxLeagueId, 10);
        _weeks.Setup(w => w.GetAsync(404)).ReturnsAsync((Week?)null);

        // Act
        var result = await CreateSut().CanSyncWeekAsync(404, OwnerUserId);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanSyncWeekAsync_Admin_ReturnsTrueWithoutReadingTheWeek()
    {
        // Arrange
        SetupUser(AdminId, "ADMIN");

        // Act
        var result = await CreateSut().CanSyncWeekAsync(300, AdminId);

        // Assert
        result.Should().BeTrue();
        _weeks.Verify(w => w.GetAsync(It.IsAny<int>()), Times.Never);
    }
}
