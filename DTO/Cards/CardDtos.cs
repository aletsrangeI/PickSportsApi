namespace DTO.Cards;

public class CardAlbumDto
{
    /// <summary>La quiniela puede usar cartas: deportiva, Liga MX y con temporada.</summary>
    public bool IsEligible { get; set; }
    public bool CardsEnabled { get; set; }
    /// <summary>El usuario puede encender o apagar las cartas.</summary>
    public bool CanManage { get; set; }
    public string SetCode { get; set; } = null!;
    public string SetName { get; set; } = null!;
    public int BaseTotal { get; set; }
    public int BaseOwned { get; set; }
    public int RareTotal { get; set; }
    public int RareOwned { get; set; }
    public List<CardPackDto> Packs { get; set; } = new();
    public List<CardDto> Cards { get; set; } = new();
    public List<CardCollectorDto> Collectors { get; set; } = new();
}

public class CardPackDto
{
    public int Id { get; set; }
    public int WeekId { get; set; }
    public string WeekName { get; set; } = null!;
    public DateTime? OpenedAt { get; set; }
}

public class CardDto
{
    public int Number { get; set; }
    public int BaseNumber { get; set; }
    public string Name { get; set; } = null!;
    /// <summary>COMMON, FULL_ART, SPECIAL_ILLUSTRATION, MEGA o GOLD.</summary>
    public string Rarity { get; set; } = null!;
    public string EffectKey { get; set; } = null!;
    public string EffectName { get; set; } = null!;
    public string EffectText { get; set; } = null!;
    public string Flavor { get; set; } = null!;
    public string? Shout { get; set; }
    /// <summary>Copias del usuario.</summary>
    public int Copies { get; set; }
    /// <summary>Copias del usuario que ya usó.</summary>
    public int UsedCopies { get; set; }
    public bool HasImage { get; set; }
    public string? ImageCredit { get; set; }
    /// <summary>Solo en cartas comunes: otros miembros con una versión más rara que la mejor del usuario.</summary>
    public List<CardHolderDto> RarerHolders { get; set; } = new();
}

public class CardHolderDto
{
    public string Alias { get; set; } = null!;
    public string? AvatarUrl { get; set; }
    public string Rarity { get; set; } = null!;
}

public class CardCollectorDto
{
    public int MemberId { get; set; }
    public string Alias { get; set; } = null!;
    public string? AvatarUrl { get; set; }
    public int BaseOwned { get; set; }
    public int RareOwned { get; set; }
    public bool IsCurrentUser { get; set; }
}

public class OpenedPackDto
{
    public int PackId { get; set; }
    public string WeekName { get; set; } = null!;
    public List<OpenedCardDto> Cards { get; set; } = new();
}

public class OpenedCardDto
{
    public int Slot { get; set; }
    public bool IsNew { get; set; }
    public CardDto Card { get; set; } = null!;
}

public class SetCardsEnabledDto
{
    public bool Enabled { get; set; }
}

public record CardImageDto(string ContentType, byte[] Data);