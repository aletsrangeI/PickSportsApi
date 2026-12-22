using Domain.Common;

namespace Domain.Entities;

/// <summary>
/// Almacena el estado de sincronización incremental por proveedor externo.
/// </summary>
public class ProviderSyncState : BaseAuditableEntity
{
    public ProviderSyncState()
    {
        Active = true;
    }

    /// <summary>Nombre identificador del proveedor (por ejemplo, "PANDASCORE").</summary>
    public string Provider { get; set; } = null!;
    /// <summary>Marca de tiempo UTC de corte para la siguiente consulta delta.</summary>
    public DateTime? LastModifiedCutoffUtc { get; set; }
    /// <summary>Fecha y hora UTC de la última ejecución de sincronización.</summary>
    public DateTime? LastRunUtc { get; set; }
    /// <summary>Último mensaje de error registrado durante la sincronización, si existió.</summary>
    public string? LastError { get; set; }
}
