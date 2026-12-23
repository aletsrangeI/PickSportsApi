using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using TimelyIO.Service.WebApi.Controllers;
using WebApi.Controllers;
using WebApi.Filters;
using Xunit;

namespace PickSportsApi.UnitTests.WebApiTests;

/// <summary>
/// Política de acceso por reflexión: los controladores administrativos exigen rol ADMIN,
/// ninguna acción pública es anónima y los endpoints de quiniela llevan el filtro de membresía con su clave de ruta.
/// </summary>
public class ControllerAccessPolicyTests
{
    public static IEnumerable<object[]> ControladoresSoloAdmin => new[]
    {
        new object[] { typeof(AdminMigrationController) },
        new object[] { typeof(UsersController) },
        new object[] { typeof(IndiceCatalogo) },
        new object[] { typeof(ContenidoCatalogo) },
        new object[] { typeof(FormFieldController) }
    };

    public static IEnumerable<object[]> AccionesConFiltroDeMembresia => new[]
    {
        new object[] { typeof(StandingsController), nameof(StandingsController.GetStandings), "id" },
        new object[] { typeof(StandingsController), nameof(StandingsController.GetAwards), "id" },
        new object[] { typeof(QuinielasController), nameof(QuinielasController.GetById), "id" },
        new object[] { typeof(BulletinController), nameof(BulletinController.GetBulletin), "quinielaId" },
        new object[] { typeof(ChallengesController), nameof(ChallengesController.GetChallengesByWeek), "quinielaId" }
    };

    [Theory]
    [MemberData(nameof(ControladoresSoloAdmin))]
    public void Controlador_ExigeRolAdminAEnvelDeClase(Type controlador)
    {
        // Arrange & Act
        var authorize = controlador.GetCustomAttribute<AuthorizeAttribute>(inherit: false);

        // Assert
        authorize.Should().NotBeNull();
        authorize!.Roles.Should().Be("ADMIN");
    }

    [Theory]
    [MemberData(nameof(ControladoresSoloAdmin))]
    public void Controlador_NoTieneAccionesAnonimas(Type controlador)
    {
        // Arrange & Act
        var anonimos = controlador
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<AllowAnonymousAttribute>() != null)
            .Select(m => m.Name)
            .ToList();

        // Assert
        controlador.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        anonimos.Should().BeEmpty();
    }

    [Fact]
    public void UsersController_RegistroYAutenticacionYaNoSonAnonimos()
    {
        // Arrange
        var acciones = new[] { nameof(UsersController.Authenticate), nameof(UsersController.Register), nameof(UsersController.RegisterAsync) };

        // Act & Assert
        foreach (var nombre in acciones)
        {
            var metodo = typeof(UsersController).GetMethod(nombre);
            metodo.Should().NotBeNull(because: nombre);
            metodo!.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull(because: nombre);
        }
    }

    [Theory]
    [MemberData(nameof(AccionesConFiltroDeMembresia))]
    public void Accion_LlevaFiltroDeMembresiaConLaClaveDeRutaCorrecta(Type controlador, string accion, string claveEsperada)
    {
        // Arrange
        var metodo = controlador.GetMethod(accion);

        // Act
        var filtro = metodo!.GetCustomAttribute<RequireQuinielaMemberAttribute>();

        // Assert
        filtro.Should().NotBeNull();
        filtro!.RouteKey.Should().Be(claveEsperada);
        PlantillaDeRuta(controlador, metodo).Should().Contain("{" + claveEsperada,
            because: "la clave del filtro debe existir en la plantilla de ruta");
    }

    [Fact]
    public void ReportsController_TieneFiltroDeMembresiaEnLaClaseConClaveId()
    {
        // Arrange & Act
        var filtro = typeof(ReportsController).GetCustomAttribute<RequireQuinielaMemberAttribute>();

        // Assert
        filtro.Should().NotBeNull();
        filtro!.RouteKey.Should().Be("id");

        var acciones = typeof(ReportsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes().OfType<HttpMethodAttribute>().Any())
            .ToList();
        acciones.Should().NotBeEmpty();
        foreach (var accion in acciones)
        {
            PlantillaDeRuta(typeof(ReportsController), accion).Should().Contain("{id}", because: accion.Name);
        }
    }

    private static string PlantillaDeRuta(Type controlador, MethodInfo metodo)
    {
        var rutaClase = controlador.GetCustomAttribute<RouteAttribute>()?.Template ?? string.Empty;
        var rutaAccion = metodo.GetCustomAttributes().OfType<HttpMethodAttribute>().FirstOrDefault()?.Template ?? string.Empty;
        return $"{rutaClase}/{rutaAccion}";
    }
}
