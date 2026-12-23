using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class CardRepository : GenericRepository<CardPack>, ICardRepository
{
    public CardRepository(ApplicationDbContext context) : base(context) { }

    /// <summary>
    /// Una sola consulta traducible a SQL: jornadas LOCKED o SCORED de la temporada, hasta maxWeekNumber, con al
    /// menos un partido activo, donde cada partido activo tiene pick manual del miembro o una carta «comodin»
    /// activa sobre ese partido, y aún no hay sobre WEEK.
    /// </summary>
    public async Task<IReadOnlyList<int>> GetWeekIdsEarningPackAsync(
        int quinielaId, int memberId, int seasonId, int maxWeekNumber, CancellationToken ct = default)
    {
        return await _context.Weeks.AsNoTracking()
            .Where(w => w.Active
                && w.SeasonId == seasonId
                && (w.Status == "LOCKED" || w.Status == "SCORED")
                && w.WeekNumber <= maxWeekNumber
                && w.Matches.Any(m => m.Active)
                && !w.Matches.Any(m => m.Active
                    && !m.Picks.Any(p => p.QuinielaId == quinielaId && p.MemberId == memberId && !p.IsAutoFilled)
                    && !_context.CardUses.Any(u => u.Active
                        && u.QuinielaId == quinielaId && u.MemberId == memberId
                        && u.EffectKey == "comodin" && u.MatchId == m.Id))
                && !_dbSet.Any(c => c.QuinielaId == quinielaId && c.MemberId == memberId && c.WeekId == w.Id
                    && c.Kind == CardPack.KindWeek))
            .OrderBy(w => w.WeekNumber)
            .Select(w => w.Id)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Jornadas SCORED de la temporada donde el miembro tiene una carta «mvp» activa y el galardón MVP de la
    /// quiniela, y aún no tiene sobre MVP. Por WeekNumber.
    /// </summary>
    public async Task<IReadOnlyList<int>> GetWeekIdsEarningMvpPackAsync(
        int quinielaId, int memberId, int seasonId, CancellationToken ct = default)
    {
        return await _context.Weeks.AsNoTracking()
            .Where(w => w.Active
                && w.SeasonId == seasonId
                && w.Status == "SCORED"
                && _context.CardUses.Any(u => u.Active
                    && u.QuinielaId == quinielaId && u.MemberId == memberId
                    && u.WeekId == w.Id && u.EffectKey == "mvp")
                && w.WeeklyAwards.Any(a => a.AwardType == "MVP"
                    && a.QuinielaId == quinielaId && a.MemberId == memberId)
                && !_dbSet.Any(c => c.QuinielaId == quinielaId && c.MemberId == memberId && c.WeekId == w.Id
                    && c.Kind == CardPack.KindMvp))
            .OrderBy(w => w.WeekNumber)
            .Select(w => w.Id)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Inserta el sobre. Si el índice único (QuinielaId, MemberId, WeekId) rechaza la inserción, la entidad se
    /// desvincula del rastreador para que un SaveChanges posterior no la reintente.
    /// </summary>
    public async Task<bool> TryAddPackAsync(CardPack pack, CancellationToken ct = default)
    {
        try
        {
            await _dbSet.AddAsync(pack, ct);
            return await _context.SaveChangesAsync(ct) > 0;
        }
        catch (DbUpdateException)
        {
            _context.Entry(pack).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<IReadOnlyList<CardPack>> GetMemberPacksAsync(int quinielaId, int memberId, CancellationToken ct = default)
    {
        return await _dbSet.AsNoTracking()
            .Where(p => p.QuinielaId == quinielaId && p.MemberId == memberId)
            .Include(p => p.Week)
            .Include(p => p.Cards.OrderBy(c => c.Slot))
            .OrderByDescending(p => p.Week.WeekNumber)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<MemberCard>> GetQuinielaCardsAsync(int quinielaId, CancellationToken ct = default)
    {
        return await _context.MemberCards.AsNoTracking()
            .Where(c => c.QuinielaId == quinielaId && c.Active)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Marca el sobre como abierto y guarda sus cartas en un solo SaveChanges. Si el sobre ya estaba abierto o el
    /// índice único (CardPackId, Slot) rechaza la escritura, todo queda sin rastrear y se devuelve false.
    /// </summary>
    public async Task<bool> TryOpenPackAsync(
        int packId, DateTime openedAtUtc, IReadOnlyList<MemberCard> cards, CancellationToken ct = default)
    {
        var pack = await _dbSet.FirstOrDefaultAsync(p => p.Id == packId, ct);
        if (pack is null || pack.OpenedAt.HasValue)
        {
            if (pack is not null) _context.Entry(pack).State = EntityState.Detached;
            return false;
        }

        try
        {
            pack.OpenedAt = openedAtUtc;
            foreach (var card in cards)
            {
                card.CardPackId = packId;
            }

            await _context.MemberCards.AddRangeAsync(cards, ct);
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            _context.Entry(pack).State = EntityState.Detached;
            foreach (var card in cards)
            {
                _context.Entry(card).State = EntityState.Detached;
            }

            return false;
        }
    }

    /// <summary>Solo número y datos de crédito; los bytes no se cargan.</summary>
    public async Task<IReadOnlyList<CardImageInfo>> GetImageInfosAsync(CancellationToken ct = default)
    {
        return await _context.CardImages.AsNoTracking()
            .OrderBy(i => i.CardNumber)
            .Select(i => new CardImageInfo(i.CardNumber, i.Author, i.License, i.SourceUrl))
            .ToListAsync(ct);
    }

    /// <summary>Proyecta solo la columna pedida (imagen completa o miniatura).</summary>
    public async Task<CardImageContent?> GetImageAsync(int cardNumber, bool thumbnail, CancellationToken ct = default)
    {
        if (thumbnail)
        {
            return await _context.CardImages.AsNoTracking()
                .Where(i => i.CardNumber == cardNumber)
                .Select(i => new CardImageContent(i.ContentType, i.ThumbData))
                .FirstOrDefaultAsync(ct);
        }

        return await _context.CardImages.AsNoTracking()
            .Where(i => i.CardNumber == cardNumber)
            .Select(i => new CardImageContent(i.ContentType, i.Data))
            .FirstOrDefaultAsync(ct);
    }
}
