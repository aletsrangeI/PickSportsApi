using Domain.Cards;
using Domain.Entities;
using Interface.UseCases;

namespace UseCases.Cards;

/// <summary>
/// SPEC-032 §4.1: reparto de los 5 espacios de un sobre. Es puro: no usa EF ni la base de datos,
/// y el azar llega por <see cref="ICardRandom"/> para poder probar los límites exactos.
/// </summary>
public sealed class CardPackEngine
{
    public const int PackSize = 5;

    /// <summary>Con esta racha de sobres sin rara, el espacio 5 sale rara.</summary>
    public const int RareStreakLength = 5;

    private static readonly int[] CommonNumbers = Enumerable.Range(1, CardCatalog.BaseTotal).ToArray();

    /// <summary>
    /// Devuelve 5 números de carta. El índice 0 es el espacio 1.
    /// </summary>
    public IReadOnlyList<int> Draw(IReadOnlyCollection<int> ownedNumbers, int packsSinceRare, ICardRandom random)
    {
        var owned = new HashSet<int>(ownedNumbers);
        var pack = new List<int>(PackSize);

        // Espacios 1 a 3: comunes que el miembro no tiene, sin repetir entre sí.
        for (var slot = 0; slot < 3; slot++)
            pack.Add(PickCommon(pack, random, owned));

        // Espacio 4: cualquier común que no esté ya en el sobre.
        pack.Add(PickCommon(pack, random, owned: null));

        // Espacio 5: la tirada decide la rareza. Con racha, siempre es rara.
        var roll = packsSinceRare >= RareStreakLength
            ? 70 + random.Next(30)
            : random.Next(100);
        var rarity = RarityForRoll(roll);

        pack.Add(rarity == CardRarity.Common
            ? PickCommon(pack, random, owned: null)
            : PickRare(rarity, random));

        return pack;
    }

    /// <summary>
    /// Sobres abiertos consecutivos más recientes (por OpenedAt y luego Id) sin ninguna carta de número mayor que 60.
    /// Los sobres sin abrir no cuentan.
    /// </summary>
    public static int PacksSinceRare(IEnumerable<CardPack> openedPacks)
    {
        var count = 0;
        var recent = openedPacks
            .Where(p => p.OpenedAt != null)
            .OrderByDescending(p => p.OpenedAt)
            .ThenByDescending(p => p.Id);

        foreach (var pack in recent)
        {
            if (pack.Cards.Any(c => c.CardNumber > CardCatalog.BaseTotal)) break;
            count++;
        }

        return count;
    }

    /// <summary>Rareza según la tirada de 0 a 99: 0–69 común, 70–87 arte completo, 88–95 ilustración especial, 96–98 mega, 99 dorada.</summary>
    private static CardRarity RarityForRoll(int roll) => roll switch
    {
        < 70 => CardRarity.Common,
        < 88 => CardRarity.FullArt,
        < 96 => CardRarity.SpecialIllustration,
        < 99 => CardRarity.Mega,
        _ => CardRarity.Gold
    };

    /// <summary>
    /// Elige un común que no esté en el sobre. Si se pasa <paramref name="owned"/>, prefiere los que el miembro no tiene;
    /// solo si no queda ninguno, completa con cualquier común del sobre que no esté repetido.
    /// </summary>
    private static int PickCommon(IReadOnlyList<int> pack, ICardRandom random, ISet<int>? owned)
    {
        var candidates = CommonNumbers
            .Where(n => !pack.Contains(n) && (owned == null || !owned.Contains(n)))
            .ToList();

        if (candidates.Count == 0)
            candidates = CommonNumbers.Where(n => !pack.Contains(n)).ToList();

        return candidates[random.Next(candidates.Count)];
    }

    private static int PickRare(CardRarity rarity, ICardRandom random)
    {
        var cards = CardCatalog.All.Where(c => c.Rarity == rarity).ToList();
        return cards[random.Next(cards.Count)].Number;
    }
}
