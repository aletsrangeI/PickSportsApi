using Domain.Entities;
using Domain.Enums;
using FluentAssertions;
using UseCases.Quinielas;
using Match = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-036 R1-R3: ventana para eliminar integrantes.</summary>
public class MemberRemovalWindowTests
{
    private static readonly DateTime Now = new(2027, 1, 8, 1, 0, 0, DateTimeKind.Utc);

    private static Quiniela NewQuiniela() => new()
    {
        Id = 1,
        QuinielaType = QuinielaType.Sports,
        IsActive = true,
        SeasonId = 7,
    };

    private static Season NewSeason() => new() { Id = 7 };

    private static Week NewWeek(string status = "PUBLISHED", DateTime? firstGame = null, params Match[] matches) => new()
    {
        SeasonId = 7,
        WeekNumber = 1,
        Status = status,
        FirstGameUtc = firstGame,
        Matches = matches.ToList(),
    };

    private static Match NewMatch(DateTime dateUtc, string state = "pre") => new() { DateUtc = dateUtc, StatusState = state };

    [Fact]
    public void IsOpen_BeforeFirstMatch_ReturnsTrue()
    {
        // Arrange
        var weeks = new[] { NewWeek(firstGame: Now.AddSeconds(1), matches: NewMatch(Now.AddSeconds(1))) };

        // Act
        var open = MemberRemovalWindow.IsOpen(NewQuiniela(), NewSeason(), weeks, Now);

        // Assert
        open.Should().BeTrue();
    }

    [Fact]
    public void IsOpen_WithoutWeeks_ReturnsTrue()
    {
        // Act
        var open = MemberRemovalWindow.IsOpen(NewQuiniela(), NewSeason(), Array.Empty<Week>(), Now);

        // Assert
        open.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    public void IsOpen_MatchDateBoundary(int secondsFromNow, bool expected)
    {
        // Arrange: sin FirstGameUtc, decide solo la fecha del partido.
        var weeks = new[] { NewWeek(matches: NewMatch(Now.AddSeconds(secondsFromNow))) };

        // Act
        var open = MemberRemovalWindow.IsOpen(NewQuiniela(), NewSeason(), weeks, Now);

        // Assert
        open.Should().Be(expected);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void IsOpen_FirstGameBoundary(int secondsFromNow, bool expected)
    {
        // Arrange
        var weeks = new[] { NewWeek(firstGame: Now.AddSeconds(secondsFromNow)) };

        // Act
        var open = MemberRemovalWindow.IsOpen(NewQuiniela(), NewSeason(), weeks, Now);

        // Assert
        open.Should().Be(expected);
    }

    [Theory]
    [InlineData("LOCKED")]
    [InlineData("SCORED")]
    public void IsOpen_WeekLockedOrScored_ReturnsFalse(string status)
    {
        // Arrange: aunque la fecha del partido siga en el futuro.
        var weeks = new[] { NewWeek(status, matches: NewMatch(Now.AddDays(3))) };

        // Act
        var open = MemberRemovalWindow.IsOpen(NewQuiniela(), NewSeason(), weeks, Now);

        // Assert
        open.Should().BeFalse();
    }

    [Theory]
    [InlineData("in")]
    [InlineData("post")]
    public void IsOpen_PublishedWeekWithStartedMatch_ReturnsFalse(string state)
    {
        // Arrange
        var weeks = new[] { NewWeek(matches: NewMatch(Now.AddDays(3), state)) };

        // Act
        var open = MemberRemovalWindow.IsOpen(NewQuiniela(), NewSeason(), weeks, Now);

        // Assert
        open.Should().BeFalse();
    }

    [Fact]
    public void IsOpen_StartedMatchInLaterWeek_ReturnsFalse()
    {
        // Arrange: entre jornadas de un torneo en marcha.
        var weeks = new[]
        {
            NewWeek(matches: NewMatch(Now.AddDays(3))),
            NewWeek(matches: new[] { NewMatch(Now.AddDays(4)), NewMatch(Now.AddDays(-1)) }),
        };

        // Act
        var open = MemberRemovalWindow.IsOpen(NewQuiniela(), NewSeason(), weeks, Now);

        // Assert
        open.Should().BeFalse();
    }

    [Fact]
    public void IsOpen_ArchivedQuiniela_ReturnsFalse()
    {
        // Arrange
        var quiniela = NewQuiniela();
        quiniela.IsActive = false;
        quiniela.ArchivedAt = Now.AddDays(-1);

        // Act
        var open = MemberRemovalWindow.IsOpen(quiniela, NewSeason(), Array.Empty<Week>(), Now);

        // Assert
        open.Should().BeFalse();
    }

    [Fact]
    public void IsOpen_FinishedSeason_ReturnsFalse()
    {
        // Arrange
        var season = NewSeason();
        season.IsFinished = true;

        // Act
        var open = MemberRemovalWindow.IsOpen(NewQuiniela(), season, Array.Empty<Week>(), Now);

        // Assert
        open.Should().BeFalse();
    }

    [Fact]
    public void IsOpen_CustomEvents_ReturnsFalse()
    {
        // Arrange
        var quiniela = NewQuiniela();
        quiniela.QuinielaType = QuinielaType.CustomEvents;

        // Act
        var open = MemberRemovalWindow.IsOpen(quiniela, NewSeason(), Array.Empty<Week>(), Now);

        // Assert
        open.Should().BeFalse();
    }

    [Fact]
    public void IsOpen_WithoutSeasonId_ReturnsFalse()
    {
        // Arrange
        var quiniela = NewQuiniela();
        quiniela.SeasonId = null;

        // Act
        var open = MemberRemovalWindow.IsOpen(quiniela, NewSeason(), Array.Empty<Week>(), Now);

        // Assert
        open.Should().BeFalse();
    }

    [Fact]
    public void IsOpen_SeasonNotFound_ReturnsFalse()
    {
        // Act
        var open = MemberRemovalWindow.IsOpen(NewQuiniela(), null, Array.Empty<Week>(), Now);

        // Assert
        open.Should().BeFalse();
    }
}
