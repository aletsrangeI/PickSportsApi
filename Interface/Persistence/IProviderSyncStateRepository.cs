using Domain.Entities;

namespace Interface.Persistence;

/// <summary>
/// Repositorio para consultar y actualizar el estado de sincronización por proveedor (<see cref="ProviderSyncState"/>).
/// </summary>
public interface IProviderSyncStateRepository : IGenericRepository<ProviderSyncState>
{
    /// <summary>Obtiene el registro de estado de sincronización para el proveedor indicado.</summary>
    Task<ProviderSyncState?> GetAsync(string provider);
}
