using System.Globalization;
using System.Security.Claims;
using Common;
using Interface.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace WebApi.Filters;

/// <summary>
/// Exige que el usuario autenticado pertenezca a la quiniela indicada por un valor de ruta.
/// Pasan: miembro de la quiniela, ADMIN del sistema activo o dueño de la quiniela.
/// Responde 401 sin identidad válida, 400 si la ruta no trae un id numérico y 403 si no tiene acceso.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class RequireQuinielaMemberAttribute : Attribute, IAsyncActionFilter
{
    /// <summary>Nombre del valor de ruta que contiene el id de la quiniela.</summary>
    public string RouteKey { get; set; } = "quinielaId";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var httpContext = context.HttpContext;

        var userId = ObtenerUsuarioId(httpContext.User);
        if (userId <= 0)
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        var valorRuta = context.RouteData.Values.TryGetValue(RouteKey, out var raw) ? raw?.ToString() : null;
        if (!int.TryParse(valorRuta, NumberStyles.Integer, CultureInfo.InvariantCulture, out var quinielaId))
        {
            context.Result = new BadRequestResult();
            return;
        }

        var unitOfWork = httpContext.RequestServices.GetRequiredService<IUnitOfWork>();

        if (await unitOfWork.QuinielaMembers.GetMembershipAsync(quinielaId, userId) != null)
        {
            await next();
            return;
        }

        var usuario = await unitOfWork.Users.GetAsync(userId);
        if (usuario != null && usuario.Active && usuario.Role == "ADMIN")
        {
            await next();
            return;
        }

        var quiniela = await unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela != null && quiniela.OwnerId == userId)
        {
            await next();
            return;
        }

        context.Result = new ObjectResult(new Response<string>
        {
            isSuccess = false,
            Message = "No perteneces a esta quiniela."
        })
        {
            StatusCode = StatusCodes.Status403Forbidden
        };
    }

    private static int ObtenerUsuarioId(ClaimsPrincipal usuario)
    {
        var claim = usuario.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? usuario.FindFirst(ClaimTypes.Name)?.Value;
        return int.TryParse(claim, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0;
    }
}
