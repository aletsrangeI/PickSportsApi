using Domain.Cards;
using FluentAssertions;

namespace PickSportsApi.UnitTests.UseCasesTests.Cards;

public class CardCatalogTests
{
    [Fact]
    public void Commons_AreSixtyCardsNumberedOneToSixty()
    {
        // Arrange + Act
        var commons = CardCatalog.All.Where(c => c.Rarity == CardRarity.Common).ToList();

        // Assert
        commons.Select(c => c.Number).Should().Equal(Enumerable.Range(1, 60).ToArray());
        commons.Should().OnlyContain(c => c.BaseNumber == c.Number);
    }

    [Fact]
    public void Set_HasNinetyOneCardsWithTheExpectedRarityCounts()
    {
        CardCatalog.All.Should().HaveCount(91);
        CardCatalog.All.Select(c => c.Number).Should().Equal(Enumerable.Range(1, 91).ToArray());
        CardCatalog.All.Count(c => c.Rarity == CardRarity.FullArt).Should().Be(16);
        CardCatalog.All.Count(c => c.Rarity == CardRarity.SpecialIllustration).Should().Be(8);
        CardCatalog.All.Count(c => c.Rarity == CardRarity.Mega).Should().Be(4);
        CardCatalog.All.Count(c => c.Rarity == CardRarity.Gold).Should().Be(3);
    }

    [Fact]
    public void RareCards_PointToACommonAndShareItsNameAndEffect()
    {
        foreach (var rare in CardCatalog.All.Where(c => c.Rarity != CardRarity.Common))
        {
            var common = CardCatalog.Get(rare.BaseNumber);

            rare.BaseNumber.Should().BeInRange(1, CardCatalog.BaseTotal);
            rare.Name.Should().Be(common.Name);
            rare.EffectKey.Should().Be(common.EffectKey);
        }
    }

    [Fact]
    public void Effects_AreTwentySixUniqueKeysAndEveryOneIsUsed()
    {
        // Arrange
        var keys = CardCatalog.Effects.Select(e => e.Key).ToList();

        // Assert
        CardCatalog.Effects.Should().HaveCount(26);
        keys.Should().OnlyHaveUniqueItems();
        CardCatalog.All.Select(c => c.EffectKey).Distinct().Should().BeEquivalentTo(keys);
        CardCatalog.All.Should().OnlyContain(c => keys.Contains(c.EffectKey));
    }

    [Fact]
    public void AllNamesFlavorsAndEffectTextsAreFilled()
    {
        CardCatalog.All.Should().OnlyContain(c => !string.IsNullOrWhiteSpace(c.Name) && !string.IsNullOrWhiteSpace(c.Flavor));
        CardCatalog.Effects.Should().OnlyContain(e => !string.IsNullOrWhiteSpace(e.Name) && !string.IsNullOrWhiteSpace(e.Text));
    }

    [Fact]
    public void OnlyMegaCardsHaveAShout()
    {
        var shouts = CardCatalog.All.Where(c => c.Shout != null).ToList();

        shouts.Should().HaveCount(4);
        shouts.Should().OnlyContain(c => c.Rarity == CardRarity.Mega);
    }

    [Fact]
    public void Exists_IsTrueOnlyForSetNumbers()
    {
        CardCatalog.Exists(0).Should().BeFalse();
        CardCatalog.Exists(1).Should().BeTrue();
        CardCatalog.Exists(91).Should().BeTrue();
        CardCatalog.Exists(92).Should().BeFalse();
    }

    [Theory]
    [InlineData(CardRarity.Common, "COMMON")]
    [InlineData(CardRarity.FullArt, "FULL_ART")]
    [InlineData(CardRarity.SpecialIllustration, "SPECIAL_ILLUSTRATION")]
    [InlineData(CardRarity.Mega, "MEGA")]
    [InlineData(CardRarity.Gold, "GOLD")]
    public void RarityCode_UsesTheApiCodes(CardRarity rarity, string code)
    {
        CardCatalog.RarityCode(rarity).Should().Be(code);
    }
}
