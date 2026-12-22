using System.Text.Json;
using UseCases.Espn;

namespace PickSportsApi.UnitTests.UseCasesTests;

public class EspnScoreboardParserTests
{
    private readonly EspnScoreboardParser _parser = new();

    // ─── JSON fixtures ────────────────────────────────────────────────────────

    private const string PostponedJson = """
    {
      "events": [
        {
          "id": "600001",
          "date": "2026-03-15T02:00:00Z",
          "week": { "number": 10 },
          "competitions": [
            {
              "status": {
                "type": {
                  "name": "STATUS_POSTPONED",
                  "state": "pre",
                  "detail": "Postponed"
                }
              },
              "venue": { "fullName": "Estadio Azteca", "address": { "city": "Ciudad de México" } },
              "competitors": [
                {
                  "homeAway": "home", "score": "0", "winner": false,
                  "team": { "id": "10", "name": "América", "abbreviation": "AME", "displayName": "Club América" }
                },
                {
                  "homeAway": "away", "score": "0", "winner": false,
                  "team": { "id": "11", "name": "Chivas", "abbreviation": "GDL", "displayName": "Chivas Guadalajara" }
                }
              ]
            }
          ]
        }
      ]
    }
    """;

    private const string FinalJson = """
    {
      "events": [
        {
          "id": "600002",
          "date": "2026-03-22T02:00:00Z",
          "week": { "number": 11 },
          "competitions": [
            {
              "status": {
                "type": { "name": "STATUS_FINAL", "state": "post", "detail": "Final" }
              },
              "competitors": [
                {
                  "homeAway": "home", "score": "2", "winner": true,
                  "team": { "id": "10", "name": "América", "abbreviation": "AME", "displayName": "Club América" }
                },
                {
                  "homeAway": "away", "score": "1", "winner": false,
                  "team": { "id": "11", "name": "Chivas", "abbreviation": "GDL", "displayName": "Chivas Guadalajara" }
                }
              ]
            }
          ]
        }
      ]
    }
    """;

    private const string TieJson = """
    {
      "events": [
        {
          "id": "600003",
          "date": "2026-03-22T02:00:00Z",
          "competitions": [
            {
              "status": {
                "type": { "name": "STATUS_FINAL", "state": "post", "detail": "Final" }
              },
              "competitors": [
                {
                  "homeAway": "home", "score": "1", "winner": false,
                  "team": { "id": "10", "name": "A", "abbreviation": "AAA", "displayName": "Equipo A" }
                },
                {
                  "homeAway": "away", "score": "1", "winner": false,
                  "team": { "id": "11", "name": "B", "abbreviation": "BBB", "displayName": "Equipo B" }
                }
              ]
            }
          ]
        }
      ]
    }
    """;

    private const string CanceledJson = """
    {
      "events": [
        {
          "id": "600004",
          "date": "2026-04-01T02:00:00Z",
          "competitions": [
            {
              "status": {
                "type": { "name": "STATUS_CANCELED", "state": "pre", "detail": "Canceled" }
              },
              "competitors": [
                {
                  "homeAway": "home", "score": "0", "winner": false,
                  "team": { "id": "10", "name": "A", "abbreviation": "AAA", "displayName": "Equipo A" }
                },
                {
                  "homeAway": "away", "score": "0", "winner": false,
                  "team": { "id": "11", "name": "B", "abbreviation": "BBB", "displayName": "Equipo B" }
                }
              ]
            }
          ]
        }
      ]
    }
    """;

    // ─── Tests ────────────────────────────────────────────────────────────────

    [Fact]
    public void ParseScoreboard_WithPostponedStatus_SetsCorrectState()
    {
        var games = _parser.ParseScoreboard(PostponedJson);

        Assert.Single(games);
        var game = games[0];
        Assert.Equal("postponed", game.StatusState);
        // CRÍTICO: partido pospuesto NUNCA debe tener ganador asignado
        Assert.Null(game.WinnerAbbr);
    }

    [Fact]
    public void ParseScoreboard_WithPostponedStatus_KeepsOriginalWeekNumber()
    {
        // El partido pospuesto DEBE mantener su semana original (no moverse)
        var games = _parser.ParseScoreboard(PostponedJson);
        Assert.Single(games);
        Assert.Equal(10, games[0].EspnWeekNumber);
    }

    [Fact]
    public void ParseScoreboard_WithFinalStatus_MapsScoresAndWinnerCorrectly()
    {
        var games = _parser.ParseScoreboard(FinalJson);

        Assert.Single(games);
        var game = games[0];
        Assert.Equal("post", game.StatusState);
        Assert.Equal(2, game.HomeScore);
        Assert.Equal(1, game.AwayScore);
        Assert.Equal("AME", game.WinnerAbbr);
    }

    [Fact]
    public void ParseScoreboard_TieGame_SetsWinnerAsEmpate()
    {
        var games = _parser.ParseScoreboard(TieJson);

        Assert.Single(games);
        Assert.Equal("EMPATE", games[0].WinnerAbbr);
    }

    [Fact]
    public void ParseScoreboard_CanceledStatus_TreatsAsPostponed()
    {
        // STATUS_CANCELED debe tratarse como postponed, nunca como post
        var games = _parser.ParseScoreboard(CanceledJson);

        Assert.Single(games);
        Assert.Equal("postponed", games[0].StatusState);
        Assert.Null(games[0].WinnerAbbr);
    }

    [Fact]
    public void ParseScoreboard_EmptyEvents_ReturnsEmptyList()
    {
        var games = _parser.ParseScoreboard("{\"events\":[]}");
        Assert.Empty(games);
    }

    [Fact]
    public void ParseScoreboard_InvalidJson_ReturnsEmptyList()
    {
        // Cuando events no existe, retorna vacío sin excepción
        var games = _parser.ParseScoreboard("{\"other\":\"data\"}");
        Assert.Empty(games);
    }

    [Fact]
    public void GroupByWeek_UsesEspnWeekNumberWhenAvailable()
    {
        var games = _parser.ParseScoreboard(FinalJson);
        var grouped = _parser.GroupByWeek(games);

        // El partido de FinalJson tiene week.number = 11
        Assert.True(grouped.ContainsKey(11));
        Assert.Single(grouped[11]);
    }

    [Fact]
    public void ParseCalendar_NflRefOnlyItems_ReturnsNoWeeksAndExposesRefsToResolve()
    {
        // Arrange: forma real del endpoint core de ESPN para NFL
        const string json = "{\"count\":2,\"items\":[" +
            "{\"$ref\":\"http://sports.core.api.espn.com/v2/sports/football/leagues/nfl/seasons/2026/types/2/weeks/1?lang=en\"}," +
            "{\"$ref\":\"http://sports.core.api.espn.com/v2/sports/football/leagues/nfl/seasons/2026/types/2/weeks/2?lang=en\"}]}";

        // Act
        var weeks = _parser.ParseCalendar(json);
        var refs = _parser.ExtractCalendarRefs(json);

        // Assert
        Assert.Empty(weeks);
        Assert.Equal(2, refs.Count);
        Assert.EndsWith("weeks/1?lang=en", refs[0]);
    }

    [Fact]
    public void ParseCalendarWeek_ResolvedNflWeek_ReadsNumberAndRealDates()
    {
        // Arrange
        const string json = "{\"number\":1,\"startDate\":\"2026-09-06T07:00Z\",\"endDate\":\"2026-09-16T06:59Z\",\"text\":\"Week 1\"}";

        // Act
        var week = _parser.ParseCalendarWeek(json);

        // Assert
        Assert.NotNull(week);
        Assert.Equal(1, week!.WeekNumber);
        Assert.Equal(new DateTime(2026, 9, 6, 7, 0, 0, DateTimeKind.Utc), week.StartDate.ToUniversalTime());
        Assert.Equal(2026, week.EndDate.Year);
    }

    [Fact]
    public void ExtractCalendarRefs_ItemsWithInlineDates_ReturnsNothing()
    {
        // Arrange: si el calendario ya trae fechas no hay nada que resolver
        const string json = "{\"items\":[{\"number\":1,\"startDate\":\"2026-09-06T07:00Z\",\"endDate\":\"2026-09-16T06:59Z\"}]}";

        // Act + Assert
        Assert.Empty(_parser.ExtractCalendarRefs(json));
        Assert.Single(_parser.ParseCalendar(json));
    }

    [Fact]
    public void GroupByWeek_SeasonCrossingNewYear_NumbersWeeksInChronologicalOrder()
    {
        // Arrange: Champions 2026-27, sin número de jornada ESPN (EspnWeekNumber = 0)
        ParsedGame Game(string id, DateTime utc) => new() { EspnGameId = id, DateUtc = utc };
        var games = new List<ParsedGame>
        {
            Game("jan", new DateTime(2027, 1, 20, 20, 0, 0, DateTimeKind.Utc)),
            Game("sep", new DateTime(2026, 9, 15, 20, 0, 0, DateTimeKind.Utc)),
            Game("dec", new DateTime(2026, 12, 9, 20, 0, 0, DateTimeKind.Utc))
        };

        // Act
        var grouped = _parser.GroupByWeek(games);

        // Assert: septiembre -> 1, diciembre -> 2, enero (ISO semana 3 de 2027) -> 3
        Assert.Equal("sep", grouped[1].Single().EspnGameId);
        Assert.Equal("dec", grouped[2].Single().EspnGameId);
        Assert.Equal("jan", grouped[3].Single().EspnGameId);
    }

    [Theory]
    [InlineData("401877045", 1)]  // Necaxa vs Atlante (Jornada 1)
    [InlineData("401876984", 7)]  // Toluca at Puebla (Jornada 7 reprogramado)
    [InlineData("401876966", 9)]  // Santos at Toluca (Jornada 9)
    [InlineData("401876964", 10)] // Jornada 10
    [InlineData("401876955", 11)] // Jornada 11
    [InlineData("401877054", 17)] // Jornada 17
    [InlineData("401840815", 1)]  // Clausura Jornada 1
    public void ResolveLigaMxJornada_MapsToOfficialJornadaCorrectly(string espnGameId, int expectedJornada)
    {
        var jornada = EspnScoreboardParser.ResolveLigaMxJornada(espnGameId);
        Assert.Equal(expectedJornada, jornada);
    }

    // ─── SPEC-033: jornadas de Liga MX sin ID conocido (R-5, R-6, R-8) ────────

    private static List<ParsedGame> LoadClausura2027Games()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Espn", "clausura-2027.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.EnumerateArray().Select(e => new ParsedGame
        {
            EspnGameId = e.GetProperty("id").GetString()!,
            DateUtc    = e.GetProperty("date").GetDateTime(),
            SeasonSlug = e.GetProperty("slug").GetString(),
            HomeTeam   = Team(e.GetProperty("home").GetString()!),
            AwayTeam   = Team(e.GetProperty("away").GetString()!)
        }).ToList();
    }

    private static ParsedTeam Team(string abbreviation) => new()
    {
        EspnTeamId   = abbreviation,
        Name         = abbreviation,
        Abbreviation = abbreviation,
        DisplayName  = abbreviation
    };

    private static ParsedGame Game(string id, string isoDate, string home, string away) => new()
    {
        EspnGameId = id,
        DateUtc    = DateTime.Parse(isoDate, System.Globalization.CultureInfo.InvariantCulture,
                         System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal),
        SeasonSlug = "torneo-clausura",
        HomeTeam   = Team(home),
        AwayTeam   = Team(away)
    };

    [Fact]
    public void AssignLigaMxJornadas_ClausuraCalendar_IsRegularWith17JornadasOf9Games()
    {
        // Arrange
        var games = LoadClausura2027Games();
        var firstNineByDate = games
            .OrderBy(g => g.DateUtc).ThenBy(g => g.EspnGameId, StringComparer.Ordinal)
            .Take(9).Select(g => g.EspnGameId).ToList();

        // Act
        var regular = EspnScoreboardParser.AssignLigaMxJornadas(games, new Dictionary<string, int>());

        // Assert
        Assert.True(regular);
        var byWeek = games.GroupBy(g => g.EspnWeekNumber).ToDictionary(g => g.Key, g => g.ToList());
        Assert.Equal(Enumerable.Range(1, 17), byWeek.Keys.OrderBy(k => k));
        foreach (var week in byWeek.Values)
        {
            Assert.Equal(9, week.Count);
            Assert.Equal(18, week.SelectMany(g => new[] { g.HomeTeam.EspnTeamId, g.AwayTeam.EspnTeamId }).Distinct().Count());
        }
        Assert.Equal(firstNineByDate.OrderBy(id => id), byWeek[1].Select(g => g.EspnGameId).OrderBy(id => id));
    }

    [Fact]
    public void AssignLigaMxJornadas_RescheduledGameWithCompleteKnownWeeks_KeepsJornadaAndOthersUnchanged()
    {
        // Arrange: calendario base y jornadas ya guardadas de cada partido.
        var baseline = LoadClausura2027Games();
        EspnScoreboardParser.AssignLigaMxJornadas(baseline, new Dictionary<string, int>());
        var expected = baseline.ToDictionary(g => g.EspnGameId, g => g.EspnWeekNumber);
        var known = new Dictionary<string, int>(expected);

        var games = LoadClausura2027Games();
        var moved = games.First(g => expected[g.EspnGameId] == 5);
        moved.DateUtc = games.First(g => expected[g.EspnGameId] == 9).DateUtc.AddDays(3);

        // Act
        var regular = EspnScoreboardParser.AssignLigaMxJornadas(games, known);

        // Assert
        Assert.True(regular);
        Assert.Equal(5, moved.EspnWeekNumber);
        foreach (var g in games)
            Assert.Equal(expected[g.EspnGameId], g.EspnWeekNumber);
    }

    [Fact]
    public void AssignLigaMxJornadas_CalendarMissingAGame_ReturnsFalse()
    {
        // Arrange: sin un partido faltan slots de equipos; el calendario no puede quedar completo.
        var games = LoadClausura2027Games();
        games.RemoveAt(40);

        // Act
        var regular = EspnScoreboardParser.AssignLigaMxJornadas(games, new Dictionary<string, int>());

        // Assert
        Assert.False(regular);
    }

    [Fact]
    public void AssignLigaMxJornadas_EmptyList_ReturnsTrue()
    {
        var regular = EspnScoreboardParser.AssignLigaMxJornadas(new List<ParsedGame>(), new Dictionary<string, int>());

        Assert.True(regular);
    }

    [Fact]
    public void AssignLigaMxJornadas_IdsFrom2026_OverrideKnownWeeks()
    {
        // Arrange: el ID de Clausura 2026 (jornada 1) y el de Apertura 2026 (jornada 16) mandan sobre knownWeeks.
        var games = new List<ParsedGame>
        {
            Game("401840815", "2026-01-05T12:00Z", "AAA", "BBB"),
            Game("401876902", "2026-07-10T12:00Z", "CCC", "DDD")
        };
        var known = new Dictionary<string, int> { ["401840815"] = 7, ["401876902"] = 3 };

        // Act
        EspnScoreboardParser.AssignLigaMxJornadas(games, known);

        // Assert
        Assert.Equal(1, games[0].EspnWeekNumber);
        Assert.Equal(16, games[1].EspnWeekNumber);
    }
}
