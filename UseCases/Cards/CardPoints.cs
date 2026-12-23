using Domain.Entities;
using Interface.Persistence;

namespace UseCases.Cards;

/// <summary>
/// SPEC-032, entrega 2: lectura de los usos de cartas y sus puntos para las tablas, el boletín, WhatsApp y los campeones.
/// Tolera un repositorio de cartas ausente (null) y resultados null: en ese caso no hay puntos.
/// </summary>
public static class CardPoints
{
    /// <summary>Usos activos de la jornada con su MemberCard y Member.</summary>
    public static async Task<IReadOnlyList<CardUse>> LoadWeekUsesAsync(IUnitOfWork unitOfWork, int quinielaId, int weekId)
    {
        var repository = unitOfWork?.CardUses;
        if (repository == null) return Array.Empty<CardUse>();

        var uses = await repository.GetWeekUsesAsync(quinielaId, weekId);
        return uses ?? Array.Empty<CardUse>();
    }

    /// <summary>Puntos de cartas ya calificados de la temporada (todas sus jornadas).</summary>
    public static async Task<IReadOnlyList<CardPointEntry>> LoadSeasonAsync(IUnitOfWork unitOfWork, int quinielaId, int seasonId)
    {
        var repository = unitOfWork?.CardUses;
        if (repository == null) return Array.Empty<CardPointEntry>();

        var entries = await repository.GetSeasonPointsAsync(quinielaId, seasonId);
        return entries ?? Array.Empty<CardPointEntry>();
    }

    /// <summary>Puntos de cartas por miembro solo de la jornada indicada. Los miembros sin entradas no aparecen.</summary>
    public static Dictionary<int, int> ForWeek(IEnumerable<CardPointEntry>? entries, int weekNumber)
    {
        return (entries ?? Enumerable.Empty<CardPointEntry>())
            .Where(e => e.WeekNumber == weekNumber)
            .GroupBy(e => e.MemberId)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Points));
    }

    /// <summary>Suma por miembro de los puntos calculados de sus usos (scores por Id de uso).</summary>
    public static Dictionary<int, int> ByMember(IEnumerable<CardUse>? uses, IReadOnlyDictionary<int, int> scoresByUseId)
    {
        return (uses ?? Enumerable.Empty<CardUse>())
            .GroupBy(u => u.MemberId)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(u => scoresByUseId.TryGetValue(u.Id, out var points) ? points : 0));
    }
}
