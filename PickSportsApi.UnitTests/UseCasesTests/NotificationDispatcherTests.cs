using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Notifications;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Microsoft.Extensions.Configuration;
using Moq;
using UseCases.Notifications;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// SPEC-030 (plan 2.5 y 4): dispatcher de notificaciones. Fija con Moq los metodos EXACTOS del
/// contrato (cualquier otro equivalente devuelve null en el mock y rompe el test):
/// - Off delega tal cual y no toca la bandeja; clave ausente o modo desconocido = Off.
/// - Shadow envia como Off, deja sombra PushState=SENT con la razon del motor y un fallo de la
///   sombra jamas rompe el envio real.
/// - On: SEND_NOW / DEFER_TO_DIGEST / INBOX_ONLY por cada razon, consolidacion por GroupKey,
///   nombres "A", "A y B", "A, B y 2 mas" (sin nombrar las MUTED), lotes por despacho y resumenes.
/// El reloj se controla con el parametro opcional del constructor.
/// </summary>
public class NotificationDispatcherTests
{
    private static readonly TimeZoneInfo Tz = QuinielaReminderApplication.GetMexicoTimeZone();

    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IWebPushNotificationService> _mockWebPush = new();
    private readonly Mock<IAppLogger<NotificationDispatcher>> _mockLogger = new();
    private readonly Mock<IConfiguration> _mockConfig = new();

    private readonly Mock<INotificationPreferenceRepository> _mockPreferences = new();
    private readonly Mock<IQuinielaNotificationSettingRepository> _mockSettings = new();
    private readonly Mock<INotificationInboxRepository> _mockInbox = new();
    private readonly Mock<IQuinielaMemberRepository> _mockMembers = new();
    private readonly Mock<IQuinielaRepository> _mockQuinielas = new();
    private readonly Mock<IPushSubscriptionRepository> _mockSubscriptions = new();

    private readonly List<(int UserId, PushNotificationPayload Payload)> _sentToUsers = new();
    private readonly List<(int QuinielaId, PushNotificationPayload Payload)> _sentToQuinielas = new();
    private readonly List<NotificationInboxItem> _insertedItems = new();
    private readonly List<NotificationInboxItem> _updatedItems = new();

    public NotificationDispatcherTests()
    {
        _mockUow.Setup(u => u.NotificationPreferences).Returns(_mockPreferences.Object);
        _mockUow.Setup(u => u.QuinielaNotificationSettings).Returns(_mockSettings.Object);
        _mockUow.Setup(u => u.NotificationInbox).Returns(_mockInbox.Object);
        _mockUow.Setup(u => u.QuinielaMembers).Returns(_mockMembers.Object);
        _mockUow.Setup(u => u.Quinielas).Returns(_mockQuinielas.Object);
        _mockUow.Setup(u => u.PushSubscriptions).Returns(_mockSubscriptions.Object);
        _mockUow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        // Valores por defecto: preferencia BALANCED por usuario, sin niveles por quiniela (ALL),
        // bandeja limpia y suscripcion activa.
        _mockPreferences
            .Setup(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<int> ids, CancellationToken _) =>
                (IReadOnlyList<NotificationPreference>)ids
                    .Select(id => new NotificationPreference { UserId = id, Active = true })
                    .ToList());
        _mockSettings
            .Setup(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<int> _, CancellationToken _) => (IReadOnlyList<QuinielaNotificationSetting>)new List<QuinielaNotificationSetting>());
        // FlushDigests reevalúa por ítem con los niveles actuales del usuario (defecto 3).
        _mockSettings
            .Setup(r => r.GetByUserIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<QuinielaNotificationSetting>)new List<QuinielaNotificationSetting>());
        _mockPreferences
            .Setup(r => r.GetByUserIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((NotificationPreference?)null);

        _mockInbox.Setup(r => r.ExistsGroupAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _mockInbox.Setup(r => r.CountPushedTodayAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        _mockInbox.Setup(r => r.GetLastPushedUtcAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateTime?)null);
        _mockInbox.Setup(r => r.GetPendingDigestAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NotificationInboxItem>());
        _mockInbox.Setup(r => r.GetUserIdsWithPendingDigestAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<int>());
        _mockInbox.Setup(r => r.InsertAsync(It.IsAny<NotificationInboxItem>()))
            .Callback<NotificationInboxItem>(item => _insertedItems.Add(item))
            .ReturnsAsync(true);
        _mockInbox.Setup(r => r.UpdateAsync(It.IsAny<NotificationInboxItem>()))
            .Callback<NotificationInboxItem>(item => _updatedItems.Add(item))
            .ReturnsAsync(true);

        _mockSubscriptions.Setup(r => r.GetActiveSubscriptionsByUserAsync(It.IsAny<int>()))
            .ReturnsAsync(new List<PushSubscription> { new() { UserId = 7, Active = true } });

        ArrangeUserPushDelivers(2);
        _mockWebPush
            .Setup(w => w.SendNotificationToQuinielaAsync(It.IsAny<int>(), It.IsAny<PushNotificationPayload>(), It.IsAny<CancellationToken>()))
            .Callback<int, PushNotificationPayload, CancellationToken>((quinielaId, payload, _) => _sentToQuinielas.Add((quinielaId, payload)))
            .ReturnsAsync(2);
    }

    // ---------------------------------------------------------------- Helpers

    /// <summary>Instante UTC equivalente a esa hora local de Mexico (2026: UTC-6 fijo, sin DST).</summary>
    private static DateTime Local(int hour, int minute, int day = 17) =>
        TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(new DateTime(2026, 11, day, hour, minute, 0), DateTimeKind.Unspecified), Tz);

    /// <summary>Medio dia local: fuera del descanso por defecto (23:00-08:00) y lejos de la hora de resumen.</summary>
    private static DateTime NoonUtc => Local(12, 0);

    private static NotificationContent WeekOpenContent(string message = "¡Jornada 5 abierta en {quinielas}!") =>
        new(NotificationCategories.WeekOpen, "WEEK_OPEN:w100", "📋 ¡Jornada 5 disponible!", message, "/fixtures?weekId=100",
            new { type = "week_opened", weekId = 100 });

    private void ArrangeMode(string mode) =>
        _mockConfig.Setup(c => c["Notifications:Policy:Mode"]).Returns(mode);

    private void ArrangeUserPushDelivers(int delivered)
    {
        _mockWebPush
            .Setup(w => w.SendNotificationToUserAsync(It.IsAny<int>(), It.IsAny<PushNotificationPayload>(), It.IsAny<CancellationToken>()))
            .Callback<int, PushNotificationPayload, CancellationToken>((userId, payload, _) => _sentToUsers.Add((userId, payload)))
            .ReturnsAsync(delivered);
    }

    private void ArrangeMembers(int quinielaId, params (int UserId, bool Active)[] members)
    {
        var list = members.Select(m => new QuinielaMember
        {
            UserId = m.UserId,
            QuinielaId = quinielaId,
            Active = m.Active,
            Alias = "alias"
        }).ToList();

        _mockMembers.Setup(r => r.GetMembersAsync(quinielaId)).ReturnsAsync(list);
    }

    private void ArrangeQuinielaName(int quinielaId, string name) =>
        _mockQuinielas.Setup(q => q.GetAsync(quinielaId))
            .ReturnsAsync(new Quiniela { Id = quinielaId, Name = name, Active = true });

    private void ArrangePreferences(params NotificationPreference[] preferences) =>
        _mockPreferences
            .Setup(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<int> _, CancellationToken _) => (IReadOnlyList<NotificationPreference>)preferences.ToList());

    private void ArrangeSettings(params (int UserId, int QuinielaId, string Level)[] rows) =>
        _mockSettings
            .Setup(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<int> _, CancellationToken _) => (IReadOnlyList<QuinielaNotificationSetting>)rows
                .Select(row => new QuinielaNotificationSetting
                {
                    UserId = row.UserId,
                    QuinielaId = row.QuinielaId,
                    Level = row.Level,
                    Active = true
                })
                .ToList());

    private void ArrangePending(params NotificationInboxItem[] items)
    {
        _mockInbox.Setup(r => r.GetUserIdsWithPendingDigestAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(items.Select(item => item.UserId).Distinct().ToList());
        _mockInbox.Setup(r => r.GetPendingDigestAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int userId, CancellationToken _) =>
                (IReadOnlyList<NotificationInboxItem>)items.Where(item => item.UserId == userId).ToList());

        foreach (var item in items)
        {
            _mockInbox.Setup(r => r.GetAsync(item.Id)).ReturnsAsync(item);
        }
    }

    private static NotificationInboxItem PendingItem(
        int id,
        int userId,
        string category = NotificationCategories.Result,
        DateTime? createdUtc = null,
        int? quinielaId = null,
        string? dataJson = null) =>
        new()
        {
            Id = id,
            UserId = userId,
            Category = category,
            GroupKey = $"RESULT:m{id}",
            Title = "⚽ Resultado de tu pick",
            Message = "Tu pick del partido ya tiene resultado",
            Url = "/standings",
            PushState = NotificationPushStates.PendingDigest,
            DecisionReason = NotificationDecisionReasons.CategoryDigest,
            CreatedUtc = createdUtc ?? Local(10, 30),
            DateLocal = "2026-11-17",
            Active = true,
            QuinielaId = quinielaId,
            DataJson = dataJson
        };

    private NotificationDispatcher CreateDispatcher(DateTime? nowUtc = null)
    {
        var clock = nowUtc.HasValue ? () => nowUtc.Value : (Func<DateTime>)(() => DateTime.UtcNow);
        return new NotificationDispatcher(_mockUow.Object, _mockWebPush.Object, _mockConfig.Object, _mockLogger.Object, clock);
    }

    // ---------------------------------------------------------------- Modo Off: delegacion exacta

    [Fact]
    public async Task DispatchToUserAsync_ModoOff_DelegaExactamenteSinTocarBandeja()
    {
        // Arrange: modo Off y un mensaje sin token (como los productores hoy).
        ArrangeMode("Off");
        var content = new NotificationContent(
            NotificationCategories.WeekOpen, "WEEK_OPEN:w100", "📋 ¡Jornada 5 disponible!",
            "Ya puedes ingresar tus pronósticos para la Jornada 5 en Quiniela A.", "/fixtures?weekId=100",
            new { type = "week_opened", weekId = 100 });
        var request = new NotificationRequest(7, 1, content);
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchToUserAsync(request);

        // Assert: delegacion exacta al servicio de push, con el payload actual (sin Tag).
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].UserId.Should().Be(7);
        _sentToUsers[0].Payload.Title.Should().Be(content.Title);
        _sentToUsers[0].Payload.Message.Should().Be(content.Message);
        _sentToUsers[0].Payload.Url.Should().Be(content.Url);
        _sentToUsers[0].Payload.Data.Should().BeSameAs(content.Data);
        _sentToUsers[0].Payload.Tag.Should().BeNull();

        _mockWebPush.Verify(w => w.SendNotificationToQuinielaAsync(
            It.IsAny<int>(), It.IsAny<PushNotificationPayload>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockInbox.Verify(r => r.InsertAsync(It.IsAny<NotificationInboxItem>()), Times.Never);
        _mockInbox.Verify(r => r.ExistsGroupAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockPreferences.Verify(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);

        summary.Should().Be(new DispatchSummary(1, 1, 0, 0, 2));
    }

    [Fact]
    public async Task DispatchToUserAsync_ModoOff_SustituyeElTokenPorElNombreDeEsaQuiniela()
    {
        // Arrange
        ArrangeMode("Off");
        ArrangeQuinielaName(5, "Quiniela X");
        var request = new NotificationRequest(7, 5, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        await dispatcher.DispatchToUserAsync(request);

        // Assert: el {quinielas} del mensaje se resuelve con la quiniela del request.
        _mockQuinielas.Verify(q => q.GetAsync(5), Times.Once);
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela X!");
        _mockInbox.Verify(r => r.InsertAsync(It.IsAny<NotificationInboxItem>()), Times.Never);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOff_EnviaUnaVezPorQuinielaSinBandeja()
    {
        // Arrange
        ArrangeMode("Off");
        ArrangeQuinielaName(1, "Quiniela A");
        ArrangeQuinielaName(2, "Quiniela B");
        var broadcast = new NotificationBroadcast(new List<int> { 1, 2 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: una llamada por quiniela con el nombre de esa quiniela, sin tocar la bandeja.
        _sentToQuinielas.Should().HaveCount(2);
        _sentToQuinielas[0].QuinielaId.Should().Be(1);
        _sentToQuinielas[0].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela A!");
        _sentToQuinielas[1].QuinielaId.Should().Be(2);
        _sentToQuinielas[1].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela B!");

        _mockWebPush.Verify(w => w.SendNotificationToUserAsync(
            It.IsAny<int>(), It.IsAny<PushNotificationPayload>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockInbox.Verify(r => r.InsertAsync(It.IsAny<NotificationInboxItem>()), Times.Never);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);

        // En Off no se consultan los miembros: no se sabe a cuantos usuarios llego.
        summary.Should().Be(new DispatchSummary(0, 2, 0, 0, 4));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ClaveAusente_ComportaComoOff()
    {
        // Arrange: sin Setup del indexer, IConfiguration["Notifications:Policy:Mode"] es null.
        var broadcast = new NotificationBroadcast(new List<int> { 1, 2 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: falla cerrado al comportamiento actual.
        _sentToQuinielas.Should().HaveCount(2);
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().BeEmpty();
        summary.Should().Be(new DispatchSummary(0, 2, 0, 0, 4));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoDesconocido_ComportaComoOff()
    {
        // Arrange
        ArrangeMode("Bogus");
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: valor no reconocido = Off.
        _sentToQuinielas.Should().HaveCount(1);
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().BeEmpty();
        summary.PushesDelivered.Should().Be(2);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoEnMayusculas_AplicaPolitica()
    {
        // Arrange: el modo no distingue mayusculas.
        ArrangeMode("ON");
        ArrangeMembers(1, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: politica On, no envio por quiniela.
        _sentToQuinielas.Should().BeEmpty();
        _sentToUsers.Should().HaveCount(1);
        summary.SentNow.Should().Be(1);
    }

    // ---------------------------------------------------------------- Modo Shadow

    [Fact]
    public async Task DispatchToUserAsync_ModoShadow_EnviaComoOffYGuardaLaSombra()
    {
        // Arrange
        ArrangeMode("Shadow");
        ArrangeQuinielaName(5, "Quiniela X");
        var request = new NotificationRequest(7, 5, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchToUserAsync(request);

        // Assert: el envio real ocurre exactamente como en Off...
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela X!");

        // ...y ademas queda la sombra: PushState=SENT con la razon que habria dicho el motor.
        _insertedItems.Should().HaveCount(1);
        var shadow = _insertedItems[0];
        shadow.UserId.Should().Be(7);
        shadow.PushState.Should().Be(NotificationPushStates.Sent);
        shadow.DecisionReason.Should().Be(NotificationDecisionReasons.Allowed);
        shadow.PushedUtc.Should().Be(NoonUtc);
        shadow.CreatedUtc.Should().Be(NoonUtc);
        shadow.Active.Should().BeTrue();
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);

        // Log de sombra con el formato del contrato.
        _mockLogger.Verify(l => l.LogInformation(
            It.Is<string>(m => m.Contains("[Notifications] SHADOW would=")),
            It.Is<object[]>(args => Equals(args[0], NotificationDecisions.SendNow)
                && Equals(args[1], NotificationDecisionReasons.Allowed)
                && Equals(args[2], 7)
                && Equals(args[3], NotificationCategories.WeekOpen))), Times.Once);

        summary.Should().Be(new DispatchSummary(1, 1, 0, 0, 2));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoShadow_EnviaPorQuinielaYEvaluaPorUsuario()
    {
        // Arrange: una quiniela con dos usuarios activos.
        ArrangeMode("Shadow");
        ArrangeMembers(1, (7, true), (8, true));
        ArrangeQuinielaName(1, "Quiniela A");
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: envio real por quiniela (una vez)...
        _sentToQuinielas.Should().HaveCount(1);
        _sentToUsers.Should().BeEmpty();

        // ...y sombra por usuario: dos items SENT y dos logs.
        _insertedItems.Should().HaveCount(2);
        _insertedItems.Should().OnlyContain(item => item.PushState == NotificationPushStates.Sent);
        _insertedItems.Select(item => item.UserId).Should().BeEquivalentTo(new[] { 7, 8 });
        _mockLogger.Verify(
            l => l.LogInformation(It.Is<string>(m => m.Contains("[Notifications] SHADOW would=")), It.IsAny<object[]>()),
            Times.Exactly(2));
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);

        summary.UsersTargeted.Should().Be(2);
        summary.SentNow.Should().Be(1);
        summary.PushesDelivered.Should().Be(2);
    }

    [Fact]
    public async Task DispatchToUserAsync_ModoShadow_FalloDeLaSombraNoRompeElEnvio()
    {
        // Arrange: el lote de preferencias explota despues de que el envio real ya ocurrio.
        ArrangeMode("Shadow");
        _mockPreferences
            .Setup(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom de sombra"));
        var request = new NotificationRequest(7, 5, WeekOpenContent(message: "Tu Jornada 5 está abierta"));
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act: no debe lanzar.
        var summary = await dispatcher.DispatchToUserAsync(request);

        // Assert: el envio real ocurrio igual, no se guardo nada y el error quedo en el log.
        _sentToUsers.Should().HaveCount(1);
        _insertedItems.Should().BeEmpty();
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
        _mockLogger.Verify(l => l.LogError(It.Is<string>(m => m.Contains("sombra")), It.IsAny<object[]>()), Times.Once);
        summary.Should().Be(new DispatchSummary(1, 1, 0, 0, 2));
    }

    [Fact]
    public async Task DispatchToUserAsync_ModoShadow_SaveLanzaNoPropagaYDevuelveElResumen()
    {
        // Arrange: el envio real ocurre y luego el guardado de la sombra explota.
        ArrangeMode("Shadow");
        _mockUow.Setup(u => u.Save(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom al guardar la sombra"));
        var request = new NotificationRequest(7, 5, WeekOpenContent(message: "Tu Jornada 5 está abierta"));
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act: no debe lanzar, igual que el despacho por broadcast.
        var summary = await dispatcher.DispatchToUserAsync(request);

        // Assert: el push salio, el error quedo en el log y el resumen es el real del envio.
        _sentToUsers.Should().HaveCount(1);
        _mockLogger.Verify(l => l.LogError(It.Is<string>(m => m.Contains("sombra")), It.IsAny<object[]>()), Times.Once);
        summary.Should().Be(new DispatchSummary(1, 1, 0, 0, 2));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoShadow_FalloAlRecolectarMiembrosNoRompeElEnvio()
    {
        // Arrange: la consulta de miembros explota despues de que el envio real ya ocurrio.
        ArrangeMode("Shadow");
        ArrangeQuinielaName(1, "Quiniela A");
        _mockMembers.Setup(r => r.GetMembersAsync(1))
            .ThrowsAsync(new InvalidOperationException("boom de miembros"));
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act: no debe lanzar.
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: el envio por quiniela ocurrio igual, no se guardo nada y quedo en el log.
        _sentToQuinielas.Should().HaveCount(1);
        _insertedItems.Should().BeEmpty();
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
        _mockLogger.Verify(l => l.LogError(It.Is<string>(m => m.Contains("sombra")), It.IsAny<object[]>()), Times.Once);
        summary.SentNow.Should().Be(1);
        summary.PushesDelivered.Should().Be(2);
    }

    [Fact]
    public async Task DispatchToUserAsync_ModoShadow_UsuarioYaConsolidado_NoInsertaSombra()
    {
        // Arrange: ya existe un item para este GroupKey; la sombra refleja la omision de On.
        ArrangeMode("Shadow");
        _mockInbox.Setup(r => r.ExistsGroupAsync(7, "WEEK_OPEN:w100", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var request = new NotificationRequest(7, 5, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchToUserAsync(request);

        // Assert: el envio real ocurre, pero la sombra no inserta nada.
        _sentToUsers.Should().HaveCount(1);
        _insertedItems.Should().BeEmpty();
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
        summary.SentNow.Should().Be(1);
    }

    // ---------------------------------------------------------------- Modo On: decisiones por usuario

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_SendNow_EnviaAlUsuarioYGuardaBandejaSent()
    {
        // Arrange: un usuario activo; WEEK_OPEN en IMMEDIATE con todo a favor.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        var content = WeekOpenContent();
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, content);
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: un push por usuario (nunca por quiniela) con Tag = GroupKey y Data del contenido.
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].UserId.Should().Be(7);
        _sentToUsers[0].Payload.Title.Should().Be(content.Title);
        _sentToUsers[0].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela A!");
        _sentToUsers[0].Payload.Url.Should().Be(content.Url);
        _sentToUsers[0].Payload.Data.Should().BeSameAs(content.Data);
        _sentToUsers[0].Payload.Tag.Should().Be(content.GroupKey);
        _mockWebPush.Verify(w => w.SendNotificationToQuinielaAsync(
            It.IsAny<int>(), It.IsAny<PushNotificationPayload>(), It.IsAny<CancellationToken>()), Times.Never);

        // Bandeja: SENT con la razon del motor, Active=true, fecha local de Mexico y DataJson.
        _insertedItems.Should().HaveCount(1);
        var item = _insertedItems[0];
        item.UserId.Should().Be(7);
        item.Category.Should().Be(NotificationCategories.WeekOpen);
        item.GroupKey.Should().Be("WEEK_OPEN:w100");
        item.PushState.Should().Be(NotificationPushStates.Sent);
        item.DecisionReason.Should().Be(NotificationDecisionReasons.Allowed);
        item.Active.Should().BeTrue();
        item.QuinielaId.Should().Be(1);
        item.QuinielaIdsCsv.Should().Be("1");
        item.CreatedUtc.Should().Be(NoonUtc);
        item.PushedUtc.Should().Be(NoonUtc);
        item.DateLocal.Should().Be("2026-11-17");
        item.DataJson.Should().Contain("\"weekId\":100");

        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
        summary.Should().Be(new DispatchSummary(1, 1, 0, 0, 2));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_MensajeDe600Caracteres_BandejaSeRecortaA500YElPushVaCompleto()
    {
        // Arrange: el mensaje supera el maximo de la columna Message (500); sin recorte el INSERT fallaria.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        var longMessage = new string('x', 600);
        var content = new NotificationContent(
            NotificationCategories.WeekOpen, "WEEK_OPEN:w100", "Titulo corto", longMessage, "/fixtures", null);
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        await dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(new List<int> { 1 }, content));

        // Assert: el push lleva el texto completo; la bandeja guarda los primeros 500 caracteres.
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].Payload.Message.Should().Be(longMessage);
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].Message.Should().HaveLength(500);
        _insertedItems[0].Message.Should().Be(longMessage[..500]);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_MensajeConEmojiEnElCorte_NoDejaSustitutoAltoSuelto()
    {
        // Arrange: 499 letras + emoji (par sustituto en las posiciones 499 y 500) + texto. El corte de 500
        // caeria a la mitad del par y PostgreSQL rechazaria el texto.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        var message = new string('x', 499) + "\U0001F600" + " mas texto";
        var content = new NotificationContent(
            NotificationCategories.WeekOpen, "WEEK_OPEN:w100", "Titulo corto", message, "/fixtures", null);
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        await dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(new List<int> { 1 }, content));

        // Assert: la bandeja mide 499 y no termina en sustituto alto.
        _insertedItems.Should().HaveCount(1);
        var saved = _insertedItems[0].Message;
        saved.Length.Should().Be(499);
        char.IsHighSurrogate(saved[^1]).Should().BeFalse();
        saved.Should().Be(new string('x', 499));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_CamposLargos_SeRecortanARespetarLosMaximosDeLaBandeja()
    {
        // Arrange: titulo 250, url 350 y GroupKey 150 superan las columnas (200, 300 y 120).
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        var content = new NotificationContent(
            NotificationCategories.WeekOpen,
            new string('G', 150),
            new string('T', 250),
            "Mensaje corto",
            "/" + new string('u', 349),
            null);
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        await dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(new List<int> { 1 }, content));

        // Assert: la bandeja guarda los maximos y la consolidacion consulta la GroupKey recortada.
        _insertedItems.Should().HaveCount(1);
        var item = _insertedItems[0];
        item.Title.Should().Be(new string('T', 200));
        item.Url.Should().Be("/" + new string('u', 299));
        item.GroupKey.Should().Be(new string('G', 120));
        _mockInbox.Verify(r => r.ExistsGroupAsync(7, new string('G', 120), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_QuinielaIdsCsvLargo_NoPartaNingunId()
    {
        // Arrange: 120 quinielas del mismo usuario => CSV de ~599 caracteres, por encima de la columna (400).
        ArrangeMode("On");
        var quinielaIds = Enumerable.Range(1000, 120).ToList();
        foreach (var quinielaId in quinielaIds)
        {
            ArrangeMembers(quinielaId, (7, true));
        }

        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        await dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(quinielaIds, WeekOpenContent()));

        // Assert: el CSV cabe en 400 y cada id es un entero completo de la lista original.
        _insertedItems.Should().HaveCount(1);
        var csv = _insertedItems[0].QuinielaIdsCsv;
        csv.Length.Should().BeLessThanOrEqualTo(400);
        csv.Length.Should().BeGreaterThan(0);
        csv.Split(',').Should().OnlyContain(part => quinielaIds.Contains(int.Parse(part)));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_ResultadoEnBalanced_DifiereAlResumen()
    {
        // Arrange: RESULT viene en DIGEST en BALANCED.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        var content = new NotificationContent(
            NotificationCategories.Result, "RESULT:m900:q1", "⚽ ¡Resultado!",
            "Tu pick del partido ya tiene resultado", "/standings", new { matchId = 900, quinielaId = 1 });
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, content);
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: sin push, bandeja PENDING_DIGEST con la razon del motor.
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].PushState.Should().Be(NotificationPushStates.PendingDigest);
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.CategoryDigest);
        _insertedItems[0].PushedUtc.Should().BeNull();
        summary.Should().Be(new DispatchSummary(1, 0, 1, 0, 0));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_UsuarioSinPreferencia_UsaBalanced()
    {
        // Arrange: sin fila de preferencias aplica el preset BALANCED (plan 4).
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        _mockPreferences
            .Setup(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<int> _, CancellationToken _) => (IReadOnlyList<NotificationPreference>)new List<NotificationPreference>());
        var content = new NotificationContent(
            NotificationCategories.Result, "RESULT:m900:q1", "⚽ ¡Resultado!",
            "Tu pick del partido ya tiene resultado", "/standings", new { matchId = 900, quinielaId = 1 });
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, content);
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: BALANCED trae RESULT en DIGEST, sin crear la fila del usuario.
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.CategoryDigest);
        summary.Deferred.Should().Be(1);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_SinSuscripcion_SoloBandejaNoSubscription()
    {
        // Arrange: el usuario no tiene dispositivos activos.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        _mockSubscriptions.Setup(r => r.GetActiveSubscriptionsByUserAsync(7))
            .ReturnsAsync(new List<PushSubscription>());
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].PushState.Should().Be(NotificationPushStates.InboxOnly);
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.NoSubscription);
        summary.Should().Be(new DispatchSummary(1, 0, 0, 1, 0));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_QuinielaMuted_SoloBandejaQuinielaMuted()
    {
        // Arrange: la unica quiniela del broadcast esta MUTED para el usuario.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        ArrangeSettings((7, 1, QuinielaNotificationLevels.Muted));
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: nada de push; la bandeja documenta la quiniela silenciada.
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].PushState.Should().Be(NotificationPushStates.InboxOnly);
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.QuinielaMuted);
        _insertedItems[0].Message.Should().Be("¡Jornada 5 abierta en !");
        summary.InboxOnly.Should().Be(1);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_TodasLasQuinielasMuted_NivelMuted()
    {
        // Arrange: el usuario esta en dos quinielas del broadcast y ambas estan MUTED.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeMembers(2, (7, true));
        ArrangeSettings(
            (7, 1, QuinielaNotificationLevels.Muted),
            (7, 2, QuinielaNotificationLevels.Muted));
        var broadcast = new NotificationBroadcast(new List<int> { 1, 2 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: nivel agregado MUTED (la mas alta de las dos) y ningun nombre en el mensaje.
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.QuinielaMuted);
        _insertedItems[0].QuinielaId.Should().BeNull();
        _insertedItems[0].QuinielaIdsCsv.Should().Be("1,2");
        _insertedItems[0].Message.Should().Be("¡Jornada 5 abierta en !");
        summary.InboxOnly.Should().Be(1);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_PresetSilent_SoloBandejaUserSilent()
    {
        // Arrange: preset SILENT gana sobre todo lo demas.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangePreferences(new NotificationPreference
        {
            UserId = 7,
            Preset = NotificationPresets.Silent,
            Active = true
        });
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.UserSilent);
        summary.InboxOnly.Should().Be(1);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_ModoDeCategoriaInboxOnly_SoloBandejaCategoryInboxOnly()
    {
        // Arrange: el usuario personalizo WEEK_OPEN en INBOX_ONLY.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangePreferences(new NotificationPreference
        {
            UserId = 7,
            Preset = NotificationPresets.Custom,
            ModeWeekOpen = NotificationModes.InboxOnly,
            Active = true
        });
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: el modo de la categoria manda sobre la criticidad del nivel.
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.CategoryInboxOnly);
        summary.InboxOnly.Should().Be(1);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_CeroDispositivosEntregados_InboxOnlySinContarEnvio()
    {
        // Arrange: el motor dice SEND_NOW pero el servicio entrega a 0 dispositivos.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        ArrangeUserPushDelivers(0);
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: no cuenta como enviado; la bandeja queda INBOX_ONLY con NO_SUBSCRIPTION.
        _sentToUsers.Should().HaveCount(1);
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].PushState.Should().Be(NotificationPushStates.InboxOnly);
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.NoSubscription);
        _insertedItems[0].PushedUtc.Should().BeNull();
        summary.Should().Be(new DispatchSummary(1, 0, 0, 1, 0));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_DeadlineIgnoraDescansoYTope()
    {
        // Arrange: 23:30 local (descanso activo) y 8 de 8 pushes hoy; DEADLINE es critico.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        _mockInbox.Setup(r => r.CountPushedTodayAsync(7, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(8);
        var content = new NotificationContent(
            NotificationCategories.Deadline, "DEADLINE_LASTHOUR:w100:2026-11-17",
            "⏰ ¡Última hora!", "Cierra tus picks de la Quiniela A", "/picks",
            new { type = "deadline_lasthour", weekId = 100 });
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, content);
        var dispatcher = CreateDispatcher(Local(23, 30));

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: DEADLINE pasa por encima de descanso y tope.
        _sentToUsers.Should().HaveCount(1);
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].PushState.Should().Be(NotificationPushStates.Sent);
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.Critical);
        _sentToUsers[0].Payload.Tag.Should().Be(content.GroupKey);
        summary.Should().Be(new DispatchSummary(1, 1, 0, 0, 2));
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_MensajeSinToken_NoConsultaNombresYNoCambia()
    {
        // Arrange
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        var content = WeekOpenContent(message: "¡La Jornada 5 ya está abierta!");
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, content);
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: sin token no se consulta Quinielas y el mensaje queda intacto.
        _mockQuinielas.Verify(q => q.GetAsync(It.IsAny<int>()), Times.Never);
        _sentToUsers[0].Payload.Message.Should().Be(content.Message);
        _insertedItems[0].Message.Should().Be(content.Message);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_MiembroInactivo_Ignorado()
    {
        // Arrange: el unico miembro esta inactivo.
        ArrangeMode("On");
        ArrangeMembers(1, (7, false));
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: nadie a quien notificar y cero consultas de politica.
        summary.Should().Be(new DispatchSummary(0, 0, 0, 0, 0));
        _sentToUsers.Should().BeEmpty();
        _mockPreferences.Verify(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_ConsolidacionPorGroupKey_OmiteAlUsuarioYaNotificado()
    {
        // Arrange: ya existe un item de este usuario para el GroupKey (week_opened + week_published).
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        _mockInbox.Setup(r => r.ExistsGroupAsync(7, "WEEK_OPEN:w100", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var broadcast = new NotificationBroadcast(new List<int> { 1 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: se omite sin insertar nada ni empujar de nuevo.
        summary.Should().Be(new DispatchSummary(1, 0, 0, 0, 0));
        _sentToUsers.Should().BeEmpty();
        _insertedItems.Should().BeEmpty();
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------- Modo On: nombres de quinielas

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_DosQuinielas_NombresUnidosYUnSoloPush()
    {
        // Arrange: el mismo usuario es miembro de las dos quinielas del broadcast.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeMembers(2, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        ArrangeQuinielaName(2, "Quiniela B");
        var broadcast = new NotificationBroadcast(new List<int> { 1, 2 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: un solo push con "A y B"; el item agrupa ambas quinielas.
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela A y Quiniela B!");
        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].QuinielaId.Should().BeNull();
        _insertedItems[0].QuinielaIdsCsv.Should().Be("1,2");
        summary.UsersTargeted.Should().Be(1);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_CuatroQuinielas_DosNombresYDosMas()
    {
        // Arrange
        ArrangeMode("On");
        for (var quinielaId = 1; quinielaId <= 4; quinielaId++)
        {
            ArrangeMembers(quinielaId, (7, true));
            ArrangeQuinielaName(quinielaId, $"Quiniela {quinielaId}");
        }

        var broadcast = new NotificationBroadcast(new List<int> { 1, 2, 3, 4 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: hasta 2 nombres y "y N mas" con el resto.
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela 1, Quiniela 2 y 2 más!");
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_QuinielaMutedNoSeNombra()
    {
        // Arrange: tres quinielas; la del medio esta MUTED. Sin fila, las otras dos cuentan como ALL.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeMembers(2, (7, true));
        ArrangeMembers(3, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        ArrangeQuinielaName(2, "Quiniela B");
        ArrangeQuinielaName(3, "Quiniela C");
        ArrangeSettings((7, 2, QuinielaNotificationLevels.Muted));
        var broadcast = new NotificationBroadcast(new List<int> { 1, 2, 3 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: la MUTED no se nombra y el nivel agregado es ALL, asi que si se envia.
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela A y Quiniela C!");
        _insertedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.Allowed);
        summary.SentNow.Should().Be(1);
    }

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_SinConsolidarNombres_UsaSoloElPrimerNombre()
    {
        // Arrange: el broadcast pide no consolidar nombres.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true));
        ArrangeMembers(2, (7, true));
        ArrangeQuinielaName(1, "Quiniela A");
        ArrangeQuinielaName(2, "Quiniela B");
        var broadcast = new NotificationBroadcast(new List<int> { 1, 2 }, WeekOpenContent(), ConsolidateNames: false);
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: el token se sustituye por el nombre de la primera quiniela.
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela A!");
    }

    // ---------------------------------------------------------------- Modo On: lotes y DispatchToUser

    [Fact]
    public async Task DispatchBroadcastAsync_ModoOn_UnaSolaLlamadaDePreferenciasYNivelesPorDespacho()
    {
        // Arrange: 2 quinielas con 3 usuarios en total.
        ArrangeMode("On");
        ArrangeMembers(1, (7, true), (8, true));
        ArrangeMembers(2, (9, true));
        ArrangeQuinielaName(1, "Quiniela A");
        ArrangeQuinielaName(2, "Quiniela B");
        var broadcast = new NotificationBroadcast(new List<int> { 1, 2 }, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchBroadcastAsync(broadcast);

        // Assert: los lotes se consultan UNA vez por despacho (no por usuario)...
        _mockPreferences.Verify(
            r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()), Times.Once);
        _mockSettings.Verify(
            r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()), Times.Once);
        _mockMembers.Verify(r => r.GetMembersAsync(It.IsAny<int>()), Times.Exactly(2));

        // ...y cada usuario recibio su push.
        _sentToUsers.Should().HaveCount(3);
        summary.Should().Be(new DispatchSummary(3, 3, 0, 0, 6));
    }

    [Fact]
    public async Task DispatchToUserAsync_ModoOn_EnviaAlUsuarioYGuardaBandejaConQuiniela()
    {
        // Arrange
        ArrangeMode("On");
        ArrangeQuinielaName(5, "Quiniela X");
        var request = new NotificationRequest(7, 5, WeekOpenContent());
        var dispatcher = CreateDispatcher(NoonUtc);

        // Act
        var summary = await dispatcher.DispatchToUserAsync(request);

        // Assert: push personal (nunca por quiniela) y bandeja con la quiniela del request.
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].UserId.Should().Be(7);
        _sentToUsers[0].Payload.Message.Should().Be("¡Jornada 5 abierta en Quiniela X!");
        _mockWebPush.Verify(w => w.SendNotificationToQuinielaAsync(
            It.IsAny<int>(), It.IsAny<PushNotificationPayload>(), It.IsAny<CancellationToken>()), Times.Never);

        _insertedItems.Should().HaveCount(1);
        _insertedItems[0].QuinielaId.Should().Be(5);
        _insertedItems[0].QuinielaIdsCsv.Should().Be("5");
        _insertedItems[0].PushState.Should().Be(NotificationPushStates.Sent);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);

        summary.Should().Be(new DispatchSummary(1, 1, 0, 0, 2));
    }

    // ---------------------------------------------------------------- FlushDigests

    [Theory]
    [InlineData("Off")]
    [InlineData("Shadow")]
    public async Task FlushDigestsAsync_FueraDeModoOn_NoHaceNada(string mode)
    {
        // Arrange
        ArrangeMode(mode);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(NoonUtc);

        // Assert: ni siquiera consulta la bandeja.
        sent.Should().Be(0);
        _mockInbox.Verify(r => r.GetUserIdsWithPendingDigestAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FlushDigestsAsync_VentanaDe89Minutos_NoEnvia()
    {
        // Arrange: el pendiente mas antiguo tiene 89 minutos (la ventana pide >= 90).
        ArrangeMode("On");
        var item = PendingItem(41, userId: 7, createdUtc: Local(10, 31));
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(12, 0));

        // Assert
        sent.Should().Be(0);
        _sentToUsers.Should().BeEmpty();
        _updatedItems.Should().BeEmpty();
    }

    [Fact]
    public async Task FlushDigestsAsync_VentanaDe90Minutos_EnviaYMarcaDigestSent()
    {
        // Arrange: 90 minutos exactos del pendiente mas antiguo; sin fila de preferencias
        // se aplica la DefaultPreference (descanso 23:00-08:00, tope 8, resumen 21:30).
        ArrangeMode("On");
        var nowUtc = Local(12, 0);
        var item = PendingItem(41, userId: 7, createdUtc: Local(10, 30));
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(nowUtc);

        // Assert: un push de resumen (Tag DIGEST) y el pendiente marcado DIGEST_SENT.
        sent.Should().Be(1);
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].UserId.Should().Be(7);
        _sentToUsers[0].Payload.Tag.Should().Be("DIGEST");

        _updatedItems.Should().HaveCount(1);
        _updatedItems[0].PushState.Should().Be(NotificationPushStates.DigestSent);
        _updatedItems[0].PushedUtc.Should().Be(nowUtc);
        _updatedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.CategoryDigest);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FlushDigestsAsync_HoraDeResumen_Envia()
    {
        // Arrange: 21:35 local (paso el 21:30 de resumen) y el pendiente nacio a las 21:00,
        // antes del instante de resumen de hoy y sin alcanzar la ventana de 90 minutos.
        ArrangeMode("On");
        var item = PendingItem(41, userId: 7, createdUtc: Local(21, 0));
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(21, 35));

        // Assert
        sent.Should().Be(1);
        _sentToUsers.Should().HaveCount(1);
        _updatedItems[0].PushState.Should().Be(NotificationPushStates.DigestSent);
    }

    [Fact]
    public async Task FlushDigestsAsync_AntesDeLaHoraDeResumen_NoEnvia()
    {
        // Arrange: 21:29 local todavia no llega al 21:30 y el pendiente tiene 39 minutos.
        ArrangeMode("On");
        var item = PendingItem(41, userId: 7, createdUtc: Local(20, 50));
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(21, 29));

        // Assert
        sent.Should().Be(0);
        _sentToUsers.Should().BeEmpty();
        _updatedItems.Should().BeEmpty();
    }

    [Fact]
    public async Task FlushDigestsAsync_TerminoElDescanso_Envia()
    {
        // Arrange: descanso 23:00-23:30; el pendiente nacio a las 23:15 (dentro del descanso)
        // y ahora son las 23:35 (20 minutos de antiguedad: ni ventana ni hora de resumen).
        ArrangeMode("On");
        var preference = new NotificationPreference
        {
            UserId = 7,
            Active = true,
            QuietHoursEnabled = true,
            QuietStartMinute = 23 * 60,
            QuietEndMinute = 23 * 60 + 30,
            DigestHourMinute = 21 * 60 + 30
        };
        _mockPreferences.Setup(r => r.GetByUserIdAsync(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(preference);

        var item = PendingItem(41, userId: 7, createdUtc: Local(23, 15));
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(23, 35));

        // Assert: al terminar el descanso sale lo acumulado durante el descanso.
        sent.Should().Be(1);
        _sentToUsers.Should().HaveCount(1);
        _updatedItems[0].PushState.Should().Be(NotificationPushStates.DigestSent);
    }

    [Fact]
    public async Task FlushDigestsAsync_DescansoActivo_NoEnvia()
    {
        // Arrange: 23:30 local cae dentro del descanso por defecto aunque ya se cumplieron
        // los 90 minutos del pendiente (22:00).
        ArrangeMode("On");
        var item = PendingItem(41, userId: 7, createdUtc: Local(22, 0));
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(23, 30));

        // Assert: se pospone, nunca se descarta.
        sent.Should().Be(0);
        _sentToUsers.Should().BeEmpty();
        _updatedItems.Should().BeEmpty();
    }

    [Fact]
    public async Task FlushDigestsAsync_TopeDiarioAlcanzado_NoEnvia()
    {
        // Arrange: ya salieron hoy 8 de 8 pushes no criticos y el pendiente cumplio la ventana.
        ArrangeMode("On");
        _mockInbox.Setup(r => r.CountPushedTodayAsync(7, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(8);
        var item = PendingItem(41, userId: 7, createdUtc: Local(10, 30));
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(12, 0));

        // Assert
        sent.Should().Be(0);
        _sentToUsers.Should().BeEmpty();
        _updatedItems.Should().BeEmpty();
    }

    [Fact]
    public async Task FlushDigestsAsync_CeroDispositivos_PendientesAInboxOnly()
    {
        // Arrange
        ArrangeMode("On");
        ArrangeUserPushDelivers(0);
        var item = PendingItem(41, userId: 7, createdUtc: Local(10, 30));
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(12, 0));

        // Assert: sin dispositivos los pendientes quedan visibles solo en bandeja.
        sent.Should().Be(0);
        _sentToUsers.Should().HaveCount(1);
        _updatedItems.Should().HaveCount(1);
        _updatedItems[0].PushState.Should().Be(NotificationPushStates.InboxOnly);
        _updatedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.NoSubscription);
        _updatedItems[0].PushedUtc.Should().BeNull();
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FlushDigestsAsync_Resultados_UsaNombresDeQuinielaYMarcaTodos()
    {
        // Arrange: dos RESULT pendientes con DataJson (el nombre sale de QuinielaId/DataJson).
        ArrangeMode("On");
        ArrangeQuinielaName(5, "Quiniela A");
        ArrangeQuinielaName(7, "Quiniela B");
        var item1 = PendingItem(41, userId: 7, createdUtc: Local(10, 30), quinielaId: 5,
            dataJson: "{\"matchId\":900,\"quinielaId\":5,\"isHit\":true,\"score\":\"2-1\"}");
        var item2 = PendingItem(42, userId: 7, createdUtc: Local(10, 40), quinielaId: 7,
            dataJson: "{\"matchId\":901,\"quinielaId\":7,\"isHit\":false}");
        ArrangePending(item1, item2);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(12, 0));

        // Assert: el compositor recibio los nombres consultando cada quiniela una vez...
        _mockQuinielas.Verify(q => q.GetAsync(5), Times.Once);
        _mockQuinielas.Verify(q => q.GetAsync(7), Times.Once);
        _sentToUsers.Should().HaveCount(1);
        _sentToUsers[0].Payload.Title.Should().Be("📊 Resultados de tus quinielas");
        _sentToUsers[0].Payload.Message.Should().Be("1 de 2 aciertos · Quiniela A 1/1 · Quiniela B 0/1");
        _sentToUsers[0].Payload.Tag.Should().Be("DIGEST");

        // ...y TODOS los pendientes del usuario quedaron DIGEST_SENT.
        sent.Should().Be(1);
        _updatedItems.Should().HaveCount(2);
        _updatedItems.Should().OnlyContain(item => item.PushState == NotificationPushStates.DigestSent);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------------------------------------------------------------- FlushDigests: reevaluación (defecto 3)

    [Fact]
    public async Task FlushDigestsAsync_UsuarioPasoAPresetSilent_NingunPushYItemAInboxOnly()
    {
        // Arrange: el ítem se difirió con BALANCED, pero al enviar el resumen el usuario ya tiene
        // preset SILENT: el motor se reevalúa y el ítem ya no debe salir como push.
        ArrangeMode("On");
        _mockPreferences.Setup(r => r.GetByUserIdAsync(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotificationPreference { UserId = 7, Preset = NotificationPresets.Silent, Active = true });
        var item = PendingItem(41, userId: 7, createdUtc: Local(10, 30));
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(12, 0));

        // Assert: ningún push; el ítem queda INBOX_ONLY con la razón del motor (regla reutilizada).
        sent.Should().Be(0);
        _sentToUsers.Should().BeEmpty();
        _updatedItems.Should().HaveCount(1);
        _updatedItems[0].PushState.Should().Be(NotificationPushStates.InboxOnly);
        _updatedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.UserSilent);
        _updatedItems[0].PushedUtc.Should().BeNull();
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FlushDigestsAsync_QuinielaPasoAMuted_NingunPushYItemAInboxOnly()
    {
        // Arrange: el ítem diferido pertenece a una quiniela que ahora está MUTED para el usuario.
        ArrangeMode("On");
        _mockSettings.Setup(r => r.GetByUserIdAsync(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<QuinielaNotificationSetting>)new List<QuinielaNotificationSetting>
            {
                new() { UserId = 7, QuinielaId = 5, Level = QuinielaNotificationLevels.Muted, Active = true }
            });
        var item = PendingItem(41, userId: 7, createdUtc: Local(10, 30), quinielaId: 5);
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(12, 0));

        // Assert: sin push; el ítem pasa a INBOX_ONLY con QUINIELA_MUTED.
        sent.Should().Be(0);
        _sentToUsers.Should().BeEmpty();
        _updatedItems.Should().HaveCount(1);
        _updatedItems[0].PushState.Should().Be(NotificationPushStates.InboxOnly);
        _updatedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.QuinielaMuted);
        _updatedItems[0].PushedUtc.Should().BeNull();
    }

    [Fact]
    public async Task FlushDigestsAsync_QuinielaEssentialConCategoriaNoCritica_ItemAInboxOnly()
    {
        // Arrange: la quiniela del ítem pasó a ESSENTIAL y su categoría (RESULT) no es esencial.
        ArrangeMode("On");
        _mockSettings.Setup(r => r.GetByUserIdAsync(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<QuinielaNotificationSetting>)new List<QuinielaNotificationSetting>
            {
                new() { UserId = 7, QuinielaId = 5, Level = QuinielaNotificationLevels.Essential, Active = true }
            });
        var item = PendingItem(41, userId: 7, createdUtc: Local(10, 30), quinielaId: 5);
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(12, 0));

        // Assert
        sent.Should().Be(0);
        _sentToUsers.Should().BeEmpty();
        _updatedItems.Should().HaveCount(1);
        _updatedItems[0].PushState.Should().Be(NotificationPushStates.InboxOnly);
        _updatedItems[0].DecisionReason.Should().Be(NotificationDecisionReasons.QuinielaEssentialOnly);
    }

    [Fact]
    public async Task FlushDigestsAsync_QuinielaEssentialConDeadlineCritico_SigueEnElResumen()
    {
        // Arrange: ESSENTIAL solo filtra categorías no esenciales: un DEADLINE pendiente no se
        // suprime y el resumen se envía como siempre (caso normal tras la reevaluación).
        ArrangeMode("On");
        _mockSettings.Setup(r => r.GetByUserIdAsync(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<QuinielaNotificationSetting>)new List<QuinielaNotificationSetting>
            {
                new() { UserId = 7, QuinielaId = 5, Level = QuinielaNotificationLevels.Essential, Active = true }
            });
        var item = PendingItem(
            41, userId: 7, category: NotificationCategories.Deadline, createdUtc: Local(10, 30), quinielaId: 5);
        ArrangePending(item);
        var dispatcher = CreateDispatcher();

        // Act
        var sent = await dispatcher.FlushDigestsAsync(Local(12, 0));

        // Assert: nada quedó en INBOX_ONLY por la reevaluación y el resumen salió.
        sent.Should().Be(1);
        _sentToUsers.Should().HaveCount(1);
        _updatedItems.Should().HaveCount(1);
        _updatedItems[0].PushState.Should().Be(NotificationPushStates.DigestSent);
        _updatedItems[0].PushedUtc.Should().Be(Local(12, 0));
    }
}
