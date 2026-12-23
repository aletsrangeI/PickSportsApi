using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class QuinielaMemberRepository : GenericRepository<QuinielaMember>, IQuinielaMemberRepository
{
    public QuinielaMemberRepository(ApplicationDbContext context) : base(context) { }

    public async Task<QuinielaMember?> GetMembershipAsync(int quinielaId, int userId)
    {
        return await _dbSet.AsNoTracking()
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.QuinielaId == quinielaId && m.UserId == userId && m.Active);
    }

    public async Task<IEnumerable<QuinielaMember>> GetMembersAsync(int quinielaId)
    {
        return await _dbSet.AsNoTracking()
            .Include(m => m.User)
            .Where(m => m.QuinielaId == quinielaId && m.Active)
            .OrderByDescending(m => m.TotalHits)
            .ThenByDescending(m => m.TotalUpsets)
            .ThenBy(m => m.TotalHumillaciones)
            .ToListAsync();
    }

    public async Task<QuinielaMember?> GetInactiveMembershipAsync(int quinielaId, int userId)
    {
        // Rastreada: el llamador la reactiva con UpdateAsync.
        return await _dbSet
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.QuinielaId == quinielaId && m.UserId == userId && !m.Active);
    }

    public async Task TransferHistoryAsync(int fromMemberId, int toMemberId)
    {
        // Índice único de picks: si el destino ya tiene el partido, gana el suyo y el del origen no se mueve.
        var targetMatchIds = (await _context.Picks
            .Where(p => p.MemberId == toMemberId)
            .Select(p => p.MatchId)
            .ToListAsync()).ToHashSet();

        var picks = await _context.Picks.Where(p => p.MemberId == fromMemberId).ToListAsync();
        foreach (var pick in picks.Where(p => !targetMatchIds.Contains(p.MatchId)))
        {
            pick.MemberId = toMemberId;
        }

        var awards = await _context.WeeklyAwards.Where(a => a.MemberId == fromMemberId).ToListAsync();
        foreach (var award in awards)
        {
            award.MemberId = toMemberId;
        }

        var fixtures = await _context.DuelFixtures
            .Where(f => f.HomeMemberId == fromMemberId || f.AwayMemberId == fromMemberId)
            .ToListAsync();
        foreach (var fixture in fixtures)
        {
            if (fixture.HomeMemberId == fromMemberId) fixture.HomeMemberId = toMemberId;
            if (fixture.AwayMemberId == fromMemberId) fixture.AwayMemberId = toMemberId;
        }

        await _context.SaveChangesAsync();
    }

    public async Task<IEnumerable<QuinielaMember>> GetByUserIdAsync(int userId)
    {
        return await _dbSet
            .Include(m => m.Quiniela)
            .Include(m => m.User)
            .Where(m => m.UserId == userId && m.Active)
            .ToListAsync();
    }
}
