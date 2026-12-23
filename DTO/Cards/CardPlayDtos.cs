namespace DTO.Cards;

public class CardPlayStateDto
{
    public int WeekId { get; set; }
    public string WeekName { get; set; } = string.Empty;
    /// <summary>BEFORE (antes del primer partido), DURING (jornada cerrada en curso) o CLOSED.</summary>
    public string Phase { get; set; } = "CLOSED";
    /// <summary>Puntos de distancia con el líder; null si aún no hay jornadas calificadas.</summary>
    public int? Gap { get; set; }
    public int MinGap { get; set; }
    public string? LeaderAlias { get; set; }
    /// <summary>El usuario cumple las condiciones generales para jugar una carta ahora.</summary>
    public bool CanPlay { get; set; }
    /// <summary>Motivo cuando CanPlay es falso.</summary>
    public string? Reason { get; set; }
    public CardUseDto? MyUse { get; set; }
    public List<CardPlayMatchDto> Matches { get; set; } = new();
    /// <summary>Solo efectos de los que el usuario tiene copias sin usar.</summary>
    public List<PlayableEffectDto> Effects { get; set; } = new();
    /// <summary>Cartas de otros miembros ya visibles en la jornada.</summary>
    public List<CardUseDto> OtherUses { get; set; } = new();
}

public class CardPlayMatchDto
{
    public int MatchId { get; set; }
    public string HomeAbbr { get; set; } = string.Empty;
    public string HomeName { get; set; } = string.Empty;
    public string AwayAbbr { get; set; } = string.Empty;
    public string AwayName { get; set; } = string.Empty;
    public DateTime DateUtc { get; set; }
    public string? MyPick { get; set; }
    /// <summary>Todavía se puede elegir: no ha empezado ni está pospuesto.</summary>
    public bool IsOpen { get; set; }
    /// <summary>Lo acepta «Refuerzo de invierno».</summary>
    public bool IsSunday { get; set; }
}

public class PlayableEffectDto
{
    public string EffectKey { get; set; } = string.Empty;
    public string EffectName { get; set; } = string.Empty;
    public string EffectText { get; set; } = string.Empty;
    public int MinMatches { get; set; }
    public int MaxMatches { get; set; }
    /// <summary>NONE, OUTCOME o TEAM.</summary>
    public string PickMode { get; set; } = "NONE";
    public int UsesLeft { get; set; }
    public bool CanUse { get; set; }
    /// <summary>Motivo cuando CanUse es falso.</summary>
    public string? Reason { get; set; }
    public List<PlayableCardDto> Cards { get; set; } = new();
}

public class PlayableCardDto
{
    public int Number { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public int AvailableCopies { get; set; }
}

public class CardUseDto
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public string Alias { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public int CardNumber { get; set; }
    public string CardName { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public string EffectKey { get; set; } = string.Empty;
    public string EffectName { get; set; } = string.Empty;
    /// <summary>Null = la jornada no se ha calificado.</summary>
    public int? Points { get; set; }
    public List<CardUseItemDto> Items { get; set; } = new();
    /// <summary>Lo revelado por un efecto de información. Solo llega a quien usó la carta.</summary>
    public List<string> Info { get; set; } = new();
    /// <summary>«Lesionado en el calentamiento» con el partido abierto: aún se puede elegir o cambiar.</summary>
    public bool CanChoosePick { get; set; }
}

public class CardUseItemDto
{
    public int MatchId { get; set; }
    public string HomeAbbr { get; set; } = string.Empty;
    public string AwayAbbr { get; set; } = string.Empty;
    /// <summary>Pick guardado en la quiniela, que no cambia.</summary>
    public string? OriginalPick { get; set; }
    /// <summary>Resultado elegido con la carta.</summary>
    public string? CardPick { get; set; }
}

public class UseCardRequestDto
{
    public int WeekId { get; set; }
    public int CardNumber { get; set; }
    public List<UseCardItemDto> Items { get; set; } = new();
}

public class UseCardItemDto
{
    public int MatchId { get; set; }
    public string? PickAbbr { get; set; }
}

public class ChooseReservedPickDto
{
    public string PickAbbr { get; set; } = string.Empty;
}