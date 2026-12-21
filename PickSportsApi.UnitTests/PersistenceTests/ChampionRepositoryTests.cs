using Domain.Entities;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using Xunit;

namespace PickSportsApi.UnitTests.PersistenceTests;

/// <summary>SPEC-024: los repositorios nuevos deben insertar con Active = true y leer por su clave unica.</summary>
public class ChampionRepositoryTests : IDisposable
{
    private const int QuinielaId = 4;
    private const int SeasonId = 50;
    private const int MemberId = 1;

    private readonly ApplicationDbContext _context;
    private readonly ChampionAnnouncementRepository _announcements;
    private readonly QuinielaChampionCupRepository _cups;

    public ChampionRepositoryTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new ApplicationDbContext(options, new AuditableEntitySaveChangesInterceptor());
        _announcements = new ChampionAnnouncementRepository(_context);
        _cups = new QuinielaChampionCupRepository(_context);

        _context.Users.Add(new User { Id = 7, Username = "alex", Email = "a@x", PasswordHash = "x", DisplayName = "Alex", Active = true });
        _context.Quinielas.Add(new Quiniela { Id = QuinielaId, Name = "Amigos", OwnerId = 7, InviteCode = "INV-1", LeagueId = 5, SeasonId = SeasonId, IsActive = true, Active = true });
        _context.Seasons.Add(new Season { Id = SeasonId, LeagueId = 5, Name = "Clausura 2027", Active = true });
        _context.QuinielaMembers.Add(new QuinielaMember { Id = MemberId, QuinielaId = QuinielaId, UserId = 7, Alias = "Alex", Active = true });
        _context.SaveChanges();
    }

    [Fact]
    public async Task ChampionAnnouncement_InsertAsync_SetsActiveAndIsReadableByKey()
    {
        // Arrange
        var announcement = new ChampionAnnouncement
        {
            QuinielaId = QuinielaId,
            SeasonId = SeasonId,
            Kind = "DUEL_CHAMPION",
            ChampionMemberId = MemberId,
            AnnouncedAt = DateTime.UtcNow,
            Recipients = 2
        };
        announcement.Active.Should().BeFalse();

        // Act
        await _announcements.InsertAsync(announcement);

        // Assert
        announcement.Active.Should().BeTrue();
        var stored = await _announcements.GetAsync(QuinielaId, SeasonId, "DUEL_CHAMPION");
        stored.Should().NotBeNull();
        stored!.ChampionMemberId.Should().Be(MemberId);
        stored.Recipients.Should().Be(2);
        (await _announcements.GetAsync(QuinielaId, SeasonId, "QUINIELA_CHAMPION")).Should().BeNull();
    }

    [Fact]
    public async Task ChampionAnnouncement_UpdateAsync_ChangesChampionAndKeepsItActive()
    {
        // Arrange
        await _announcements.InsertAsync(new ChampionAnnouncement
        {
            QuinielaId = QuinielaId,
            SeasonId = SeasonId,
            Kind = "QUINIELA_CHAMPION",
            ChampionMemberId = MemberId,
            AnnouncedAt = DateTime.UtcNow,
            Recipients = 1
        });
        var stored = await _announcements.GetAsync(QuinielaId, SeasonId, "QUINIELA_CHAMPION");

        // Act
        stored!.ChampionMemberId = 2;
        stored.Recipients = 0;
        await _announcements.UpdateAsync(stored);

        // Assert
        var updated = await _announcements.GetAsync(QuinielaId, SeasonId, "QUINIELA_CHAMPION");
        updated.Should().NotBeNull();
        updated!.ChampionMemberId.Should().Be(2);
        updated.Active.Should().BeTrue();
    }

    [Fact]
    public async Task QuinielaChampionCup_InsertAsync_SetsActiveAndIsReadableByKey()
    {
        // Arrange
        var cup = new QuinielaChampionCup
        {
            QuinielaId = QuinielaId,
            SeasonId = SeasonId,
            CupName = "Copa de Oro",
            PunishmentText = "Paga la cena"
        };
        cup.Active.Should().BeFalse();

        // Act
        await _cups.InsertAsync(cup);

        // Assert
        cup.Active.Should().BeTrue();
        var stored = await _cups.GetAsync(QuinielaId, SeasonId);
        stored.Should().NotBeNull();
        stored!.CupName.Should().Be("Copa de Oro");
        stored.PunishmentText.Should().Be("Paga la cena");
    }

    [Fact]
    public async Task QuinielaChampionCup_UpdateAsync_UpdatesFields()
    {
        // Arrange
        await _cups.InsertAsync(new QuinielaChampionCup
        {
            QuinielaId = QuinielaId,
            SeasonId = SeasonId,
            CupName = "Copa",
            PunishmentText = "Castigo"
        });
        var stored = await _cups.GetAsync(QuinielaId, SeasonId);

        // Act
        stored!.CupName = "Copa Nueva";
        stored.PunishmentText = "Castigo Nuevo";
        await _cups.UpdateAsync(stored);

        // Assert
        var updated = await _cups.GetAsync(QuinielaId, SeasonId);
        updated!.CupName.Should().Be("Copa Nueva");
        updated.PunishmentText.Should().Be("Castigo Nuevo");
        updated.Active.Should().BeTrue();
    }

    public void Dispose() => _context.Dispose();
}
