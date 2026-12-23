using Domain.Common;
using Domain.Enums;

namespace Domain.Entities;

public class Quiniela : BaseAuditableEntity
{
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public QuinielaType QuinielaType { get; set; } = QuinielaType.Sports;
    public int? LeagueId { get; set; }
    public int OwnerId { get; set; }
    public string InviteCode { get; set; } = null!;
    public decimal EntryFee { get; set; } = 0.00m;
    public decimal FirstPlacePct { get; set; } = 70.00m;
    public decimal SecondPlacePct { get; set; } = 20.00m;
    public decimal ThirdPlacePct { get; set; } = 10.00m;
    public bool IsActive { get; set; } = true;

    /// <summary>Temporada a la que pertenece la quiniela (SPEC-020). Null = sin temporada asignada (Eventos Personalizados o liga sin temporadas).</summary>
    public int? SeasonId { get; set; }

    /// <summary>Fecha en que la quiniela se archivó al abrir la siguiente temporada (SPEC-020). Null = no archivada por temporada; con IsActive=false significa "oculta".</summary>
    public DateTime? ArchivedAt { get; set; }

    /// <summary>SPEC-013: activa trofeos, rachas y duelos en esta quiniela. Apagado por defecto (no altera quinielas existentes).</summary>
    public bool GamificationEnabled { get; set; }

    /// <summary>SPEC-032: activa sobres y álbum de cartas. Apagado por defecto; solo Liga MX.</summary>
    public bool CardsEnabled { get; set; }

    public League? League { get; set; }
    public Season? Season { get; set; }
    public User Owner { get; set; } = null!;
    public ICollection<QuinielaMember> Members { get; set; } = new List<QuinielaMember>();
    public ICollection<Pick> Picks { get; set; } = new List<Pick>();
    public ICollection<WeeklyAward> WeeklyAwards { get; set; } = new List<WeeklyAward>();
    public ICollection<WeeklyBulletin> WeeklyBulletins { get; set; } = new List<WeeklyBulletin>();
    public ICollection<PickAuditLog> AuditLogs { get; set; } = new List<PickAuditLog>();
    public ICollection<EventGroup> EventGroups { get; set; } = new List<EventGroup>();
}