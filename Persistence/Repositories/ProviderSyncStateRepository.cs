using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class ProviderSyncStateRepository : GenericRepository<ProviderSyncState>, IProviderSyncStateRepository
{
    public ProviderSyncStateRepository(ApplicationDbContext context) : base(context) { }

    public async Task<ProviderSyncState?> GetAsync(string provider)
    {
        return await _dbSet.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Provider == provider && p.Active);
    }
}
