using Domain.Entities;

namespace Interface.Persistence;

public sealed record CardImageInfo(int CardNumber, string? Author, string? License, string? SourceUrl);
public sealed record CardImageContent(string ContentType, byte[] Data);

/// <summary>SPEC-032: sobres, copias e imágenes de las cartas coleccionables.</summary>
public interface ICardRepository : IGenericRepository<CardPack>
{
    /// <summary>
    /// Jornadas de la temporada, bloqueadas o calificadas (LOCKED o SCORED) y con WeekNumber menor o igual a
    /// maxWeekNumber, donde el miembro tiene pick manual (IsAutoFilled = false) en todos los partidos activos
    /// (al menos uno) y todavía no tiene sobre WEEK. El partido reservado con «comodin» cuenta como llenado. Ordenadas por WeekNumber.
    /// </summary>
    Task<IReadOnlyList<int>> GetWeekIdsEarningPackAsync(int quinielaId, int memberId, int seasonId, int maxWeekNumber, CancellationToken ct = default);

    /// <summary>
    /// Jornadas SCORED de la temporada donde el miembro usó «mvp», tiene el galardón MVP y aún no tiene sobre MVP.
    /// </summary>
    Task<IReadOnlyList<int>> GetWeekIdsEarningMvpPackAsync(int quinielaId, int memberId, int seasonId, CancellationToken ct = default);

    /// <summary>
    /// Inserta un sobre. Devuelve false, sin lanzar y sin dejar la entidad rastreada, si otra petición ya lo creó
    /// (índice único QuinielaId, MemberId, WeekId, Kind).
    /// </summary>
    Task<bool> TryAddPackAsync(CardPack pack, CancellationToken ct = default);

    /// <summary>Sobres del miembro con su jornada y sus cartas, sin rastreo, ordenados por WeekNumber.</summary>
    Task<IReadOnlyList<CardPack>> GetMemberPacksAsync(int quinielaId, int memberId, CancellationToken ct = default);

    /// <summary>Todas las copias activas de la quiniela, sin rastreo.</summary>
    Task<IReadOnlyList<MemberCard>> GetQuinielaCardsAsync(int quinielaId, CancellationToken ct = default);

    /// <summary>
    /// Guarda en un solo SaveChanges la apertura (OpenedAt) y las cartas. Devuelve false, sin lanzar y sin dejar
    /// entidades rastreadas, si el sobre ya estaba abierto o si otra petición lo abrió antes (índice único CardPackId, Slot).
    /// </summary>
    Task<bool> TryOpenPackAsync(int packId, DateTime openedAtUtc, IReadOnlyList<MemberCard> cards, CancellationToken ct = default);

    /// <summary>Datos de las imágenes disponibles, sin cargar los bytes.</summary>
    Task<IReadOnlyList<CardImageInfo>> GetImageInfosAsync(CancellationToken ct = default);

    /// <summary>Bytes de la imagen (o su miniatura); null si ese número no tiene imagen propia.</summary>
    Task<CardImageContent?> GetImageAsync(int cardNumber, bool thumbnail, CancellationToken ct = default);
}