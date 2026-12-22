using Domain.Common;
using Domain.Entities;
using FluentAssertions;
using UseCases.Notifications;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// SPEC-030: motor de politica. Fija el ORDEN de las reglas (spec 3.4) y sus bordes exactos:
/// tope 7/8 envia y 8/8 difiere; rafaga a 30:00 exactos NO es rafaga; el inicio del descanso
/// ES descanso y el fin NO; start == end deja el descanso desactivado.
/// </summary>
public class NotificationPolicyEngineTests
{
    /// <summary>Zona fija UTC-6 (sin DST) para razonar en hora local determinista.</summary>
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone(
        "TestUTC-6", TimeSpan.FromHours(-6), "TestUTC-6", "TestUTC-6");

    /// <summary>Medio dia local: fuera del descanso por defecto (23:00-08:00).</summary>
    private static DateTime NoonUtc => Local(2026, 11, 17, 12, 0);

    // Hora local (UTC-6) -> instante UTC equivalente.
    private static DateTime Local(int year, int month, int day, int hour, int minute, int second = 0) =>
        DateTime.SpecifyKind(new DateTime(year, month, day, hour, minute, second).AddHours(6), DateTimeKind.Utc);

    private static PolicyInput Input(
        string category = NotificationCategories.Roundup,
        bool isCritical = false,
        NotificationPreference? preference = null,
        string quinielaLevel = QuinielaNotificationLevels.All,
        bool hasSubscription = true,
        DateTime? nowUtc = null,
        int pushedToday = 0,
        DateTime? lastPushed = null) =>
        new(category, isCritical, preference, quinielaLevel, hasSubscription,
            nowUtc ?? NoonUtc, Tz, pushedToday, lastPushed);

    private static NotificationPreference Preference(int dailyCap = 8) => new()
    {
        UserId = 5,
        Active = true,
        DailyCap = dailyCap
    };

    // ---------------------------------------------------------------- Regla 1: preset y default

    [Fact]
    public void Decide_PreferenciaNula_SeTrataComoBalanced_ResultadoDifiere()
    {
        // Arrange: sin fila de preferencias aplica BALANCED (RESULT en DIGEST, no IMMEDIATE).
        var input = Input(category: NotificationCategories.Result, preference: null);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.DeferToDigest);
        decision.Reason.Should().Be(NotificationDecisionReasons.CategoryDigest);
    }

    [Fact]
    public void Decide_PreferenciaNula_WeekOpenSeEnvia()
    {
        // Arrange: BALANCED trae WeekOpen en IMMEDIATE.
        var input = Input(category: NotificationCategories.WeekOpen, preference: null);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Allowed);
    }

    [Fact]
    public void Decide_PresetSilencioso_SoloBandeja()
    {
        // Arrange
        var silent = NotificationPolicyEngine.ApplyPreset(Preference(), NotificationPresets.Silent);
        var input = Input(category: NotificationCategories.WeekOpen, preference: silent);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.InboxOnly);
        decision.Reason.Should().Be(NotificationDecisionReasons.UserSilent);
    }

    [Fact]
    public void Decide_PresetSilencioso_GanaAlAvisoCritico()
    {
        // Arrange: DEADLINE critico, pero SILENT se evalua antes (precedencia regla 1 > regla 5).
        var silent = NotificationPolicyEngine.ApplyPreset(Preference(), NotificationPresets.Silent);
        var input = Input(category: NotificationCategories.Deadline, isCritical: true, preference: silent);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.InboxOnly);
        decision.Reason.Should().Be(NotificationDecisionReasons.UserSilent);
    }

    // ---------------------------------------------------------------- Regla 2: suscripcion

    [Fact]
    public void Decide_SinSuscripcionActiva_SoloBandeja()
    {
        // Arrange
        var input = Input(hasSubscription: false);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.InboxOnly);
        decision.Reason.Should().Be(NotificationDecisionReasons.NoSubscription);
    }

    [Fact]
    public void Decide_SinSuscripcion_GanaAlAvisoCritico()
    {
        // Arrange: sin dispositivos no hay push posible, ni siquiera para DEADLINE.
        var input = Input(category: NotificationCategories.Deadline, isCritical: true, hasSubscription: false);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.InboxOnly);
        decision.Reason.Should().Be(NotificationDecisionReasons.NoSubscription);
    }

    // ---------------------------------------------------------------- Regla 3: nivel por quiniela

    [Fact]
    public void Decide_QuinielaMuted_SoloBandeja()
    {
        // Arrange
        var input = Input(quinielaLevel: QuinielaNotificationLevels.Muted);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.InboxOnly);
        decision.Reason.Should().Be(NotificationDecisionReasons.QuinielaMuted);
    }

    [Fact]
    public void Decide_QuinielaMuted_GanaAlAvisoCritico()
    {
        // Arrange: DEADLINE con quiniela MUTED queda solo en bandeja (spec 3.4, nota de precedencia).
        var input = Input(category: NotificationCategories.Deadline, isCritical: true,
            quinielaLevel: QuinielaNotificationLevels.Muted);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.InboxOnly);
        decision.Reason.Should().Be(NotificationDecisionReasons.QuinielaMuted);
    }

    [Fact]
    public void Decide_QuinielaEssential_CategoriaNoEsencial_SoloBandeja()
    {
        // Arrange: con la quiniela en ESSENTIAL, RESULT no es esencial.
        var input = Input(category: NotificationCategories.Result,
            quinielaLevel: QuinielaNotificationLevels.Essential);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.InboxOnly);
        decision.Reason.Should().Be(NotificationDecisionReasons.QuinielaEssentialOnly);
    }

    [Fact]
    public void Decide_QuinielaEssential_ConDeadline_SeEnviaCritico()
    {
        // Arrange: DEADLINE es esencial, pasa el filtro de la regla 3.
        var input = Input(category: NotificationCategories.Deadline,
            quinielaLevel: QuinielaNotificationLevels.Essential);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Critical);
    }

    [Fact]
    public void Decide_QuinielaEssential_ConWeekOpen_SeEnvia()
    {
        // Arrange: WEEK_OPEN es esencial y BALANCED lo trae IMMEDIATE.
        var input = Input(category: NotificationCategories.WeekOpen,
            quinielaLevel: QuinielaNotificationLevels.Essential);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Allowed);
    }

    // ---------------------------------------------------------------- Regla 4: modo INBOX_ONLY

    [Fact]
    public void Decide_ModoDeCategoriaInboxOnly_SoloBandeja()
    {
        // Arrange
        var preference = Preference();
        preference.ModeRoundup = NotificationModes.InboxOnly;
        var input = Input(preference: preference);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.InboxOnly);
        decision.Reason.Should().Be(NotificationDecisionReasons.CategoryInboxOnly);
    }

    [Fact]
    public void Decide_ModoInboxOnly_GanaALaCriticidad()
    {
        // Arrange: aunque IsCritical sea true, el modo INBOX_ONLY se evalua antes (regla 4 > regla 5).
        var preference = Preference();
        preference.ModeResult = NotificationModes.InboxOnly;
        var input = Input(category: NotificationCategories.Result, isCritical: true, preference: preference);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.InboxOnly);
        decision.Reason.Should().Be(NotificationDecisionReasons.CategoryInboxOnly);
    }

    // ---------------------------------------------------------------- Regla 5: critico

    [Fact]
    public void Decide_CategoriaDeadline_EsCriticaSinFlag()
    {
        // Arrange: DEADLINE es critica aunque el dispatcher no marque IsCritical.
        var input = Input(category: NotificationCategories.Deadline, isCritical: false);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Critical);
    }

    [Fact]
    public void Decide_AvisoCritico_IgnoraDescansoTopeYRafaga()
    {
        // Arrange: 23:30 local (descanso activo), tope rebasado y push hace 1 minuto.
        var input = Input(
            category: NotificationCategories.Deadline,
            isCritical: true,
            nowUtc: Local(2026, 11, 16, 23, 30),
            pushedToday: 50,
            lastPushed: Local(2026, 11, 16, 23, 29));

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Critical);
    }

    [Fact]
    public void Decide_IsCriticalConModoDigest_GanaCriticidad()
    {
        // Arrange: RESULT esta en DIGEST en BALANCED, pero IsCritical se evalua antes (regla 5 > regla 6).
        var input = Input(category: NotificationCategories.Result, isCritical: true);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Critical);
    }

    // ---------------------------------------------------------------- Regla 6: modo DIGEST

    [Fact]
    public void Decide_ModoDigest_DifiereAlResumen()
    {
        // Arrange: SOCIAL en DIGEST en BALANCED.
        var input = Input(category: NotificationCategories.Social, preference: null);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.DeferToDigest);
        decision.Reason.Should().Be(NotificationDecisionReasons.CategoryDigest);
    }

    // ---------------------------------------------------------------- Regla 7: horario de descanso

    [Fact]
    public void Decide_EnHorarioDescanso_DifiereAlResumen()
    {
        // Arrange: 23:30 local cae dentro del descanso por defecto (23:00-08:00).
        var input = Input(nowUtc: Local(2026, 11, 16, 23, 30));

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.DeferToDigest);
        decision.Reason.Should().Be(NotificationDecisionReasons.QuietHours);
    }

    [Fact]
    public void Decide_EnMadrugada_TambienEsDescanso()
    {
        // Arrange: ventana que cruza medianoche, 02:00 local sigue siendo descanso.
        var input = Input(nowUtc: Local(2026, 11, 17, 2, 0));

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.DeferToDigest);
        decision.Reason.Should().Be(NotificationDecisionReasons.QuietHours);
    }

    // ---------------------------------------------------------------- Regla 8: tope diario

    [Fact]
    public void Decide_TopeDiario_SieteDeOcho_Envia()
    {
        // Arrange: borde del tope, 7 de 8 todavia envia.
        var input = Input(preference: Preference(dailyCap: 8), pushedToday: 7);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Allowed);
    }

    [Fact]
    public void Decide_TopeDiario_OchoDeOcho_Difiere()
    {
        // Arrange: 8 de 8 alcanza el tope (>=).
        var input = Input(preference: Preference(dailyCap: 8), pushedToday: 8);

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.DeferToDigest);
        decision.Reason.Should().Be(NotificationDecisionReasons.DailyCap);
    }

    [Fact]
    public void Decide_TopeDiario_GanaALaRafaga()
    {
        // Arrange: tope alcanzado y ademas push hace 1 minuto; el tope se evalua antes (regla 8 > regla 9).
        var input = Input(preference: Preference(dailyCap: 8), pushedToday: 8,
            lastPushed: Local(2026, 11, 17, 11, 59));

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.DeferToDigest);
        decision.Reason.Should().Be(NotificationDecisionReasons.DailyCap);
    }

    // ---------------------------------------------------------------- Regla 9: anti-rafaga

    [Fact]
    public void Decide_Rafaga_Hace29Minutos59Segundos_Difiere()
    {
        // Arrange: hace 29:59 todavia es rafaga (< 30 min).
        var input = Input(lastPushed: Local(2026, 11, 17, 11, 30, 1));

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.DeferToDigest);
        decision.Reason.Should().Be(NotificationDecisionReasons.Burst);
    }

    [Fact]
    public void Decide_Rafaga_Hace30MinutosExactos_Envia()
    {
        // Arrange: a 30:00 exactos NO es rafaga.
        var input = Input(lastPushed: Local(2026, 11, 17, 11, 30));

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Allowed);
    }

    [Fact]
    public void Decide_Rafaga_Hace31Minutos_Envia()
    {
        // Arrange
        var input = Input(lastPushed: Local(2026, 11, 17, 11, 29));

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Allowed);
    }

    // ---------------------------------------------------------------- Regla 10: default

    [Fact]
    public void Decide_SinReglasQueFrenen_EnviaAhora()
    {
        // Arrange
        var input = Input();

        // Act
        var decision = NotificationPolicyEngine.Decide(input);

        // Assert
        decision.Decision.Should().Be(NotificationDecisions.SendNow);
        decision.Reason.Should().Be(NotificationDecisionReasons.Allowed);
    }

    // ---------------------------------------------------------------- ModeFor

    [Fact]
    public void ModeFor_MapeaLasSeisCategorias()
    {
        // Arrange
        var preference = new NotificationPreference
        {
            ModeDeadline = NotificationModes.Digest,
            ModeWeekOpen = NotificationModes.InboxOnly,
            ModeStandings = NotificationModes.Digest,
            ModeRoundup = NotificationModes.InboxOnly,
            ModeResult = NotificationModes.Digest,
            ModeSocial = NotificationModes.InboxOnly
        };

        // Act / Assert
        NotificationPolicyEngine.ModeFor(preference, NotificationCategories.Deadline)
            .Should().Be(NotificationModes.Digest);
        NotificationPolicyEngine.ModeFor(preference, NotificationCategories.WeekOpen)
            .Should().Be(NotificationModes.InboxOnly);
        NotificationPolicyEngine.ModeFor(preference, NotificationCategories.Standings)
            .Should().Be(NotificationModes.Digest);
        NotificationPolicyEngine.ModeFor(preference, NotificationCategories.Roundup)
            .Should().Be(NotificationModes.InboxOnly);
        NotificationPolicyEngine.ModeFor(preference, NotificationCategories.Result)
            .Should().Be(NotificationModes.Digest);
        NotificationPolicyEngine.ModeFor(preference, NotificationCategories.Social)
            .Should().Be(NotificationModes.InboxOnly);
    }

    [Fact]
    public void ModeFor_CategoriaDesconocida_LanzaArgumentException()
    {
        // Arrange
        var preference = Preference();

        // Act
        var act = () => NotificationPolicyEngine.ModeFor(preference, "NO_EXISTE");

        // Assert
        act.Should().Throw<ArgumentException>().WithMessage("*Categoría*");
    }

    [Fact]
    public void Decide_CategoriaDesconocida_LanzaArgumentException()
    {
        // Arrange
        var input = Input(category: "NO_EXISTE");

        // Act
        var act = () => NotificationPolicyEngine.Decide(input);

        // Assert
        act.Should().Throw<ArgumentException>().WithMessage("*Categoría*");
    }

    // ---------------------------------------------------------------- DefaultPreference

    [Fact]
    public void DefaultPreference_EsPresetBalancedConValoresPorDefecto()
    {
        // Arrange / Act
        var preference = NotificationPolicyEngine.DefaultPreference();

        // Assert: preset BALANCED con los defaults de la entidad, UserId 0 y Active true.
        preference.UserId.Should().Be(0);
        preference.Active.Should().BeTrue();
        preference.Preset.Should().Be(NotificationPresets.Balanced);
        preference.ModeDeadline.Should().Be(NotificationModes.Immediate);
        preference.ModeWeekOpen.Should().Be(NotificationModes.Immediate);
        preference.ModeStandings.Should().Be(NotificationModes.Immediate);
        preference.ModeRoundup.Should().Be(NotificationModes.Immediate);
        preference.ModeResult.Should().Be(NotificationModes.Digest);
        preference.ModeSocial.Should().Be(NotificationModes.Digest);
        preference.QuietHoursEnabled.Should().BeTrue();
        preference.QuietStartMinute.Should().Be(23 * 60);
        preference.QuietEndMinute.Should().Be(8 * 60);
        preference.DailyCap.Should().Be(8);
        preference.DigestHourMinute.Should().Be(21 * 60 + 30);
    }

    // ---------------------------------------------------------------- ApplyPreset

    [Fact]
    public void ApplyPreset_All_DejaTodoInmediato()
    {
        // Arrange: parte de un BALANCED (Result/Social en DIGEST).
        var original = NotificationPolicyEngine.DefaultPreference();

        // Act
        var result = NotificationPolicyEngine.ApplyPreset(original, NotificationPresets.All);

        // Assert
        result.Preset.Should().Be(NotificationPresets.All);
        result.ModeDeadline.Should().Be(NotificationModes.Immediate);
        result.ModeWeekOpen.Should().Be(NotificationModes.Immediate);
        result.ModeStandings.Should().Be(NotificationModes.Immediate);
        result.ModeRoundup.Should().Be(NotificationModes.Immediate);
        result.ModeResult.Should().Be(NotificationModes.Immediate);
        result.ModeSocial.Should().Be(NotificationModes.Immediate);
    }

    [Fact]
    public void ApplyPreset_Balanced_ResultSetYSocialADigest()
    {
        // Arrange: parte de un ALL (todo IMMEDIATE).
        var original = NotificationPolicyEngine.ApplyPreset(
            NotificationPolicyEngine.DefaultPreference(), NotificationPresets.All);

        // Act
        var result = NotificationPolicyEngine.ApplyPreset(original, NotificationPresets.Balanced);

        // Assert
        result.Preset.Should().Be(NotificationPresets.Balanced);
        result.ModeDeadline.Should().Be(NotificationModes.Immediate);
        result.ModeWeekOpen.Should().Be(NotificationModes.Immediate);
        result.ModeStandings.Should().Be(NotificationModes.Immediate);
        result.ModeRoundup.Should().Be(NotificationModes.Immediate);
        result.ModeResult.Should().Be(NotificationModes.Digest);
        result.ModeSocial.Should().Be(NotificationModes.Digest);
    }

    [Fact]
    public void ApplyPreset_Essential_SoloDeadlineYWeekOpenInmediato()
    {
        // Arrange
        var original = NotificationPolicyEngine.DefaultPreference();

        // Act
        var result = NotificationPolicyEngine.ApplyPreset(original, NotificationPresets.Essential);

        // Assert
        result.Preset.Should().Be(NotificationPresets.Essential);
        result.ModeDeadline.Should().Be(NotificationModes.Immediate);
        result.ModeWeekOpen.Should().Be(NotificationModes.Immediate);
        result.ModeStandings.Should().Be(NotificationModes.InboxOnly);
        result.ModeRoundup.Should().Be(NotificationModes.InboxOnly);
        result.ModeResult.Should().Be(NotificationModes.InboxOnly);
        result.ModeSocial.Should().Be(NotificationModes.InboxOnly);
    }

    [Fact]
    public void ApplyPreset_Silent_TodoInboxOnly()
    {
        // Arrange
        var original = NotificationPolicyEngine.DefaultPreference();

        // Act
        var result = NotificationPolicyEngine.ApplyPreset(original, NotificationPresets.Silent);

        // Assert
        result.Preset.Should().Be(NotificationPresets.Silent);
        result.ModeDeadline.Should().Be(NotificationModes.InboxOnly);
        result.ModeWeekOpen.Should().Be(NotificationModes.InboxOnly);
        result.ModeStandings.Should().Be(NotificationModes.InboxOnly);
        result.ModeRoundup.Should().Be(NotificationModes.InboxOnly);
        result.ModeResult.Should().Be(NotificationModes.InboxOnly);
        result.ModeSocial.Should().Be(NotificationModes.InboxOnly);
    }

    [Fact]
    public void ApplyPreset_NoMutaLaOriginal()
    {
        // Arrange
        var original = NotificationPolicyEngine.DefaultPreference();

        // Act
        var result = NotificationPolicyEngine.ApplyPreset(original, NotificationPresets.Silent);

        // Assert: la original conserva su preset y sus modos.
        result.Should().NotBeSameAs(original);
        original.Preset.Should().Be(NotificationPresets.Balanced);
        original.ModeDeadline.Should().Be(NotificationModes.Immediate);
        original.ModeResult.Should().Be(NotificationModes.Digest);
    }

    [Fact]
    public void ApplyPreset_ConservaDescansoTopeYHoraDeResumen()
    {
        // Arrange
        var original = new NotificationPreference
        {
            UserId = 7,
            Active = true,
            QuietHoursEnabled = false,
            QuietStartMinute = 100,
            QuietEndMinute = 200,
            DailyCap = 3,
            DigestHourMinute = 1000
        };

        // Act
        var result = NotificationPolicyEngine.ApplyPreset(original, NotificationPresets.Essential);

        // Assert
        result.UserId.Should().Be(7);
        result.Active.Should().BeTrue();
        result.QuietHoursEnabled.Should().BeFalse();
        result.QuietStartMinute.Should().Be(100);
        result.QuietEndMinute.Should().Be(200);
        result.DailyCap.Should().Be(3);
        result.DigestHourMinute.Should().Be(1000);
    }

    [Fact]
    public void ApplyPreset_Custom_LanzaArgumentException()
    {
        // Arrange
        var original = NotificationPolicyEngine.DefaultPreference();

        // Act
        var act = () => NotificationPolicyEngine.ApplyPreset(original, NotificationPresets.Custom);

        // Assert: CUSTOM jamas se aplica con ApplyPreset.
        act.Should().Throw<ArgumentException>().WithMessage("*Preset*");
    }

    [Fact]
    public void ApplyPreset_PresetDesconocido_LanzaArgumentException()
    {
        // Arrange
        var original = NotificationPolicyEngine.DefaultPreference();

        // Act
        var act = () => NotificationPolicyEngine.ApplyPreset(original, "BLA");

        // Assert
        act.Should().Throw<ArgumentException>().WithMessage("*Preset*");
    }

    // ---------------------------------------------------------------- IsInQuietHours

    [Fact]
    public void IsInQuietHours_DescansoDesactivado_SiempreFalso()
    {
        // Arrange
        var preference = Preference();
        preference.QuietHoursEnabled = false;

        // Act / Assert
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 16, 23, 30), Tz).Should().BeFalse();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 2, 0), Tz).Should().BeFalse();
        NotificationPolicyEngine.IsInQuietHours(preference, NoonUtc, Tz).Should().BeFalse();
    }

    [Fact]
    public void IsInQuietHours_InicioYFinIguales_NuncaEsDescanso()
    {
        // Arrange: start == end desactiva el descanso de facto.
        var preference = Preference();
        preference.QuietStartMinute = 23 * 60;
        preference.QuietEndMinute = 23 * 60;

        // Act / Assert
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 16, 23, 0), Tz).Should().BeFalse();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 16, 23, 30), Tz).Should().BeFalse();
        NotificationPolicyEngine.IsInQuietHours(preference, NoonUtc, Tz).Should().BeFalse();
    }

    [Fact]
    public void IsInQuietHours_VentanaQueNoCruzaMedianoche()
    {
        // Arrange: 01:00 - 05:00.
        var preference = Preference();
        preference.QuietStartMinute = 60;
        preference.QuietEndMinute = 300;

        // Act / Assert: el inicio ES descanso y el fin NO.
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 0, 59), Tz).Should().BeFalse();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 1, 0), Tz).Should().BeTrue();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 3, 0), Tz).Should().BeTrue();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 4, 59), Tz).Should().BeTrue();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 5, 0), Tz).Should().BeFalse();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 12, 0), Tz).Should().BeFalse();
    }

    [Fact]
    public void IsInQuietHours_VentanaQueCruzaMedianoche()
    {
        // Arrange: descanso por defecto 23:00 - 08:00.
        var preference = Preference();

        // Act / Assert: el inicio ES descanso y el fin NO.
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 16, 22, 59), Tz).Should().BeFalse();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 16, 23, 0), Tz).Should().BeTrue();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 16, 23, 30), Tz).Should().BeTrue();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 2, 0), Tz).Should().BeTrue();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 7, 59), Tz).Should().BeTrue();
        NotificationPolicyEngine.IsInQuietHours(preference, Local(2026, 11, 17, 8, 0), Tz).Should().BeFalse();
        NotificationPolicyEngine.IsInQuietHours(preference, NoonUtc, Tz).Should().BeFalse();
    }

    [Fact]
    public void IsInQuietHours_ConvierteConLaZonaHoraria()
    {
        // Arrange: mismo instante UTC, distinta hora local segun la zona.
        var preference = Preference();
        var instant = new DateTime(2026, 11, 17, 9, 0, 0, DateTimeKind.Utc);

        // Act: 09:00 UTC son las 03:00 en UTC-6 (descanso) pero 09:00 en UTC (fuera).
        var enMexico = NotificationPolicyEngine.IsInQuietHours(preference, instant, Tz);
        var enUtc = NotificationPolicyEngine.IsInQuietHours(preference, instant, TimeZoneInfo.Utc);

        // Assert
        enMexico.Should().BeTrue();
        enUtc.Should().BeFalse();
    }

    // ---------------------------------------------------------------- NextQuietEndUtc

    [Fact]
    public void NextQuietEndUtc_FueraDeDescanso_DevuelveAhora()
    {
        // Arrange
        var preference = Preference();
        var now = NoonUtc;

        // Act
        var end = NotificationPolicyEngine.NextQuietEndUtc(preference, now, Tz);

        // Assert
        end.Should().Be(now);
    }

    [Fact]
    public void NextQuietEndUtc_Madrugada_TerminaHoy()
    {
        // Arrange: 02:00 local; el descanso (23:00-08:00) termina hoy a las 08:00 local.
        var preference = Preference();

        // Act
        var end = NotificationPolicyEngine.NextQuietEndUtc(preference, Local(2026, 11, 17, 2, 0), Tz);

        // Assert: 08:00 local del mismo dia = 14:00 UTC.
        end.Should().Be(new DateTime(2026, 11, 17, 14, 0, 0));
    }

    [Fact]
    public void NextQuietEndUtc_AntesDeMedianoche_TerminaManana()
    {
        // Arrange: 23:30 local del lunes; el descanso termina manana a las 08:00 local.
        var preference = Preference();

        // Act
        var end = NotificationPolicyEngine.NextQuietEndUtc(preference, Local(2026, 11, 16, 23, 30), Tz);

        // Assert: 08:00 local del martes = 14:00 UTC del martes.
        end.Should().Be(new DateTime(2026, 11, 17, 14, 0, 0));
    }

    [Fact]
    public void NextQuietEndUtc_ExactamenteEnElInicio_TerminaManana()
    {
        // Arrange: 23:00 local exactos (el inicio ES descanso).
        var preference = Preference();

        // Act
        var end = NotificationPolicyEngine.NextQuietEndUtc(preference, Local(2026, 11, 16, 23, 0), Tz);

        // Assert
        end.Should().Be(new DateTime(2026, 11, 17, 14, 0, 0));
    }

    [Fact]
    public void NextQuietEndUtc_VentanaQueNoCruza_TerminaHoy()
    {
        // Arrange: descanso 01:00-05:00 y son las 02:00 local.
        var preference = Preference();
        preference.QuietStartMinute = 60;
        preference.QuietEndMinute = 300;

        // Act
        var end = NotificationPolicyEngine.NextQuietEndUtc(preference, Local(2026, 11, 17, 2, 0), Tz);

        // Assert: 05:00 local de hoy = 11:00 UTC.
        end.Should().Be(new DateTime(2026, 11, 17, 11, 0, 0));
    }

    [Fact]
    public void NextQuietEndUtc_DescansoQueTerminaALaMedianoche()
    {
        // Arrange: descanso 23:00-00:00 y son las 23:30 local.
        var preference = Preference();
        preference.QuietEndMinute = 0;

        // Act
        var end = NotificationPolicyEngine.NextQuietEndUtc(preference, Local(2026, 11, 16, 23, 30), Tz);

        // Assert: termina a la medianoche de manana = 00:00 local = 06:00 UTC.
        end.Should().Be(new DateTime(2026, 11, 17, 6, 0, 0));
    }

    [Fact]
    public void NextQuietEndUtc_DescansoDesactivado_DevuelveAhora()
    {
        // Arrange
        var preference = Preference();
        preference.QuietHoursEnabled = false;
        var now = Local(2026, 11, 16, 23, 30);

        // Act
        var end = NotificationPolicyEngine.NextQuietEndUtc(preference, now, Tz);

        // Assert
        end.Should().Be(now);
    }

    [Fact]
    public void NextQuietEndUtc_InicioIgualAFin_DevuelveAhora()
    {
        // Arrange
        var preference = Preference();
        preference.QuietStartMinute = 23 * 60;
        preference.QuietEndMinute = 23 * 60;
        var now = Local(2026, 11, 16, 23, 30);

        // Act
        var end = NotificationPolicyEngine.NextQuietEndUtc(preference, now, Tz);

        // Assert
        end.Should().Be(now);
    }

    // ---------------------------------------------------------------- Constantes del contrato

    [Fact]
    public void Constantes_DePolitica_TienenLosValoresDelContrato()
    {
        // Arrange / Act / Assert: plan 2.4 (los bordes de arriba dependen de estos valores).
        NotificationPolicyEngine.BurstWindowMinutes.Should().Be(30);
        NotificationPolicyEngine.DigestWindowMinutes.Should().Be(90);
    }
}
