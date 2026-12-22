using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using UseCases.Esports;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

[Collection("PandaScoreStatic")]
public class PandaScoreClientTests
{
    private const string TestToken = "token-prueba-pandascore-028";

    [Fact]
    public async Task GetBracketAsync_PartidoTerminado_MapeaGanadorDosResultadosYCabeceraBearer()
    {
        // Arrange
        var json = FixtureLoader.ReadAllText("bracket_lec_summer2026_playoffs_21813.json");
        var handler = new FakePandaScoreHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            response.Headers.Add("X-Rate-Limit-Remaining", "987");
            return response;
        });

        var client = CreateClient(handler);

        // Act
        var matches = await client.GetBracketAsync(21813);

        // Assert
        var grandFinal = matches.Single(m => m.Id == 1661676);
        grandFinal.WinnerTeamId.Should().Be(88);
        grandFinal.Results.Should().HaveCount(2);

        handler.AuthorizationHeaders.Should().ContainSingle().Which.Should().Be($"Bearer {TestToken}");
        client.RequestsUsed.Should().Be(1);
        client.RateLimitRemaining.Should().Be(987);
    }

    [Fact]
    public async Task GetModifiedMatchesAsync_ConstruyeUrlDeltaConRangoOrdenYPerPage()
    {
        // Arrange
        var handler = new FakePandaScoreHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            });

        var client = CreateClient(handler);
        var since = new DateTime(2026, 9, 1, 10, 0, 0, DateTimeKind.Utc);
        var until = new DateTime(2026, 9, 2, 10, 0, 0, DateTimeKind.Utc);

        // Act
        await client.GetModifiedMatchesAsync(since, until);

        // Assert
        handler.RequestedUrls.Should().ContainSingle();
        var url = handler.RequestedUrls[0];
        url.Should().Contain("range[modified_at]=2026-09-01T10:00:00Z,2026-09-02T10:00:00Z");
        url.Should().Contain("sort=modified_at");
        url.Should().Contain("per_page=100");
        client.RequestsUsed.Should().Be(1);
    }

    [Fact]
    public async Task GetModifiedMatchesAsync_CuandoDeshabilitado_LanzaInvalidOperationException()
    {
        // Arrange
        var handler = new FakePandaScoreHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            });

        var client = CreateClient(handler, enabled: false);

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetModifiedMatchesAsync(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow));

        // Assert
        ex.Message.Should().Contain("no está habilitado");
        handler.RequestedUrls.Should().BeEmpty();
        client.RequestsUsed.Should().Be(0);
    }

    [Fact]
    public async Task GetTournamentMatchesAsync_CuandoPrimeraPaginaTieneCienElementos_PidePaginaDos()
    {
        // Arrange
        var page1Json = BuildMinimalMatchesJson(1, 100);
        var page2Json = BuildMinimalMatchesJson(101, 2);

        var callCount = 0;
        var handler = new FakePandaScoreHandler(_ =>
        {
            callCount++;
            var body = callCount == 1 ? page1Json : page2Json;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        });

        var client = CreateClient(handler);

        // Act
        var matches = await client.GetTournamentMatchesAsync(20577);

        // Assert
        matches.Should().HaveCount(102);
        handler.RequestedUrls.Should().HaveCount(2);
        handler.RequestedUrls[0].Should().Contain("page=1");
        handler.RequestedUrls[1].Should().Contain("page=2");
        client.RequestsUsed.Should().Be(2);
    }

    [Fact]
    public async Task GetStandingsAsync_CuandoResponde429ConRetryAfterCero_ReintentaUnaVezYEntregaResultado()
    {
        // Arrange
        var json = FixtureLoader.ReadAllText("standings_lec_summer2026_regular_21344.json");
        var attempt = 0;

        var handler = new FakePandaScoreHandler(_ =>
        {
            attempt++;
            if (attempt == 1)
            {
                var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                rateLimited.Headers.Add("Retry-After", "0");
                return rateLimited;
            }

            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            ok.Headers.Add("X-Rate-Limit-Remaining", "940");
            return ok;
        });

        var client = CreateClient(handler);

        // Act
        var standings = await client.GetStandingsAsync(21344);

        // Assert
        standings.Should().HaveCount(10);
        client.RequestsUsed.Should().Be(2);
        client.RateLimitRemaining.Should().Be(940);
    }

    [Fact]
    public async Task GetLeagueSeriesAsync_CuandoResponde404_LanzaHttpRequestExceptionSinExponerToken()
    {
        // Arrange
        var handler = new FakePandaScoreHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var client = CreateClient(handler);

        // Act
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetLeagueSeriesAsync(293));

        // Assert
        ex.StatusCode.Should().Be(HttpStatusCode.NotFound);
        ex.Message.Should().Contain("404");
        ex.Message.Should().NotContain(TestToken);
        client.RequestsUsed.Should().Be(1);
    }

    [Fact]
    public async Task RateLimitRemaining_SeComparteEntreInstanciasDistintasDePandaScoreClient()
    {
        // Arrange
        var handler1 = new FakePandaScoreHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            };
            response.Headers.Add("X-Rate-Limit-Remaining", "740");
            return response;
        });
        var handler2 = new FakePandaScoreHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            });

        var client1 = CreateClient(handler1);
        var client2 = CreateClient(handler2);

        // Act
        await client1.GetLeagueSeriesAsync(293);

        // Assert
        client1.RateLimitRemaining.Should().Be(740);
        client2.RateLimitRemaining.Should().Be(740);
        client1.RequestsUsed.Should().Be(1);
        client2.RequestsUsed.Should().Be(0);
    }

    private static PandaScoreClient CreateClient(FakePandaScoreHandler handler, bool enabled = true)
    {
        var httpClient = new HttpClient(handler);
        var options = Options.Create(new PandaScoreOptions
        {
            BaseUrl = "https://api.pandascore.co",
            Token = TestToken,
            Enabled = enabled,
            PerPage = 100
        });

        return new PandaScoreClient(httpClient, options);
    }

    private static string BuildMinimalMatchesJson(int startId, int count)
    {
        var items = Enumerable.Range(startId, count)
            .Select(id => new
            {
                id,
                name = $"Match {id}",
                status = "not_started",
                number_of_games = 3,
                tournament_id = 20577,
                serie_id = 10419,
                league_id = 293,
                forfeit = false,
                modified_at = "2026-04-01T08:00:00Z"
            });

        return JsonSerializer.Serialize(items);
    }

    private sealed class FakePandaScoreHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public FakePandaScoreHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<string> RequestedUrls { get; } = new();
        public List<string?> AuthorizationHeaders { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUrls.Add(request.RequestUri?.OriginalString ?? string.Empty);
            AuthorizationHeaders.Add(request.Headers.Authorization?.ToString());
            return Task.FromResult(_responder(request));
        }
    }
}
