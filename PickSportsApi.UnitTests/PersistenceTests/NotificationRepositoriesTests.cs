using Domain.Common;
using Domain.Entities;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using Xunit;

namespace PickSportsApi.UnitTests.PersistenceTests;

/// <summary>
/// SPEC-030: repositorios de notificaciones contra EF InMemory REAL (sin mocks).
/// Anti-regresion: toda entidad nueva se crea con Active = true; sin eso la fila existe pero ningun
/// repositorio la lee, y los mocks de IUnitOfWork no lo detectan.
/// </summary>
public class NotificationRepositoriesTests : IDisposable
{
    private const string Today = "2026-11-17";
    private const string Yesterday = "2026-11-16";

    private readonly ApplicationDbContext _context;
    private readonly NotificationPreferenceRepository _preferences;
    private readonly QuinielaNotificationSettingRepository _settings;
    private readonly NotificationInboxRepository _inbox;

    public NotificationRepositoriesTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new ApplicationDbContext(options, new AuditableEntitySaveChangesInterceptor());
        _preferences = new NotificationPreferenceRepository(_context);
        _settings = new QuinielaNotificationSettingRepository(_context);
        _inbox = new NotificationInboxRepository(_context);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    private static NotificationInboxItem NewItem(
        int userId,
        string category = NotificationCategories.Result,
        string pushState = NotificationPushStates.Sent,
        DateTime? createdUtc = null,
        DateTime? pushedUtc = null,
        string groupKey = "GK",
        string dateLocal = Today,
        bool active = true) => new()
    {
        UserId = userId,
        Category = category,
        GroupKey = groupKey,
        Title = "Titulo",
        Message = "Mensaje",
        PushState = pushState,
        DecisionReason = NotificationDecisionReasons.Allowed,
        CreatedUtc = createdUtc ?? new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc),
        PushedUtc = pushedUtc,
        DateLocal = dateLocal,
        Active = active
    };

    private static NotificationInboxItem ConRazon(NotificationInboxItem item, string reason)
    {
        item.DecisionReason = reason;
        return item;
    }

    // ---------- NotificationPreferenceRepository ----------

    [Fact]
    public async Task GetByUserIdAsync_RowInsertedWithActiveTrue_IsReadable()
    {
        // Arrange - BaseEntity.Active vale false por defecto: si el creador olvida Active = true, la fila es invisible.
        var inserted = await _preferences.InsertAsync(new NotificationPreference
        {
            UserId = 1,
            Preset = NotificationPresets.Essential,
            Active = true
        });

        // Act
        var stored = await _preferences.GetByUserIdAsync(1);

        // Assert
        inserted.Should().BeTrue();
        stored.Should().NotBeNull();
        stored!.Active.Should().BeTrue();
        stored.Preset.Should().Be(NotificationPresets.Essential);
    }

    [Fact]
    public async Task GetByUserIdAsync_RowOfAnotherUserOrInactive_IsNotVisible()
    {
        // Arrange
        _context.NotificationPreferences.Add(new NotificationPreference { UserId = 1, Active = true });
        _context.NotificationPreferences.Add(new NotificationPreference { UserId = 2, Active = false });
        await _context.SaveChangesAsync();

        // Act
        var ofOtherUser = await _preferences.GetByUserIdAsync(3);
        var inactive = await _preferences.GetByUserIdAsync(2);

        // Assert
        ofOtherUser.Should().BeNull();
        inactive.Should().BeNull();
    }

    [Fact]
    public async Task GetByUserIdsAsync_ReturnsOnlyActiveRowsOfRequestedUsers()
    {
        // Arrange
        _context.NotificationPreferences.AddRange(
            new NotificationPreference { UserId = 1, Active = true },
            new NotificationPreference { UserId = 2, Active = true },
            new NotificationPreference { UserId = 3, Active = false });
        await _context.SaveChangesAsync();

        // Act
        var found = await _preferences.GetByUserIdsAsync(new[] { 1, 2, 3, 3 });
        var none = await _preferences.GetByUserIdsAsync(Array.Empty<int>());

        // Assert
        found.Select(p => p.UserId).Should().BeEquivalentTo(new[] { 1, 2 });
        none.Should().BeEmpty();
    }

    // ---------- QuinielaNotificationSettingRepository ----------

    [Fact]
    public async Task QuinielaSettings_SettingInsertedWithActiveTrue_IsReadablePerUser()
    {
        // Arrange
        var inserted = await _settings.InsertAsync(new QuinielaNotificationSetting
        {
            UserId = 1,
            QuinielaId = 10,
            Level = QuinielaNotificationLevels.Essential,
            Active = true
        });
        _context.QuinielaNotificationSettings.Add(new QuinielaNotificationSetting
        {
            UserId = 1, QuinielaId = 11, Level = QuinielaNotificationLevels.All, Active = true
        });
        _context.QuinielaNotificationSettings.Add(new QuinielaNotificationSetting
        {
            UserId = 2, QuinielaId = 10, Level = QuinielaNotificationLevels.All, Active = true
        });
        await _context.SaveChangesAsync();

        // Act
        var ofUser1 = await _settings.GetByUserIdAsync(1);
        var ofUser2 = await _settings.GetByUserIdAsync(2);

        // Assert
        inserted.Should().BeTrue();
        ofUser1.Should().HaveCount(2);
        ofUser1.Should().OnlyContain(s => s.UserId == 1 && s.Active);
        ofUser1.Select(s => s.QuinielaId).Should().BeEquivalentTo(new[] { 10, 11 });
        ofUser2.Should().ContainSingle().Which.Level.Should().Be(QuinielaNotificationLevels.All);
    }

    [Fact]
    public async Task QuinielaSettings_GetByUserIdsAsync_FiltersByUserAndActive()
    {
        // Arrange
        _context.QuinielaNotificationSettings.AddRange(
            new QuinielaNotificationSetting { UserId = 1, QuinielaId = 10, Active = true },
            new QuinielaNotificationSetting { UserId = 2, QuinielaId = 10, Active = true },
            new QuinielaNotificationSetting { UserId = 3, QuinielaId = 10, Active = true },
            new QuinielaNotificationSetting { UserId = 3, QuinielaId = 11, Active = false });
        await _context.SaveChangesAsync();

        // Act
        var found = await _settings.GetByUserIdsAsync(new[] { 1, 2, 3 });

        // Assert
        found.Select(s => s.UserId).Should().BeEquivalentTo(new[] { 1, 2, 3 });
        found.Should().OnlyContain(s => s.Active);
        (await _settings.GetByUserIdsAsync(Array.Empty<int>())).Should().BeEmpty();
    }

    // ---------- NotificationInboxRepository: lectura ----------

    [Fact]
    public async Task GetByUserAsync_ItemInsertedWithActiveTrue_IsReadableDescendingByCreatedUtc()
    {
        // Arrange
        var t1 = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 11, 17, 11, 0, 0, DateTimeKind.Utc);
        var t3 = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

        var inserted = await _inbox.InsertAsync(NewItem(1, createdUtc: t1));
        _context.NotificationInboxItems.AddRange(
            NewItem(1, createdUtc: t2),
            NewItem(1, createdUtc: t3),
            NewItem(1, createdUtc: t3, active: false));
        await _context.SaveChangesAsync();

        // Act
        var items = await _inbox.GetByUserAsync(1, 10, beforeUtc: null);

        // Assert
        inserted.Should().BeTrue();
        items.Should().HaveCount(3); // la fila inactiva existe pero nadie la lee
        items.Select(i => i.CreatedUtc).Should().BeInDescendingOrder();
        items.First().CreatedUtc.Should().Be(t3);
        items.Last().CreatedUtc.Should().Be(t1);
    }

    [Fact]
    public async Task InsertAsync_FilaInvalidaFalla_ElSiguienteInsertValidoFunciona()
    {
        // Arrange: Title nulo viola el modelo; el guardado falla con DbUpdateException.
        var invalid = NewItem(1);
        invalid.Title = null!;

        // Act
        var act = () => _inbox.InsertAsync(invalid);

        // Assert: el fallo se relanza y la fila invalida no queda rastreada como Added.
        await act.Should().ThrowAsync<DbUpdateException>();
        _context.Entry(invalid).State.Should().Be(EntityState.Detached);

        // Act: mismo contexto, fila valida. Sin la desvinculacion, este Save reintentaria la fila invalida y fallaria.
        var inserted = await _inbox.InsertAsync(NewItem(1));

        // Assert
        inserted.Should().BeTrue();
        (await _context.NotificationInboxItems.CountAsync()).Should().Be(1);
        (await _context.NotificationInboxItems.SingleAsync()).Title.Should().Be("Titulo");
    }

    [Fact]
    public async Task GetByUserAsync_BeforeUtcPagesAndTakeLimits()
    {
        // Arrange
        var t1 = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 11, 17, 11, 0, 0, DateTimeKind.Utc);
        var t3 = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
        var t4 = new DateTime(2026, 11, 17, 13, 0, 0, DateTimeKind.Utc);

        _context.NotificationInboxItems.AddRange(
            NewItem(1, createdUtc: t1),
            NewItem(1, createdUtc: t2),
            NewItem(1, createdUtc: t3),
            NewItem(1, createdUtc: t4));
        await _context.SaveChangesAsync();

        // Act
        var firstPage = await _inbox.GetByUserAsync(1, 2, beforeUtc: null);
        var secondPage = await _inbox.GetByUserAsync(1, 2, beforeUtc: firstPage.Last().CreatedUtc);
        var afterLast = await _inbox.GetByUserAsync(1, 2, beforeUtc: t1);

        // Assert
        firstPage.Select(i => i.CreatedUtc).Should().Equal(t4, t3);
        secondPage.Select(i => i.CreatedUtc).Should().Equal(t2, t1);
        afterLast.Should().BeEmpty(); // borde: el cursor excluye la fila en la que va
    }

    [Fact]
    public async Task GetByUserAsync_ReturnsOnlyThatUsersItems()
    {
        // Arrange
        _context.NotificationInboxItems.AddRange(
            NewItem(1),
            NewItem(1),
            NewItem(2));
        await _context.SaveChangesAsync();

        // Act
        var ofUser1 = await _inbox.GetByUserAsync(1, 10, beforeUtc: null);

        // Assert - aislamiento por UserId
        ofUser1.Should().HaveCount(2);
        ofUser1.Should().OnlyContain(i => i.UserId == 1);
    }

    // ---------- NotificationInboxRepository: tope y ráfaga ----------

    [Fact]
    public async Task CountPushedTodayAsync_ResumenDeVariosItems_CuentaComoUnSoloPush()
    {
        // Arrange (spec 3.6): un push de resumen cuenta como 1. Aquí 8 ítems DIGEST_SENT salieron
        // en el MISMO resumen (mismo PushedUtc) y no deben llenar un tope diario de 8.
        var digestPushUtc = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 8; i++)
        {
            _context.NotificationInboxItems.Add(NewItem(
                1, pushState: NotificationPushStates.DigestSent, dateLocal: Today, pushedUtc: digestPushUtc));
        }
        await _context.SaveChangesAsync();

        // Act
        var count = await _inbox.CountPushedTodayAsync(1, Today);

        // Assert: las 8 filas del mismo resumen cuentan 1 contra el tope.
        count.Should().Be(1);
    }

    [Fact]
    public async Task CountPushedTodayAsync_DosResumenesDistintos_CuentanDos()
    {
        // Arrange: dos resúmenes en el día (dos instantes PushedUtc distintos), 5 y 3 ítems.
        var firstPushUtc = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
        var secondPushUtc = new DateTime(2026, 11, 17, 18, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 5; i++)
        {
            _context.NotificationInboxItems.Add(NewItem(
                1, pushState: NotificationPushStates.DigestSent, dateLocal: Today, pushedUtc: firstPushUtc));
        }
        for (var i = 0; i < 3; i++)
        {
            _context.NotificationInboxItems.Add(NewItem(
                1, pushState: NotificationPushStates.DigestSent, dateLocal: Today, pushedUtc: secondPushUtc));
        }
        await _context.SaveChangesAsync();

        // Act
        var count = await _inbox.CountPushedTodayAsync(1, Today);

        // Assert: cada resumen aporta 1, no cada fila.
        count.Should().Be(2);
    }

    [Fact]
    public async Task CountPushedTodayAsync_SentMasResumen_SumanBienYDeadlineSigueSinContar()
    {
        // Arrange: 3 pushes individuales + 1 resumen (4 ítems DIGEST_SENT del mismo instante);
        // los DEADLINE (SENT y DIGEST_SENT) siguen sin contar contra el tope.
        var digestPushUtc = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
        _context.NotificationInboxItems.AddRange(
            NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc)),
            NewItem(1, category: NotificationCategories.WeekOpen, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: new DateTime(2026, 11, 17, 10, 30, 0, DateTimeKind.Utc)),
            NewItem(1, category: NotificationCategories.Standings, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: new DateTime(2026, 11, 17, 11, 0, 0, DateTimeKind.Utc)),
            NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.DigestSent, dateLocal: Today, pushedUtc: digestPushUtc),
            NewItem(1, category: NotificationCategories.Social, pushState: NotificationPushStates.DigestSent, dateLocal: Today, pushedUtc: digestPushUtc),
            NewItem(1, category: NotificationCategories.Roundup, pushState: NotificationPushStates.DigestSent, dateLocal: Today, pushedUtc: digestPushUtc),
            NewItem(1, category: NotificationCategories.WeekOpen, pushState: NotificationPushStates.DigestSent, dateLocal: Today, pushedUtc: digestPushUtc),
            NewItem(1, category: NotificationCategories.Deadline, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: digestPushUtc),
            NewItem(1, category: NotificationCategories.Deadline, pushState: NotificationPushStates.DigestSent, dateLocal: Today, pushedUtc: digestPushUtc));
        await _context.SaveChangesAsync();

        // Act
        var count = await _inbox.CountPushedTodayAsync(1, Today);

        // Assert: 3 SENT + 1 resumen = 4; los DEADLINE no cuentan aunque compartan instante.
        count.Should().Be(4);
    }

    [Fact]
    public async Task CountPushedTodayAsync_SentAndDigestSentCount_DeadlineOtherDayAndUnpushedDoNot()
    {
        // Arrange
        _context.NotificationInboxItems.AddRange(
            NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: DateTime.UtcNow),
            NewItem(1, category: NotificationCategories.Social, pushState: NotificationPushStates.DigestSent, dateLocal: Today, pushedUtc: DateTime.UtcNow),
            NewItem(1, category: NotificationCategories.Deadline, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: DateTime.UtcNow),
            NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, dateLocal: Yesterday, pushedUtc: DateTime.UtcNow),
            NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.PendingDigest, dateLocal: Today),
            NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.InboxOnly, dateLocal: Today),
            NewItem(2, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: DateTime.UtcNow));
        await _context.SaveChangesAsync();

        // Act
        var countUser1 = await _inbox.CountPushedTodayAsync(1, Today);
        var countUser2 = await _inbox.CountPushedTodayAsync(2, Today);
        var countOtherDay = await _inbox.CountPushedTodayAsync(1, Yesterday);

        // Assert
        countUser1.Should().Be(2); // SENT + DIGEST_SENT de hoy; DEADLINE, otro día y no empujados no cuentan
        countUser2.Should().Be(1); // aislamiento por UserId
        countOtherDay.Should().Be(1); // el SENT de ayer cuenta para el tope de ayer
    }

    [Fact]
    public async Task GetLastPushedUtcAsync_ReturnsMaxPushOfCategorySentOrDigestSent()
    {
        // Arrange
        var t1 = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 11, 17, 11, 0, 0, DateTimeKind.Utc);
        var t3 = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

        _context.NotificationInboxItems.AddRange(
            NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, pushedUtc: t1),
            NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.DigestSent, pushedUtc: t2),
            NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.InboxOnly, pushedUtc: t3), // mas reciente pero no empujado
            NewItem(1, category: NotificationCategories.Standings, pushState: NotificationPushStates.Sent, pushedUtc: t3));
        await _context.SaveChangesAsync();

        // Act
        var lastResult = await _inbox.GetLastPushedUtcAsync(1, NotificationCategories.Result);
        var lastRoundup = await _inbox.GetLastPushedUtcAsync(1, NotificationCategories.Roundup);

        // Assert
        lastResult.Should().Be(t2);
        lastRoundup.Should().BeNull(); // sin pushes de esa categoria: null, no excepcion
    }

    [Fact]
    public async Task CountPushedTodayAsync_SentConRazonDiferida_NoCuentaComoPush()
    {
        // Arrange: en Shadow la fila queda SENT aunque la politica la habria diferido. Solo cuentan
        // las SENT con razon ALLOWED o CRITICAL (lo que de verdad salio como push).
        _context.NotificationInboxItems.AddRange(
            ConRazon(NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: DateTime.UtcNow), NotificationDecisionReasons.Allowed),
            ConRazon(NewItem(1, category: NotificationCategories.Social, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: DateTime.UtcNow), NotificationDecisionReasons.Critical),
            ConRazon(NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: DateTime.UtcNow), NotificationDecisionReasons.CategoryDigest),
            ConRazon(NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: DateTime.UtcNow), NotificationDecisionReasons.Burst),
            ConRazon(NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, dateLocal: Today, pushedUtc: DateTime.UtcNow), NotificationDecisionReasons.DailyCap));
        await _context.SaveChangesAsync();

        // Act
        var count = await _inbox.CountPushedTodayAsync(1, Today);

        // Assert
        count.Should().Be(2); // ALLOWED y CRITICAL; CATEGORY_DIGEST, BURST y DAILY_CAP no cuentan
    }

    [Fact]
    public async Task GetLastPushedUtcAsync_SentConRazonDiferida_NoCuentaComoPush()
    {
        // Arrange: la fila mas reciente quedo SENT pero la politica la difirio: no es un push real.
        var t1 = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        var t3 = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
        _context.NotificationInboxItems.AddRange(
            ConRazon(NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, pushedUtc: t1), NotificationDecisionReasons.Allowed),
            ConRazon(NewItem(1, category: NotificationCategories.Result, pushState: NotificationPushStates.Sent, pushedUtc: t3), NotificationDecisionReasons.CategoryDigest));
        await _context.SaveChangesAsync();

        // Act
        var last = await _inbox.GetLastPushedUtcAsync(1, NotificationCategories.Result);

        // Assert
        last.Should().Be(t1);
    }

    [Fact]
    public async Task ExistsGroupAsync_TrueOnlyForSameUserAndSameKey()
    {
        // Arrange
        _context.NotificationInboxItems.AddRange(
            NewItem(1, groupKey: "WEEK_OPEN:w123"),
            NewItem(2, groupKey: "WEEK_OPEN:w123"),
            NewItem(1, groupKey: "ROUNDUP:2026-11-17", active: false));
        await _context.SaveChangesAsync();

        // Act / Assert
        (await _inbox.ExistsGroupAsync(1, "WEEK_OPEN:w123")).Should().BeTrue();
        (await _inbox.ExistsGroupAsync(2, "WEEK_OPEN:w123")).Should().BeTrue();
        (await _inbox.ExistsGroupAsync(1, "STANDINGS:w123")).Should().BeFalse();
        (await _inbox.ExistsGroupAsync(3, "WEEK_OPEN:w123")).Should().BeFalse();
        (await _inbox.ExistsGroupAsync(1, "ROUNDUP:2026-11-17")).Should().BeFalse(); // la inactiva no consolida
    }

    // ---------- NotificationInboxRepository: resumen (digest) ----------

    [Fact]
    public async Task GetPendingDigestAsync_ReturnsOnlyThatUsersPendingOrderedByCreatedAsc()
    {
        // Arrange
        var t1 = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 11, 17, 11, 0, 0, DateTimeKind.Utc);
        var t3 = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

        _context.NotificationInboxItems.AddRange(
            NewItem(1, pushState: NotificationPushStates.PendingDigest, createdUtc: t3),
            NewItem(1, pushState: NotificationPushStates.PendingDigest, createdUtc: t1),
            NewItem(1, pushState: NotificationPushStates.Sent, createdUtc: t2),
            NewItem(2, pushState: NotificationPushStates.PendingDigest, createdUtc: t2));
        await _context.SaveChangesAsync();

        // Act
        var pending = await _inbox.GetPendingDigestAsync(1);

        // Assert
        pending.Select(i => i.CreatedUtc).Should().Equal(t1, t3); // asc: el mas antiguo decide la ventana
        pending.Should().OnlyContain(i => i.UserId == 1 && i.PushState == NotificationPushStates.PendingDigest);
    }

    [Fact]
    public async Task GetUserIdsWithPendingDigestAsync_ReturnsDistinctUserIds()
    {
        // Arrange
        _context.NotificationInboxItems.AddRange(
            NewItem(1, pushState: NotificationPushStates.PendingDigest),
            NewItem(1, pushState: NotificationPushStates.PendingDigest),
            NewItem(2, pushState: NotificationPushStates.PendingDigest),
            NewItem(3, pushState: NotificationPushStates.Sent));
        await _context.SaveChangesAsync();

        // Act
        var userIds = await _inbox.GetUserIdsWithPendingDigestAsync();

        // Assert
        userIds.Should().BeEquivalentTo(new[] { 1, 2 });
    }

    // ---------- NotificationInboxRepository: lectura (marcar) ----------

    [Fact]
    public async Task MarkReadAsync_ItemOfAnotherUser_ReturnsFalseAndDoesNotTouchIt()
    {
        // Arrange
        _context.NotificationInboxItems.Add(NewItem(2));
        await _context.SaveChangesAsync();
        var itemId = _context.NotificationInboxItems.Single().Id;
        var nowUtc = new DateTime(2026, 11, 17, 15, 0, 0, DateTimeKind.Utc);

        // Act
        var asThief = await _inbox.MarkReadAsync(1, itemId, nowUtc);
        var asOwner = await _inbox.MarkReadAsync(2, itemId, nowUtc);
        var again = await _inbox.MarkReadAsync(2, itemId, nowUtc.AddMinutes(5));

        // Assert - IDOR: un id ajeno se comporta como un id inexistente
        asThief.Should().BeFalse();
        asOwner.Should().BeTrue();
        again.Should().BeTrue(); // idempotente: ya leido no falla ni repite el guardado
        _context.NotificationInboxItems.Single().ReadUtc.Should().Be(nowUtc);
    }

    [Fact]
    public async Task MarkAllReadAsync_MarksOnlyThatUsersUnreadAndReturnsHowMany()
    {
        // Arrange
        var nowUtc = new DateTime(2026, 11, 17, 15, 0, 0, DateTimeKind.Utc);
        _context.NotificationInboxItems.AddRange(
            NewItem(1),
            NewItem(1),
            NewItem(1, pushState: NotificationPushStates.Sent),
            NewItem(2));
        var readItem = _context.NotificationInboxItems.Add(NewItem(1)).Entity;
        readItem.ReadUtc = nowUtc.AddHours(-1);
        await _context.SaveChangesAsync();

        // Act
        var marked = await _inbox.MarkAllReadAsync(1, nowUtc);
        var markedAgain = await _inbox.MarkAllReadAsync(1, nowUtc.AddMinutes(1));
        var unreadUser1 = await _inbox.CountUnreadAsync(1);
        var unreadUser2 = await _inbox.CountUnreadAsync(2);

        // Assert
        marked.Should().Be(3); // solo los ReadUtc == null del usuario; el ya leido no se re-guarda
        markedAgain.Should().Be(0);
        unreadUser1.Should().Be(0);
        unreadUser2.Should().Be(1); // aislamiento: el item del otro usuario queda intacto
        _context.NotificationInboxItems.Count(i => i.UserId == 1 && i.ReadUtc == nowUtc).Should().Be(3);
    }

    // ---------- NotificationInboxRepository: retencion ----------

    [Fact]
    public async Task DeleteOlderThanAsync_RemovesOldExceptPendingDigest_ReturnsHowMany()
    {
        // Arrange
        var limit = new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc);
        _context.NotificationInboxItems.AddRange(
            NewItem(1, pushState: NotificationPushStates.Sent, createdUtc: limit.AddDays(-3)),        // fuera: SENT viejo
            NewItem(1, pushState: NotificationPushStates.InboxOnly, createdUtc: limit.AddDays(-2)),   // fuera: INBOX_ONLY viejo
            NewItem(1, pushState: NotificationPushStates.Sent, createdUtc: limit.AddDays(-1), active: false), // fuera: la desactivada tambien se purga
            NewItem(1, pushState: NotificationPushStates.PendingDigest, createdUtc: limit.AddDays(-1)), // se conserva
            NewItem(1, pushState: NotificationPushStates.Sent, createdUtc: limit),                    // borde: en el limite se queda
            NewItem(1, pushState: NotificationPushStates.Sent, createdUtc: limit.AddHours(12)));        // reciente: se queda
        await _context.SaveChangesAsync();

        // Act
        var deleted = await _inbox.DeleteOlderThanAsync(limit);

        // Assert
        deleted.Should().Be(3);
        var remaining = await _context.NotificationInboxItems.ToListAsync();
        remaining.Should().HaveCount(3);
        remaining.Should().OnlyContain(i => i.PushState == NotificationPushStates.PendingDigest || i.CreatedUtc >= limit);
    }
}
