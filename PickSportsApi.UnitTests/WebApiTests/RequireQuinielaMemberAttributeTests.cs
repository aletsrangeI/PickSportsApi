using System.Security.Claims;
using Common;
using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using WebApi.Filters;
using Xunit;

namespace PickSportsApi.UnitTests.WebApiTests;

/// <summary>
/// Pruebas de <see cref="RequireQuinielaMemberAttribute"/>: decide si el usuario del token
/// puede entrar a la quiniela indicada por la ruta (miembro, ADMIN activo, dueño).
/// </summary>
public class RequireQuinielaMemberAttributeTests
{
    private const int QuinielaId = 10;
    private const int UserId = 5;
    private const string MensajeAjeno = "No perteneces a esta quiniela.";

    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IQuinielaMemberRepository> _mockMembers = new();
    private readonly Mock<IUserRepository> _mockUsers = new();
    private readonly Mock<IQuinielaRepository> _mockQuinielas = new();

    public RequireQuinielaMemberAttributeTests()
    {
        _mockUow.Setup(u => u.QuinielaMembers).Returns(_mockMembers.Object);
        _mockUow.Setup(u => u.Users).Returns(_mockUsers.Object);
        _mockUow.Setup(u => u.Quinielas).Returns(_mockQuinielas.Object);
    }

    private static ClaimsPrincipal Usuario(string? nameIdentifier = UserIdTexto, string? name = null)
    {
        var claims = new List<Claim>();
        if (nameIdentifier != null) claims.Add(new Claim(ClaimTypes.NameIdentifier, nameIdentifier));
        if (name != null) claims.Add(new Claim(ClaimTypes.Name, name));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
    }

    private const string UserIdTexto = "5";

    private ActionExecutingContext CrearContexto(ClaimsPrincipal usuario, string? valorRuta, string routeKey = "quinielaId")
    {
        var services = new ServiceCollection();
        services.AddSingleton(_mockUow.Object);

        var httpContext = new DefaultHttpContext
        {
            User = usuario,
            RequestServices = services.BuildServiceProvider()
        };

        var routeData = new RouteData();
        if (valorRuta != null) routeData.Values[routeKey] = valorRuta;

        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());
        return new ActionExecutingContext(actionContext, new List<IFilterMetadata>(),
            new Dictionary<string, object?>(), new object());
    }

    private static async Task<(ActionExecutingContext Contexto, bool NextLlamado)> EjecutarAsync(
        RequireQuinielaMemberAttribute filtro, ActionExecutingContext contexto)
    {
        var nextLlamado = false;
        ActionExecutionDelegate next = () =>
        {
            nextLlamado = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        };

        await filtro.OnActionExecutionAsync(contexto, next);
        return (contexto, nextLlamado);
    }

    [Fact]
    public async Task MiembroDeLaQuiniela_PermiteContinuar()
    {
        // Arrange
        _mockMembers.Setup(m => m.GetMembershipAsync(QuinielaId, UserId))
            .ReturnsAsync(new QuinielaMember { QuinielaId = QuinielaId, UserId = UserId, Role = "MEMBER" });
        var contexto = CrearContexto(Usuario(), QuinielaId.ToString());

        // Act
        var (resultado, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute(), contexto);

        // Assert
        nextLlamado.Should().BeTrue();
        resultado.Result.Should().BeNull();
    }

    [Fact]
    public async Task AdminDelSistemaActivoSinMembresia_PermiteContinuar()
    {
        // Arrange
        _mockMembers.Setup(m => m.GetMembershipAsync(QuinielaId, UserId)).ReturnsAsync((QuinielaMember?)null);
        _mockUsers.Setup(u => u.GetAsync(UserId)).ReturnsAsync(new User { Id = UserId, Role = "ADMIN", Active = true });
        var contexto = CrearContexto(Usuario(), QuinielaId.ToString());

        // Act
        var (resultado, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute(), contexto);

        // Assert
        nextLlamado.Should().BeTrue();
        resultado.Result.Should().BeNull();
    }

    [Fact]
    public async Task AdminDelSistemaInactivoSinMembresia_Responde403ConMensaje()
    {
        // Arrange
        _mockMembers.Setup(m => m.GetMembershipAsync(QuinielaId, UserId)).ReturnsAsync((QuinielaMember?)null);
        _mockUsers.Setup(u => u.GetAsync(UserId)).ReturnsAsync(new User { Id = UserId, Role = "ADMIN", Active = false });
        _mockQuinielas.Setup(q => q.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId, OwnerId = 99 });
        var contexto = CrearContexto(Usuario(), QuinielaId.ToString());

        // Act
        var (resultado, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute(), contexto);

        // Assert
        nextLlamado.Should().BeFalse();
        AfirmarRechazoAjeno(resultado.Result);
    }

    [Fact]
    public async Task DuenoSinMembresia_PermiteContinuar()
    {
        // Arrange
        _mockMembers.Setup(m => m.GetMembershipAsync(QuinielaId, UserId)).ReturnsAsync((QuinielaMember?)null);
        _mockUsers.Setup(u => u.GetAsync(UserId)).ReturnsAsync(new User { Id = UserId, Role = "USER", Active = true });
        _mockQuinielas.Setup(q => q.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId, OwnerId = UserId });
        var contexto = CrearContexto(Usuario(), QuinielaId.ToString());

        // Act
        var (resultado, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute(), contexto);

        // Assert
        nextLlamado.Should().BeTrue();
        resultado.Result.Should().BeNull();
    }

    [Fact]
    public async Task UsuarioAjeno_Responde403ConMensajeYNoContinua()
    {
        // Arrange
        _mockMembers.Setup(m => m.GetMembershipAsync(QuinielaId, UserId)).ReturnsAsync((QuinielaMember?)null);
        _mockUsers.Setup(u => u.GetAsync(UserId)).ReturnsAsync(new User { Id = UserId, Role = "USER", Active = true });
        _mockQuinielas.Setup(q => q.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId, OwnerId = 99 });
        var contexto = CrearContexto(Usuario(), QuinielaId.ToString());

        // Act
        var (resultado, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute(), contexto);

        // Assert
        nextLlamado.Should().BeFalse();
        AfirmarRechazoAjeno(resultado.Result);
    }

    [Fact]
    public async Task SinClaimDeUsuario_Responde401()
    {
        // Arrange
        var contexto = CrearContexto(Usuario(nameIdentifier: null), QuinielaId.ToString());

        // Act
        var (resultado, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute(), contexto);

        // Assert
        nextLlamado.Should().BeFalse();
        resultado.Result.Should().BeOfType<UnauthorizedResult>();
        _mockMembers.Verify(m => m.GetMembershipAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("abc")]
    public async Task IdentidadNoValida_Responde401(string claimInvalido)
    {
        // Arrange
        var contexto = CrearContexto(Usuario(nameIdentifier: claimInvalido), QuinielaId.ToString());

        // Act
        var (resultado, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute(), contexto);

        // Assert
        nextLlamado.Should().BeFalse();
        resultado.Result.Should().BeOfType<UnauthorizedResult>();
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    public async Task ValorDeRutaNoNumerico_Responde400(string valorRuta)
    {
        // Arrange
        var contexto = CrearContexto(Usuario(), valorRuta);

        // Act
        var (resultado, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute(), contexto);

        // Assert
        nextLlamado.Should().BeFalse();
        resultado.Result.Should().BeOfType<BadRequestResult>();
    }

    [Fact]
    public async Task ValorDeRutaAusente_Responde400()
    {
        // Arrange
        var contexto = CrearContexto(Usuario(), valorRuta: null);

        // Act
        var (resultado, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute(), contexto);

        // Assert
        nextLlamado.Should().BeFalse();
        resultado.Result.Should().BeOfType<BadRequestResult>();
    }

    [Fact]
    public async Task RouteKeyPersonalizada_LeeElIdDeEsaClave()
    {
        // Arrange
        _mockMembers.Setup(m => m.GetMembershipAsync(QuinielaId, UserId))
            .ReturnsAsync(new QuinielaMember { QuinielaId = QuinielaId, UserId = UserId });
        var contexto = CrearContexto(Usuario(), QuinielaId.ToString(), routeKey: "id");

        // Act
        var (_, nextLlamado) = await EjecutarAsync(new RequireQuinielaMemberAttribute { RouteKey = "id" }, contexto);

        // Assert
        nextLlamado.Should().BeTrue();
    }

    [Fact]
    public void RouteKeyPorDefecto_EsQuinielaId()
    {
        // Arrange & Act
        var filtro = new RequireQuinielaMemberAttribute();

        // Assert
        filtro.RouteKey.Should().Be("quinielaId");
    }

    private static void AfirmarRechazoAjeno(IActionResult? resultado)
    {
        var objeto = resultado.Should().BeOfType<ObjectResult>().Subject;
        objeto.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        var respuesta = objeto.Value.Should().BeOfType<Response<string>>().Subject;
        respuesta.isSuccess.Should().BeFalse();
        respuesta.Message.Should().Be(MensajeAjeno);
    }
}
