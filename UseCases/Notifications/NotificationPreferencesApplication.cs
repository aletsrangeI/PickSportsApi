using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Notifications;
using FluentValidation;
using Interface.Persistence;
using Interface.UseCases;
using Microsoft.Extensions.Configuration;
using Validator.Notifications;

namespace UseCases.Notifications;

/// <summary>
/// SPEC-030 (plan 2.7): preferencias y bandeja del usuario autenticado. Todo se filtra por el
/// userId del parametro (IDOR): ningun repositorio recibe otro userId que el del token.
/// Sin fila de preferencias se aplica BALANCED por defecto y NO se crea la fila al leer.
/// </summary>
public class NotificationPreferencesApplication : INotificationPreferencesApplication
{
    /// <summary>plan 2.7: el take de la bandeja se acota a 1..100.</summary>
    private const int MaxInboxTake = 100;

    private readonly IUnitOfWork _unitOfWork;
    private readonly UpdateNotificationPreferencesRequestValidator _updateValidator;
    private readonly SetQuinielaNotificationLevelRequestValidator _levelValidator;
    private readonly Func<DateTime> _utcNow;
    private readonly IConfiguration? _configuration;

    /// <summary>
    /// El reloj entra como dependencia opcional para poder fijarlo en las pruebas; la DI
    /// no lo registra y entonces se usa DateTime.UtcNow (igual que el dispatcher).
    /// La configuracion (ultimo parametro, opcional) indica si la politica esta activa (PolicyActive).
    /// </summary>
    public NotificationPreferencesApplication(
        IUnitOfWork unitOfWork,
        UpdateNotificationPreferencesRequestValidator updateValidator,
        SetQuinielaNotificationLevelRequestValidator levelValidator,
        Func<DateTime>? utcNow = null,
        IConfiguration? configuration = null)
    {
        _unitOfWork = unitOfWork;
        _updateValidator = updateValidator;
        _levelValidator = levelValidator;
        _utcNow = utcNow ?? (static () => DateTime.UtcNow);
        _configuration = configuration;
    }

    public async Task<Response<NotificationPreferencesDto>> GetPreferencesAsync(int userId, CancellationToken ct = default)
    {
        // Sin fila NO se crea nada: se muestran los defaults (BALANCED).
        var preference = await _unitOfWork.NotificationPreferences.GetByUserIdAsync(userId, ct)
            ?? NotificationPolicyEngine.DefaultPreference();

        var response = new Response<NotificationPreferencesDto>
        {
            isSuccess = true,
            Data = await BuildPreferencesDtoAsync(userId, preference, ct),
            Message = "Preferencias de notificación obtenidas."
        };

        return response;
    }

    public async Task<Response<NotificationPreferencesDto>> UpdatePreferencesAsync(
        int userId,
        UpdateNotificationPreferencesRequestDto request,
        CancellationToken ct = default)
    {
        var response = new Response<NotificationPreferencesDto>();

        var validationResult = await _updateValidator.ValidateAsync(request, ct);
        if (!validationResult.IsValid)
        {
            response.isSuccess = false;
            response.Message = string.Join("; ", validationResult.Errors.Select(e => e.ErrorMessage));
            return response;
        }

        var existing = await _unitOfWork.NotificationPreferences.GetByUserIdAsync(userId, ct);

        // Fila nueva: Active = true (regla anti-regresion; sin eso la fila existe pero nadie la lee).
        // Fila existente: ya viene rastreada por GetByUserIdAsync, pero UpdateAsync copia la fila
        // completa, asi que se relee por id antes de tocarla.
        var row = existing == null
            ? new NotificationPreference { UserId = userId, Active = true }
            : await _unitOfWork.NotificationPreferences.GetAsync(existing.Id) ?? existing;

        if (request.Preset == NotificationPresets.Custom)
        {
            // CUSTOM: mandan los modos del request; el que falte conserva el actual.
            row.Preset = NotificationPresets.Custom;
            row.ModeDeadline = request.ModeDeadline ?? row.ModeDeadline;
            row.ModeWeekOpen = request.ModeWeekOpen ?? row.ModeWeekOpen;
            row.ModeStandings = request.ModeStandings ?? row.ModeStandings;
            row.ModeRoundup = request.ModeRoundup ?? row.ModeRoundup;
            row.ModeResult = request.ModeResult ?? row.ModeResult;
            row.ModeSocial = request.ModeSocial ?? row.ModeSocial;
        }
        else
        {
            // Preset conocido: ApplyPreset fija Preset y los 6 modos; ignora los modos del request.
            row = NotificationPolicyEngine.ApplyPreset(row, request.Preset);
        }

        // Siempre se guardan descanso, tope y hora de resumen.
        row.QuietHoursEnabled = request.QuietHoursEnabled;
        row.QuietStartMinute = request.QuietStartMinute;
        row.QuietEndMinute = request.QuietEndMinute;
        row.DailyCap = request.DailyCap;
        row.DigestHourMinute = request.DigestHourMinute;

        if (existing == null)
        {
            await _unitOfWork.NotificationPreferences.InsertAsync(row);
        }
        else
        {
            await _unitOfWork.NotificationPreferences.UpdateAsync(row);
        }

        await _unitOfWork.Save(ct);

        response.isSuccess = true;
        response.Data = await BuildPreferencesDtoAsync(userId, row, ct);
        response.Message = "Preferencias de notificación actualizadas.";
        return response;
    }

    public async Task<Response<NotificationPreferencesDto>> SetQuinielaLevelAsync(
        int userId,
        int quinielaId,
        SetQuinielaNotificationLevelRequestDto request,
        CancellationToken ct = default)
    {
        var response = new Response<NotificationPreferencesDto>();

        var validationResult = await _levelValidator.ValidateAsync(request, ct);
        if (!validationResult.IsValid)
        {
            response.isSuccess = false;
            response.Message = string.Join("; ", validationResult.Errors.Select(e => e.ErrorMessage));
            return response;
        }

        // Solo un miembro ACTIVO puede silenciar su propia quiniela (el controlador traduce a 403).
        var memberships = (await _unitOfWork.QuinielaMembers.GetByUserIdAsync(userId)).ToList();
        if (!memberships.Any(m => m.QuinielaId == quinielaId && m.Active))
        {
            response.isSuccess = false;
            response.Message = "No eres miembro de esta quiniela.";
            return response;
        }

        var settings = await _unitOfWork.QuinielaNotificationSettings.GetByUserIdAsync(userId, ct);
        var existing = settings.FirstOrDefault(s => s.QuinielaId == quinielaId);

        if (existing == null)
        {
            await _unitOfWork.QuinielaNotificationSettings.InsertAsync(new QuinielaNotificationSetting
            {
                UserId = userId,
                QuinielaId = quinielaId,
                Level = request.Level,
                Active = true
            });
        }
        else
        {
            var fresh = await _unitOfWork.QuinielaNotificationSettings.GetAsync(existing.Id) ?? existing;
            fresh.Level = request.Level;
            await _unitOfWork.QuinielaNotificationSettings.UpdateAsync(fresh);
        }

        await _unitOfWork.Save(ct);

        var preference = await _unitOfWork.NotificationPreferences.GetByUserIdAsync(userId, ct)
            ?? NotificationPolicyEngine.DefaultPreference();

        response.isSuccess = true;
        response.Data = await BuildPreferencesDtoAsync(userId, preference, ct);
        response.Message = "Nivel de notificación de la quiniela actualizado.";
        return response;
    }

    public async Task<Response<NotificationInboxDto>> GetInboxAsync(
        int userId,
        int take,
        DateTime? beforeUtc,
        CancellationToken ct = default)
    {
        // Fuera de rango se acota; nunca se rechaza.
        if (take < 1)
        {
            take = 1;
        }

        if (take > MaxInboxTake)
        {
            take = MaxInboxTake;
        }

        // take + 1 a proposito: el sobrante solo dice si hay mas pagina.
        var items = await _unitOfWork.NotificationInbox.GetByUserAsync(userId, take + 1, beforeUtc, ct);
        var hasMore = items.Count > take;
        var page = items.Take(take).ToList();

        var unreadCount = await _unitOfWork.NotificationInbox.CountUnreadAsync(userId, ct);

        var dtoItems = page
            .Select(i => new NotificationInboxItemDto(
                i.Id,
                i.Category,
                i.Title,
                i.Message,
                i.Url,
                i.QuinielaId,
                i.CreatedUtc,
                i.ReadUtc != null,
                i.PushState))
            .ToList();

        var nextBeforeUtc = hasMore && page.Count > 0 ? page[^1].CreatedUtc : (DateTime?)null;

        var response = new Response<NotificationInboxDto>
        {
            isSuccess = true,
            Data = new NotificationInboxDto(dtoItems, unreadCount, nextBeforeUtc),
            Message = "Bandeja de notificaciones obtenida."
        };

        return response;
    }

    public async Task<Response<bool>> MarkAllReadAsync(int userId, CancellationToken ct = default)
    {
        var nowUtc = _utcNow();
        await _unitOfWork.NotificationInbox.MarkAllReadAsync(userId, nowUtc, ct);
        await _unitOfWork.Save(ct);

        var response = new Response<bool>
        {
            isSuccess = true,
            Data = true,
            Message = "Notificaciones marcadas como leídas."
        };

        return response;
    }

    public async Task<Response<bool>> MarkReadAsync(int userId, int itemId, CancellationToken ct = default)
    {
        var response = new Response<bool>();

        // IDOR: el repositorio filtra por userId; un id ajeno se comporta como inexistente
        // (el controlador traduce este mensaje a 404).
        var nowUtc = _utcNow();
        var marked = await _unitOfWork.NotificationInbox.MarkReadAsync(userId, itemId, nowUtc, ct);
        if (!marked)
        {
            response.isSuccess = false;
            response.Message = "Notificación no encontrada.";
            return response;
        }

        response.isSuccess = true;
        response.Data = true;
        response.Message = "Notificación marcada como leída.";
        return response;
    }

    /// <summary>
    /// DTO completo: preferencia (ya resuelta) + todas las quinielas activas del usuario con su nivel
    /// (ALL si no hay fila). El nombre viene de Quinielas.GetAsync(quinielaId).Name.
    /// </summary>
    private async Task<NotificationPreferencesDto> BuildPreferencesDtoAsync(
        int userId,
        NotificationPreference preference,
        CancellationToken ct)
    {
        var memberships = (await _unitOfWork.QuinielaMembers.GetByUserIdAsync(userId)).ToList();

        var settings = await _unitOfWork.QuinielaNotificationSettings.GetByUserIdAsync(userId, ct);
        var levelByQuiniela = settings
            .GroupBy(s => s.QuinielaId)
            .ToDictionary(group => group.Key, group => group.First().Level);

        var quinielas = new List<QuinielaNotificationSettingDto>();
        foreach (var membership in memberships.Where(m => m.Active))
        {
            var quiniela = await _unitOfWork.Quinielas.GetAsync(membership.QuinielaId);
            var level = levelByQuiniela.TryGetValue(membership.QuinielaId, out var rowLevel)
                ? rowLevel
                : QuinielaNotificationLevels.All;

            quinielas.Add(new QuinielaNotificationSettingDto(
                membership.QuinielaId,
                quiniela?.Name ?? string.Empty,
                level));
        }

        return new NotificationPreferencesDto(
            preference.Preset,
            preference.ModeDeadline,
            preference.ModeWeekOpen,
            preference.ModeStandings,
            preference.ModeRoundup,
            preference.ModeResult,
            preference.ModeSocial,
            preference.QuietHoursEnabled,
            preference.QuietStartMinute,
            preference.QuietEndMinute,
            preference.DailyCap,
            preference.DigestHourMinute,
            quinielas,
            IsPolicyOn());
    }

    /// <summary>true solo si Notifications:Policy:Mode es On (sin distinguir mayusculas, con trim). Off, Shadow y ausente = false.</summary>
    private bool IsPolicyOn() =>
        string.Equals(_configuration?["Notifications:Policy:Mode"]?.Trim(), "On", StringComparison.OrdinalIgnoreCase);
}
