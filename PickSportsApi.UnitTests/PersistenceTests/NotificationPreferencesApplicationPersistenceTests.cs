using Domain.Common;
using Domain.Entities;
using DTO.Notifications;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using UseCases.Notifications;
using Validator.Notifications;

namespace PickSportsApi.UnitTests.PersistenceTests;

/// <summary>
/// SPEC-030: NotificationPreferencesApplication sobre EF InMemory REAL (UnitOfWork y repositorios
/// de verdad, sin mocks). Anti-regresion (AGENTS.md): lo que la aplicacion guarda con Active = true
/// debe poder leerse en un Update -> Get; sin Active la fila existe pero ningun repositorio la lee,
/// y los mocks de IUnitOfWork no lo detectan.
/// </summary>
public class NotificationPreferencesApplicationPersistenceTests : IDisposable
{
    private const int UserId = 10;
    private const int QuinielaId = 5;

    private readonly ApplicationDbContext _context;
    private readonly UnitOfWork _unitOfWork;
    private readonly NotificationPreferencesApplication _app;

    public NotificationPreferencesApplicationPersistenceTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new ApplicationDbContext(options, new AuditableEntitySaveChangesInterceptor());
        _unitOfWork = new UnitOfWork(_context);
        _app = new NotificationPreferencesApplication(
            _unitOfWork,
            new UpdateNotificationPreferencesRequestValidator(),
            new SetQuinielaNotificationLevelRequestValidator());
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _unitOfWork.Dispose();
        _context.Dispose();
    }

    [Fact]
    public async Task UpdateThenGet_PersistsRowWithActiveTrue_AndItIsReadable()
    {
        // Arrange: primera vez no hay fila (GET mostraria defaults BALANCED)
        var before = await _app.GetPreferencesAsync(UserId);
        before.Data.Preset.Should().Be(NotificationPresets.Balanced);
        (await _context.NotificationPreferences.CountAsync()).Should().Be(0); // leer no crea fila

        var update = new UpdateNotificationPreferencesRequestDto(
            NotificationPresets.Essential,
            ModeDeadline: null,
            ModeWeekOpen: null,
            ModeStandings: null,
            ModeRoundup: null,
            ModeResult: null,
            ModeSocial: null,
            QuietHoursEnabled: false,
            QuietStartMinute: 600,
            QuietEndMinute: 200,
            DailyCap: 15,
            DigestHourMinute: 300);

        // Act: PUT y luego GET
        var put = await _app.UpdatePreferencesAsync(UserId, update);
        var get = await _app.GetPreferencesAsync(UserId);

        // Assert: lo guardado se lee (regla anti-regresion: Active = true incluido)
        put.isSuccess.Should().BeTrue();
        get.isSuccess.Should().BeTrue();
        get.Data.Preset.Should().Be(NotificationPresets.Essential); // ya no es el default BALANCED
        get.Data.ModeDeadline.Should().Be(NotificationModes.Immediate);
        get.Data.ModeStandings.Should().Be(NotificationModes.InboxOnly);
        get.Data.ModeRoundup.Should().Be(NotificationModes.InboxOnly);
        get.Data.ModeResult.Should().Be(NotificationModes.InboxOnly);
        get.Data.ModeSocial.Should().Be(NotificationModes.InboxOnly);
        get.Data.QuietHoursEnabled.Should().BeFalse();
        get.Data.QuietStartMinute.Should().Be(600);
        get.Data.QuietEndMinute.Should().Be(200);
        get.Data.DailyCap.Should().Be(15);
        get.Data.DigestHourMinute.Should().Be(300);

        var stored = await _context.NotificationPreferences.SingleAsync(p => p.UserId == UserId);
        stored.Active.Should().BeTrue(); // la fila existe Y se lee: sin Active seria invisible
    }

    [Fact]
    public async Task UpdateTwiceWithPresets_RowIsUpdatedNotDuplicated()
    {
        // Arrange
        var first = new UpdateNotificationPreferencesRequestDto(
            NotificationPresets.All,
            ModeDeadline: null, ModeWeekOpen: null, ModeStandings: null, ModeRoundup: null,
            ModeResult: null, ModeSocial: null,
            QuietHoursEnabled: true, QuietStartMinute: 1380, QuietEndMinute: 480,
            DailyCap: 8, DigestHourMinute: 1290);
        await _app.UpdatePreferencesAsync(UserId, first);

        // Act: segunda actualizacion cambia de preset
        var second = new UpdateNotificationPreferencesRequestDto(
            NotificationPresets.Silent,
            ModeDeadline: NotificationModes.Immediate, // ignorado: el preset manda
            ModeWeekOpen: null, ModeStandings: null, ModeRoundup: null,
            ModeResult: null, ModeSocial: null,
            QuietHoursEnabled: true, QuietStartMinute: 1380, QuietEndMinute: 480,
            DailyCap: 9, DigestHourMinute: 1290);
        var put = await _app.UpdatePreferencesAsync(UserId, second);
        var get = await _app.GetPreferencesAsync(UserId);

        // Assert
        put.isSuccess.Should().BeTrue();
        (await _context.NotificationPreferences.CountAsync(p => p.UserId == UserId)).Should().Be(1);
        get.Data.Preset.Should().Be(NotificationPresets.Silent);
        get.Data.ModeDeadline.Should().Be(NotificationModes.InboxOnly); // ApplyPreset, no el request
        get.Data.DailyCap.Should().Be(9);
    }

    [Fact]
    public async Task SetQuinielaLevelThenGet_PersistsLevelForActiveMember_WithActiveTrue()
    {
        // Arrange: usuario, quiniela y membresia activa (la membresia carga Quiniela y User con Include)
        _context.Users.Add(new User
        {
            Id = UserId,
            Username = "member",
            Email = "member@picksports.test",
            PasswordHash = "hash",
            DisplayName = "Miembro",
            Active = true
        });
        _context.QuinielaMembers.Add(new QuinielaMember
        {
            Id = 1,
            QuinielaId = QuinielaId,
            UserId = UserId,
            Alias = "Miembro",
            Active = true
        });
        _context.Quinielas.Add(new Quiniela
        {
            Id = QuinielaId,
            Name = "Quiniela de la Oficina",
            InviteCode = "INVITE-5",
            Active = true
        });
        await _context.SaveChangesAsync();

        // Act: PUT del nivel y GET completo
        var set = await _app.SetQuinielaLevelAsync(UserId, QuinielaId, new SetQuinielaNotificationLevelRequestDto(QuinielaNotificationLevels.Muted));
        var get = await _app.GetPreferencesAsync(UserId);

        // Assert
        set.isSuccess.Should().BeTrue();
        get.Data.Quinielas.Should().ContainSingle()
            .Which.Level.Should().Be(QuinielaNotificationLevels.Muted);

        var stored = await _context.QuinielaNotificationSettings.SingleAsync(s => s.UserId == UserId);
        stored.Active.Should().BeTrue(); // anti-regresion: el dispatcher lee solo filas activas
        stored.QuinielaId.Should().Be(QuinielaId);
    }

    [Fact]
    public async Task InboxRoundTrip_ItemsAndReadMarksSurviveThroughTheRealRepositories()
    {
        // Arrange: bandeja con un item ya leido y uno pendiente
        var created = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
        _context.NotificationInboxItems.AddRange(
            new NotificationInboxItem
            {
                Id = 1,
                UserId = UserId,
                Category = NotificationCategories.Result,
                GroupKey = "RESULT:m1:q5",
                Title = "Resultado",
                Message = "Mensaje",
                PushState = NotificationPushStates.InboxOnly,
                DecisionReason = NotificationDecisionReasons.Allowed,
                CreatedUtc = created,
                ReadUtc = created.AddMinutes(5),
                DateLocal = "2026-11-17",
                Active = true
            },
            new NotificationInboxItem
            {
                Id = 2,
                UserId = UserId,
                Category = NotificationCategories.WeekOpen,
                GroupKey = "WEEK_OPEN:w100",
                Title = "Jornada",
                Message = "Mensaje",
                PushState = NotificationPushStates.InboxOnly,
                DecisionReason = NotificationDecisionReasons.Allowed,
                CreatedUtc = created.AddMinutes(10),
                DateLocal = "2026-11-17",
                Active = true
            });
        await _context.SaveChangesAsync();

        // Act
        var inbox = await _app.GetInboxAsync(UserId, take: 10, beforeUtc: null);
        var marked = await _app.MarkReadAsync(UserId, 2);
        var afterMark = await _app.GetInboxAsync(UserId, take: 10, beforeUtc: null);

        // Assert
        inbox.Data.Items.Should().HaveCount(2);
        inbox.Data.Items.Should().Contain(i => i.Id == 1 && i.IsRead);
        inbox.Data.Items.Should().Contain(i => i.Id == 2 && !i.IsRead);
        inbox.Data.UnreadCount.Should().Be(1);
        inbox.Data.NextBeforeUtc.Should().BeNull();

        marked.isSuccess.Should().BeTrue();
        afterMark.Data.UnreadCount.Should().Be(0);
        afterMark.Data.Items.Should().OnlyContain(i => i.IsRead);
    }
}
