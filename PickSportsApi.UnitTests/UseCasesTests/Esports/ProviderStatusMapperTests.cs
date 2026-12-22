using FluentAssertions;
using UseCases.Esports;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

public class ProviderStatusMapperTests
{
    private readonly ProviderStatusMapper _mapper = new();

    [Theory]
    [InlineData("not_started", "pre")]
    [InlineData("running", "in")]
    [InlineData("finished", "post")]
    [InlineData("postponed", "postponed")]
    [InlineData("canceled", "postponed")]
    public void ToStatusState_EstadosConocidosDelProveedor_MapeaAlEstadoInterno(string providerStatus, string expectedState)
    {
        // Arrange & Act
        var result = _mapper.ToStatusState(providerStatus);

        // Assert
        result.Should().Be(expectedState);
    }

    [Theory]
    [InlineData("unknown_status")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ToStatusState_ValorDesconocidoONulo_DevuelvePreSinExcepcion(string? providerStatus)
    {
        // Arrange & Act
        var result = _mapper.ToStatusState(providerStatus!);

        // Assert
        result.Should().Be("pre");
    }
}
