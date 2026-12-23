using Domain.Entities;

namespace Interface.Persistence;

/// <summary>Puntos de cartas ya calificados de un miembro en una jornada.</summary>
public sealed record CardPointEntry(int MemberId, int WeekNumber, int Points);

/// <summary>SPEC-032, entrega 2: usos de cartas.</summary>
public interface ICardUseRepository : IGenericRepository<CardUse>
{
    /// <summary>Usos activos del miembro en la quiniela, sin rastreo, con MemberCard.</summary>
    Task<IReadOnlyList<CardUse>> GetMemberUsesAsync(int quinielaId, int memberId, CancellationToken ct = default);

    /// <summary>Usos activos de la jornada, sin rastreo, con MemberCard y Member.User.</summary>
    Task<IReadOnlyList<CardUse>> GetWeekUsesAsync(int quinielaId, int weekId, CancellationToken ct = default);

    /// <summary>
    /// Inserta el uso y su bitácora en un solo SaveChanges. Devuelve false, sin lanzar y sin dejar entidades
    /// rastreadas, si un índice único lo rechaza (la copia ya se usó o el miembro ya usó carta en la jornada).
    /// </summary>
    Task<bool> TryAddAsync(CardUse use, IReadOnlyList<PickAuditLog> logs, CancellationToken ct = default);

    /// <summary>SPEC-036: borra físicamente los usos del integrante en la quiniela y guarda. Sus copias y sobres se conservan.</summary>
    Task DeleteByMemberAsync(int quinielaId, int memberId, CancellationToken ct = default);

    /// <summary>Cambia SelectionJson de un uso y guarda la bitácora en un solo SaveChanges.</summary>
    Task UpdateSelectionAsync(int useId, string selectionJson, PickAuditLog log, CancellationToken ct = default);

    /// <summary>Sobrescribe Points de los usos indicados (clave = Id del uso).</summary>
    Task SavePointsAsync(IReadOnlyDictionary<int, int> pointsByUseId, CancellationToken ct = default);

    /// <summary>Usos activos con Points distinto de null en jornadas de la temporada.</summary>
    Task<IReadOnlyList<CardPointEntry>> GetSeasonPointsAsync(int quinielaId, int seasonId, CancellationToken ct = default);

    /// <summary>
    /// Partidos activos terminados ("post" con WinnerAbbr) antes de la fecha donde juega alguno de los equipos,
    /// con HomeTeam y AwayTeam, del más reciente al más antiguo, máximo 60. Sin rastreo.
    /// </summary>
    Task<IReadOnlyList<Match>> GetFinishedMatchesOfTeamsAsync(IReadOnlyCollection<int> teamIds, DateTime beforeUtc, CancellationToken ct = default);
}