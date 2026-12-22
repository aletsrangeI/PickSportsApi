using Domain.Entities;
using FluentAssertions;
using UseCases.Common.Mapping;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-028 (plan A1 §7): el DTO de liga expone el proveedor de datos.</summary>
public class AppMapperLeagueProviderTests
{
    [Fact]
    public void ToLeagueDTO_LigaPandaScore_ExponeElProveedor()
    {
        // Arrange
        var mapper = new AppMapper();
        var league = new League { Id = 7, Code = "lck", Name = "LCK", Provider = "PANDASCORE", Active = true };

        // Act
        var dto = mapper.ToLeagueDTO(league);

        // Assert
        dto.Provider.Should().Be("PANDASCORE");
    }

    [Fact]
    public void ToLeagueDTO_LigaSinProveedorExplicito_UsaESPNPorDefecto()
    {
        // Arrange: League.Provider por defecto es ESPN
        var mapper = new AppMapper();
        var league = new League { Id = 1, Code = "mex.1", Name = "Liga MX", Active = true };

        // Act
        var dto = mapper.ToLeagueDTO(league);

        // Assert
        dto.Provider.Should().Be("ESPN");
    }
}
