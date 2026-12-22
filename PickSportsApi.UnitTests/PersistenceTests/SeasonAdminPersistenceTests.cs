using Common;
using Domain.Entities;
using DTO.Season;
using FluentAssertions;
using Interface.UseCases;
using Microsoft.EntityFrameworkCore;
using Moq;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using UseCases.Seasons;
using Xunit;
using Match = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.PersistenceTests;

/// <summary>SPEC-033: el cambio de vigente y el alta de temporadas deben verse en el almacén real (EF InMemory), no solo en mocks.</summary>
public class SeasonAdminPersistenceTests : IDisposable
{
    private const int AdminId = 1;
    private const int MxLeagueId = 1;
    private const int OtherLeagueId = 2;

    private readonly ApplicationDbContext _context;
    private readonly Mock<IEspnSyncService> _espn = new();
    private readonly Mock<IAppLogger<SeasonAdminApplication>> _logger = new();

    public SeasonAdminPersistenceTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new ApplicationDbContext(options, new AuditableEntitySaveChangesInterceptor());

        _context.Leagues.Add(new League { Id = MxLeagueId, Code = "mex.1", Name = "Liga MX", Country = "México", EspnApiPath = "sports/soccer/mex.1", WeeksCount = 17, Active = true });
        _context.Leagues.Add(new League { Id = OtherLeagueId, Code = "uefa.champions", Name = "Champions", EspnApiPath = "sports/soccer/uefa.champions", WeeksCount = 8, Active = true });
        _context.Users.Add(new User { Id = AdminId, Username = "admin", Email = "a@x", PasswordHash = "x", DisplayName = "Admin", Role = "ADMIN", Active = true });
        _context.Seasons.Add(new Season { Id = 1, LeagueId = MxLeagueId, Year = 2026, SeasonType = 2, Name = "Apertura 2026", IsCurrent = true, Active = true });
        _context.Seasons.Add(new Season { Id = 2, LeagueId = MxLeagueId, Year = 2027, SeasonType = 1, Name = "Clausura 2027", IsCurrent = false, Active = true });
        _context.Seasons.Add(new Season { Id = 3, LeagueId = OtherLeagueId, Year = 2026, SeasonType = 1, Name = "Champions 2026", IsCurrent = true, Active = true });
        _context.Weeks.Add(new Week { Id = 20, SeasonId = 2, WeekNumber = 1, Name = "Jornada 1", Active = true });
        _context.Teams.Add(new Team { Id = 1, LeagueId = MxLeagueId, EspnTeamId = "1", Name = "Local", Abbreviation = "LOC", DisplayName = "Local FC", Active = true });
        _context.Teams.Add(new Team { Id = 2, LeagueId = MxLeagueId, EspnTeamId = "2", Name = "Visita", Abbreviation = "VIS", DisplayName = "Visita FC", Active = true });
        _context.Matches.Add(new Match { Id = 200, WeekId = 20, EspnGameId = "e1", HomeTeamId = 1, AwayTeamId = 2, Active = true });
        _context.SaveChanges();

        _espn.Setup(e => e.SyncFullSeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(true, 17, 153, 18, "L1_CALENDAR", null));
    }

    private SeasonAdminApplication CreateSut() =>
        new(new UnitOfWork(_context), _espn.Object, _logger.Object);

    public void Dispose() => _context.Dispose();

    [Fact]
    public async Task SetCurrentAsync_LeavesExactlyOneCurrentInLeagueAndDoesNotTouchOtherLeagues()
    {
        // Arrange: Apertura 2026 es la vigente de Liga MX; la Champions tiene su propia vigente
        // Act
        var result = await CreateSut().SetCurrentAsync(2, AdminId);

        // Assert
        result.isSuccess.Should().BeTrue();
        var stored = await _context.Seasons.AsNoTracking().ToListAsync();
        stored.Where(s => s.LeagueId == MxLeagueId && s.IsCurrent).Select(s => s.Id).Should().Equal(2);
        stored.Single(s => s.Id == 3).IsCurrent.Should().BeTrue();
    }

    [Fact]
    public async Task CreateAsync_PersistsActiveSeasonThatIsListedWithoutBecomingCurrent()
    {
        // Arrange: la Apertura 2026 existe y Clausura 2027 es nueva
        var sut = CreateSut();

        // Act
        var created = await sut.CreateAsync(new CreateSeasonDto(MxLeagueId, "Apertura 2027", 2027, 2), AdminId);
        var listed = await sut.GetSeasonsAsync(MxLeagueId);

        // Assert
        created.isSuccess.Should().BeTrue();
        var row = await _context.Seasons.AsNoTracking().SingleAsync(s => s.Name == "Apertura 2027");
        row.Active.Should().BeTrue();
        row.IsCurrent.Should().BeFalse();
        row.StartDate.Should().BeNull();
        row.EndDate.Should().BeNull();
        listed.Data!.Should().Contain(s => s.Id == row.Id && s.Name == "Apertura 2027" && !s.IsCurrent);
        listed.Data!.Should().Contain(s => s.Id == 1 && s.IsCurrent);
    }
}
