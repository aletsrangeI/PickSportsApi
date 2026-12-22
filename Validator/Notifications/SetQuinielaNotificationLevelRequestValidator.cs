using Domain.Common;
using DTO.Notifications;
using FluentValidation;

namespace Validator.Notifications;

/// <summary>SPEC-030 (plan 2.7): PUT api/notification-preferences/quinielas/{quinielaId}.</summary>
public class SetQuinielaNotificationLevelRequestValidator : AbstractValidator<SetQuinielaNotificationLevelRequestDto>
{
    public SetQuinielaNotificationLevelRequestValidator()
    {
        RuleFor(x => x.Level)
            .Must(level => QuinielaNotificationLevels.AllValues.Contains(level ?? string.Empty))
            .WithMessage("Nivel de quiniela no válido.");
    }
}
