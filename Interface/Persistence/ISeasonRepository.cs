using Domain.Entities;

namespace Interface.Persistence;

public interface ISeasonRepository : IGenericRepository<Season>
{
    Task<Season?> GetCurrentSeasonAsync(int leagueId);
    /// <summary>Obtiene una temporada por identificador de liga e identificador de serie del proveedor externo.</summary>
    Task<Season?> GetByProviderSerieIdAsync(int leagueId, long providerSerieId);
}
