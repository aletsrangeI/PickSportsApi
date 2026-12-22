using FluentAssertions;
using UseCases.Esports;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

public class BracketLabelFormatterTests
{
    [Theory]
    [InlineData("Upper bracket semifinal 2: VIT vs G2", "Semifinal superior")]
    [InlineData("Upper bracket final: G2 vs KC", "Final superior")]
    [InlineData("Lower bracket quarterfinal 1: GX vs Navi", "Cuartos de final inferior")]
    [InlineData("Lower bracket round 1: BFX vs DK", "Ronda 1 inferior")]
    [InlineData("Lower bracket final: KC vs MKOI", "Final inferior")]
    [InlineData("Grand final: G2 vs MKOI", "Gran final")]
    [InlineData("Grand Final: BLG vs GEN", "Gran final")]
    [InlineData("Quarterfinal 4: TES vs IG", "Cuartos de final")]
    [InlineData("Semifinal 2: IG vs GEN", "Semifinal")]
    [InlineData("Round 1: GEN vs IG", "Ronda 1")]
    public void Format_EjemplosObligatorios_TraduceCorrectamente(string providerMatchName, string expectedLabel)
    {
        // Arrange & Act
        var result = BracketLabelFormatter.Format(providerMatchName);

        // Assert
        result.Should().Be(expectedLabel);
    }

    [Theory]
    [InlineData("Upper bracket quarterfinal 1", "Cuartos de final superior")]
    [InlineData("LOWER BRACKET SEMIFINAL", "Semifinal inferior")]
    [InlineData("Grand final", "Gran final")]
    public void Format_SinDosPuntosYConDistintasMayusculas_TraduceCorrectamente(string providerMatchName, string expectedLabel)
    {
        // Arrange & Act
        var result = BracketLabelFormatter.Format(providerMatchName);

        // Assert
        result.Should().Be(expectedLabel);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Format_EntradaVaciaONula_DevuelveCadenaVacia(string? providerMatchName)
    {
        // Arrange & Act
        var result = BracketLabelFormatter.Format(providerMatchName!);

        // Assert
        result.Should().BeEmpty();
    }
}
