using System.Globalization;
using System.Net;
using System.Text;
using Common;
using Domain.Common;
using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Moq;
using UseCases.Broadcasters;
using UseCases.Espn;
using Match = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// SPEC-035: sincronizacion de una jornada (R2 limite de 1000, R3 registro de fallos, R5 ventana en vivo por dias
/// del Este de EE. UU.) con reloj falso.
/// </summary>
public class EspnSyncServiceWeekTests
{
    private const int LeagueId = 3;
    private const int SeasonId = 30;
    private const int WeekId = 300;

    private readonly Mock<IUnitOfWork> _uow = new() { DefaultValue = DefaultValue.Mock };
    private readonly Mock<IEspnHealthLogRepository> _health = new();
    private readonly List<string> _requestedUrls = new();

    public EspnSyncServiceWeekTests()
    {
        _uow.Setup(u => u.EspnHealthLogs).Returns(_health.Object);
        _health.Setup(h => h.InsertAsync(It.IsAny<EspnHealthLog>())).ReturnsAsync(true);
        _uow.Setup(u => u.Teams.GetByEspnIdAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync((Team?)null);
        _uow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture);

    private static DateTime Utc(string iso) => At(iso).UtcDateTime;

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8) };

    private static string Scoreboard(params string[] events) => "{\"events\":[" + string.Join(",", events) + "]}";

    /// <summary>Evento de ESPN con dos equipos (ids 1 y 2) y el estado indicado.</summary>
    private static string Game(string id, string isoDate, string state = "pre") => $$$"""
        {"id":"{{{id}}}","date":"{{{isoDate}}}","season":{"slug":"regular-season"},
         "competitions":[{"status":{"type":{"name":"STATUS_SCHEDULED","state":"{{{state}}}","detail":""}},
           "competitors":[
             {"homeAway":"home","score":"0","team":{"id":"1","name":"A","abbreviation":"ATL","displayName":"Atlas"}},
             {"homeAway":"away","score":"0","team":{"id":"2","name":"B","abbreviation":"QRO","displayName":"Queretaro"}}]}]}
        """;

    private static Match WeekMatch(string espnId, string isoDate, string state = "pre", int weekId = WeekId) => new()
    {
        WeekId = weekId,
        EspnGameId = espnId,
        DateUtc = Utc(isoDate),
        StatusState = state,
        HomeTeamId = 1,
        AwayTeamId = 2
    };

    private static League LigaMx() => new()
    {
        Code = "mex.1", EspnApiPath = "sports/soccer/mex.1", SportKey = "soccer", WeeksCount = 17
    };

    /// <summary>Jornada 5 de Enero 2027: su mes de ESPN es 202701.</summary>
    private static Week Jornada5() => new()
    {
        Id = WeekId, SeasonId = SeasonId, WeekNumber = 5,
        StartDate = new DateTime(2027, 1, 5, 0, 0, 0, DateTimeKind.Utc),
        EndDate = new DateTime(2027, 1, 12, 0, 0, 0, DateTimeKind.Utc)
    };

    private void Arrange(League league, Week week)
    {
        league.Id = LeagueId;
        var season = new Season { Id = SeasonId, LeagueId = LeagueId, Year = 2027, Name = "Clausura 2027", SeasonType = 1 };
        _uow.Setup(u => u.Weeks.GetAsync(WeekId)).ReturnsAsync(week);
        _uow.Setup(u => u.Seasons.GetAsync(SeasonId)).ReturnsAsync(season);
        _uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(league);
    }

    /// <summary>Partidos de la jornada; cada uno resuelve también por su EspnGameId.</summary>
    private void SetWeekMatches(params Match[] matches)
    {
        _uow.Setup(u => u.Matches.GetByWeekIdAsync(WeekId)).ReturnsAsync(matches.ToList());
        foreach (var match in matches)
            _uow.Setup(u => u.Matches.GetByEspnGameIdAsync(match.EspnGameId)).ReturnsAsync(match);
    }

    private EspnSyncService CreateService(Func<HttpRequestMessage, HttpResponseMessage> respond, TimeProvider? clock = null)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("EspnClient")).Returns(() => new HttpClient(new StubHandler(request =>
        {
            _requestedUrls.Add(request.RequestUri!.ToString());
            return respond(request);
        })));
        var logger = new Mock<IAppLogger<EspnSyncService>>();
        return new EspnSyncService(factory.Object, _uow.Object, new EspnScoreboardParser(), logger.Object, new BroadcastRuleEngine(), clock);
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // ── R2: limite de la consulta mensual ─────────────────────────────────────

    [Fact]
    public async Task SyncWeekAsync_MonthlyScoreboard_RequestsLimitOneThousand()
    {
        // Arrange
        Arrange(LigaMx(), Jornada5());
        var service = CreateService(_ => Ok(Scoreboard()));

        // Act
        await service.SyncWeekAsync(WeekId);

        // Assert
        _requestedUrls.Should().NotBeEmpty();
        _requestedUrls.Should().OnlyContain(u => u.Contains("/scoreboard?dates=202701&limit=1000"));
    }

    // ── R3: registro de fallos ────────────────────────────────────────────────

    [Fact]
    public async Task SyncWeekAsync_LigaMxServerError_RecordsOneFailedRowWithStatusCode()
    {
        // Arrange
        Arrange(LigaMx(), Jornada5());
        var service = CreateService(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        // Act
        var result = await service.SyncWeekAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeFalse();
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l =>
            !l.IsSuccess && l.HttpStatusCode == 500 && l.ErrorMessage == "HTTP 500" && l.EndpointTested.Contains("/scoreboard"))),
            Times.Once);
    }

    [Fact]
    public async Task SyncWeekAsync_NetworkException_RecordsRowWithCodeZero()
    {
        // Arrange
        Arrange(LigaMx(), Jornada5());
        var service = CreateService(_ => throw new HttpRequestException("sin red"));

        // Act
        await service.SyncWeekAsync(WeekId);

        // Assert
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l =>
            !l.IsSuccess && l.HttpStatusCode == 0 && l.ErrorMessage == "Sin respuesta de ESPN")), Times.Once);
    }

    [Fact]
    public async Task SyncWeekLiveAsync_Cancelled_ThrowsAndRecordsNothing()
    {
        // Arrange: la cancelacion del llamador no es un fallo de ESPN.
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z"));
        using var cts = new CancellationTokenSource();
        var service = CreateService(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        }, new FakeClock(At("2027-01-09T02:50:00Z")));

        // Act
        Func<Task> act = () => service.SyncWeekLiveAsync(WeekId, cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _health.Verify(h => h.InsertAsync(It.IsAny<EspnHealthLog>()), Times.Never);
    }

    // ── R5: ventana en vivo ───────────────────────────────────────────────────

    [Fact]
    public async Task SyncWeekLiveAsync_GameKickingOffAtNineOclockInMexico_RequestsEasternDayOnly()
    {
        // Arrange: 2027-01-09 03:00 UTC es 2027-01-08 22:00 en el Este de EE. UU.
        Arrange(LigaMx(), Jornada5());
        var match = WeekMatch("g1", "2027-01-09T03:00Z");
        SetWeekMatches(match);
        var service = CreateService(_ => Ok(Scoreboard(Game("g1", "2027-01-09T03:00Z"))), new FakeClock(At("2027-01-09T02:50:00Z")));

        // Act
        var result = await service.SyncWeekLiveAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        _requestedUrls.Should().OnlyContain(u => u.Contains("dates=20270108&limit=1000"));
        _requestedUrls.Should().NotContain(u => u.Contains("dates=202701&"));
    }

    [Fact]
    public async Task SyncWeekLiveAsync_GamesOnTwoEasternDays_RequestsBothDays()
    {
        // Arrange
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(
            WeekMatch("g1", "2027-01-09T03:00Z", "in"),
            WeekMatch("g2", "2027-01-10T03:00Z", "in"));
        var service = CreateService(_ => Ok(Scoreboard()), new FakeClock(At("2027-01-10T04:00:00Z")));

        // Act
        await service.SyncWeekLiveAsync(WeekId);

        // Assert
        _requestedUrls.Should().HaveCount(2);
        _requestedUrls.Should().Contain(u => u.Contains("dates=20270108&limit=1000"));
        _requestedUrls.Should().Contain(u => u.Contains("dates=20270109&limit=1000"));
    }

    [Fact]
    public async Task SyncWeekLiveAsync_SameGameReturnedByTwoDays_IsUpdatedOnce()
    {
        // Arrange: ESPN devuelve el mismo juego en los dos dias pedidos.
        Arrange(LigaMx(), Jornada5());
        var g1 = WeekMatch("g1", "2027-01-09T03:00Z", "in");
        var g2 = WeekMatch("g2", "2027-01-10T03:00Z", "in");
        SetWeekMatches(g1, g2);
        var both = Scoreboard(Game("g1", "2027-01-09T03:00Z", "in"), Game("g2", "2027-01-10T03:00Z", "in"));
        var service = CreateService(_ => Ok(both), new FakeClock(At("2027-01-10T04:00:00Z")));

        // Act
        await service.SyncWeekLiveAsync(WeekId);

        // Assert
        _requestedUrls.Should().HaveCount(2);
        _uow.Verify(u => u.Matches.UpdateAsync(g1), Times.Once);
        _uow.Verify(u => u.Matches.UpdateAsync(g2), Times.Once);
    }

    [Fact]
    public async Task SyncWeekLiveAsync_OtherWeekGameOnSameDay_IsNotInsertedNorMoved()
    {
        // Arrange: "other" pertenece a otra jornada de la misma temporada y se juega el mismo dia.
        Arrange(LigaMx(), Jornada5());
        var g1 = WeekMatch("g1", "2027-01-09T03:00Z");
        var other = WeekMatch("other", "2027-01-09T03:00Z", weekId: 999);
        SetWeekMatches(g1);
        _uow.Setup(u => u.Matches.GetByEspnGameIdAsync("other")).ReturnsAsync(other);
        var scoreboard = Scoreboard(Game("g1", "2027-01-09T03:00Z"), Game("other", "2027-01-09T03:00Z"));
        var service = CreateService(_ => Ok(scoreboard), new FakeClock(At("2027-01-09T03:30:00Z")));

        // Act
        var result = await service.SyncWeekLiveAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        _uow.Verify(u => u.Matches.InsertAsync(It.IsAny<Match>()), Times.Never);
        _uow.Verify(u => u.Matches.UpdateAsync(other), Times.Never);
        other.WeekId.Should().Be(999);
        _uow.Verify(u => u.Matches.UpdateAsync(g1), Times.Once);
    }

    [Theory]
    [InlineData("2027-01-09T02:40:00Z", true)]   // 20 minutos antes exactos: dentro
    [InlineData("2027-01-09T02:39:59Z", false)]  // un segundo antes: fuera
    [InlineData("2027-01-09T06:30:00Z", true)]   // 3 horas y media despues exactas: dentro
    [InlineData("2027-01-09T06:30:01Z", false)]  // un segundo despues: fuera
    public async Task SyncWeekLiveAsync_WindowLimits_AreInclusiveAtBothEnds(string now, bool countsAsLive)
    {
        // Arrange: partido "pre" a las 03:00 UTC.
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z"));
        var service = CreateService(_ => Ok(Scoreboard(Game("g1", "2027-01-09T03:00Z"))), new FakeClock(At(now)));

        // Act
        await service.SyncWeekLiveAsync(WeekId);

        // Assert
        var requestedLive = _requestedUrls.Any(u => u.Contains("dates=20270108&limit=1000"));
        requestedLive.Should().Be(countsAsLive);
        if (!countsAsLive)
            _requestedUrls.Should().OnlyContain(u => u.Contains("dates=202701&limit=1000"), "sin dias en vivo delega en la consulta mensual");
    }

    [Fact]
    public async Task SyncWeekLiveAsync_InProgressGameStartedFiveHoursAgo_StillCounts()
    {
        // Arrange
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z", "in"));
        var service = CreateService(_ => Ok(Scoreboard()), new FakeClock(At("2027-01-09T08:00:00Z")));

        // Act
        await service.SyncWeekLiveAsync(WeekId);

        // Assert
        _requestedUrls.Should().Contain(u => u.Contains("dates=20270108&limit=1000"));
    }

    [Fact]
    public async Task SyncWeekLiveAsync_NoGameInWindow_DelegatesToMonthlySyncWeek()
    {
        // Arrange: el unico partido es de febrero, fuera de la ventana.
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-02-01T03:00Z"));
        var service = CreateService(_ => Ok(Scoreboard()), new FakeClock(At("2027-01-09T02:50:00Z")));

        // Act
        await service.SyncWeekLiveAsync(WeekId);

        // Assert
        _requestedUrls.Should().NotBeEmpty();
        _requestedUrls.Should().OnlyContain(u => u.Contains("dates=202701&limit=1000"));
    }

    [Fact]
    public async Task SyncWeekLiveAsync_AmericanFootball_DelegatesToWeeklyRequest()
    {
        // Arrange: el fútbol americano sigue pidiendo su semana.
        var league = new League { Code = "nfl", EspnApiPath = "sports/football/nfl", SportKey = "football", WeeksCount = 18 };
        Arrange(league, Jornada5());
        SetWeekMatches(WeekMatch("nfl-1", "2027-01-09T03:00Z"));
        var service = CreateService(_ => Ok(Scoreboard()), new FakeClock(At("2027-01-09T02:50:00Z")));

        // Act
        await service.SyncWeekLiveAsync(WeekId);

        // Assert
        _requestedUrls.Should().NotBeEmpty();
        _requestedUrls.Should().OnlyContain(u => u.Contains("/football/nfl/scoreboard?week=5&seasontype=2"));
    }

    [Fact]
    public async Task SyncWeekLiveAsync_PandaScoreLeague_DoesNotCallHttp()
    {
        // Arrange
        var league = new League { Code = "lol", Provider = ProviderCodes.PandaScore };
        Arrange(league, Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z", "in"));
        var service = CreateService(_ => Ok(Scoreboard()), new FakeClock(At("2027-01-09T02:50:00Z")));

        // Act
        var result = await service.SyncWeekLiveAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeFalse();
        _requestedUrls.Should().BeEmpty();
    }

    [Fact]
    public async Task SyncWeekLiveAsync_ScoreboardOkWithoutKnownGames_ReturnsErrorAndWritesNothing()
    {
        // Arrange: ESPN responde 200, pero el unico partido devuelto no pertenece a la jornada.
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z"));
        var service = CreateService(_ => Ok(Scoreboard(Game("other", "2027-01-09T03:00Z"))), new FakeClock(At("2027-01-09T02:50:00Z")));

        // Act
        var result = await service.SyncWeekLiveAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.FallbackLevel.Should().Be("ERROR");
        result.ErrorMessage.Should().Be("No se encontraron partidos en vivo para esta jornada en ESPN.");
        _uow.Verify(u => u.Matches.InsertAsync(It.IsAny<Match>()), Times.Never);
        _uow.Verify(u => u.Matches.UpdateAsync(It.IsAny<Match>()), Times.Never);
    }

    [Fact]
    public async Task SyncFullSeasonAsync_AllRequestsServerError_RecordsFailedScoreboardRowWith500()
    {
        // Arrange: liga de futbol sin fechas de temporada: se pide el scoreboard del año y ESPN responde 500.
        var league = LigaMx();
        league.Id = LeagueId;
        var season = new Season { Id = SeasonId, LeagueId = LeagueId, Year = 2027, Name = "Clausura 2027", SeasonType = 1 };
        _uow.Setup(u => u.Seasons.GetAsync(SeasonId)).ReturnsAsync(season);
        _uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(league);
        _uow.Setup(u => u.Weeks.GetBySeasonIdAsync(SeasonId)).ReturnsAsync(new List<Week>());
        var service = CreateService(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        // Act
        await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        _health.Verify(h => h.InsertAsync(It.Is<EspnHealthLog>(l =>
            !l.IsSuccess && l.HttpStatusCode == 500 && l.EndpointTested.Contains("dates=2027&limit=1000"))), Times.Once);
    }

    // ── SPEC-035 (R1): partidos nuevos frente a actualizados ──────────────────

    [Fact]
    public async Task SyncWeekAsync_GameAlreadyStored_CountsAsUpdatedNotNew()
    {
        // Arrange: el partido ya existe en la jornada y ESPN lo devuelve.
        Arrange(LigaMx(), Jornada5());
        var stored = WeekMatch("g1", "2027-01-09T03:00Z");
        SetWeekMatches(stored);
        var service = CreateService(_ => Ok(Scoreboard(Game("g1", "2027-01-09T03:00Z"))));

        // Act
        var result = await service.SyncWeekAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.MatchesUpserted.Should().Be(0);
        result.MatchesUpdated.Should().Be(1);
        _uow.Verify(u => u.Matches.UpdateAsync(stored), Times.Once);
    }

    [Fact]
    public async Task SyncWeekAsync_NewAndStoredGames_SplitIntoInsertedAndUpdated()
    {
        // Arrange: g1 ya existe; g2 es nuevo.
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z"));
        _uow.Setup(u => u.Matches.GetByEspnGameIdAsync("g2")).ReturnsAsync((Match?)null);
        var service = CreateService(_ => Ok(Scoreboard(
            Game("g1", "2027-01-09T03:00Z"), Game("g2", "2027-01-10T03:00Z"))));

        // Act
        var result = await service.SyncWeekAsync(WeekId);

        // Assert
        result.MatchesUpserted.Should().Be(1);
        result.MatchesUpdated.Should().Be(1);
        _uow.Verify(u => u.Matches.InsertAsync(It.Is<Match>(m => m.EspnGameId == "g2")), Times.Once);
    }

    [Fact]
    public async Task ImportManualJsonAsync_GameAlreadyStored_CountsAsUpdated()
    {
        // Arrange
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z"));
        var service = CreateService(_ => throw new InvalidOperationException("la importación no debe consultar ESPN"));

        // Act
        var result = await service.ImportManualJsonAsync(WeekId, Scoreboard(Game("g1", "2027-01-09T03:00Z")));

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.FallbackLevel.Should().Be("MANUAL");
        result.MatchesUpserted.Should().Be(0);
        result.MatchesUpdated.Should().Be(1);
    }

    [Fact]
    public async Task SyncWeekLiveAsync_GameAlreadyStored_CountsAsUpdated()
    {
        // Arrange: partido en vivo que ya está guardado.
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z", "in"));
        var service = CreateService(_ => Ok(Scoreboard(Game("g1", "2027-01-09T03:00Z", "in"))), new FakeClock(At("2027-01-09T03:30:00Z")));

        // Act
        var result = await service.SyncWeekLiveAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.MatchesUpserted.Should().Be(0);
        result.MatchesUpdated.Should().Be(1);
    }

    // ── SPEC-035 (R3): ProviderReturnedEmpty solo con respuesta completa y sin partidos ──

    [Fact]
    public async Task SyncWeekAsync_EmptyScoreboardAnsweredOk_SetsProviderReturnedEmpty()
    {
        // Arrange: ESPN responde 200 sin partidos.
        Arrange(LigaMx(), Jornada5());
        var service = CreateService(_ => Ok(Scoreboard()));

        // Act
        var result = await service.SyncWeekAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Be("No se encontraron partidos para esta jornada en ESPN.");
        result.ProviderReturnedEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task SyncWeekAsync_ServerErrorWithoutGames_IsNotProviderReturnedEmpty()
    {
        // Arrange: un fallo HTTP no cuenta como "ESPN respondió vacío".
        Arrange(LigaMx(), Jornada5());
        var service = CreateService(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        // Act
        var result = await service.SyncWeekAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ProviderReturnedEmpty.Should().BeFalse();
    }

    [Fact]
    public async Task SyncWeekAsync_OneMonthFailsAndTheOtherIsEmpty_IsNotProviderReturnedEmpty()
    {
        // Arrange: la jornada cruza enero y febrero; febrero falla y enero responde vacío.
        var week = new Week
        {
            Id = WeekId, SeasonId = SeasonId, WeekNumber = 5,
            StartDate = new DateTime(2027, 1, 30, 0, 0, 0, DateTimeKind.Utc),
            EndDate = new DateTime(2027, 2, 6, 0, 0, 0, DateTimeKind.Utc)
        };
        Arrange(LigaMx(), week);
        var service = CreateService(request => request.RequestUri!.ToString().Contains("dates=202702")
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : Ok(Scoreboard()));

        // Act
        var result = await service.SyncWeekAsync(WeekId);

        // Assert
        _requestedUrls.Should().HaveCount(2);
        result.ProviderReturnedEmpty.Should().BeFalse();
    }

    [Fact]
    public async Task SyncWeekLiveAsync_EmptyScoreboardAnsweredOk_SetsProviderReturnedEmpty()
    {
        // Arrange: partido en la ventana en vivo y ESPN responde 200 sin partidos.
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z"));
        var service = CreateService(_ => Ok(Scoreboard()), new FakeClock(At("2027-01-09T02:50:00Z")));

        // Act
        var result = await service.SyncWeekLiveAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ProviderReturnedEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task SyncWeekLiveAsync_DayRequestFails_IsNotProviderReturnedEmpty()
    {
        // Arrange: la consulta del día en vivo falla con 500.
        Arrange(LigaMx(), Jornada5());
        SetWeekMatches(WeekMatch("g1", "2027-01-09T03:00Z"));
        var service = CreateService(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError), new FakeClock(At("2027-01-09T02:50:00Z")));

        // Act
        var result = await service.SyncWeekLiveAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ProviderReturnedEmpty.Should().BeFalse();
    }

    [Fact]
    public async Task SyncWeekAsync_GamesFound_LeavesProviderReturnedEmptyFalse()
    {
        // Arrange
        Arrange(LigaMx(), Jornada5());
        var service = CreateService(_ => Ok(Scoreboard(Game("g1", "2027-01-09T03:00Z"))));

        // Act
        var result = await service.SyncWeekAsync(WeekId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.ProviderReturnedEmpty.Should().BeFalse();
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
