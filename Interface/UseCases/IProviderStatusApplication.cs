using DTO.Providers;

namespace Interface.UseCases;

/// <summary>SPEC-035: estado de los proveedores de datos (ESPN y PandaScore).</summary>
public interface IProviderStatusApplication
{
    /// <summary>Devuelve siempre dos elementos, en este orden: ESPN y PANDASCORE. No llama a ningún proveedor.</summary>
    Task<IReadOnlyList<ProviderStatusDto>> GetAllAsync(CancellationToken ct = default);
}