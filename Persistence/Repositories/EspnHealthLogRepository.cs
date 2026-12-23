using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class EspnHealthLogRepository : GenericRepository<EspnHealthLog>, IEspnHealthLogRepository
{
    public EspnHealthLogRepository(ApplicationDbContext context) : base(context) { }

    public async Task<EspnHealthLog?> GetLatestHealthStatusAsync()
    {
        return await _dbSet.AsNoTracking()
            .OrderByDescending(h => h.CheckedAt)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// SPEC-035: los conteos y fechas se calculan en la base (sin traer filas); solo se lee el mensaje
    /// del fallo más reciente del periodo. Funciona con PostgreSQL y con EF InMemory.
    /// </summary>
    public async Task<EspnHealthSummary> GetSummarySinceAsync(DateTime sinceUtc, CancellationToken ct = default)
    {
        var periodo = _dbSet.AsNoTracking().Where(h => h.CheckedAt >= sinceUtc);

        var calls = await periodo.CountAsync(ct);
        if (calls == 0)
            return new EspnHealthSummary(0, 0, null, null, null);

        var failures = await periodo.CountAsync(h => !h.IsSuccess, ct);
        var lastChecked = await periodo.MaxAsync(h => (DateTime?)h.CheckedAt, ct);
        var lastFailure = await periodo
            .Where(h => !h.IsSuccess)
            .MaxAsync(h => (DateTime?)h.CheckedAt, ct);

        string? lastError = null;
        if (lastFailure.HasValue)
        {
            var failureAt = lastFailure.Value;
            lastError = await periodo
                .Where(h => !h.IsSuccess && h.CheckedAt == failureAt)
                .OrderByDescending(h => h.Id)
                .Select(h => h.ErrorMessage)
                .FirstOrDefaultAsync(ct);
        }

        return new EspnHealthSummary(calls, failures, lastChecked, lastFailure, lastError);
    }
}
