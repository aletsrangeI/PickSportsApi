using Domain.Common;
using DTO.Providers;
using FluentAssertions;
using UseCases.Esports;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

public class LolStageClassifierTests
{
    private readonly LolStageClassifier _classifier = new();

    [Fact]
    public void Classify_LecRegularSeason_DevuelveRoundRobin()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("matches_lec_summer2026_regular_21344.json"));

        // Act
        var kind = _classifier.Classify("Regular Season", hasBracket: false, matches);

        // Assert
        kind.Should().Be(StageKinds.RoundRobin);
    }

    [Fact]
    public void Classify_WorldsGroupStageSinLlave_DevuelveSwiss()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("matches_worlds2026_swiss_22047.json"));

        // Act
        var kind = _classifier.Classify("Group Stage", hasBracket: false, matches);

        // Assert
        kind.Should().Be(StageKinds.Swiss);
    }

    [Fact]
    public void Classify_LckRounds1Y2_DevuelveRoundRobin()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("matches_lck_2026_rounds1-2_20577.json"));

        // Act
        var kind = _classifier.Classify("Rounds 1-2", hasBracket: false, matches);

        // Assert
        kind.Should().Be(StageKinds.RoundRobin);
    }

    [Fact]
    public void Classify_LecPlayoffsConLowerBracket_DevuelveDoubleElim()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("bracket_lec_summer2026_playoffs_21813.json"));

        // Act
        var kind = _classifier.Classify("Playoffs", hasBracket: true, matches);

        // Assert
        kind.Should().Be(StageKinds.DoubleElim);
    }

    [Fact]
    public void Classify_WorldsPlayoffsSinLowerBracket_DevuelveSingleElim()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("bracket_worlds2026_playoffs_22048.json"));

        // Act
        var kind = _classifier.Classify("Playoffs", hasBracket: true, matches);

        // Assert
        kind.Should().Be(StageKinds.SingleElim);
    }

    [Fact]
    public void Classify_WorldsPlayIn_DevuelvePlayIn()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("bracket_worlds2026_playin_22046.json"));

        // Act
        var kind = _classifier.Classify("Play-In", hasBracket: true, matches);

        // Assert
        kind.Should().Be(StageKinds.PlayIn);
    }

    [Fact]
    public void Classify_TorneoDeGrupoDistintoAGroupStageSinLlave_DevuelveGroups()
    {
        // Arrange
        var now = new DateTime(2026, 7, 1, 8, 0, 0, DateTimeKind.Utc);
        var matches = new[]
        {
            new ProviderMatchDto(
                Id: 1,
                Name: "GEN vs T1",
                ScheduledAtUtc: now,
                Status: "not_started",
                NumberOfGames: 3,
                TournamentId: 10,
                SerieId: 1,
                LeagueId: 293,
                Opponents: Array.Empty<ProviderOpponentDto>(),
                Results: Array.Empty<ProviderResultDto>(),
                WinnerTeamId: null,
                PreviousMatches: Array.Empty<ProviderPrevMatchDto>(),
                Forfeit: false,
                ModifiedAtUtc: now)
        };

        // Act
        var kind = _classifier.Classify("Round 3-4 Rise Group", hasBracket: false, matches);

        // Assert
        kind.Should().Be(StageKinds.Groups);
    }

    [Fact]
    public void Classify_SinPartidosYSinLlave_DevuelveRoundRobinYNoSwiss()
    {
        // Arrange
        var matches = Array.Empty<ProviderMatchDto>();

        // Act
        var kind = _classifier.Classify("Group Stage", hasBracket: false, matches);

        // Assert
        kind.Should().Be(StageKinds.RoundRobin);
    }
}
