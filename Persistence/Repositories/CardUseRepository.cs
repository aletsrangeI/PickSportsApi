using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class CardUseRepository : GenericRepository<CardUse>, ICardUseRepository
{
    public CardUseRepository(ApplicationDbContext context) : base(context) { }

    /// <summary>Usos activos del miembro en la quiniela, sin rastreo, con su copia.</summary>
    public async Task<IReadOnlyList<CardUse>> GetMemberUsesAsync(int quinielaId, int memberId, CancellationToken ct = default)
    {
        return await _dbSet.AsNoTracking()
            .Where(u => u.Active && u.QuinielaId == quinielaId && u.MemberId == memberId)
            .Include(u => u.MemberCard)
            .OrderBy(u => u.UsedAtUtc)
            .ToListAsync(ct);
    }

    /// <summary>Usos activos de la jornada, sin rastreo, con su copia y el usuario del miembro.</summary>
    public async Task<IReadOnlyList<CardUse>> GetWeekUsesAsync(int quinielaId, int weekId, CancellationToken ct = default)
    {
        return await _dbSet.AsNoTracking()
            .Where(u => u.Active && u.QuinielaId == quinielaId && u.WeekId == weekId)
            .Include(u => u.MemberCard)
            .Include(u => u.Member).ThenInclude(m => m.User)
            .OrderBy(u => u.UsedAtUtc)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Comprueba antes los dos índices únicos (copia, y miembro por jornada) porque EF InMemory no los aplica.
    /// Si el índice real rechaza la escritura, la entidad y su bitácora se desvinculan del rastreador.
    /// </summary>
    public async Task<bool> TryAddAsync(CardUse use, IReadOnlyList<PickAuditLog> logs, CancellationToken ct = default)
    {
        var yaUsada = await _dbSet.AnyAsync(u => u.MemberCardId == use.MemberCardId
            || (u.QuinielaId == use.QuinielaId && u.MemberId == use.MemberId && u.WeekId == use.WeekId), ct);
        if (yaUsada) return false;

        try
        {
            await _dbSet.AddAsync(use, ct);
            if (logs.Count > 0)
            {
                await _context.PickAuditLogs.AddRangeAsync(logs, ct);
            }

            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            _context.Entry(use).State = EntityState.Detached;
            foreach (var log in logs)
            {
                _context.Entry(log).State = EntityState.Detached;
            }

            return false;
        }
    }

    /// <summary>
    /// Cambia la selección del uso y guarda la bitácora en un solo SaveChanges. Si el uso no existe, no hace nada.
    /// </summary>
    public async Task UpdateSelectionAsync(int useId, string selectionJson, PickAuditLog log, CancellationToken ct = default)
    {
        var use = await _dbSet.FirstOrDefaultAsync(u => u.Id == useId, ct);
        if (use is null) return;

        use.SelectionJson = selectionJson;
        await _context.PickAuditLogs.AddAsync(log, ct);
        await _context.SaveChangesAsync(ct);
    }

    public async Task DeleteByMemberAsync(int quinielaId, int memberId, CancellationToken ct = default)
    {
        var existing = await _dbSet
            .Where(u => u.QuinielaId == quinielaId && u.MemberId == memberId)
            .ToListAsync(ct);
        if (existing.Count == 0) return;

        _dbSet.RemoveRange(existing);
        await _context.SaveChangesAsync(ct);
    }

    /// <summary>Sobrescribe Points de los usos indicados en un solo SaveChanges.</summary>
    public async Task SavePointsAsync(IReadOnlyDictionary<int, int> pointsByUseId, CancellationToken ct = default)
    {
        if (pointsByUseId.Count == 0) return;

        var ids = pointsByUseId.Keys.ToArray();
        var uses = await _dbSet.Where(u => ids.Contains(u.Id)).ToListAsync(ct);
        foreach (var use in uses)
        {
            use.Points = pointsByUseId[use.Id];
        }

        await _context.SaveChangesAsync(ct);
    }

    /// <summary>Usos activos ya calificados de la quiniela en jornadas de la temporada, sin rastreo.</summary>
    public async Task<IReadOnlyList<CardPointEntry>> GetSeasonPointsAsync(int quinielaId, int seasonId, CancellationToken ct = default)
    {
        return await _dbSet.AsNoTracking()
            .Where(u => u.Active && u.QuinielaId == quinielaId
                && u.Week.SeasonId == seasonId && u.Points != null)
            .Select(u => new CardPointEntry(u.MemberId, u.Week.WeekNumber, u.Points!.Value))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Partidos activos terminados (post con ganador) antes de la fecha donde juega alguno de los equipos,
    /// del más reciente al más antiguo, máximo 60. Una sola consulta traducible a SQL.
    /// </summary>
    public async Task<IReadOnlyList<Match>> GetFinishedMatchesOfTeamsAsync(
        IReadOnlyCollection<int> teamIds, DateTime beforeUtc, CancellationToken ct = default)
    {
        var ids = teamIds.ToArray();
        if (ids.Length == 0) return Array.Empty<Match>();

        return await _context.Matches.AsNoTracking()
            .Where(m => m.Active
                && m.StatusState == "post"
                && m.WinnerAbbr != null && m.WinnerAbbr != ""
                && m.DateUtc < beforeUtc
                && (ids.Contains(m.HomeTeamId) || ids.Contains(m.AwayTeamId)))
            .Include(m => m.HomeTeam)
            .Include(m => m.AwayTeam)
            .OrderByDescending(m => m.DateUtc)
            .Take(60)
            .ToListAsync(ct);
    }
}
