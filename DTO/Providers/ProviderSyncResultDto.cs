namespace DTO.Providers;

/// <summary>
/// Resumen cuantitativo de un ciclo de sincronización delta con el proveedor.
/// </summary>
public record ProviderSyncResultDto(
    int MatchesProcessed,
    int MatchesCreated,
    int MatchesUpdated,
    int StagesCreated,
    int WeeksCreated,
    int TeamsCreated,
    int SkippedUnknownLeague,
    DateTime? NewCutoffUtc,
    int ProviderRequestsUsed);
