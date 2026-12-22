using Domain.Common;
using DTO.Notifications;
using FluentValidation;

namespace Validator.Notifications;

/// <summary>
/// SPEC-030 (plan 2.7): PUT api/notification-preferences. Un modo individual nulo no es error
/// (se conserva el actual); uno presente pero desconocido si lo es. Los mensajes son EXACTOS.
/// </summary>
public class UpdateNotificationPreferencesRequestValidator : AbstractValidator<UpdateNotificationPreferencesRequestDto>
{
    private static bool IsValidPreset(string? preset) =>
        NotificationPresets.AllValues.Contains(preset ?? string.Empty);

    /// <summary>Nulo = "conserva el actual"; vacio o desconocido = error.</summary>
    private static bool IsValidMode(string? mode) =>
        string.IsNullOrEmpty(mode) || NotificationModes.All.Contains(mode);

    public UpdateNotificationPreferencesRequestValidator()
    {
        RuleFor(x => x.Preset)
            .Must(IsValidPreset)
            .WithMessage("Preset de notificaciones no válido.");

        RuleFor(x => x.ModeDeadline)
            .Must(IsValidMode).WithMessage("Modo de notificación no válido.");
        RuleFor(x => x.ModeWeekOpen)
            .Must(IsValidMode).WithMessage("Modo de notificación no válido.");
        RuleFor(x => x.ModeStandings)
            .Must(IsValidMode).WithMessage("Modo de notificación no válido.");
        RuleFor(x => x.ModeRoundup)
            .Must(IsValidMode).WithMessage("Modo de notificación no válido.");
        RuleFor(x => x.ModeResult)
            .Must(IsValidMode).WithMessage("Modo de notificación no válido.");
        RuleFor(x => x.ModeSocial)
            .Must(IsValidMode).WithMessage("Modo de notificación no válido.");

        RuleFor(x => x.QuietStartMinute)
            .InclusiveBetween(0, 1439).WithMessage("Minuto fuera de rango (0-1439).");
        RuleFor(x => x.QuietEndMinute)
            .InclusiveBetween(0, 1439).WithMessage("Minuto fuera de rango (0-1439).");
        RuleFor(x => x.DigestHourMinute)
            .InclusiveBetween(0, 1439).WithMessage("Minuto fuera de rango (0-1439).");

        RuleFor(x => x.DailyCap)
            .InclusiveBetween(1, 50).WithMessage("El tope diario debe estar entre 1 y 50.");
    }
}
