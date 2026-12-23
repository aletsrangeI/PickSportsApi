using System.Net;
using System.Text;
using Domain.Common;
using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases.Knockout;
using Microsoft.Extensions.Logging;
using Moq;
using UseCases.Liguilla.Espn;
using UseCases.Liguilla.Strategies;

namespace PickSportsApi.UnitTests.UseCasesTests.Knockout;

/// <summary>SPEC-035 (R3): las consultas de eliminatorias a ESPN quedan en EspnHealthLogs.</summary>
public class EspnKnockoutSyncHealthTests
{
    private const int LeagueId = 7;
    private const int SeasonId = 70;

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IEspnHealthLogRepository> _health = new();
    private readonly Mock<IKnockoutStrategyResolver> _resolver = new();
    private readonly Mock<IKnockoutFormatStrategy> _strategy = new();
    private readonly Mock<ILogger<EspnKnockoutSyncService>> _logger = new();
    private readonly List<string> _requestedUrls = new();
    private readonly League _league = new()
    {
        Id = LeagueId,
        Code = "nhl",
        EspnApiPath = "sports/hockey/nhl",
        KnockoutFormatCode = KnockoutFormatCodes.NhlBestOf7
    };

    public EspnKnockoutSyncHealthTests()
    {
        _strategy.Setup(s => s.FormatCode).Returns(KnockoutFormatCodes.NhlBestOf7);
        _strategy.Setup(s => s.Rounds).Returns(new[] { new KnockoutRound("R1", 1, 8, 10, 8) });
        _strategy.Setup(s => s.AdvanceWinners(It.IsAny<IReadOnlyList<LiguillaNode>>())).Returns(Array.Empty<LiguillaNode>());
        _resolver.Setup(r => r.For(_league)).Returns(_strategy.Object);

        _uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(_league);
        // Ventana completa en la temporada: no hace falta el scoreboard "vigente" extra.
        _uow.Setup(u => u.Seasons.GetCurrentSeasonAsync(LeagueId)).ReturnsAsync(new Season
        {
            Id = SeasonId,
            LeagueId = LeagueId,
            Year = 2026,
            IsCurrent = true,
            StartDate = new DateTime(2026, 9, 15, 0, 0, 0, DateTimeKind.Utc),
            EndDate = new DateTime(2027, 7, 1, 0, 0, 0, DateTimeKind.Utc)
        });
        _uow.Setup(u => u.Teams.GetByLeagueIdAsync(LeagueId)).ReturnsAsync(new List<Team>());
        _uow.Setup(u => u.Liguilla.GetNodesBySeasonAsync(SeasonId, It.IsAny<CancellationToken>())).ReturnsAsync(new List<LiguillaNode>());
        _uow.Setup(u => u.EspnHealthLogs).Returns(_health.Object);
        _health.Setup(h => h.InsertAsync(It.IsAny<EspnHealthLog>())).ReturnsAsync(true);
    }

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Espn", name + ".json"));

    private EspnKnockoutSyncService CreateService(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("EspnClient")).Returns(() => new HttpClient(new StubHandler(request =>
        {
            _requestedUrls.Add(request.RequestUri!.ToString());
            return respond(request);
        })));
        return new EspnKnockoutSyncService(_uow.Object, _resolver.Object, new EspnKnockoutParser(), factory.Object, _logger.Object);
    }

    [Fact]
    public async Task SyncLeagueAsync_ScoreboardServerError_RecordsFailedRowsWithStatusCodeAndNoSuccessRow()
    {
        // Arrange
        var service = CreateService(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        // Act
        var changed = await service.SyncLeagueAsync(LeagueId);

        // Assert
        changed.Should().Be(0);
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l =>
            !l.IsSuccess && l.HttpStatusCode == 500 && l.ErrorMessage == "HTTP 500" && l.EndpointTested.Contains("/scoreboard"))),
            Times.AtLeastOnce);
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l => l.IsSuccess)), Times.Never);
    }

    [Fact]
    public async Task SyncLeagueAsync_AllRequestsSucceed_RecordsExactlyOneSuccessRow()
    {
        // Arrange: scoreboards vacios y standings reales; ningun cruce, asi que no se escribe nada mas.
        var standings = Fixture("nhl-standings-2026-level3");
        var service = CreateService(request => request.RequestUri!.AbsolutePath.Contains("standings")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(standings, Encoding.UTF8) }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"events\":[]}", Encoding.UTF8) });

        // Act
        await service.SyncLeagueAsync(LeagueId);

        // Assert
        _requestedUrls.Should().Contain(u => u.Contains("/scoreboard"));
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l => l.IsSuccess && l.HttpStatusCode == 200)), Times.Once);
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l => !l.IsSuccess)), Times.Never);
    }

    [Fact]
    public async Task SyncLeagueAsync_NetworkFailure_RecordsOneRowWithCodeZero()
    {
        // Arrange
        var service = CreateService(_ => throw new HttpRequestException("sin red"));

        // Act
        var changed = await service.SyncLeagueAsync(LeagueId);

        // Assert
        changed.Should().Be(0);
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l =>
            !l.IsSuccess && l.HttpStatusCode == 0 && l.ErrorMessage == "Sin respuesta de ESPN")), Times.Once);
    }

    [Fact]
    public async Task SyncLeagueAsync_MixedCycleScoreboardOkStandingsFail_RecordsOnlyTheFailedRow()
    {
        // Arrange: el scoreboard responde 200 pero los standings fallan: el ciclo tuvo un fallo, no hay fila de exito.
        var service = CreateService(request => request.RequestUri!.AbsolutePath.Contains("standings")
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"events\":[]}", Encoding.UTF8) });

        // Act
        await service.SyncLeagueAsync(LeagueId);

        // Assert
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l => !l.IsSuccess && l.HttpStatusCode == 500)), Times.AtLeastOnce);
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l => l.IsSuccess)), Times.Never);
    }

    [Fact]
    public async Task SyncLeagueAsync_PrimaryHost403SecondaryOk_RecordsSuccessForSecondaryAndNoFailure()
    {
        // Arrange: el host primario responde 403 y el secundario 200: el 403 no cuenta como fallo.
        var standings = Fixture("nhl-standings-2026-level3");
        var service = CreateService(request =>
        {
            if (request.RequestUri!.Host == "site.web.api.espn.com")
                return new HttpResponseMessage(HttpStatusCode.Forbidden);

            var body = request.RequestUri.AbsolutePath.Contains("standings") ? standings : "{\"events\":[]}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };
        });

        // Act
        await service.SyncLeagueAsync(LeagueId);

        // Assert
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l => !l.IsSuccess)), Times.Never);
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l =>
            l.IsSuccess && l.EndpointTested.Contains("site.api.espn.com"))), Times.Once);
    }

    [Fact]
    public async Task SyncLeagueAsync_Forbidden403OnBothHosts_RecordsFailedRowWith403()
    {
        // Arrange
        var service = CreateService(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        // Act
        await service.SyncLeagueAsync(LeagueId);

        // Assert
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l =>
            !l.IsSuccess && l.HttpStatusCode == 403 && l.ErrorMessage == "HTTP 403")), Times.AtLeastOnce);
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l => l.IsSuccess)), Times.Never);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
