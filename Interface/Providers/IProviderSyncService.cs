using DTO.Providers;

namespace Interface.Providers;

/// <summary>
/// Servicio de sincronización incremental y descubrimiento de series desde el proveedor externo.
/// </summary>
public interface IProviderSyncService
{
    /// <summary>Ejecuta una sincronización delta global de partidos modificados.</summary>
    Task<ProviderSyncResultDto> SyncDeltaAsync(CancellationToken ct = default);

    /// <summary>Descubre y registra nuevas series activas para las ligas habilitadas del proveedor.</summary>
    Task<int> DiscoverNewSeriesAsync(CancellationToken ct = default);
}
