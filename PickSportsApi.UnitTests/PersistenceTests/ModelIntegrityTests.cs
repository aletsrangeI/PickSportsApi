using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Persistence.Context;
using Persistence.Initialization;
using Persistence.Interceptors;
using Persistence.Repositories;
using Xunit;

namespace PickSportsApi.UnitTests.PersistenceTests;

public class ModelIntegrityTests : IDisposable
{
    private readonly ApplicationDbContext _context;

    public ModelIntegrityTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        var interceptor = new AuditableEntitySaveChangesInterceptor();
        _context = new ApplicationDbContext(options, interceptor);
    }

    [Fact]
    public async Task DatabaseInitializer_SeedsSportsAndLeaguesCorrectly()
    {
        // Arrange
        var initializer = new DatabaseInitializer(_context, new NullLogger<DatabaseInitializer>());

        // Act
        await initializer.SeedAsync();

        // Assert
        var sports = await _context.Sports.ToListAsync();
        Assert.Equal(4, sports.Count);
        Assert.Contains(sports, s => s.Code == "SOCCER" && s.HasDraw);
        Assert.Contains(sports, s => s.Code == "NFL" && !s.HasDraw);
        Assert.Contains(sports, s => s.Code == "HOCKEY" && !s.HasDraw);
        Assert.Contains(sports, s => s.Code == "ESPORTS_LOL" && !s.HasDraw);

        var leagues = await _context.Leagues.ToListAsync();
        Assert.Equal(11, leagues.Count);
        Assert.Contains(leagues, l => l.Code == "mex.1");
        Assert.Contains(leagues, l => l.Code == "nfl");
        Assert.Contains(leagues, l => l.Code == "nhl" && l.KnockoutFormatCode == "NHL_BEST_OF_7");

        // SPEC-028: las seis ligas de League of Legends usan PandaScore y no tienen ruta de ESPN.
        var providerLeagues = leagues.Where(l => l.Provider == "PANDASCORE").ToList();
        Assert.Equal(6, providerLeagues.Count);
        Assert.All(providerLeagues, l => Assert.Equal(string.Empty, l.EspnApiPath));
        Assert.Contains(providerLeagues, l => l.Code == "lck");
        Assert.Contains(providerLeagues, l => l.Code == "lec");
        Assert.Contains(providerLeagues, l => l.Code == "lcs");
        Assert.Contains(providerLeagues, l => l.Code == "msi");
        Assert.Contains(providerLeagues, l => l.Code == "worlds");
        Assert.Contains(providerLeagues, l => l.Code == "first-stand");

        var providerLeagueIds = providerLeagues
            .Select(l => l.ProviderLeagueId!.Value)
            .OrderBy(id => id)
            .ToList();
        Assert.Equal(new long[] { 293L, 297L, 300L, 4197L, 4198L, 5369L }, providerLeagueIds);

        var admin = await _context.Users.FirstOrDefaultAsync(u => u.Email == "admin@picksports.local");
        Assert.NotNull(admin);
        Assert.Equal("ADMIN", admin.Role);

        var configs = await _context.SystemConfigs.ToListAsync();
        Assert.NotEmpty(configs);
        Assert.Contains(configs, c => c.Key == "App:MinSupportedClientVersion" && c.Value == "2.0.0");
        Assert.Contains(configs, c => c.Key == "App:LatestClientVersion" && c.Value == "2.0.0");
    }

    [Fact]
    public async Task DatabaseInitializer_RaisesExistingClientVersionsToFloor_AndNeverLowersThem()
    {
        // Arrange: una base ya desplegada con 1.3.0 como minima y un valor futuro (2.0.0) como ultima
        _context.SystemConfigs.AddRange(
            new SystemConfig { Key = "App:MinSupportedClientVersion", Value = "1.3.0", IsPublic = true, Active = true },
            new SystemConfig { Key = "App:LatestClientVersion", Value = "2.0.0", IsPublic = true, Active = true });
        await _context.SaveChangesAsync();
        var initializer = new DatabaseInitializer(_context, new NullLogger<DatabaseInitializer>());

        // Act
        await initializer.SeedAsync();

        // Assert
        var configs = await _context.SystemConfigs.ToListAsync();
        Assert.Equal("2.0.0", configs.Single(c => c.Key == "App:MinSupportedClientVersion").Value);
        Assert.Equal("2.0.0", configs.Single(c => c.Key == "App:LatestClientVersion").Value);
    }

    [Fact]
    public async Task PickRepository_UpsertPick_UpdatesExistingOrInsertsNew()
    {
        // Arrange
        var repo = new PickRepository(_context);
        var initialPick = new Pick
        {
            QuinielaId = 1,
            MemberId = 1,
            MatchId = 10,
            PickAbbr = "AME",
            IsHit = true,
            IsUpsetHit = true,
            IsHumillacion = true,
            IsSomnifero = true,
            IsEmpateFallido = true
        };

        // Act - Insert
        var inserted = await repo.UpsertPickAsync(initialPick);

        // Assert - Inserted
        Assert.True(inserted);
        var stored = await repo.GetPickAsync(1, 1, 10);
        Assert.NotNull(stored);
        Assert.Equal("AME", stored.PickAbbr);

        // Act - Update (Usuario cambia de opinión antes del bloqueo)
        var updatedPick = new Pick
        {
            QuinielaId = 1,
            MemberId = 1,
            MatchId = 10,
            PickAbbr = "EMPATE",
            IsHit = false,
            IsUpsetHit = false,
            IsHumillacion = false,
            IsSomnifero = false,
            IsEmpateFallido = false
        };
        var updated = await repo.UpsertPickAsync(updatedPick);

        // Assert - Updated
        Assert.True(updated);
        var storedUpdated = await repo.GetPickAsync(1, 1, 10);
        Assert.NotNull(storedUpdated);
        Assert.Equal("EMPATE", storedUpdated.PickAbbr);
        Assert.False(storedUpdated.IsHit);
        Assert.False(storedUpdated.IsUpsetHit);
        Assert.False(storedUpdated.IsHumillacion);
        Assert.False(storedUpdated.IsSomnifero);
        Assert.False(storedUpdated.IsEmpateFallido);

        // Solo debe haber 1 pick para esa tupla
        var count = await _context.Picks.CountAsync(p => p.QuinielaId == 1 && p.MemberId == 1 && p.MatchId == 10);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task PickRepository_InsertMissingAutoFilledPicks_NeverOverwritesHumanPicks()
    {
        // Arrange
        var repo = new PickRepository(_context);

        // Pick humano existente para MemberId 1
        await repo.UpsertPickAsync(new Pick
        {
            QuinielaId = 1,
            MemberId = 1,
            MatchId = 10,
            PickAbbr = "AME",
            IsAutoFilled = false
        });

        // Intentar autollenar MemberId 1 y MemberId 2
        var autoPicks = new List<Pick>
        {
            new Pick { QuinielaId = 1, MemberId = 1, MatchId = 10, PickAbbr = "CHI" }, // Debería ser IGNORADO
            new Pick { QuinielaId = 1, MemberId = 2, MatchId = 10, PickAbbr = "EMPATE" } // Debería ser INSERTADO
        };

        // Act
        var insertedCount = await repo.InsertMissingAutoFilledPicksAsync(autoPicks);

        // Assert
        Assert.Equal(1, insertedCount);

        // El pick humano debe conservarse como AME
        var humanPick = await repo.GetPickAsync(1, 1, 10);
        Assert.NotNull(humanPick);
        Assert.Equal("AME", humanPick.PickAbbr);
        Assert.False(humanPick.IsAutoFilled);

        // El pick faltante debe haberse insertado como EMPATE con IsAutoFilled = true
        var botPick = await repo.GetPickAsync(1, 2, 10);
        Assert.NotNull(botPick);
        Assert.Equal("EMPATE", botPick.PickAbbr);
        Assert.True(botPick.IsAutoFilled);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }
}
