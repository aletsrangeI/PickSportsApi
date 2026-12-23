using System.Security.Claims;
using DTO.Liguilla;
using Interface.Persistence;
using Interface.UseCases;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using Moq;
using WebApi.Controllers;
using Xunit;

namespace PickSportsApi.UnitTests.WebApiTests;

/// <summary>
/// Los nodos de Liguilla pertenecen a la temporada (compartidos entre quinielas):
/// <c>ResolveNode</c> solo lo puede resolver el ADMIN del sistema según el rol del token.
/// </summary>
public class LiguillaResolveNodeAccessTests
{
    private const int QuinielaId = 10;
    private const int UserId = 5;

    private sealed class FakeEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "PickSportsApi";
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private readonly Mock<ILiguillaApplication> _app = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new() { DefaultValue = DefaultValue.Mock };

    private LiguillaController CrearControlador(string rolDelToken, bool esMiembroConRol, string? rolMembresia = null)
    {
        _unitOfWork.Setup(u => u.QuinielaMembers.GetMembershipAsync(QuinielaId, UserId))
            .ReturnsAsync(esMiembroConRol
                ? new Domain.Entities.QuinielaMember { QuinielaId = QuinielaId, UserId = UserId, Role = rolMembresia! }
                : null);

        var controlador = new LiguillaController(_app.Object, _unitOfWork.Object, new FakeEnvironment());
        var identidad = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, UserId.ToString()),
            new Claim(ClaimTypes.Role, rolDelToken)
        }, "Test");
        controlador.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identidad) }
        };
        return controlador;
    }

    private static ResolveLiguillaNodeRequestDto Dto() => new() { NodeId = 1, WinnerTeamId = 2 };

    [Theory]
    [InlineData("OWNER")]
    [InlineData("ADMIN")]
    public async Task ResolveNode_MiembroConRolDeQuinielaPeroTokenUsuario_Forbid(string rolMembresia)
    {
        // Arrange: el rol de la quiniela ya no basta; solo cuenta el rol del token
        var controlador = CrearControlador("USER", esMiembroConRol: true, rolMembresia: rolMembresia);

        // Act
        var result = await controlador.ResolveNode(QuinielaId, Dto());

        // Assert
        Assert.IsType<ForbidResult>(result);
        _app.Verify(a => a.ResolveNodeAsync(It.IsAny<int>(), It.IsAny<ResolveLiguillaNodeRequestDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ResolveNode_SinMembresiaYTokenUsuario_Forbid()
    {
        // Arrange
        var controlador = CrearControlador("USER", esMiembroConRol: false);

        // Act
        var result = await controlador.ResolveNode(QuinielaId, Dto());

        // Assert
        Assert.IsType<ForbidResult>(result);
        _app.Verify(a => a.ResolveNodeAsync(It.IsAny<int>(), It.IsAny<ResolveLiguillaNodeRequestDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ResolveNode_TokenAdmin_DelegaEnLaAplicacion()
    {
        // Arrange
        var controlador = CrearControlador("ADMIN", esMiembroConRol: false);
        _app.Setup(a => a.ResolveNodeAsync(QuinielaId, It.IsAny<ResolveLiguillaNodeRequestDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await controlador.ResolveNode(QuinielaId, Dto());

        // Assert
        Assert.IsType<OkObjectResult>(result);
        _app.Verify(a => a.ResolveNodeAsync(QuinielaId, It.IsAny<ResolveLiguillaNodeRequestDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
