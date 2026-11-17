using FluentAssertions;
using UseCases.Esports;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

public class PandaScoreJsonMapperTests
{
    [Fact]
    public void ParseMatches_LlaveLecSummer2026_MapeaOchoPartidosYAristasDeLlave()
    {
        // Arrange
        var json = FixtureLoader.ReadAllText("bracket_lec_summer2026_playoffs_21813.json");

        // Act
        var matches = PandaScoreJsonMapper.ParseMatches(json);

        // Assert
        matches.Should().HaveCount(8);

        var grandFinal = matches.Single(m => m.Id == 1661676);
        grandFinal.NumberOfGames.Should().Be(5);
        grandFinal.PreviousMatches.Should().HaveCount(2);
        grandFinal.PreviousMatches.Should().Contain(p => p.Type == "winner" && p.MatchId == 1661675);
        grandFinal.PreviousMatches.Should().Contain(p => p.Type == "winner" && p.MatchId == 1661677);
        grandFinal.ModifiedAtUtc.Kind.Should().Be(DateTimeKind.Utc);

        var lowerQuarterfinal2 = matches.Single(m => m.Id == 1661680);
        lowerQuarterfinal2.NumberOfGames.Should().Be(5);
        lowerQuarterfinal2.PreviousMatches.Should().ContainSingle(p => p.Type == "loser" && p.MatchId == 1661674);
    }

    [Fact]
    public void ParseStandings_LecSummer2026Regular_MapeaDiezFilasYPrimerLugarKc()
    {
        // Arrange
        var json = FixtureLoader.ReadAllText("standings_lec_summer2026_regular_21344.json");

        // Act
        var standings = PandaScoreJsonMapper.ParseStandings(json);

        // Assert
        standings.Should().HaveCount(10);

        var leader = standings.Single(s => s.Rank == 1);
        leader.Acronym.Should().Be("KC");
        leader.Wins.Should().Be(9);
        leader.Losses.Should().Be(0);
    }

    [Fact]
    public void ParseStandings_Worlds2026Swiss_MapeaDieciseisFilasConEmpatesEnRank()
    {
        // Arrange
        var json = FixtureLoader.ReadAllText("standings_worlds2026_swiss_22047.json");

        // Act
        var standings = PandaScoreJsonMapper.ParseStandings(json);

        // Assert
        standings.Should().HaveCount(16);
        standings[0].Rank.Should().Be(1);
        standings[0].Acronym.Should().Be("GEN");
        standings[1].Rank.Should().Be(1);
        standings[1].Acronym.Should().Be("DK");
        standings[2].Rank.Should().Be(3);
    }

    [Fact]
    public void ParseMatches_Worlds2026Swiss_MapeaTreintaYTresPartidosPorBestOf()
    {
        // Arrange
        var json = FixtureLoader.ReadAllText("matches_worlds2026_swiss_22047.json");

        // Act
        var matches = PandaScoreJsonMapper.ParseMatches(json);

        // Assert
        matches.Should().HaveCount(33);
        matches.Count(m => m.NumberOfGames == 1).Should().Be(20);
        matches.Count(m => m.NumberOfGames == 3).Should().Be(13);
    }

    [Fact]
    public void ParseTournaments_Lck2026Serie_MapeaSeisTorneosYHasBracket()
    {
        // Arrange
        var json = FixtureLoader.ReadAllText("tournaments_lck_2026_serie_10419.json");

        // Act
        var tournaments = PandaScoreJsonMapper.ParseTournaments(json);

        // Assert
        tournaments.Should().HaveCount(6);
        tournaments.Single(t => t.Name == "Road to MSI").HasBracket.Should().BeTrue();
        tournaments.Single(t => t.Name == "Play-In").HasBracket.Should().BeTrue();
        tournaments.Single(t => t.Name == "Playoffs").HasBracket.Should().BeTrue();
        tournaments.Single(t => t.Name == "Rounds 1-2").HasBracket.Should().BeFalse();
    }

    [Fact]
    public void ParseMatches_ConCamposAusentesYOponenteNulo_TomaValoresPorDefectoSinLanzar()
    {
        // Arrange
        const string json = """
        [
          {
            "id": 999,
            "opponents": [
              { "type": "Team", "opponent": null },
              { "type": "Team", "opponent": { "id": 50, "acronym": "T1", "name": "T1" } }
            ]
          }
        ]
        """;

        // Act
        var matches = PandaScoreJsonMapper.ParseMatches(json);

        // Assert
        matches.Should().ContainSingle();
        var match = matches[0];
        match.Id.Should().Be(999);
        match.ScheduledAtUtc.Should().BeNull();
        match.WinnerTeamId.Should().BeNull();
        match.Results.Should().BeEmpty();
        match.PreviousMatches.Should().BeEmpty();
        match.ModifiedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        match.Opponents.Should().ContainSingle(o => o.TeamId == 50 && o.Acronym == "T1");
    }

    [Fact]
    public void ParseSeries_ConCamposOpcionalesNulos_MapeaFechasUtc()
    {
        // Arrange
        const string json = """
        [
          {
            "id": 11014,
            "league_id": 297,
            "full_name": "2026",
            "year": 2026,
            "season": null,
            "begin_at": "2026-10-15T08:00:00Z",
            "end_at": "2026-11-15T00:02:00Z"
          }
        ]
        """;

        // Act
        var series = PandaScoreJsonMapper.ParseSeries(json);

        // Assert
        series.Should().ContainSingle();
        var serie = series[0];
        serie.Id.Should().Be(11014);
        serie.LeagueId.Should().Be(297);
        serie.FullName.Should().Be("2026");
        serie.Year.Should().Be(2026);
        serie.Season.Should().BeNull();
        serie.BeginAtUtc.Should().NotBeNull();
        serie.BeginAtUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
        serie.EndAtUtc.Should().NotBeNull();
        serie.EndAtUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }
}
