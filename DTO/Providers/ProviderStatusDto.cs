namespace DTO.Providers;

/// <summary>
/// SPEC-035: estado de un proveedor de datos para el panel de administración.
/// </summary>
/// <param name="Provider">"ESPN" o "PANDASCORE".</param>
/// <param name="Status">"OK", "ERROR", "IDLE" (sin consultas en 24 h) o "DISABLED".</param>
/// <param name="Calls24h">Consultas de las últimas 24 h; null si el proveedor no las registra (PandaScore).</param>
/// <param name="Failures24h">Fallos de las últimas 24 h; null si el proveedor no los registra (PandaScore).</param>
/// <param name="QuotaRemaining">Cuota restante informada por el proveedor; null si no la informa (ESPN).</param>
public record ProviderStatusDto(
    string Provider,
    bool Enabled,
    string Status,
    DateTime? LastRunUtc,
    int? Calls24h,
    int? Failures24h,
    string? LastError,
    int? QuotaRemaining);