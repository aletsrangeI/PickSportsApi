using Domain.Cards;
using Domain.Entities;
using FluentAssertions;
using Interface.UseCases;
using UseCases.Cards;

namespace PickSportsApi.UnitTests.UseCasesTests.Cards;

/// <summary>Azar fijo para pruebas: cada llamada se resuelve con la función dada.</summary>
internal sealed class ScriptedCardRandom : ICardRandom
{
    private readonly Func<int, int> _next;

    public ScriptedCardRandom(Func<int, int> next) => _next = next;

    public int Next(int maxExclusive) => _next(maxExclusive);
}

public class CardPackEngineTests
{
    private readonly CardPackEngine _engine = new();

    /// <summary>Tirada fija para el espacio 5 (Next(100)). El resto de llamadas devuelve 0.</summary>
    private static ScriptedCardRandom RollOf(int roll) => new(max => max == 100 ? roll : 0);

    private static CardPack OpenedPack(int id, DateTime? openedAt, params int[] numbers) => new()
    {
        Id = id,
        OpenedAt = openedAt,
        Cards = numbers.Select((n, i) => new MemberCard { CardNumber = n, Slot = i + 1 }).ToList()
    };

    [Fact]
    public void Draw_FirstThreeSlots_AreCommonsTheMemberDoesNotHave()
    {
        // Arrange: tiene las comunes 1 a 10.
        var owned = Enumerable.Range(1, 10).ToList();

        // Act
        var pack = _engine.Draw(owned, 0, RollOf(0));

        // Assert
        pack.Take(3).Should().OnlyContain(n => n > 10 && n <= 60);
        pack.Take(3).Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(57)]
    [InlineData(58)]
    [InlineData(59)]
    [InlineData(60)]
    public void Draw_NearlyCompleteAlbum_StillFillsFiveDistinctCards(int ownedCommons)
    {
        // Arrange: el miembro tiene casi todas las comunes; los espacios faltantes se completan con comunes repetidas del álbum.
        var owned = Enumerable.Range(1, ownedCommons).ToList();
        var missing = CardCatalog.BaseTotal - ownedCommons;

        // Act
        var pack = _engine.Draw(owned, 0, new ScriptedCardRandom(_ => 0));

        // Assert
        pack.Should().HaveCount(5);
        pack.Should().OnlyHaveUniqueItems();
        pack.Take(Math.Min(3, missing)).Should().OnlyContain(n => !owned.Contains(n));
        pack.Take(3).Should().OnlyContain(n => n >= 1 && n <= CardCatalog.BaseTotal);
    }

    [Fact]
    public void Draw_FourthSlot_IsAnyCommonNotAlreadyInThePack()
    {
        // Arrange: tiene las 60 comunes; el espacio 4 no tiene copias que evitar, solo repetidos del sobre.
        var owned = Enumerable.Range(1, 60).ToList();

        // Act
        var pack = _engine.Draw(owned, 0, RollOf(0));

        // Assert
        pack[3].Should().BeInRange(1, 60);
        pack.Take(3).Should().NotContain(pack[3]);
    }

    [Theory]
    [InlineData(0, CardRarity.Common)]
    [InlineData(69, CardRarity.Common)]
    [InlineData(70, CardRarity.FullArt)]
    [InlineData(87, CardRarity.FullArt)]
    [InlineData(88, CardRarity.SpecialIllustration)]
    [InlineData(95, CardRarity.SpecialIllustration)]
    [InlineData(96, CardRarity.Mega)]
    [InlineData(98, CardRarity.Mega)]
    [InlineData(99, CardRarity.Gold)]
    public void Draw_FifthSlotRarity_FollowsTheRollBoundaries(int roll, CardRarity expected)
    {
        // Act
        var pack = _engine.Draw(Array.Empty<int>(), 0, RollOf(roll));

        // Assert
        CardCatalog.Get(pack[4]).Rarity.Should().Be(expected);
    }

    [Fact]
    public void Draw_WithFourPacksSinceRare_FifthSlotStillUsesTheRoll()
    {
        // Arrange: con 4 sobres sin rara todavía no hay racha; la tirada 5 sale común.
        // Act
        var pack = _engine.Draw(Array.Empty<int>(), 4, RollOf(5));

        // Assert
        CardCatalog.Get(pack[4]).Rarity.Should().Be(CardRarity.Common);
    }

    [Fact]
    public void Draw_WithFivePacksSinceRare_FifthSlotIsRareEvenIfTheRollWouldBeCommon()
    {
        // Arrange: con racha, el espacio 5 usa 70 + Next(30). Next(100) daría 5 (común) y no debe usarse.
        var random = new ScriptedCardRandom(max => max == 30 ? 0 : 5);

        // Act
        var pack = _engine.Draw(Array.Empty<int>(), 5, random);

        // Assert
        CardCatalog.Get(pack[4]).Rarity.Should().Be(CardRarity.FullArt);
    }

    [Fact]
    public void Draw_WithFivePacksSinceRare_TopOfStreakRollIsGold()
    {
        // Act: Next(30) = 29 → tirada 99 → dorada.
        var pack = _engine.Draw(Array.Empty<int>(), 5, new ScriptedCardRandom(max => max == 30 ? 29 : 0));

        // Assert
        CardCatalog.Get(pack[4]).Rarity.Should().Be(CardRarity.Gold);
    }

    [Fact]
    public void Draw_NeverRepeatsANumberInsideOnePack()
    {
        // Arrange + Act + Assert: 500 sobres con colecciones y rachas aleatorias (semillas fijas).
        for (var seed = 1; seed <= 500; seed++)
        {
            var random = new Random(seed);
            var owned = Enumerable.Range(1, 91).Where(_ => random.Next(3) == 0).ToList();

            var pack = _engine.Draw(owned, seed % 7, new ScriptedCardRandom(m => random.Next(m)));

            pack.Should().HaveCount(5);
            pack.Should().OnlyHaveUniqueItems();
        }
    }

    [Fact]
    public void PacksSinceRare_NoPacks_IsZero()
    {
        CardPackEngine.PacksSinceRare(Array.Empty<CardPack>()).Should().Be(0);
    }

    [Fact]
    public void PacksSinceRare_IgnoresUnopenedPacks()
    {
        var t = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var packs = new[] { OpenedPack(1, t, 5), OpenedPack(2, null, 6) };

        CardPackEngine.PacksSinceRare(packs).Should().Be(1);
    }

    [Fact]
    public void PacksSinceRare_CountsNewestPacksUntilTheFirstRareOne()
    {
        // Arrange: la rara más reciente corta la racha; las comunes anteriores a ella no cuentan.
        var t = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var packs = new[]
        {
            OpenedPack(1, t, 61),
            OpenedPack(2, t.AddDays(1), 5),
            OpenedPack(3, t.AddDays(2), 6),
            OpenedPack(4, t.AddDays(3), 7)
        };

        // Act + Assert
        CardPackEngine.PacksSinceRare(packs).Should().Be(3);
    }

    [Fact]
    public void PacksSinceRare_WithSameOpenedAt_OrdersByIdDescending()
    {
        // Arrange: mismo instante; el de Id mayor es el más reciente (común), y el 1 es rara.
        var t = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var packs = new[] { OpenedPack(1, t, 61), OpenedPack(2, t, 5) };

        // Act + Assert
        CardPackEngine.PacksSinceRare(packs).Should().Be(1);
    }

    [Fact]
    public void Simulation_SeventeenPacks_WithFixedSeed_CompletesAtLeastFiftyFiveCommons()
    {
        // Arrange
        var random = new Random(2027);
        var rng = new ScriptedCardRandom(m => random.Next(m));
        var packs = new List<CardPack>();
        var owned = new HashSet<int>();

        // Act: 17 sobres, cada uno con su racha calculada sobre los anteriores.
        for (var i = 1; i <= 17; i++)
        {
            var numbers = _engine.Draw(owned, CardPackEngine.PacksSinceRare(packs), rng);
            packs.Add(new CardPack
            {
                Id = i,
                OpenedAt = new DateTime(2027, 1, i, 0, 0, 0, DateTimeKind.Utc),
                Cards = numbers.Select((n, s) => new MemberCard { CardNumber = n, Slot = s + 1 }).ToList()
            });
            owned.UnionWith(numbers);
        }

        // Assert
        owned.Count(n => n <= CardCatalog.BaseTotal).Should().BeGreaterThanOrEqualTo(55);
    }
}
