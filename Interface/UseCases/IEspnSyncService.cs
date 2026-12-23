namespace Interface.UseCases;

public interface IEspnSyncService
{
    /// <summary>Sincroniza los partidos de una jornada específica desde ESPN.</summary>
    Task<SyncResult> SyncWeekAsync(int weekId, CancellationToken ct = default);

    /// <summary>
    /// SPEC-035: consulta solo los días (hora del Este de EE. UU.) con partidos en juego o por empezar y
    /// solo actualiza partidos que ya pertenecen a la jornada. Si no aplica (fútbol americano o ningún
    /// día calculado) delega en <see cref="SyncWeekAsync"/>.
    /// </summary>
    Task<SyncResult> SyncWeekLiveAsync(int weekId, CancellationToken ct = default);

    /// <summary>
    /// Sincroniza TODAS las jornadas de una temporada con fallback en cascada:
    /// L1 (calendar endpoint) → L2 (scoreboard date-range) → L3 (config stubs).
    /// </summary>
    Task<SyncResult> SyncFullSeasonAsync(int seasonId, CancellationToken ct = default);

    /// <summary>Importa partidos desde un JSON pegado manualmente del navegador.</summary>
    Task<SyncResult> ImportManualJsonAsync(int weekId, string rawJson);
}

public record SyncResult(
    bool IsSuccess,
    int WeeksSynced,
    int MatchesUpserted,
    int TeamsUpserted,
    /// <summary>"L1_CALENDAR" | "L2_SCOREBOARD" | "L3_CONFIG" | "MANUAL" | "ERROR"</summary>
    string FallbackLevel,
    string? ErrorMessage,
    /// <summary>SPEC-033: true si alguna jornada de Liga MX no quedó completa (todos los equipos una vez).</summary>
    bool IrregularCalendar = false,
    /// <summary>SPEC-035: partidos que ya existían y se actualizaron (no cuentan en <see cref="MatchesUpserted"/>).</summary>
    int MatchesUpdated = 0,
    /// <summary>
    /// SPEC-035 (R3): true solo si ESPN respondió bien a todas las consultas de la jornada y no quedó ningún partido.
    /// Con un fallo HTTP o de red es false.
    /// </summary>
    bool ProviderReturnedEmpty = false
);
