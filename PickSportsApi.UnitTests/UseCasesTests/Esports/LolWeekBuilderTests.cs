using Domain.Common;
using DTO.Providers;
using FluentAssertions;
using UseCases.Esports;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

public class LolWeekBuilderTests
{
    private readonly LolWeekBuilder _builder = new();

    [Fact]
    public void Build_LckRounds1Y2_Agrupa90PartidosSinHuecosDeTresDiasDentroDeJornada()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("matches_lck_2026_rounds1-2_20577.json"));
        var byId = matches.ToDictionary(m => m.Id);

        // Act
        var weeks = _builder.Build(StageKinds.RoundRobin, matches, bracket: null);

        // Assert
        weeks.Should().NotBeEmpty();

        var allIds = weeks.SelectMany(w => w.MatchIds).ToList();
        allIds.Should().HaveCount(90);
        allIds.Should().OnlyHaveUniqueItems();

        for (var w = 0; w < weeks.Count; w++)
        {
            var week = weeks[w];
            week.Order.Should().Be(w + 1);
            week.Label.Should().Be($"Semana {w + 1}");

            var weekDates = week.MatchIds
                .Select(id => byId[id].ScheduledAtUtc!.Value.Date)
                .ToList();

            for (var i = 1; i < weekDates.Count; i++)
            {
                (weekDates[i] - weekDates[i - 1]).Days.Should().BeLessThan(3);
            }

            if (w > 0)
            {
                var prevLastDate = byId[weeks[w - 1].MatchIds[^1]].ScheduledAtUtc!.Value.Date;
                var currFirstDate = weekDates[0];
                (currFirstDate - prevLastDate).Days.Should().BeGreaterThanOrEqualTo(3);
            }
        }
    }

    [Fact]
    public void Build_LecRegularSeason_PrimeraJornadaSoloContienePartidosDel24Al26DeJulio()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("matches_lec_summer2026_regular_21344.json"));
        var byId = matches.ToDictionary(m => m.Id);
        var startDate = new DateTime(2026, 7, 24);
        var endDate = new DateTime(2026, 7, 26);

        // Act
        var weeks = _builder.Build(StageKinds.RoundRobin, matches, bracket: null);

        // Assert
        weeks.Should().NotBeEmpty();
        weeks.SelectMany(w => w.MatchIds).Should().HaveCount(45);

        var firstWeek = weeks[0];
        firstWeek.Order.Should().Be(1);
        firstWeek.Label.Should().Be("Semana 1");

        var firstWeekIds = firstWeek.MatchIds.ToHashSet();
        var expectedFirstWeekIds = matches
            .Where(m => m.ScheduledAtUtc!.Value.Date >= startDate && m.ScheduledAtUtc!.Value.Date <= endDate)
            .Select(m => m.Id)
            .ToHashSet();

        firstWeekIds.Should().BeEquivalentTo(expectedFirstWeekIds);
        firstWeek.MatchIds.Select(id => byId[id].ScheduledAtUtc!.Value).Should().BeInAscendingOrder();
    }

    [Fact]
    public void Build_WorldsSwiss_Reparte33PartidosEnRondasSuizas()
    {
        // Arrange
        var matches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("matches_worlds2026_swiss_22047.json"));

        // Act
        var weeks = _builder.Build(StageKinds.Swiss, matches, bracket: null);

        // Assert
        weeks.Should().HaveCount(5);
        var allIds = weeks.SelectMany(w => w.MatchIds).ToList();
        allIds.Should().HaveCount(33);
        allIds.Should().OnlyHaveUniqueItems();

        for (var i = 0; i < weeks.Count; i++)
        {
            weeks[i].Order.Should().Be(i + 1);
            weeks[i].Label.Should().Be($"Ronda {i + 1} (suizo)");
        }

        weeks.Should().NotContain(w => w.Label == "Otros (suizo)");
    }

    [Fact]
    public void Build_LecPlayoffs_ProduceSieteEtiquetasOMenosEnOrdenCronologicoYTerminaEnGranFinal()
    {
        // Arrange
        var bracketMatches = PandaScoreJsonMapper.ParseMatches(
            FixtureLoader.ReadAllText("bracket_lec_summer2026_playoffs_21813.json"));

        // Act
        var weeks = _builder.Build(StageKinds.DoubleElim, bracketMatches, bracketMatches);

        // Assert
        weeks.Should().NotBeEmpty();
        weeks.Count.Should().BeLessThanOrEqualTo(7);
        weeks.Select(w => w.Label).Should().OnlyHaveUniqueItems();
        weeks.Select(w => w.StartUtc).Should().BeInAscendingOrder();
        weeks.Select(w => w.Order).Should().Equal(Enumerable.Range(1, weeks.Count));

        var lastWeek = weeks[^1];
        lastWeek.Label.Should().Be("Gran final");
        lastWeek.MatchIds.Should().ContainSingle();
    }

    [Fact]
    public void Build_EntradaVacia_DevuelveListaVacia()
    {
        // Arrange
        var matches = Array.Empty<ProviderMatchDto>();

        // Act
        var weeks = _builder.Build(StageKinds.RoundRobin, matches, bracket: null);

        // Assert
        weeks.Should().BeEmpty();
    }

    [Fact]
    public void Build_LlaveConPartidosSinDosOponentesYNombreEnBracket_FiltraYUsaNombreDelBracket()
    {
        // Arrange
        var t1 = new DateTime(2026, 9, 5, 15, 0, 0, DateTimeKind.Utc);
        var t2 = t1.AddDays(7);
        var twoOpponents = new[]
        {
            new ProviderOpponentDto(1, "T1", "T1", null),
            new ProviderOpponentDto(2, "GEN", "Gen.G", null)
        };
        var oneOpponent = new[] { new ProviderOpponentDto(1, "T1", "T1", null) };

        var matches = new[]
        {
            CrearPartido(10, string.Empty, t1, twoOpponents),
            CrearPartido(11, "Grand final: TBD", t2, oneOpponent)
        };
        var bracket = new[]
        {
            CrearPartido(10, "Upper bracket semifinal 1: T1 vs GEN", t1, twoOpponents),
            CrearPartido(11, "Grand final: TBD", t2, oneOpponent)
        };

        // Act
        var weeks = _builder.Build(StageKinds.DoubleElim, matches, bracket);

        // Assert
        weeks.Should().ContainSingle();
        weeks[0].Order.Should().Be(1);
        weeks[0].Label.Should().Be("Semifinal superior");
        weeks[0].MatchIds.Should().Equal(10L);
    }

    [Fact]
    public void Build_LlaveConPartidoConDosOponentesSinFecha_NoGeneraJornadaNiAlteraLasDemas()
    {
        // Arrange
        var t1 = new DateTime(2026, 9, 5, 15, 0, 0, DateTimeKind.Utc);
        var twoOpponents = new[]
        {
            new ProviderOpponentDto(1, "T1", "T1", null),
            new ProviderOpponentDto(2, "GEN", "Gen.G", null)
        };

        var matches = new[]
        {
            CrearPartido(10, "Upper bracket semifinal 1: T1 vs GEN", t1, twoOpponents),
            CrearPartido(11, "Grand final: T1 vs GEN", scheduledAtUtc: null, twoOpponents)
        };

        // Act
        var weeks = _builder.Build(StageKinds.DoubleElim, matches, bracket: null);

        // Assert
        weeks.Should().ContainSingle();
        weeks[0].Order.Should().Be(1);
        weeks[0].Label.Should().Be("Semifinal superior");
        weeks[0].StartUtc.Should().Be(t1);
        weeks[0].EndUtc.Should().Be(t1);
        weeks[0].MatchIds.Should().Equal(10L);
    }

    [Fact]
    public void Build_SuizoConDesempateConFecha_CreaJornadaOtrosSuizoAlFinal()
    {
        // Arrange
        var t1 = new DateTime(2026, 10, 10, 14, 0, 0, DateTimeKind.Utc);
        var t2 = t1.AddHours(2);
        var t3 = t1.AddDays(1);
        var twoOpponents = new[]
        {
            new ProviderOpponentDto(1, "T1", "T1", null),
            new ProviderOpponentDto(2, "GEN", "Gen.G", null)
        };
        var oneOpponent = new[] { new ProviderOpponentDto(1, "T1", "T1", null) };

        var matches = new[]
        {
            CrearPartido(1, "Round 1: T1 vs GEN", t1, twoOpponents),
            CrearPartido(2, "Round 1: G2 vs FNC", t2, twoOpponents),
            CrearPartido(3, "Tiebreaker: T1 vs GEN", t3, twoOpponents),
            CrearPartido(4, "Tiebreaker: G2 vs FNC", scheduledAtUtc: null, twoOpponents),
            CrearPartido(5, "Tiebreaker: T1 vs TBD", t3.AddHours(1), oneOpponent)
        };

        // Act
        var weeks = _builder.Build(StageKinds.Swiss, matches, bracket: null);

        // Assert
        weeks.Should().HaveCount(2);
        weeks[0].Order.Should().Be(1);
        weeks[0].Label.Should().Be("Ronda 1 (suizo)");
        weeks[0].MatchIds.Should().Equal(1L, 2L);

        weeks[1].Order.Should().Be(2);
        weeks[1].Label.Should().Be("Otros (suizo)");
        weeks[1].StartUtc.Should().Be(t3);
        weeks[1].EndUtc.Should().Be(t3);
        weeks[1].MatchIds.Should().Equal(3L);
    }

    [Fact]
    public void Build_SuizoSoloConDesempateSinRondasPrevias_UsaOrdenUnoEnOtrosSuizo()
    {
        // Arrange
        var t1 = new DateTime(2026, 10, 12, 16, 0, 0, DateTimeKind.Utc);
        var twoOpponents = new[]
        {
            new ProviderOpponentDto(1, "T1", "T1", null),
            new ProviderOpponentDto(2, "GEN", "Gen.G", null)
        };

        var matches = new[]
        {
            CrearPartido(1, "Tiebreaker: T1 vs GEN", t1, twoOpponents)
        };

        // Act
        var weeks = _builder.Build(StageKinds.Swiss, matches, bracket: null);

        // Assert
        weeks.Should().ContainSingle();
        weeks[0].Order.Should().Be(1);
        weeks[0].Label.Should().Be("Otros (suizo)");
        weeks[0].StartUtc.Should().Be(t1);
        weeks[0].EndUtc.Should().Be(t1);
        weeks[0].MatchIds.Should().Equal(1L);
    }

    [Fact]
    public void Build_SuizoSinPartidosOtros_NoCreaJornadaOtrosSuizo()
    {
        // Arrange
        var t1 = new DateTime(2026, 10, 10, 14, 0, 0, DateTimeKind.Utc);
        var twoOpponents = new[]
        {
            new ProviderOpponentDto(1, "T1", "T1", null),
            new ProviderOpponentDto(2, "GEN", "Gen.G", null)
        };

        var matches = new[]
        {
            CrearPartido(1, "Round 1: T1 vs GEN", t1, twoOpponents),
            CrearPartido(2, "Round 1: G2 vs FNC", t1.AddHours(2), twoOpponents)
        };

        // Act
        var weeks = _builder.Build(StageKinds.Swiss, matches, bracket: null);

        // Assert
        weeks.Should().ContainSingle();
        weeks[0].Order.Should().Be(1);
        weeks[0].Label.Should().Be("Ronda 1 (suizo)");
        weeks.Should().NotContain(w => w.Label == "Otros (suizo)");
    }

    private static ProviderMatchDto CrearPartido(
        long id,
        string name,
        DateTime? scheduledAtUtc,
        IReadOnlyList<ProviderOpponentDto> opponents) =>
        new(
            Id: id,
            Name: name,
            ScheduledAtUtc: scheduledAtUtc,
            Status: "not_started",
            NumberOfGames: 5,
            TournamentId: 1,
            SerieId: 1,
            LeagueId: 1,
            Opponents: opponents,
            Results: Array.Empty<ProviderResultDto>(),
            WinnerTeamId: null,
            PreviousMatches: Array.Empty<ProviderPrevMatchDto>(),
            Forfeit: false,
            ModifiedAtUtc: scheduledAtUtc ?? new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));
}
