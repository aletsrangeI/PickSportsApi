using Domain.Common;

namespace Domain.Entities;

public class LiguillaNode : BaseAuditableEntity
{
    public int SeasonId { get; set; }
    public string Round { get; set; } = string.Empty; // "QF", "SF", "FINAL"
    public int NodeNumber { get; set; } // 1..4 QF, 5..6 SF, 7 FINAL

    public int? TeamAId { get; set; }
    public int? TeamBId { get; set; }
    public Team? TeamA { get; set; }
    public Team? TeamB { get; set; }

    /// <summary>Id del cruce en ESPN (SPEC-027); permite resolver el nodo sin intervencion del admin.</summary>
    public string? EspnEventGroupKey { get; set; }
    /// <summary>"east"/"west" (NHL) o "afc"/"nfc" (NFL); null si la liga no divide por conferencia.</summary>
    public string? Conference { get; set; }

    /// <summary>SPEC-028 Fase 2: etiqueta visible del nodo ("Semifinal superior"); null en formatos fijos.</summary>
    public string? Label { get; set; }
    /// <summary>SPEC-028 Fase 2: aristas entrantes como JSON <c>[{"from":123,"kind":"winner"}]</c> (id de partido del proveedor); null en formatos fijos.</summary>
    public string? IncomingEdgesJson { get; set; }

    public int? SeedA { get; set; }
    public int? SeedB { get; set; }

    public int? WinnerTeamId { get; set; }
    public Team? WinnerTeam { get; set; }

    public bool IsResolved { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    public DateTime? KickoffUtc { get; set; }

    public Season Season { get; set; } = null!;
}
