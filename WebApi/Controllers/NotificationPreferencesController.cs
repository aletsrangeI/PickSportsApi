using System.Security.Claims;
using DTO.Notifications;
using Interface.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

/// <summary>
/// SPEC-030 (plan 2.7): preferencias de notificación y bandeja in-app del usuario autenticado.
/// Controlador tradicional que SOLO orquesta: la lógica vive en INotificationPreferencesApplication
/// y el userId sale siempre del token (ClaimTypes.NameIdentifier/Name), jamás del body o de la
/// ruta (IDOR). Las rutas tienen dos prefijos (notification-preferences y notification-inbox),
/// por eso el prefijo de clase es "api" y cada acción declara su ruta completa.
/// </summary>
[Authorize]
[ApiController]
[Route("api")]
public class NotificationPreferencesController : ControllerBase
{
    private readonly INotificationPreferencesApplication _preferencesApplication;

    public NotificationPreferencesController(INotificationPreferencesApplication preferencesApplication)
    {
        _preferencesApplication = preferencesApplication;
    }

    private int GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? User.FindFirst(ClaimTypes.Name)?.Value;
        return int.TryParse(claim, out var id) ? id : 0;
    }

    /// <summary>
    /// GET /api/notification-preferences
    /// Preferencias del usuario autenticado (defaults BALANCED si no hay fila).
    /// </summary>
    [HttpGet("notification-preferences")]
    public async Task<IActionResult> GetPreferences(CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _preferencesApplication.GetPreferencesAsync(userId, ct);
        if (!response.isSuccess)
        {
            return BadRequest(response);
        }
        return Ok(response);
    }

    /// <summary>
    /// PUT /api/notification-preferences
    /// Actualiza las preferencias del usuario autenticado. Si el preset no es CUSTOM se
    /// aplican los modos del preset y se ignoran los modos individuales.
    /// </summary>
    [HttpPut("notification-preferences")]
    public async Task<IActionResult> UpdatePreferences(
        [FromBody] UpdateNotificationPreferencesRequestDto request,
        CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _preferencesApplication.UpdatePreferencesAsync(userId, request, ct);
        if (!response.isSuccess)
        {
            return BadRequest(response);
        }
        return Ok(response);
    }

    /// <summary>
    /// PUT /api/notification-preferences/quinielas/{quinielaId}
    /// Fija el nivel de notificación (ALL/ESSENTIAL/MUTED) del usuario para una de SUS quinielas.
    /// 403 cuando la aplicación reporta que no es miembro activo de la quiniela.
    /// </summary>
    [HttpPut("notification-preferences/quinielas/{quinielaId:int}")]
    public async Task<IActionResult> SetQuinielaLevel(
        int quinielaId,
        [FromBody] SetQuinielaNotificationLevelRequestDto request,
        CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _preferencesApplication.SetQuinielaLevelAsync(userId, quinielaId, request, ct);
        if (!response.isSuccess)
        {
            if (response.Message == "No eres miembro de esta quiniela.")
            {
                return StatusCode(403, response);
            }
            return BadRequest(response);
        }
        return Ok(response);
    }

    /// <summary>
    /// GET /api/notification-inbox?take=30&amp;beforeUtc=
    /// Bandeja del usuario autenticado (paginada por CreatedUtc, mas recientes primero).
    /// </summary>
    [HttpGet("notification-inbox")]
    public async Task<IActionResult> GetInbox(
        [FromQuery] int take = 30,
        [FromQuery] DateTime? beforeUtc = null,
        CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _preferencesApplication.GetInboxAsync(userId, take, beforeUtc, ct);
        return Ok(response);
    }

    /// <summary>
    /// POST /api/notification-inbox/read-all
    /// Marca como leída toda la bandeja del usuario autenticado.
    /// </summary>
    [HttpPost("notification-inbox/read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _preferencesApplication.MarkAllReadAsync(userId, ct);
        return Ok(response);
    }

    /// <summary>
    /// POST /api/notification-inbox/{id}/read
    /// Marca como leído un ítem de la bandeja del usuario autenticado. 404 si el ítem no es
    /// suyo o no existe (el repositorio siempre filtra por UserId del token).
    /// </summary>
    [HttpPost("notification-inbox/{id:int}/read")]
    public async Task<IActionResult> MarkRead(int id, CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _preferencesApplication.MarkReadAsync(userId, id, ct);
        if (!response.isSuccess && response.Message == "Notificación no encontrada.")
        {
            return NotFound(response);
        }
        return Ok(response);
    }
}
