using Domain.Common;
using DTO.Notifications;
using FluentAssertions;
using Validator.Notifications;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// SPEC-030 (plan 2.7): mensajes EXACTOS de los validadores de preferencias de notificacion,
/// mas un caso valido por validador. Un modo individual nulo NO es error (se conserva el actual).
/// </summary>
public class NotificationPreferenceValidatorsTests
{
    private readonly UpdateNotificationPreferencesRequestValidator _updateValidator = new();
    private readonly SetQuinielaNotificationLevelRequestValidator _levelValidator = new();

    // ---------------------------------------------------------------- Helpers

    private static UpdateNotificationPreferencesRequestDto ValidUpdate(
        string preset = NotificationPresets.Custom,
        string? modeDeadline = null,
        string? modeWeekOpen = null,
        string? modeStandings = null,
        string? modeRoundup = null,
        string? modeResult = null,
        string? modeSocial = null,
        int quietStartMinute = 23 * 60,
        int quietEndMinute = 8 * 60,
        int dailyCap = 8,
        int digestHourMinute = 21 * 60 + 30) => new(
            preset,
            modeDeadline,
            modeWeekOpen,
            modeStandings,
            modeRoundup,
            modeResult,
            modeSocial,
            QuietHoursEnabled: true,
            quietStartMinute,
            quietEndMinute,
            dailyCap,
            digestHourMinute);

    private static UpdateNotificationPreferencesRequestDto WithMode(int index, string? mode)
    {
        var modes = new string?[] { null, null, null, null, null, null };
        modes[index] = mode;
        return ValidUpdate(
            modeDeadline: modes[0],
            modeWeekOpen: modes[1],
            modeStandings: modes[2],
            modeRoundup: modes[3],
            modeResult: modes[4],
            modeSocial: modes[5]);
    }

    // ---------------------------------------------------------------- UpdateNotificationPreferencesRequestValidator: caso valido

    [Fact]
    public async Task Update_ValidFullCustom_Passes()
    {
        // Arrange: CUSTOM con los 6 modos y minutos en los bordes validos
        var request = new UpdateNotificationPreferencesRequestDto(
            NotificationPresets.Custom,
            NotificationModes.Immediate,
            NotificationModes.Digest,
            NotificationModes.InboxOnly,
            NotificationModes.Immediate,
            NotificationModes.Digest,
            NotificationModes.InboxOnly,
            QuietHoursEnabled: false,
            QuietStartMinute: 0,
            QuietEndMinute: 1439,
            DailyCap: 50,
            DigestHourMinute: 1439);

        // Act
        var result = await _updateValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Update_ValidPresetWithNullModes_Passes()
    {
        // Arrange: los modos individuales nulos se conservan: no son error
        var request = ValidUpdate(NotificationPresets.Balanced);

        // Act
        var result = await _updateValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    // ---------------------------------------------------------------- Preset

    [Theory]
    [InlineData("MEGA")]
    [InlineData("")]
    public async Task Update_UnknownPreset_FailsWithExactMessage(string preset)
    {
        // Arrange
        var request = ValidUpdate(preset);

        // Act
        var result = await _updateValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorMessage == "Preset de notificaciones no válido.");
    }

    // ---------------------------------------------------------------- Modos

    [Fact]
    public async Task Update_EachOfTheSixModes_InvalidFailsWithExactMessage()
    {
        for (var i = 0; i < 6; i++)
        {
            // Arrange: solo el modo #i es invalido
            var request = WithMode(i, "SMOKE");

            // Act
            var result = await _updateValidator.ValidateAsync(request);

            // Assert
            result.IsValid.Should().BeFalse($"el modo individual #{i} debe invalidar la solicitud");
            result.Errors.Should().Contain(e => e.ErrorMessage == "Modo de notificación no válido.");
        }
    }

    [Fact]
    public async Task Update_AllSixModes_ValidValuesPass()
    {
        // Arrange: cada modo con un valor distinto pero valido
        var request = ValidUpdate(
            modeDeadline: NotificationModes.Immediate,
            modeWeekOpen: NotificationModes.Digest,
            modeStandings: NotificationModes.InboxOnly,
            modeRoundup: NotificationModes.Digest,
            modeResult: NotificationModes.InboxOnly,
            modeSocial: NotificationModes.Immediate);

        // Act
        var result = await _updateValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    // ---------------------------------------------------------------- Minutos

    [Theory]
    [InlineData(-1)]
    [InlineData(1440)]
    public async Task Update_QuietStartMinuteOutOfRange_FailsWithExactMessage(int minute)
    {
        // Arrange
        var request = ValidUpdate(quietStartMinute: minute);

        // Act
        var result = await _updateValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorMessage == "Minuto fuera de rango (0-1439).");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1440)]
    public async Task Update_QuietEndMinuteOutOfRange_FailsWithExactMessage(int minute)
    {
        // Arrange
        var request = ValidUpdate(quietEndMinute: minute);

        // Act
        var result = await _updateValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorMessage == "Minuto fuera de rango (0-1439).");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1440)]
    public async Task Update_DigestHourMinuteOutOfRange_FailsWithExactMessage(int minute)
    {
        // Arrange
        var request = ValidUpdate(digestHourMinute: minute);

        // Act
        var result = await _updateValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorMessage == "Minuto fuera de rango (0-1439).");
    }

    // ---------------------------------------------------------------- Tope diario

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task Update_DailyCapOutOfRange_FailsWithExactMessage(int dailyCap)
    {
        // Arrange
        var request = ValidUpdate(dailyCap: dailyCap);

        // Act
        var result = await _updateValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorMessage == "El tope diario debe estar entre 1 y 50.");
    }

    // ---------------------------------------------------------------- SetQuinielaNotificationLevelRequestValidator

    [Theory]
    [InlineData(QuinielaNotificationLevels.All)]
    [InlineData(QuinielaNotificationLevels.Essential)]
    [InlineData(QuinielaNotificationLevels.Muted)]
    public async Task Level_KnownValue_Passes(string level)
    {
        // Arrange
        var request = new SetQuinielaNotificationLevelRequestDto(level);

        // Act
        var result = await _levelValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("LOUD")]
    [InlineData("all")]
    [InlineData("")]
    public async Task Level_UnknownValue_FailsWithExactMessage(string level)
    {
        // Arrange
        var request = new SetQuinielaNotificationLevelRequestDto(level);

        // Act
        var result = await _levelValidator.ValidateAsync(request);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorMessage == "Nivel de quiniela no válido.");
    }
}
