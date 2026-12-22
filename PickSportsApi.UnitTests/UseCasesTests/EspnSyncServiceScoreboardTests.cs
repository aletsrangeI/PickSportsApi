using System.Net;
using System.Text;
using System.Text.Json;
using Common;
using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Moq;
using UseCases.Broadcasters;
using UseCases.Espn;
using Match = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// L2 (scoreboard por rango de fechas) de EspnSyncService: ventana de temporada para hockey,
/// deteccion de truncamiento (ESPN no pagina: tope duro de 1000 eventos) y exclusion de pretemporada.
/// </summary>
public class EspnSyncServiceScoreboardTests
{
    private const int LeagueId = 3;
    private const int SeasonId = 30;
    private const int EspnEventLimit = 1000;

    private readonly Mock<IUnitOfWork> _uow = new() { DefaultValue = DefaultValue.Mock };
    private readonly List<string> _requestedUrls = new();
    private readonly List<string> _insertedGameIds = new();

    public EspnSyncServiceScoreboardTests()
    {
        _uow.Setup(u => u.Weeks.GetBySeasonIdAsync(It.IsAny<int>())).ReturnsAsync(new List<Week>());
        _uow.Setup(u => u.Matches.GetBySeasonIdAsync(It.IsAny<int>())).ReturnsAsync(new List<Match>());
        _uow.Setup(u => u.Teams.GetByEspnIdAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync((Team?)null);
        _uow.Setup(u => u.Matches.GetByEspnGameIdAsync(It.IsAny<string>())).ReturnsAsync((Match?)null);
        _uow.Setup(u => u.Matches.InsertAsync(It.IsAny<Match>()))
            .Callback<Match>(m => _insertedGameIds.Add(m.EspnGameId))
            .ReturnsAsync(true);
        _uow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string Event(string id, string isoDate, string slug = "regular-season") => $$$"""
        {"id":"{{{id}}}","date":"{{{isoDate}}}","season":{"slug":"{{{slug}}}"},
         "competitions":[{"status":{"type":{"name":"STATUS_FINAL","state":"post","detail":"Final"}},
           "competitors":[
             {"homeAway":"home","score":"2","winner":true,"team":{"id":"1","name":"A","abbreviation":"AAA","displayName":"Team A"}},
             {"homeAway":"away","score":"1","team":{"id":"2","name":"B","abbreviation":"BBB","displayName":"Team B"}}]}]}
        """;

    private static string Scoreboard(IEnumerable<string> events) => "{\"events\":[" + string.Join(",", events) + "]}";

    private static string Scoreboard(params string[] events) => Scoreboard((IEnumerable<string>)events);

    private static string Query(HttpRequestMessage request) => request.RequestUri!.Query;

    private EspnSyncService CreateService(Func<HttpRequestMessage, string> respond)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("EspnClient")).Returns(() => new HttpClient(new StubHandler(request =>
        {
            _requestedUrls.Add(request.RequestUri!.ToString());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request), Encoding.UTF8) };
        })));
        var logger = new Mock<IAppLogger<EspnSyncService>>();
        return new EspnSyncService(factory.Object, _uow.Object, new EspnScoreboardParser(), logger.Object, new BroadcastRuleEngine());
    }

    private void Arrange(League league, Season season)
    {
        league.Id = LeagueId;
        season.Id = SeasonId;
        season.LeagueId = LeagueId;
        _uow.Setup(u => u.Seasons.GetAsync(SeasonId)).ReturnsAsync(season);
        _uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(league);
    }

    private static League Nhl() => new() { Code = "nhl", EspnApiPath = "sports/hockey/nhl", SportKey = "hockey" };

    private static Season NhlSeason() => new()
    {
        Year = 2027,
        Name = "Temporada 2026-27",
        StartDate = new DateTime(2026, 9, 15, 0, 0, 0, DateTimeKind.Utc),
        EndDate = new DateTime(2027, 7, 1, 0, 0, 0, DateTimeKind.Utc),
        IsCurrent = true,
        SeasonType = 2
    };

    /// <summary>Respuesta vacia para cualquier URL que no sea un scoreboard (p. ej. el calendario L1).</summary>
    private static string NotScoreboard(HttpRequestMessage request) => "{}";

    private bool Requested(string datesValue) =>
        _requestedUrls.Any(u => u.Contains("/scoreboard") && u.Contains($"dates={datesValue}&"));

    // ── Truncamiento ──────────────────────────────────────────────────────────

    [Fact]
    public async Task SyncFullSeasonAsync_YearResponseHitsEspnLimit_RequestsMonthByMonthAndReturnsUnion()
    {
        // Arrange: dates=2026 llega al tope duro de 1000 eventos (truncado); los meses traen el detalle real.
        Arrange(Nhl(), NhlSeason());
        var truncated = Enumerable.Range(0, EspnEventLimit).Select(i => Event($"trunc-{i}", "2026-10-01T12:00Z")).ToList();
        var service = CreateService(request =>
        {
            var q = Query(request);
            if (!request.RequestUri!.AbsolutePath.EndsWith("/scoreboard")) return NotScoreboard(request);
            if (q.Contains("dates=2026&")) return Scoreboard(truncated);
            if (q.Contains("dates=202610&")) return Scoreboard(Event("oct-1", "2026-10-10T12:00Z"), Event("oct-2", "2026-10-20T12:00Z"));
            if (q.Contains("dates=202611&")) return Scoreboard(Event("nov-1", "2026-11-10T12:00Z"), Event("dup", "2026-11-30T12:00Z"));
            if (q.Contains("dates=202612&")) return Scoreboard(Event("dup", "2026-11-30T12:00Z"), Event("dec-1", "2026-12-05T12:00Z"));
            if (q.Contains("dates=2027&")) return Scoreboard(Event("feb-1", "2027-02-10T12:00Z"));
            return Scoreboard();
        });

        // Act
        var result = await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        for (var month = 1; month <= 12; month++)
            Requested($"2026{month:00}").Should().BeTrue($"el mes {month:00} de 2026 debe pedirse al detectar truncamiento");
        _insertedGameIds.Should().BeEquivalentTo(new[] { "oct-1", "oct-2", "nov-1", "dup", "dec-1", "feb-1" });
        _insertedGameIds.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task SyncFullSeasonAsync_YearResponseBelowLimit_DoesNotRequestMonths()
    {
        // Arrange
        Arrange(Nhl(), NhlSeason());
        var service = CreateService(request =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/scoreboard")) return NotScoreboard(request);
            if (Query(request).Contains("dates=2026&")) return Scoreboard(Event("a", "2026-10-10T12:00Z"));
            if (Query(request).Contains("dates=2027&")) return Scoreboard(Event("b", "2027-02-10T12:00Z"));
            return Scoreboard();
        });

        // Act
        await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        _requestedUrls.Where(u => u.Contains("dates=2026") && !u.Contains("dates=2026&")).Should().BeEmpty();
        _insertedGameIds.Should().BeEquivalentTo(new[] { "a", "b" });
    }

    // ── Ventana de temporada en hockey ───────────────────────────────────────

    [Fact]
    public async Task SyncFullSeasonAsync_Hockey_UsesSeasonWindowAndDropsPreviousSeasonGames()
    {
        // Arrange: dates=2026 mezcla el final de la temporada anterior (feb-2026) con la nueva.
        Arrange(Nhl(), NhlSeason());
        var service = CreateService(request =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/scoreboard")) return NotScoreboard(request);
            if (Query(request).Contains("dates=2026&"))
                return Scoreboard(Event("prev-season", "2026-02-10T12:00Z"), Event("new-oct", "2026-10-05T12:00Z"));
            if (Query(request).Contains("dates=2027&"))
                return Scoreboard(Event("new-mar", "2027-03-01T12:00Z"), Event("after-end", "2027-08-01T12:00Z"));
            return Scoreboard();
        });

        // Act
        await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        Requested("2026").Should().BeTrue("la ventana 2026-09 a 2027-07 abarca dos anios calendario");
        Requested("2027").Should().BeTrue();
        _insertedGameIds.Should().BeEquivalentTo(new[] { "new-oct", "new-mar" });
    }

    [Fact]
    public async Task SyncFullSeasonAsync_HockeyCurrentSeasonWithoutDates_ResolvesWindowFromEspnAndRenamesSeason()
    {
        // Arrange: la temporada aun no guarda ventana; ESPN la publica en leagues[0].season.
        var season = new Season { Year = 2027, Name = "Temporada 2027", IsCurrent = true, SeasonType = 2 };
        Arrange(Nhl(), season);
        var service = CreateService(request =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/scoreboard")) return NotScoreboard(request);
            if (string.IsNullOrEmpty(Query(request)))
                return "{\"leagues\":[{\"season\":{\"startDate\":\"2026-09-15T07:00Z\",\"endDate\":\"2027-07-01T06:59Z\"}}],\"events\":[]}";
            if (Query(request).Contains("dates=2026&")) return Scoreboard(Event("prev", "2026-02-10T12:00Z"), Event("new", "2026-10-05T12:00Z"));
            return Scoreboard();
        });

        // Act
        await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        season.Name.Should().Be("Temporada 2026-27");
        season.StartDate.Should().NotBeNull();
        season.EndDate.Should().NotBeNull();
        _insertedGameIds.Should().BeEquivalentTo(new[] { "new" });
    }

    // ── Pretemporada ──────────────────────────────────────────────────────────

    [Fact]
    public async Task SyncFullSeasonAsync_WindowedBranch_ExcludesPreseasonGames()
    {
        // Arrange
        Arrange(Nhl(), NhlSeason());
        var service = CreateService(request =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/scoreboard")) return NotScoreboard(request);
            if (Query(request).Contains("dates=2026&"))
                return Scoreboard(
                    Event("pre-1", "2026-09-20T12:00Z", "preseason"),
                    Event("reg-1", "2026-10-05T12:00Z", "regular-season"));
            return Scoreboard();
        });

        // Act
        await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        _insertedGameIds.Should().BeEquivalentTo(new[] { "reg-1" });
    }

    // ── Sin cambios: Liga MX y NFL ───────────────────────────────────────────

    [Fact]
    public async Task SyncFullSeasonAsync_LigaMxClausura_KeepsSingleYearRequestAndNoWindowFiltering()
    {
        // Arrange
        var league = new League { Code = "mex.1", EspnApiPath = "sports/soccer/mex.1", SportKey = "soccer" };
        var season = new Season { Year = 2026, Name = "Clausura 2026", IsCurrent = true, SeasonType = 2 };
        Arrange(league, season);
        var service = CreateService(request =>
            Query(request).Contains("dates=2026&")
                ? Scoreboard(Event("mx-1", "2026-02-10T12:00Z", "torneo-clausura"), Event("mx-pre", "2026-01-05T12:00Z", "preseason"))
                : Scoreboard());

        // Act
        await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        _requestedUrls.Should().OnlyContain(u => u.Contains("/scoreboard?dates=2026&limit=1000"));
        _insertedGameIds.Should().BeEquivalentTo(new[] { "mx-1", "mx-pre" });
        season.StartDate.Should().BeNull();
        season.Name.Should().Be("Clausura 2026");
    }

    [Fact]
    public async Task SyncFullSeasonAsync_Nfl_KeepsSingleYearRequestAndNoWindowFiltering()
    {
        // Arrange
        var league = new League { Code = "nfl", EspnApiPath = "sports/football/nfl", SportKey = "football", WeeksCount = 18 };
        var season = new Season { Year = 2026, Name = "Temporada 2026", IsCurrent = true, SeasonType = 2 };
        Arrange(league, season);
        var service = CreateService(request =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/scoreboard")) return NotScoreboard(request);
            return Query(request).Contains("dates=2026&")
                ? Scoreboard(Event("nfl-1", "2026-09-13T17:00Z"), Event("nfl-pre", "2026-08-15T17:00Z", "preseason"))
                : Scoreboard();
        });

        // Act
        await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        _requestedUrls.Where(u => u.Contains("/scoreboard")).Should().OnlyContain(u => u.Contains("dates=2026&limit=1000"));
        _insertedGameIds.Should().BeEquivalentTo(new[] { "nfl-1", "nfl-pre" });
        season.StartDate.Should().BeNull();
    }

    // ── SPEC-033: jornadas de Liga MX (R-5, R-6, R-7, R-8) ───────────────────

    private static League LigaMx() => new()
    {
        Code = "mex.1", EspnApiPath = "sports/soccer/mex.1", SportKey = "soccer", WeeksCount = 17
    };

    private static Season ClausuraSeason() => new()
    {
        Year = 2027, Name = "Clausura 2027", IsCurrent = false, SeasonType = 1
    };

    private static List<(string Id, string Date, string Slug, string Home, string Away)> ClausuraFixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Espn", "clausura-2027.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.EnumerateArray().Select(e => (
            e.GetProperty("id").GetString()!,
            e.GetProperty("date").GetString()!,
            e.GetProperty("slug").GetString()!,
            e.GetProperty("home").GetString()!,
            e.GetProperty("away").GetString()!)).ToList();
    }

    private static string FixtureEvent((string Id, string Date, string Slug, string Home, string Away) g) => $$$"""
        {"id":"{{{g.Id}}}","date":"{{{g.Date}}}","season":{"slug":"{{{g.Slug}}}"},
         "competitions":[{"status":{"type":{"name":"STATUS_SCHEDULED","state":"pre","detail":""}},
           "competitors":[
             {"homeAway":"home","team":{"id":"{{{g.Home}}}","name":"{{{g.Home}}}","abbreviation":"{{{g.Home}}}","displayName":"{{{g.Home}}}"}},
             {"homeAway":"away","team":{"id":"{{{g.Away}}}","name":"{{{g.Away}}}","abbreviation":"{{{g.Away}}}","displayName":"{{{g.Away}}}"}}]}]}
        """;

    private EspnSyncService ClausuraService(IEnumerable<string> events)
    {
        var scoreboard = Scoreboard(events);
        return CreateService(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/scoreboard") && Query(request).Contains("dates=2027&")
                ? scoreboard
                : NotScoreboard(request));
    }

    [Theory]
    [InlineData("Clausura 2027")]
    [InlineData("Torneo de Primavera")] // el nombre se puede editar al crear la temporada
    public async Task SyncFullSeasonAsync_ClausuraCalendar_CreatesSeventeenJornadasOfNineGamesWithAllTeams(string seasonName)
    {
        // Arrange: calendario real de ESPN (153 partidos, 18 equipos). Con el código anterior daba 19 jornadas.
        var season = ClausuraSeason();
        season.Name = seasonName;
        Arrange(LigaMx(), season);
        var fixture = ClausuraFixture();
        var weeks = new List<Week>();
        var matches = new List<Match>();
        _uow.Setup(u => u.Weeks.InsertAsync(It.IsAny<Week>()))
            .Callback<Week>(w => { w.Id = w.WeekNumber; weeks.Add(w); });
        _uow.Setup(u => u.Matches.InsertAsync(It.IsAny<Match>()))
            .Callback<Match>(m => matches.Add(m))
            .ReturnsAsync(true);
        var service = ClausuraService(fixture.Select(FixtureEvent));

        // Act
        var result = await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.IrregularCalendar.Should().BeFalse();
        weeks.Select(w => w.WeekNumber).Should().BeEquivalentTo(Enumerable.Range(1, 17));
        var teamsByGame = fixture.ToDictionary(f => f.Id, f => (f.Home, f.Away));
        var byWeek = matches.GroupBy(m => m.WeekId).ToList();
        byWeek.Should().HaveCount(17);
        foreach (var jornada in byWeek)
        {
            jornada.Should().HaveCount(9);
            var teams = jornada.SelectMany(m => new[] { teamsByGame[m.EspnGameId].Home, teamsByGame[m.EspnGameId].Away }).ToList();
            teams.Should().HaveCount(18);
            teams.Distinct().Should().HaveCount(18);
        }
    }

    [Fact]
    public async Task SyncFullSeasonAsync_ClausuraWithLiguilla_KnockoutGamesStayOutOfEveryJornada()
    {
        // Arrange: un cuarto de final de la liguilla dentro del rango del Clausura (R-7).
        Arrange(LigaMx(), ClausuraSeason());
        var matches = new List<Match>();
        _uow.Setup(u => u.Matches.InsertAsync(It.IsAny<Match>()))
            .Callback<Match>(m => matches.Add(m))
            .ReturnsAsync(true);
        var events = ClausuraFixture().Select(FixtureEvent).ToList();
        events.Add(FixtureEvent(("401999999", "2027-05-12T01:00Z", "apertura---quarterfinals", "ATL", "QRO")));
        var service = ClausuraService(events);

        // Act
        var result = await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        matches.Should().HaveCount(153);
        matches.Should().NotContain(m => m.EspnGameId == "401999999");
    }

    [Fact]
    public async Task SyncFullSeasonAsync_ClausuraCalendarMissingAGame_LoadsAnyWayAndFlagsIrregular()
    {
        // Arrange: sin un partido no hay 9 partidos y 18 equipos en cada jornada (R-8).
        Arrange(LigaMx(), ClausuraSeason());
        var events = ClausuraFixture().Where((_, i) => i != 40).Select(FixtureEvent);
        var service = ClausuraService(events);

        // Act
        var result = await service.SyncFullSeasonAsync(SeasonId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.IrregularCalendar.Should().BeTrue();
    }

    [Fact]
    public async Task SyncWeekAsync_LigaMxGameSavedInAnotherJornada_KeepsJornadaButUpdatesDateAndScore()
    {
        // Arrange: el partido está guardado en la jornada 5; ESPN lo trae en la ventana de la jornada 9.
        Arrange(LigaMx(), ClausuraSeason());
        var week9 = new Week
        {
            Id = 109, SeasonId = SeasonId, WeekNumber = 9,
            StartDate = new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc),
            EndDate   = new DateTime(2027, 3, 4, 0, 0, 0, DateTimeKind.Utc)
        };
        _uow.Setup(u => u.Weeks.GetAsync(109)).ReturnsAsync(week9);
        _uow.Setup(u => u.Weeks.GetAsync(105)).ReturnsAsync(new Week { Id = 105, SeasonId = SeasonId, WeekNumber = 5 });
        var existing = new Match
        {
            EspnGameId = "401944000", WeekId = 105, HomeTeamId = 1, AwayTeamId = 2,
            DateUtc = new DateTime(2027, 1, 20, 20, 0, 0, DateTimeKind.Utc), StatusState = "pre"
        };
        _uow.Setup(u => u.Matches.GetByEspnGameIdAsync("401944000")).ReturnsAsync(existing);
        var scoreboard = Scoreboard(
            """
            {"id":"401944000","date":"2027-03-02T20:00Z","season":{"slug":"torneo-clausura"},
             "competitions":[{"status":{"type":{"name":"STATUS_FINAL","state":"post","detail":"Final"}},
               "competitors":[
                 {"homeAway":"home","score":"2","winner":true,"team":{"id":"1","name":"A","abbreviation":"ATL","displayName":"Atlas"}},
                 {"homeAway":"away","score":"1","team":{"id":"2","name":"B","abbreviation":"QRO","displayName":"Queretaro"}}]}]}
            """);
        var service = CreateService(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/scoreboard") ? scoreboard : NotScoreboard(request));

        // Act
        var result = await service.SyncWeekAsync(109);

        // Assert
        result.IsSuccess.Should().BeTrue();
        existing.WeekId.Should().Be(105);
        existing.DateUtc.Should().Be(new DateTime(2027, 3, 2, 20, 0, 0, DateTimeKind.Utc));
        existing.HomeScore.Should().Be(2);
        existing.AwayScore.Should().Be(1);
        _uow.Verify(u => u.Matches.UpdateAsync(existing), Times.Once);
    }

    [Fact]
    public async Task SyncFullSeasonAsync_SecondSyncWithPostponedJornada_KeepsEveryGameInItsSavedJornada()
    {
        // Arrange: primera carga del calendario real; se guardan jornadas y partidos.
        Arrange(LigaMx(), ClausuraSeason());
        var fixture = ClausuraFixture();
        var weeks = new List<Week>();
        var matches = new List<Match>();
        _uow.Setup(u => u.Weeks.InsertAsync(It.IsAny<Week>()))
            .Callback<Week>(w => { w.Id = 100 + w.WeekNumber; w.Active = true; weeks.Add(w); });
        _uow.Setup(u => u.Matches.InsertAsync(It.IsAny<Match>()))
            .Callback<Match>(m => matches.Add(m))
            .ReturnsAsync(true);
        await ClausuraService(fixture.Select(FixtureEvent)).SyncFullSeasonAsync(SeasonId);
        var before = matches.ToDictionary(m => m.EspnGameId, m => m.WeekId);

        // La jornada 5 completa se pospone a las fechas de la jornada 9: sin las jornadas guardadas,
        // los partidos de la 6 ocuparían la 5.
        var moved = matches.Where(m => m.WeekId == 105).ToList();
        var movedIds = moved.Select(m => m.EspnGameId).ToHashSet();
        var newDate = matches.Where(m => m.WeekId == 109).Max(m => m.DateUtc);
        var rescheduled = fixture
            .Select(g => movedIds.Contains(g.Id) ? g with { Date = newDate.ToString("yyyy-MM-ddTHH:mm") + "Z" } : g);
        _uow.Setup(u => u.Weeks.GetBySeasonIdAsync(SeasonId)).ReturnsAsync(weeks);
        _uow.Setup(u => u.Weeks.GetAsync(It.IsAny<int>())).ReturnsAsync((int id) => weeks.First(w => w.Id == id));
        _uow.Setup(u => u.Matches.GetBySeasonIdAsync(SeasonId)).ReturnsAsync(matches.ToList());
        _uow.Setup(u => u.Matches.GetByEspnGameIdAsync(It.IsAny<string>()))
            .ReturnsAsync((string id) => matches.FirstOrDefault(m => m.EspnGameId == id));

        // Act
        var result = await ClausuraService(rescheduled.Select(FixtureEvent)).SyncFullSeasonAsync(SeasonId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.IrregularCalendar.Should().BeFalse();
        matches.Should().HaveCount(153);
        matches.ToDictionary(m => m.EspnGameId, m => m.WeekId).Should().BeEquivalentTo(before);
        moved.Should().HaveCount(9).And.OnlyContain(m => m.DateUtc == newDate);
    }

    [Fact]
    public async Task SyncWeekAsync_LigaMxOnlyKnockoutGamesInWindow_DoesNotAddThemToTheJornada()
    {
        // Arrange: en la ventana de la jornada 17 ESPN solo trae un cuarto de final (R-7).
        Arrange(LigaMx(), ClausuraSeason());
        _uow.Setup(u => u.Weeks.GetAsync(117)).ReturnsAsync(new Week
        {
            Id = 117, SeasonId = SeasonId, WeekNumber = 17,
            StartDate = new DateTime(2027, 5, 10, 0, 0, 0, DateTimeKind.Utc),
            EndDate   = new DateTime(2027, 5, 14, 0, 0, 0, DateTimeKind.Utc)
        });
        var scoreboard = Scoreboard(FixtureEvent(("401999999", "2027-05-12T01:00Z", "clausura---quarterfinals", "ATL", "QRO")));
        var service = CreateService(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/scoreboard") ? scoreboard : NotScoreboard(request));

        // Act
        var result = await service.SyncWeekAsync(117);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Be("No se encontraron partidos para esta jornada en ESPN.");
        _uow.Verify(u => u.Matches.InsertAsync(It.IsAny<Match>()), Times.Never);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
