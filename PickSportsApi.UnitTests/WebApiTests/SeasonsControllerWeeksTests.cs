using Common;
using Domain.Entities;
using DTO.Espn;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Microsoft.AspNetCore.Mvc;
using Moq;
using WebApi.Controllers;
using Xunit;
using DbMatch = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.WebApiTests;

/// <summary>
/// Pruebas unitarias de <see cref="SeasonsController.GetWeeks"/> (SPEC-028): el recorte por
/// <c>League.WeeksCount</c> solo aplica a las ligas de ESPN, porque las ligas de otros proveedores
/// (por ejemplo, PandaScore) no tienen un número fijo de jornadas regulares.
/// Patrón tomado de <c>AdminProviderSyncControllerTests</c> (controlador real con Moq sobre <see cref="IUnitOfWork"/>).
/// </summary>
public class SeasonsControllerWeeksTests
{
    private const int LigaId = 10;
    private const int TemporadaId = 5;

    private readonly Mock<IUnitOfWork> _mockUnitOfWork = new();
    private readonly Mock<ISeasonRepository> _mockSeasons = new();
    private readonly Mock<IWeekRepository> _mockWeeks = new();
    private readonly Mock<IMatchRepository> _mockMatches = new();
    private readonly Mock<ILeagueRepository> _mockLeagues = new();
    private readonly Mock<IEspnSyncService> _mockEspnSync = new();

    public SeasonsControllerWeeksTests()
    {
        _mockUnitOfWork.Setup(u => u.Seasons).Returns(_mockSeasons.Object);
        _mockUnitOfWork.Setup(u => u.Weeks).Returns(_mockWeeks.Object);
        _mockUnitOfWork.Setup(u => u.Matches).Returns(_mockMatches.Object);
        _mockUnitOfWork.Setup(u => u.Leagues).Returns(_mockLeagues.Object);
    }

    [Fact]
    public async Task GetWeeks_ConLigaPandaScore_DevuelveLas30JornadasSinRecortar()
    {
        // Arrange: la liga de LoL conserva el WeeksCount predeterminado (17) pero tiene 30 jornadas
        var league = new League
        {
            Id = LigaId,
            Code = "lck",
            Name = "LCK",
            Provider = "PANDASCORE",
            EspnApiPath = string.Empty,
            WeeksCount = 17
        };

        _mockSeasons.Setup(s => s.GetAsync(TemporadaId))
            .ReturnsAsync(new Season { Id = TemporadaId, LeagueId = LigaId, Name = "LCK 2026" });
        _mockLeagues.Setup(l => l.GetAsync(LigaId)).ReturnsAsync(league);
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(TemporadaId)).ReturnsAsync(CrearJornadas(30));
        _mockMatches.Setup(m => m.GetByWeekIdAsync(It.IsAny<int>())).ReturnsAsync(new List<DbMatch>());

        var controller = new SeasonsController(_mockUnitOfWork.Object, new Mock<ISeasonAdminApplication>().Object);

        // Act
        var actionResult = await controller.GetWeeks(TemporadaId);

        // Assert
        var jornadas = ObtenerJornadas(actionResult);
        jornadas.Should().HaveCount(30);
        jornadas.Select(j => j.WeekNumber).Should().Equal(Enumerable.Range(1, 30));
    }

    [Fact]
    public async Task GetWeeks_ConLigaEspn_RecortaAlWeeksCountDeLaLiga()
    {
        // Arrange: ESPN con WeeksCount = 17 y 20 jornadas (la J18 en adelante es Liguilla) sigue devolviendo 17
        var league = new League
        {
            Id = LigaId,
            Code = "mex.1",
            Name = "Liga MX",
            Provider = "ESPN",
            EspnApiPath = "sports/soccer/mex.1",
            WeeksCount = 17
        };

        _mockSeasons.Setup(s => s.GetAsync(TemporadaId))
            .ReturnsAsync(new Season { Id = TemporadaId, LeagueId = LigaId, Name = "Apertura 2026" });
        _mockLeagues.Setup(l => l.GetAsync(LigaId)).ReturnsAsync(league);
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(TemporadaId)).ReturnsAsync(CrearJornadas(20));
        _mockMatches.Setup(m => m.GetByWeekIdAsync(It.IsAny<int>())).ReturnsAsync(new List<DbMatch>());

        var controller = new SeasonsController(_mockUnitOfWork.Object, new Mock<ISeasonAdminApplication>().Object);

        // Act
        var actionResult = await controller.GetWeeks(TemporadaId);

        // Assert
        var jornadas = ObtenerJornadas(actionResult);
        jornadas.Should().HaveCount(17);
        jornadas.Max(j => j.WeekNumber).Should().Be(17);
    }

    private static List<Week> CrearJornadas(int cantidad) =>
        Enumerable.Range(1, cantidad).Select(numero => new Week
        {
            Id = 100 + numero,
            SeasonId = TemporadaId,
            WeekNumber = numero,
            Name = $"Jornada {numero}",
            Status = "PUBLISHED",
            Active = true
        }).ToList();

    private static List<WeekSummaryDto> ObtenerJornadas(IActionResult actionResult)
    {
        var ok = actionResult.Should().BeOfType<OkObjectResult>().Subject;
        var response = ok.Value.Should().BeOfType<Response<IEnumerable<WeekSummaryDto>>>().Subject;
        return response.Data.ToList();
    }
}
