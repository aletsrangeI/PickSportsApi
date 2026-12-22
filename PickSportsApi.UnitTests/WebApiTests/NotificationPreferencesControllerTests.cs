using System.Security.Claims;
using Common;
using DTO.Notifications;
using FluentAssertions;
using Interface.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using WebApi.Controllers;

namespace PickSportsApi.UnitTests.WebApiTests;

/// <summary>
/// SPEC-030 (T36, plan 2.7): NotificationPreferencesController SOLO orquesta. Fija:
/// - 401 cuando el token no trae un userId interpretable (ClaimTypes.NameIdentifier/Name);
/// - mapeo 200/400/403/404: 403 solo con "No eres miembro de esta quiniela.",
///   404 solo con "Notificación no encontrada.";
/// - IDOR: el userId que llega a la aplicación SIEMPRE es el del token, jamás uno del body o de la ruta.
/// </summary>
public class NotificationPreferencesControllerTests
{
    private const int TokenUserId = 42;
    private const int OtherQuinielaId = 7;

    private readonly Mock<INotificationPreferencesApplication> _mockApp = new();

    // ---------------------------------------------------------------- Helpers

    private NotificationPreferencesController CreateController(params Claim[] claims)
    {
        var controller = new NotificationPreferencesController(_mockApp.Object);
        var identity = new ClaimsIdentity(claims, "Test");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
        return controller;
    }

    private static Claim[] IdClaims(int userId) =>
        new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) };

    private static NotificationPreferencesDto PreferencesData() => new(
        "BALANCED",
        "IMMEDIATE",
        "IMMEDIATE",
        "IMMEDIATE",
        "IMMEDIATE",
        "DIGEST",
        "DIGEST",
        QuietHoursEnabled: true,
        QuietStartMinute: 23 * 60,
        QuietEndMinute: 8 * 60,
        DailyCap: 8,
        DigestHourMinute: 21 * 60 + 30,
        Quinielas: new List<QuinielaNotificationSettingDto>());

    private static Response<NotificationPreferencesDto> PreferencesResponse(
        bool isSuccess = true,
        string message = "Preferencias de notificación obtenidas.") => new()
    {
        isSuccess = isSuccess,
        Message = message,
        Data = PreferencesData()
    };

    private static Response<NotificationInboxDto> InboxResponse() => new()
    {
        isSuccess = true,
        Message = "Bandeja de notificaciones obtenida.",
        Data = new NotificationInboxDto(new List<NotificationInboxItemDto>(), 0, null)
    };

    private static Response<bool> BoolResponse(
        bool isSuccess = true,
        string message = "Notificación marcada como leída.") => new()
    {
        isSuccess = isSuccess,
        Message = message,
        Data = isSuccess
    };

    private static UpdateNotificationPreferencesRequestDto UpdateRequest() => new(
        "BALANCED", null, null, null, null, null, null,
        QuietHoursEnabled: true,
        QuietStartMinute: 23 * 60,
        QuietEndMinute: 8 * 60,
        DailyCap: 8,
        DigestHourMinute: 21 * 60 + 30);

    private static SetQuinielaNotificationLevelRequestDto LevelRequest(string level = "ALL") => new(level);

    // ---------------------------------------------------------------- Contrato del controlador

    [Fact]
    public void Controlador_EsTradicionalConAuthorizeYRutaApi()
    {
        // Arrange
        var controllerType = typeof(NotificationPreferencesController);

        // Act & Assert: controlador tradicional, autorizado y con prefijo "api" (dos prefijos de ruta).
        controllerType.IsSubclassOf(typeof(ControllerBase)).Should().BeTrue();

        var authorize = controllerType.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false)
            .Cast<AuthorizeAttribute>().SingleOrDefault();
        authorize.Should().NotBeNull();

        var apiController = controllerType.GetCustomAttributes(typeof(ApiControllerAttribute), inherit: false)
            .Cast<ApiControllerAttribute>().SingleOrDefault();
        apiController.Should().NotBeNull();

        var route = controllerType.GetCustomAttributes(typeof(RouteAttribute), inherit: false)
            .Cast<RouteAttribute>().SingleOrDefault();
        route.Should().NotBeNull();
        route!.Template.Should().Be("api");
    }

    // ---------------------------------------------------------------- 401 sin userId

    [Fact]
    public async Task GetPreferences_SinUserIdEnToken_Devuelve401YNoLlamaAplicacion()
    {
        // Arrange: identidad sin claims -> GetCurrentUserId() = 0
        var controller = CreateController();

        // Act
        var result = await controller.GetPreferences(CancellationToken.None);

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
        _mockApp.Verify(a => a.GetPreferencesAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetPreferences_UserIdNoNumerico_Devuelve401()
    {
        // Arrange
        var controller = CreateController(new Claim(ClaimTypes.NameIdentifier, "abc"));

        // Act
        var result = await controller.GetPreferences(CancellationToken.None);

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
        _mockApp.Verify(a => a.GetPreferencesAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdatePreferences_SinUsuario_Devuelve401()
    {
        // Arrange
        var controller = CreateController();

        // Act
        var result = await controller.UpdatePreferences(UpdateRequest(), CancellationToken.None);

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
        _mockApp.Verify(a => a.UpdatePreferencesAsync(It.IsAny<int>(), It.IsAny<UpdateNotificationPreferencesRequestDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetQuinielaLevel_SinUsuario_Devuelve401()
    {
        // Arrange
        var controller = CreateController();

        // Act
        var result = await controller.SetQuinielaLevel(OtherQuinielaId, LevelRequest(), CancellationToken.None);

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
        _mockApp.Verify(a => a.SetQuinielaLevelAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<SetQuinielaNotificationLevelRequestDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetInbox_SinUsuario_Devuelve401()
    {
        // Arrange
        var controller = CreateController();

        // Act
        var result = await controller.GetInbox();

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
        _mockApp.Verify(a => a.GetInboxAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MarkAllRead_SinUsuario_Devuelve401()
    {
        // Arrange
        var controller = CreateController();

        // Act
        var result = await controller.MarkAllRead(CancellationToken.None);

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
        _mockApp.Verify(a => a.MarkAllReadAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MarkRead_SinUsuario_Devuelve401()
    {
        // Arrange
        var controller = CreateController();

        // Act
        var result = await controller.MarkRead(99, CancellationToken.None);

        // Assert
        Assert.IsType<UnauthorizedResult>(result);
        _mockApp.Verify(a => a.MarkReadAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------- GET / PUT preferencias

    [Fact]
    public async Task GetPreferences_Exito_Devuelve200ConLaRespuesta()
    {
        // Arrange
        var response = PreferencesResponse();
        _mockApp
            .Setup(a => a.GetPreferencesAsync(TokenUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.GetPreferences(CancellationToken.None);

        // Assert
        var ok = Assert.IsType<OkObjectResult>(result);
        ok.Value.Should().BeSameAs(response);
        _mockApp.Verify(a => a.GetPreferencesAsync(TokenUserId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetPreferences_SoloClaimName_UsaEseUserId()
    {
        // Arrange: sin NameIdentifier, el userId sale del claim Name.
        var response = PreferencesResponse();
        _mockApp
            .Setup(a => a.GetPreferencesAsync(TokenUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(new Claim(ClaimTypes.Name, TokenUserId.ToString()));

        // Act
        var result = await controller.GetPreferences(CancellationToken.None);

        // Assert
        Assert.IsType<OkObjectResult>(result);
        _mockApp.Verify(a => a.GetPreferencesAsync(TokenUserId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetPreferences_NameIdentifierTienePrioridadSobreName()
    {
        // Arrange
        _mockApp
            .Setup(a => a.GetPreferencesAsync(TokenUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(PreferencesResponse());
        var controller = CreateController(
            new Claim(ClaimTypes.NameIdentifier, TokenUserId.ToString()),
            new Claim(ClaimTypes.Name, "999"));

        // Act
        await controller.GetPreferences(CancellationToken.None);

        // Assert: el userId que llega a la aplicación es el del NameIdentifier (42), no el del Name.
        _mockApp.Verify(a => a.GetPreferencesAsync(TokenUserId, It.IsAny<CancellationToken>()), Times.Once);
        _mockApp.Verify(a => a.GetPreferencesAsync(999, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetPreferences_AplicacionFalla_Devuelve400()
    {
        // Arrange
        var response = PreferencesResponse(false, "Preset de notificaciones no válido.");
        _mockApp
            .Setup(a => a.GetPreferencesAsync(TokenUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.GetPreferences(CancellationToken.None);

        // Assert
        var bad = Assert.IsType<BadRequestObjectResult>(result);
        bad.Value.Should().BeSameAs(response);
    }

    [Fact]
    public async Task UpdatePreferences_Exito_Devuelve200YpasaElRequestDelBody()
    {
        // Arrange
        var request = UpdateRequest();
        var response = PreferencesResponse(true, "Preferencias de notificación actualizadas.");
        _mockApp
            .Setup(a => a.UpdatePreferencesAsync(TokenUserId, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.UpdatePreferences(request, CancellationToken.None);

        // Assert
        var ok = Assert.IsType<OkObjectResult>(result);
        ok.Value.Should().BeSameAs(response);
        _mockApp.Verify(a => a.UpdatePreferencesAsync(TokenUserId, request, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdatePreferences_ValidacionFallida_Devuelve400()
    {
        // Arrange
        var request = UpdateRequest();
        var response = PreferencesResponse(false, "Minuto fuera de rango (0-1439).");
        _mockApp
            .Setup(a => a.UpdatePreferencesAsync(TokenUserId, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.UpdatePreferences(request, CancellationToken.None);

        // Assert
        var bad = Assert.IsType<BadRequestObjectResult>(result);
        bad.Value.Should().BeSameAs(response);
    }

    // ---------------------------------------------------------------- PUT nivel por quiniela

    [Fact]
    public async Task SetQuinielaLevel_Exito_Devuelve200()
    {
        // Arrange
        var response = PreferencesResponse(true, "Nivel de notificación de la quiniela actualizado.");
        _mockApp
            .Setup(a => a.SetQuinielaLevelAsync(TokenUserId, OtherQuinielaId, It.IsAny<SetQuinielaNotificationLevelRequestDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.SetQuinielaLevel(OtherQuinielaId, LevelRequest("MUTED"), CancellationToken.None);

        // Assert
        var ok = Assert.IsType<OkObjectResult>(result);
        ok.Value.Should().BeSameAs(response);
    }

    [Fact]
    public async Task SetQuinielaLevel_NoEresMiembro_Devuelve403()
    {
        // Arrange
        var response = PreferencesResponse(false, "No eres miembro de esta quiniela.");
        _mockApp
            .Setup(a => a.SetQuinielaLevelAsync(TokenUserId, OtherQuinielaId, It.IsAny<SetQuinielaNotificationLevelRequestDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.SetQuinielaLevel(OtherQuinielaId, LevelRequest("MUTED"), CancellationToken.None);

        // Assert
        var forbidden = Assert.IsType<ObjectResult>(result);
        forbidden.StatusCode.Should().Be(403);
        forbidden.Value.Should().BeSameAs(response);
    }

    [Fact]
    public async Task SetQuinielaLevel_OtroFallo_Devuelve400No403()
    {
        // Arrange: cualquier otro mensaje de fallo es 400, no 403.
        var response = PreferencesResponse(false, "Nivel de quiniela no válido.");
        _mockApp
            .Setup(a => a.SetQuinielaLevelAsync(TokenUserId, OtherQuinielaId, It.IsAny<SetQuinielaNotificationLevelRequestDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.SetQuinielaLevel(OtherQuinielaId, LevelRequest("INVALIDO"), CancellationToken.None);

        // Assert
        var bad = Assert.IsType<BadRequestObjectResult>(result);
        bad.Value.Should().BeSameAs(response);
    }

    [Fact]
    public async Task SetQuinielaLevel_UserIdDelToken_NoDelBodyNiDeLaRuta()
    {
        // Arrange (IDOR): la ruta trae la quiniela y el body el nivel; el usuario SIEMPRE es el del token.
        var response = PreferencesResponse();
        _mockApp
            .Setup(a => a.SetQuinielaLevelAsync(TokenUserId, OtherQuinielaId, It.IsAny<SetQuinielaNotificationLevelRequestDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        await controller.SetQuinielaLevel(OtherQuinielaId, LevelRequest("ALL"), CancellationToken.None);

        // Assert: la aplicación recibe (42, 7); jamás otro userId.
        _mockApp.Verify(a => a.SetQuinielaLevelAsync(
            TokenUserId, OtherQuinielaId, It.IsAny<SetQuinielaNotificationLevelRequestDto>(), It.IsAny<CancellationToken>()), Times.Once);
        _mockApp.Verify(a => a.SetQuinielaLevelAsync(
            It.Is<int>(id => id != TokenUserId), It.IsAny<int>(), It.IsAny<SetQuinielaNotificationLevelRequestDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------- Bandeja

    [Fact]
    public async Task GetInbox_Exito_Devuelve200ConTakePorDefecto30YSinBeforeUtc()
    {
        // Arrange
        var response = InboxResponse();
        _mockApp
            .Setup(a => a.GetInboxAsync(TokenUserId, 30, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act: sin query -> take 30, beforeUtc null
        var result = await controller.GetInbox();

        // Assert
        var ok = Assert.IsType<OkObjectResult>(result);
        ok.Value.Should().BeSameAs(response);
        _mockApp.Verify(a => a.GetInboxAsync(TokenUserId, 30, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetInbox_PasaTakeYBeforeUtcDelQueryYUserIdDelToken()
    {
        // Arrange
        var beforeUtc = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
        var response = InboxResponse();
        _mockApp
            .Setup(a => a.GetInboxAsync(TokenUserId, 15, beforeUtc, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.GetInbox(15, beforeUtc, CancellationToken.None);

        // Assert
        var ok = Assert.IsType<OkObjectResult>(result);
        ok.Value.Should().BeSameAs(response);
        _mockApp.Verify(a => a.GetInboxAsync(TokenUserId, 15, beforeUtc, It.IsAny<CancellationToken>()), Times.Once);
        _mockApp.Verify(a => a.GetInboxAsync(It.Is<int>(id => id != TokenUserId), It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MarkAllRead_Exito_Devuelve200ConUserIdDelToken()
    {
        // Arrange
        var response = BoolResponse(true, "Notificaciones marcadas como leídas.");
        _mockApp
            .Setup(a => a.MarkAllReadAsync(TokenUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.MarkAllRead(CancellationToken.None);

        // Assert
        var ok = Assert.IsType<OkObjectResult>(result);
        ok.Value.Should().BeSameAs(response);
        _mockApp.Verify(a => a.MarkAllReadAsync(TokenUserId, It.IsAny<CancellationToken>()), Times.Once);
        _mockApp.Verify(a => a.MarkAllReadAsync(It.Is<int>(id => id != TokenUserId), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MarkRead_Exito_Devuelve200()
    {
        // Arrange
        var response = BoolResponse();
        _mockApp
            .Setup(a => a.MarkReadAsync(TokenUserId, 99, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.MarkRead(99, CancellationToken.None);

        // Assert
        var ok = Assert.IsType<OkObjectResult>(result);
        ok.Value.Should().BeSameAs(response);
    }

    [Fact]
    public async Task MarkRead_NotificacionNoEncontrada_Devuelve404()
    {
        // Arrange: ítem ajeno o inexistente (el repositorio filtra por UserId del token).
        var response = BoolResponse(false, "Notificación no encontrada.");
        _mockApp
            .Setup(a => a.MarkReadAsync(TokenUserId, 99, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        var result = await controller.MarkRead(99, CancellationToken.None);

        // Assert
        var notFound = Assert.IsType<NotFoundObjectResult>(result);
        notFound.Value.Should().BeSameAs(response);
    }

    [Fact]
    public async Task MarkRead_UserIdDelToken_ItemIdDeLaRuta()
    {
        // Arrange (IDOR): token 42 + id de ruta 99 -> la aplicación recibe (42, 99),
        // nunca toma el id de la ruta como userId.
        var response = BoolResponse();
        _mockApp
            .Setup(a => a.MarkReadAsync(TokenUserId, 99, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var controller = CreateController(IdClaims(TokenUserId));

        // Act
        await controller.MarkRead(99, CancellationToken.None);

        // Assert
        _mockApp.Verify(a => a.MarkReadAsync(TokenUserId, 99, It.IsAny<CancellationToken>()), Times.Once);
        _mockApp.Verify(a => a.MarkReadAsync(It.Is<int>(id => id != TokenUserId), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
