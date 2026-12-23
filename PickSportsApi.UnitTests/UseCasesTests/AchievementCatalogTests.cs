using Domain.Gamification;
using FluentAssertions;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-025: invariantes del catalogo de trofeos por niveles.</summary>
public class AchievementCatalogTests
{
    [Fact]
    public void Catalogo_TieneTreintaYCuatroTrofeos()
    {
        AchievementCatalog.All.Should().HaveCount(34);
    }

    [Fact]
    public void Codigos_SonUnicos()
    {
        AchievementCatalog.All.Select(a => a.Code).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Codigos_TienenCuarentaCaracteresOMenos()
    {
        AchievementCatalog.All.Should().OnlyContain(a => a.Code.Length <= 40);
    }

    [Fact]
    public void HayOchoFamilias_ConLasClavesEsperadas()
    {
        AchievementCatalog.Families.Should().HaveCount(8);
        AchievementCatalog.Families.Select(f => f.Key).Should().BeEquivalentTo(new[]
        {
            AchievementCatalog.RachaDeFuego, AchievementCatalog.CazadorDeSorpresas, AchievementCatalog.Punteria,
            AchievementCatalog.SoloYoLoVi, AchievementCatalog.ReyDeLaJornada, AchievementCatalog.EnElPodio,
            AchievementCatalog.JornadaGrande, AchievementCatalog.Constancia
        });
    }

    [Fact]
    public void Umbrales_SonEstrictamenteCrecientesPorFamilia()
    {
        foreach (var familia in AchievementCatalog.Families)
        {
            var umbrales = AchievementCatalog.LevelsOf(familia.Key).Select(a => a.Target!.Value).ToList();

            umbrales.Should().NotBeEmpty(because: familia.Key);
            umbrales.Distinct().Count().Should().Be(umbrales.Count, because: familia.Key);
            umbrales.Should().BeInAscendingOrder(because: familia.Key);
        }
    }

    [Fact]
    public void BroncesYPlatas_NoTienenTitulo()
    {
        AchievementCatalog.All
            .Where(a => a.Tier is AchievementCatalog.Bronze or AchievementCatalog.Silver)
            .Should().OnlyContain(a => a.TitleName == null);
    }

    [Fact]
    public void OrosYPlatinos_TienenTituloUnico()
    {
        var conTitulo = AchievementCatalog.All
            .Where(a => a.Tier is AchievementCatalog.Gold or AchievementCatalog.Platinum)
            .ToList();

        conTitulo.Should().OnlyContain(a => !string.IsNullOrWhiteSpace(a.TitleName));
        conTitulo.Select(a => a.TitleName).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Niveles_TienenLaCantidadEsperadaPorMetal()
    {
        AchievementCatalog.All.Count(a => a.Tier == AchievementCatalog.Bronze).Should().Be(8);
        AchievementCatalog.All.Count(a => a.Tier == AchievementCatalog.Silver).Should().Be(8);
        AchievementCatalog.All.Count(a => a.Tier == AchievementCatalog.Gold).Should().Be(8);
        AchievementCatalog.All.Count(a => a.Tier == AchievementCatalog.Platinum).Should().Be(10);
    }

    [Fact]
    public void CollectorRequirements_SonDieciseis()
    {
        AchievementCatalog.CollectorRequirements.Should().HaveCount(16);
        AchievementCatalog.CollectorRequirements.Should().OnlyContain(a => a.Tier == AchievementCatalog.Bronze || a.Tier == AchievementCatalog.Silver);
    }

    [Fact]
    public void Gamerscore_PlatinoDeFamiliaVale150()
    {
        AchievementCatalog.All
            .Where(a => a.Family != null && a.Tier == AchievementCatalog.Platinum)
            .Should().NotBeEmpty()
            .And.OnlyContain(a => a.Gamerscore == 150);
    }

    [Fact]
    public void Gamerscore_Coleccionista_Vale150()
    {
        AchievementCatalog.Find(AchievementCatalog.Coleccionista)!.Gamerscore.Should().Be(150);
    }

    [Fact]
    public void Gamerscore_CampeonDeQuiniela_Vale200()
    {
        AchievementCatalog.Find(AchievementCatalog.CampeonDeQuiniela)!.Gamerscore.Should().Be(200);
    }

    [Fact]
    public void Gamerscore_CampeonDeDuelos_Vale200()
    {
        AchievementCatalog.Find(AchievementCatalog.CampeonDeDuelos)!.Gamerscore.Should().Be(200);
    }

    [Fact]
    public void NingunTexto_MencionaColiseoNiGladiador()
    {
        var textos = AchievementCatalog.All
            .SelectMany(a => new[] { a.Code, a.Name, a.Description, a.TitleName ?? string.Empty })
            .Concat(AchievementCatalog.Families.SelectMany(f => new[] { f.Key, f.Name, f.Metric, f.Unit }));

        textos.Should().NotContain(t => t.Contains("coliseo", StringComparison.OrdinalIgnoreCase)
                                     || t.Contains("gladiador", StringComparison.OrdinalIgnoreCase));
    }
}
