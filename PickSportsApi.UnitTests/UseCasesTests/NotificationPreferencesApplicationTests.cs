using Domain.Common;
using Domain.Entities;
using DTO.Notifications;
using FluentAssertions;
using Interface.Persistence;
using Moq;
using UseCases.Notifications;
using Validator.Notifications;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// SPEC-030 (plan 2.7): NotificationPreferencesApplication con Moq sobre los metodos EXACTOS del
/// contrato. Fija:
/// - sin fila se lee BALANCED y NO se crea la fila;
/// - PUT con preset conocido ignora los modos del request; CUSTOM los usa;
/// - toda fila nueva nace con Active = true;
/// - el nivel por quiniela solo se toca siendo miembro activo (mensaje exacto);
/// - bandeja: take acotado a 1..100 y NextBeforeUtc = CreatedUtc del ultimo devuelto;
/// - IDOR: TODA llamada de repositorio recibe el userId del parametro, nunca otro.
/// El reloj se fija con el parametro opcional del constructor.
/// </summary>
public class NotificationPreferencesApplicationTests
{
    private const int UserId = 10;
    private const int QuinielaId = 5;

    private static readonly DateTime FixedUtcNow = new(2026, 11, 17, 20, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<INotificationPreferenceRepository> _preferences = new();
    private readonly Mock<IQuinielaNotificationSettingRepository> _settings = new();
    private readonly Mock<INotificationInboxRepository> _inbox = new();
    private readonly Mock<IQuinielaMemberRepository> _members = new();
    private readonly Mock<IQuinielaRepository> _quinielas = new();

    private readonly NotificationPreferencesApplication _app;

    public NotificationPreferencesApplicationTests()
    {
        _uow.Setup(u => u.NotificationPreferences).Returns(_preferences.Object);
        _uow.Setup(u => u.QuinielaNotificationSettings).Returns(_settings.Object);
        _uow.Setup(u => u.NotificationInbox).Returns(_inbox.Object);
        _uow.Setup(u => u.QuinielaMembers).Returns(_members.Object);
        _uow.Setup(u => u.Quinielas).Returns(_quinielas.Object);
        _uow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        // Defaults: sin membresias, sin niveles por quiniela y sin fila de preferencias.
        _members.Setup(r => r.GetByUserIdAsync(UserId)).ReturnsAsync(new List<QuinielaMember>());
        _settings
            .Setup(r => r.GetByUserIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QuinielaNotificationSetting>());
        _inbox.Setup(r => r.GetByUserAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<NotificationInboxItem>)new List<NotificationInboxItem>());
        _quinielas.Setup(r => r.GetAsync(It.IsAny<int>()))
            .ReturnsAsync(new Quiniela { Id = QuinielaId, Name = "Quiniela de la Oficina", Active = true });

        _app = new NotificationPreferencesApplication(
            _uow.Object,
            new UpdateNotificationPreferencesRequestValidator(),
            new SetQuinielaNotificationLevelRequestValidator(),
            utcNow: () => FixedUtcNow);
    }

    // ---------------------------------------------------------------- PolicyActive (solo lectura)

    [Theory]
    [InlineData("On", true)]
    [InlineData("on", true)]
    [InlineData(" ON ", true)]
    [InlineData("Off", false)]
    [InlineData("Shadow", false)]
    [InlineData(null, false)]
    public async Task GetPreferencesAsync_PolicyActive_SoloTrueConModoOn(string? mode, bool expected)
    {
        // ARRANGE: la configuracion expone el modo de la politica; sin fila de preferencias.
        var configuration = new Mock<Microsoft.Extensions.Configuration.IConfiguration>();
        configuration.Setup(c => c["Notifications:Policy:Mode"]).Returns(mode);
        var app = new NotificationPreferencesApplication(
            _uow.Object,
            new UpdateNotificationPreferencesRequestValidator(),
            new SetQuinielaNotificationLevelRequestValidator(),
            utcNow: () => FixedUtcNow,
            configuration: configuration.Object);

        // ACT
        var response = await app.GetPreferencesAsync(UserId);

        // ASSERT
        response.isSuccess.Should().BeTrue();
        response.Data!.PolicyActive.Should().Be(expected);
    }

    // ---------------------------------------------------------------- Helpers

    private static UpdateNotificationPreferencesRequestDto ValidUpdate(
        string preset = NotificationPresets.Balanced,
        string? modeDeadline = null,
        string? modeWeekOpen = null,
        string? modeStandings = null,
        string? modeRoundup = null,
        string? modeResult = null,
        string? modeSocial = null,
        bool quietHoursEnabled = true,
        int quietStartMinute = 23 * 60,
        int quietEndMinute = 8 * 60,
        int dailyCap = 8,
        int digestHourMinute = 21 * 60 + 30) => new(
            preset,
            modeDeadline,
            modeWeekOpen,
            modeStandings,
            modeRoundup,
            modeResult,
            modeSocial,
            quietHoursEnabled,
            quietStartMinute,
            quietEndMinute,
            dailyCap,
            digestHourMinute);

    private static NotificationInboxItem NewItem(
        int id,
        DateTime createdUtc,
        DateTime? readUtc = null,
        string pushState = NotificationPushStates.InboxOnly) => new()
    {
        Id = id,
        UserId = UserId,
        Category = NotificationCategories.Result,
        GroupKey = $"RESULT:m{id}",
        Title = "Titulo",
        Message = "Mensaje",
        PushState = pushState,
        DecisionReason = NotificationDecisionReasons.Allowed,
        CreatedUtc = createdUtc,
        ReadUtc = readUtc,
        DateLocal = "2026-11-17",
        Active = true
    };

    private void ArrangeActiveMember(params int[] quinielaIds)
    {
        var memberships = quinielaIds
            .Select((quinielaId, index) => new QuinielaMember
            {
                Id = index + 1,
                QuinielaId = quinielaId,
                UserId = UserId,
                Alias = "Miembro",
                Active = true
            })
            .ToList();

        _members.Setup(r => r.GetByUserIdAsync(UserId)).ReturnsAsync(memberships);
    }

    // ---------------------------------------------------------------- GetPreferencesAsync

    [Fact]
    public async Task GetPreferencesAsync_WithoutRow_ReturnsBalancedDefaults_AndDoesNotCreateTheRow()
    {
        // Arrange: GetByUserIdAsync devuelve null por defecto (fila inexistente).

        // Act
        var response = await _app.GetPreferencesAsync(UserId);

        // Assert
        response.isSuccess.Should().BeTrue();
        response.Data.Preset.Should().Be(NotificationPresets.Balanced);
        response.Data.ModeDeadline.Should().Be(NotificationModes.Immediate);
        response.Data.ModeResult.Should().Be(NotificationModes.Digest);
        response.Data.ModeSocial.Should().Be(NotificationModes.Digest);
        response.Data.QuietHoursEnabled.Should().BeTrue();
        response.Data.QuietStartMinute.Should().Be(23 * 60);
        response.Data.QuietEndMinute.Should().Be(8 * 60);
        response.Data.DailyCap.Should().Be(8);
        response.Data.DigestHourMinute.Should().Be(21 * 60 + 30);
        response.Data.Quinielas.Should().BeEmpty();
        _preferences.Verify(r => r.InsertAsync(It.IsAny<NotificationPreference>()), Times.Never);
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetPreferencesAsync_WithRow_ReturnsStoredPresetAndActiveQuinielasWithLevel()
    {
        // Arrange: fila CUSTOM del usuario + dos membresias activas y una inactiva; la 6 esta MUTED.
        var stored = new NotificationPreference
        {
            Id = 1,
            UserId = UserId,
            Preset = NotificationPresets.Custom,
            Active = true
        };
        stored.ModeResult = NotificationModes.InboxOnly;
        _preferences.Setup(r => r.GetByUserIdAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored);

        _members.Setup(r => r.GetByUserIdAsync(UserId)).ReturnsAsync(new List<QuinielaMember>
        {
            new() { Id = 1, QuinielaId = QuinielaId, UserId = UserId, Active = true },
            new() { Id = 2, QuinielaId = 6, UserId = UserId, Active = true },
            new() { Id = 3, QuinielaId = 7, UserId = UserId, Active = false }
        });
        _settings.Setup(r => r.GetByUserIdAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QuinielaNotificationSetting>
            {
                new() { UserId = UserId, QuinielaId = 6, Level = QuinielaNotificationLevels.Muted, Active = true }
            });

        // Act
        var response = await _app.GetPreferencesAsync(UserId);

        // Assert
        response.Data.Preset.Should().Be(NotificationPresets.Custom);
        response.Data.ModeResult.Should().Be(NotificationModes.InboxOnly);
        response.Data.Quinielas.Should().HaveCount(2); // la membresia inactiva no aparece
        response.Data.Quinielas.Should().ContainSingle(q => q.QuinielaId == QuinielaId)
            .Which.Level.Should().Be(QuinielaNotificationLevels.All); // sin fila de nivel = ALL
        response.Data.Quinielas.Should().ContainSingle(q => q.QuinielaId == 6)
            .Which.Level.Should().Be(QuinielaNotificationLevels.Muted);
    }

    // ---------------------------------------------------------------- UpdatePreferencesAsync

    [Fact]
    public async Task UpdatePreferencesAsync_PresetKnown_IgnoresIndividualModesFromRequest()
    {
        // Arrange: preset ALL con modos individuales que pretenden colarse
        var request = ValidUpdate(
            preset: NotificationPresets.All,
            modeResult: NotificationModes.InboxOnly, // debe ignorarse: ALL lo pone IMMEDIATE
            modeSocial: NotificationModes.Digest,    // debe ignorarse: ALL lo pone IMMEDIATE
            quietHoursEnabled: false,
            quietStartMinute: 600,
            quietEndMinute: 200,
            dailyCap: 12,
            digestHourMinute: 300);

        NotificationPreference? inserted = null;
        _preferences.Setup(r => r.InsertAsync(It.IsAny<NotificationPreference>()))
            .Callback<NotificationPreference>(p => inserted = p)
            .ReturnsAsync(true);

        // Act
        var response = await _app.UpdatePreferencesAsync(UserId, request);

        // Assert
        response.isSuccess.Should().BeTrue();
        response.Data.Preset.Should().Be(NotificationPresets.All);
        response.Data.ModeDeadline.Should().Be(NotificationModes.Immediate);
        response.Data.ModeResult.Should().Be(NotificationModes.Immediate);
        response.Data.ModeSocial.Should().Be(NotificationModes.Immediate);
        response.Data.QuietHoursEnabled.Should().BeFalse();
        response.Data.QuietStartMinute.Should().Be(600);
        response.Data.QuietEndMinute.Should().Be(200);
        response.Data.DailyCap.Should().Be(12);
        response.Data.DigestHourMinute.Should().Be(300);

        inserted.Should().NotBeNull();
        inserted!.UserId.Should().Be(UserId);
        inserted.Active.Should().BeTrue(); // anti-regresion: sin Active la fila existe pero nadie la lee
        _preferences.Verify(r => r.UpdateAsync(It.IsAny<NotificationPreference>()), Times.Never);
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdatePreferencesAsync_PresetCustom_UsesRequestModes_AndKeepsCurrentForMissingOnes()
    {
        // Arrange: fila existente ESSENTIAL (se relee por id antes del UpdateAsync)
        var existing = new NotificationPreference
        {
            Id = 1,
            UserId = UserId,
            Preset = NotificationPresets.Essential,
            Active = true
        };
        existing.ModeStandings = NotificationModes.InboxOnly;
        existing.ModeRoundup = NotificationModes.InboxOnly;
        existing.ModeResult = NotificationModes.InboxOnly;
        existing.ModeSocial = NotificationModes.InboxOnly;

        _preferences.Setup(r => r.GetByUserIdAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        _preferences.Setup(r => r.GetAsync(1)).ReturnsAsync(existing);

        var request = ValidUpdate(
            preset: NotificationPresets.Custom,
            modeDeadline: null,                      // falta -> conserva el actual (IMMEDIATE)
            modeWeekOpen: NotificationModes.Digest,   // del request
            modeStandings: null,                      // conserva INBOX_ONLY
            modeRoundup: null,                        // conserva INBOX_ONLY
            modeResult: NotificationModes.Immediate,  // del request
            modeSocial: NotificationModes.Digest,     // del request
            dailyCap: 20);

        // Act
        var response = await _app.UpdatePreferencesAsync(UserId, request);

        // Assert
        response.isSuccess.Should().BeTrue();
        response.Data.Preset.Should().Be(NotificationPresets.Custom);
        response.Data.ModeDeadline.Should().Be(NotificationModes.Immediate);
        response.Data.ModeWeekOpen.Should().Be(NotificationModes.Digest);
        response.Data.ModeStandings.Should().Be(NotificationModes.InboxOnly);
        response.Data.ModeRoundup.Should().Be(NotificationModes.InboxOnly);
        response.Data.ModeResult.Should().Be(NotificationModes.Immediate);
        response.Data.ModeSocial.Should().Be(NotificationModes.Digest);
        response.Data.DailyCap.Should().Be(20);
        _preferences.Verify(r => r.InsertAsync(It.IsAny<NotificationPreference>()), Times.Never);
        _preferences.Verify(
            r => r.UpdateAsync(It.Is<NotificationPreference>(p =>
                p.Id == 1 &&
                p.Preset == NotificationPresets.Custom &&
                p.ModeSocial == NotificationModes.Digest &&
                p.DailyCap == 20)),
            Times.Once);
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdatePreferencesAsync_UnknownPreset_RejectsWithExactValidatorMessage()
    {
        // Arrange
        var request = ValidUpdate(preset: "MEGA");

        // Act
        var response = await _app.UpdatePreferencesAsync(UserId, request);

        // Assert
        response.isSuccess.Should().BeFalse();
        response.Message.Should().Contain("Preset de notificaciones no válido.");
        _preferences.Verify(r => r.InsertAsync(It.IsAny<NotificationPreference>()), Times.Never);
        _preferences.Verify(r => r.UpdateAsync(It.IsAny<NotificationPreference>()), Times.Never);
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdatePreferencesAsync_InvalidMode_RejectsWithExactValidatorMessage()
    {
        // Arrange: un solo modo individual invalido
        var request = ValidUpdate(preset: NotificationPresets.Custom, modeResult: "SMOKE");

        // Act
        var response = await _app.UpdatePreferencesAsync(UserId, request);

        // Assert
        response.isSuccess.Should().BeFalse();
        response.Message.Should().Contain("Modo de notificación no válido.");
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------- SetQuinielaLevelAsync

    [Fact]
    public async Task SetQuinielaLevelAsync_UserNotMember_RejectsWithExactMessage()
    {
        // Arrange: el usuario no tiene membresias
        var request = new SetQuinielaNotificationLevelRequestDto(QuinielaNotificationLevels.Muted);

        // Act
        var response = await _app.SetQuinielaLevelAsync(UserId, QuinielaId, request);

        // Assert
        response.isSuccess.Should().BeFalse();
        response.Message.Should().Be("No eres miembro de esta quiniela.");
        _settings.Verify(r => r.InsertAsync(It.IsAny<QuinielaNotificationSetting>()), Times.Never);
        _settings.Verify(r => r.UpdateAsync(It.IsAny<QuinielaNotificationSetting>()), Times.Never);
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetQuinielaLevelAsync_InactiveMembership_IsRejectedToo()
    {
        // Arrange: membresia inactiva de la quiniela 5: no cuenta como miembro
        _members.Setup(r => r.GetByUserIdAsync(UserId)).ReturnsAsync(new List<QuinielaMember>
        {
            new() { Id = 1, QuinielaId = QuinielaId, UserId = UserId, Active = false }
        });
        var request = new SetQuinielaNotificationLevelRequestDto(QuinielaNotificationLevels.Muted);

        // Act
        var response = await _app.SetQuinielaLevelAsync(UserId, QuinielaId, request);

        // Assert
        response.isSuccess.Should().BeFalse();
        response.Message.Should().Be("No eres miembro de esta quiniela.");
        _settings.Verify(r => r.InsertAsync(It.IsAny<QuinielaNotificationSetting>()), Times.Never);
    }

    [Fact]
    public async Task SetQuinielaLevelAsync_ActiveMember_InsertsSettingWithActiveTrue()
    {
        // Arrange
        ArrangeActiveMember(QuinielaId);

        // El alta se refleja en la lectura posterior (misma instancia de lista).
        var stored = new List<QuinielaNotificationSetting>();
        _settings.Setup(r => r.GetByUserIdAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<QuinielaNotificationSetting>)stored);
        _settings.Setup(r => r.InsertAsync(It.IsAny<QuinielaNotificationSetting>()))
            .Callback<QuinielaNotificationSetting>(s => stored.Add(s))
            .ReturnsAsync(true);

        var request = new SetQuinielaNotificationLevelRequestDto(QuinielaNotificationLevels.Essential);

        // Act
        var response = await _app.SetQuinielaLevelAsync(UserId, QuinielaId, request);

        // Assert
        response.isSuccess.Should().BeTrue();
        var inserted = stored.Should().ContainSingle().Subject;
        inserted.UserId.Should().Be(UserId);
        inserted.QuinielaId.Should().Be(QuinielaId);
        inserted.Level.Should().Be(QuinielaNotificationLevels.Essential);
        inserted.Active.Should().BeTrue(); // anti-regresion: sin Active la fila es invisible para el dispatcher
        response.Data.Quinielas.Should().ContainSingle()
            .Which.Level.Should().Be(QuinielaNotificationLevels.Essential);
        _settings.Verify(r => r.UpdateAsync(It.IsAny<QuinielaNotificationSetting>()), Times.Never);
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SetQuinielaLevelAsync_ExistingSetting_UpdatesItWithoutInserting()
    {
        // Arrange
        ArrangeActiveMember(QuinielaId);

        var existing = new QuinielaNotificationSetting
        {
            Id = 9,
            UserId = UserId,
            QuinielaId = QuinielaId,
            Level = QuinielaNotificationLevels.All,
            Active = true
        };
        _settings.Setup(r => r.GetByUserIdAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QuinielaNotificationSetting> { existing });
        _settings.Setup(r => r.GetAsync(9)).ReturnsAsync(existing);

        var request = new SetQuinielaNotificationLevelRequestDto(QuinielaNotificationLevels.Muted);

        // Act
        var response = await _app.SetQuinielaLevelAsync(UserId, QuinielaId, request);

        // Assert
        response.isSuccess.Should().BeTrue();
        existing.Level.Should().Be(QuinielaNotificationLevels.Muted);
        _settings.Verify(r => r.InsertAsync(It.IsAny<QuinielaNotificationSetting>()), Times.Never);
        _settings.Verify(r => r.UpdateAsync(It.Is<QuinielaNotificationSetting>(s => s.Id == 9)), Times.Once);
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SetQuinielaLevelAsync_InvalidLevel_RejectsWithExactValidatorMessage()
    {
        // Arrange
        ArrangeActiveMember(QuinielaId);
        var request = new SetQuinielaNotificationLevelRequestDto("LOUD");

        // Act
        var response = await _app.SetQuinielaLevelAsync(UserId, QuinielaId, request);

        // Assert
        response.isSuccess.Should().BeFalse();
        response.Message.Should().Be("Nivel de quiniela no válido.");
        _settings.Verify(r => r.InsertAsync(It.IsAny<QuinielaNotificationSetting>()), Times.Never);
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------- GetInboxAsync

    [Fact]
    public async Task GetInboxAsync_MoreItemsThanTake_SetsNextBeforeUtcToLastReturnedItem()
    {
        // Arrange: piden 2; el repositorio (llamado con take + 1 = 3) devuelve 3
        var t1 = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 11, 17, 11, 0, 0, DateTimeKind.Utc);
        var t3 = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
        _inbox.Setup(r => r.GetByUserAsync(UserId, 3, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<NotificationInboxItem>)new List<NotificationInboxItem>
            {
                NewItem(3, t3),
                NewItem(2, t2),
                NewItem(1, t1)
            });
        _inbox.Setup(r => r.CountUnreadAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync(7);

        // Act
        var response = await _app.GetInboxAsync(UserId, take: 2, beforeUtc: null);

        // Assert
        response.isSuccess.Should().BeTrue();
        response.Data.Items.Should().HaveCount(2); // el sobrante solo dice que hay mas pagina
        response.Data.Items[0].Id.Should().Be(3);
        response.Data.Items[1].Id.Should().Be(2);
        response.Data.Items.Should().OnlyContain(i => !i.IsRead);
        response.Data.UnreadCount.Should().Be(7);
        response.Data.NextBeforeUtc.Should().Be(t2); // CreatedUtc del ultimo devuelto
        _inbox.Verify(r => r.GetByUserAsync(UserId, 3, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetInboxAsync_NoMoreItems_NextBeforeUtcIsNull()
    {
        // Arrange: piden 2 y solo hay 2
        var t1 = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 11, 17, 11, 0, 0, DateTimeKind.Utc);
        _inbox.Setup(r => r.GetByUserAsync(UserId, 3, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<NotificationInboxItem>)new List<NotificationInboxItem>
            {
                NewItem(2, t2),
                NewItem(1, t1)
            });
        _inbox.Setup(r => r.CountUnreadAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync(2);

        // Act
        var response = await _app.GetInboxAsync(UserId, take: 2, beforeUtc: null);

        // Assert
        response.Data.Items.Should().HaveCount(2);
        response.Data.NextBeforeUtc.Should().BeNull();
        response.Data.UnreadCount.Should().Be(2);
    }

    [Theory]
    [InlineData(0, 1)]     // fuera de rango por abajo -> 1 (el repositorio recibe take + 1 = 2)
    [InlineData(-5, 1)]
    [InlineData(500, 100)] // fuera de rango por arriba -> 100 (el repositorio recibe 101)
    public async Task GetInboxAsync_TakeOutOfRange_IsClamped(int requested, int expectedTake)
    {
        // Arrange
        _inbox.Setup(r => r.GetByUserAsync(UserId, expectedTake + 1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<NotificationInboxItem>)new List<NotificationInboxItem>());
        _inbox.Setup(r => r.CountUnreadAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync(0);

        // Act
        var response = await _app.GetInboxAsync(UserId, requested, beforeUtc: null);

        // Assert
        response.isSuccess.Should().BeTrue();
        response.Data.Items.Should().BeEmpty();
        _inbox.Verify(r => r.GetByUserAsync(UserId, expectedTake + 1, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetInboxAsync_WithBeforeUtc_PassesItThroughToTheRepository()
    {
        // Arrange
        var cursor = new DateTime(2026, 11, 17, 11, 0, 0, DateTimeKind.Utc);
        _inbox.Setup(r => r.GetByUserAsync(UserId, 11, cursor, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<NotificationInboxItem>)new List<NotificationInboxItem>());
        _inbox.Setup(r => r.CountUnreadAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync(0);

        // Act
        var response = await _app.GetInboxAsync(UserId, take: 10, beforeUtc: cursor);

        // Assert
        response.isSuccess.Should().BeTrue();
        _inbox.Verify(r => r.GetByUserAsync(UserId, 11, cursor, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------------------------------------------------------------- MarkAllRead / MarkRead

    [Fact]
    public async Task MarkAllReadAsync_MarksWithFixedClock_AndSavesOnce()
    {
        // Act
        var response = await _app.MarkAllReadAsync(UserId);

        // Assert
        response.isSuccess.Should().BeTrue();
        response.Data.Should().BeTrue();
        _inbox.Verify(r => r.MarkAllReadAsync(UserId, FixedUtcNow, It.IsAny<CancellationToken>()), Times.Once);
        _uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MarkReadAsync_ItemNotFoundOrForeign_ReturnsExactMessage()
    {
        // Arrange: el repositorio filtra por userId (IDOR); un id ajeno devuelve false igual que uno inexistente
        _inbox.Setup(r => r.MarkReadAsync(UserId, 55, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var response = await _app.MarkReadAsync(UserId, 55);

        // Assert
        response.isSuccess.Should().BeFalse();
        response.Message.Should().Be("Notificación no encontrada.");
    }

    [Fact]
    public async Task MarkReadAsync_ItemOfUser_MarksWithFixedClock()
    {
        // Arrange
        _inbox.Setup(r => r.MarkReadAsync(UserId, 55, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var response = await _app.MarkReadAsync(UserId, 55);

        // Assert
        response.isSuccess.Should().BeTrue();
        response.Data.Should().BeTrue();
        _inbox.Verify(r => r.MarkReadAsync(UserId, 55, FixedUtcNow, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------------------------------------------------------------- IDOR

    [Fact]
    public async Task EveryRepositoryCall_ReceivesTheUserIdOfTheParameter_NeverAnother()
    {
        // Arrange: el usuario es miembro activo de la quiniela 5
        ArrangeActiveMember(QuinielaId);

        // Act: recorre todos los metodos de la aplicacion
        await _app.GetPreferencesAsync(UserId);
        await _app.UpdatePreferencesAsync(UserId, ValidUpdate());
        await _app.SetQuinielaLevelAsync(UserId, QuinielaId, new SetQuinielaNotificationLevelRequestDto(QuinielaNotificationLevels.All));
        await _app.GetInboxAsync(UserId, 30, null);
        await _app.MarkAllReadAsync(UserId);
        await _app.MarkReadAsync(UserId, 55);

        // Assert (IDOR): ninguna llamada al repositorio cruza el userId del parametro
        _preferences.Verify(r => r.GetByUserIdAsync(UserId, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        _preferences.Verify(r => r.GetByUserIdAsync(It.Is<int>(id => id != UserId), It.IsAny<CancellationToken>()), Times.Never);
        _settings.Verify(r => r.GetByUserIdAsync(It.Is<int>(id => id != UserId), It.IsAny<CancellationToken>()), Times.Never);
        _settings.Verify(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()), Times.Never);
        _members.Verify(r => r.GetByUserIdAsync(It.Is<int>(id => id != UserId)), Times.Never);
        _inbox.Verify(r => r.GetByUserAsync(It.Is<int>(id => id != UserId), It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()), Times.Never);
        _inbox.Verify(r => r.CountUnreadAsync(It.Is<int>(id => id != UserId), It.IsAny<CancellationToken>()), Times.Never);
        _inbox.Verify(r => r.MarkAllReadAsync(It.Is<int>(id => id != UserId), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _inbox.Verify(r => r.MarkReadAsync(It.Is<int>(id => id != UserId), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _quinielas.Verify(r => r.GetAsync(It.Is<int>(id => id != QuinielaId)), Times.Never);
    }
}
