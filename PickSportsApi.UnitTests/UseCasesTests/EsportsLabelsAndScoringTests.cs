using Domain.Entities;
using DTO.Bulletin;
using FluentAssertions;
using Interface.Persistence;
using Moq;
using UseCases.Bulletin;
using UseCases.Scoring;
using Xunit;
using M = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

public class EsportsLabelsAndScoringTests
{
    private const int QuinielaId = 10, LeagueId = 5, AdminUserId = 99;

    // ---------- 1. Etiqueta de jornada (Week.DisplayName / DisplayNameWithArticle) ----------

    [Fact]
    public void DisplayName_JornadaEspn_SinEtapa_DevuelveJornadaConElNumero()
    {
        // Arrange: liga ESPN, sin etapa, aunque Name traiga otro texto
        var week = new Week { WeekNumber = 7, Name = "Semana 7", StageId = null };

        // Act
        var label = week.DisplayName;

        // Assert
        label.Should().Be("Jornada 7");
    }

    [Fact]
    public void DisplayName_PandaScore_ConEtapa_DevuelveElNombreReal()
    {
        // Arrange: PandaScore, con etapa y Name "Semana 1"
        var week = new Week { WeekNumber = 1, Name = "Semana 1", StageId = 100 };

        // Act
        var label = week.DisplayName;

        // Assert
        label.Should().Be("Semana 1");
    }

    [Fact]
    public void DisplayName_PandaScore_ConEtapaPeroNombreVacio_CaeEnJornadaConElNumero()
    {
        // Arrange
        var week = new Week { WeekNumber = 4, Name = "   ", StageId = 100 };

        // Act
        var label = week.DisplayName;

        // Assert
        label.Should().Be("Jornada 4");
    }

    [Theory]
    [InlineData("Cuartos de final inferior", "los Cuartos de final inferior")]
    [InlineData("Octavos de final", "los Octavos de final")]
    [InlineData("Semana 1", "la Semana 1")]
    [InlineData("Semifinal superior", "la Semifinal superior")]
    public void DisplayNameWithArticle_UsaLosParaCuartosYOctavosYLaParaElResto(string name, string expected)
    {
        // Arrange
        var week = new Week { WeekNumber = 2, Name = name, StageId = 100 };

        // Act
        var result = week.DisplayNameWithArticle;

        // Assert
        result.Should().Be(expected);
    }

    [Fact]
    public void DisplayNameWithArticle_JornadaEspn_ConservaLaJornadaDeSiempre()
    {
        // Arrange
        var week = new Week { WeekNumber = 7, StageId = null };

        // Act
        var result = week.DisplayNameWithArticle;

        // Assert
        result.Should().Be("la Jornada 7");
    }

    // ---------- 2. Mensaje de calificación con la etiqueta de PandaScore ----------

    [Fact]
    public async Task ScoreWeekAsync_EnLigaPandaScore_MensajeUsaLaEtiquetaSemana1()
    {
        // Arrange: liga PandaScore (UsesEspn == false), jornada con etapa y nombre "Semana 1"
        var unitOfWork = BuildScoringUnitOfWork(provider: "PANDASCORE", week: new Week
        {
            Id = 3, SeasonId = 2, WeekNumber = 1, Name = "Semana 1", StageId = 100, Status = "LOCKED"
        });
        var sut = new ScoringApplication(unitOfWork.Object, new ScoringEngine());

        // Act
        var result = await sut.ScoreWeekAsync(QuinielaId, 3, AdminUserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().StartWith("Semana 1 calificada exitosamente.");
    }

    [Fact]
    public async Task ScoreWeekAsync_EnLigaEspn_MensajeConservaLaJornada()
    {
        // Arrange: liga ESPN (Liga MX): el texto debe seguir siendo "Jornada 10 calificada exitosamente."
        var unitOfWork = BuildScoringUnitOfWork(provider: "ESPN", week: new Week
        {
            Id = 3, SeasonId = 2, WeekNumber = 10, Name = "Jornada 10", Status = "LOCKED"
        });
        var sut = new ScoringApplication(unitOfWork.Object, new ScoringEngine());

        // Act
        var result = await sut.ScoreWeekAsync(QuinielaId, 3, AdminUserId);

        // Assert
        result.Message.Should().StartWith("Jornada 10 calificada exitosamente.");
    }

    private static Mock<IUnitOfWork> BuildScoringUnitOfWork(string provider, Week week)
    {
        var member = new QuinielaMember { Id = 1, UserId = 1, Alias = "Alex" };
        var match = new M
        {
            Id = 1, WeekId = week.Id, Week = week, StatusState = "post", WinnerAbbr = "A",
            HomeScore = 2, AwayScore = 0, DateUtc = new DateTime(2026, 9, 20, 0, 0, 0, DateTimeKind.Utc)
        };
        var picks = new List<Pick> { new() { MemberId = 1, MatchId = 1, Match = match, PickAbbr = "A" } };

        var unitOfWork = new Mock<IUnitOfWork> { DefaultValue = DefaultValue.Mock };
        unitOfWork.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId, LeagueId = LeagueId });
        unitOfWork.Setup(u => u.QuinielaMembers.GetMembershipAsync(QuinielaId, AdminUserId)).ReturnsAsync(new QuinielaMember { Id = 50, Role = "ADMIN" });
        unitOfWork.Setup(u => u.QuinielaMembers.GetMembersAsync(QuinielaId)).ReturnsAsync(new List<QuinielaMember> { member });
        unitOfWork.Setup(u => u.Weeks.GetAsync(week.Id)).ReturnsAsync(week);
        unitOfWork.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(new League { Id = LeagueId, Provider = provider, WeeksCount = 0 });
        unitOfWork.Setup(u => u.Matches.GetByWeekIdAsync(week.Id)).ReturnsAsync(new List<M> { match });
        unitOfWork.Setup(u => u.Picks.GetAllPicksForWeekAsync(QuinielaId, week.Id)).ReturnsAsync(picks);
        unitOfWork.Setup(u => u.Picks.GetAllPicksForQuinielaAsync(QuinielaId)).ReturnsAsync(picks);
        return unitOfWork;
    }

    // ---------- 3. Humillación apagada en esports ----------

    [Fact]
    public void EvaluatePicksAndMatches_Serie3Con0_EnLigaNoEsports_MarcaHumillacion()
    {
        // Arrange: 3-0 en una serie (3 mapas de diferencia) apostando por el perdedor
        var engine = new ScoringEngine();
        var match = new M { Id = 1, StatusState = "post", WinnerAbbr = "A", HomeScore = 3, AwayScore = 0 };
        var pick = new Pick { MatchId = 1, MemberId = 1, PickAbbr = "B" };

        // Act
        engine.EvaluatePicksAndMatches(new[] { match }, new[] { pick }, 5, isEsports: false);

        // Assert
        pick.IsHumillacion.Should().BeTrue();
    }

    [Fact]
    public void EvaluatePicksAndMatches_Serie3Con0_EnEsports_NoMarcaHumillacion()
    {
        // Arrange
        var engine = new ScoringEngine();
        var match = new M { Id = 1, StatusState = "post", WinnerAbbr = "A", HomeScore = 3, AwayScore = 0 };
        var pick = new Pick { MatchId = 1, MemberId = 1, PickAbbr = "B" };

        // Act
        engine.EvaluatePicksAndMatches(new[] { match }, new[] { pick }, 5, isEsports: true);

        // Assert
        pick.IsHumillacion.Should().BeFalse();
        pick.IsHit.Should().BeFalse();
    }

    [Fact]
    public void EvaluatePicksAndMatches_SinParametroEsports_ConservaElComportamientoDeSiempre()
    {
        // Arrange: llamada sin isEsports (Liga MX y NFL): la humillación sigue igual
        var engine = new ScoringEngine();
        var match = new M { Id = 1, StatusState = "post", WinnerAbbr = "A", HomeScore = 0, AwayScore = 0 };
        var pick = new Pick { MatchId = 1, MemberId = 1, PickAbbr = "A" };

        // Act
        engine.EvaluatePicksAndMatches(new[] { match }, new[] { pick }, 5);

        // Assert
        pick.IsHit.Should().BeTrue();
        pick.IsSomnifero.Should().BeFalse();
    }

    // ---------- 4. Subidas y bajadas solo con jornadas anteriores ----------

    [Fact]
    public void CalculateGeneralStandings_PrimeraJornadaConWeekNumber7_NoTieneDeltas()
    {
        // Arrange: la temporada arranca en la jornada 7; solo hay picks de esa jornada
        var engine = new ScoringEngine();
        var members = new List<QuinielaMember> { new() { Id = 1, Alias = "Alex" } };
        var picks = new List<Pick> { PickInWeek(weekNumber: 7, memberId: 1, isHit: true) };

        // Act
        var row = engine.CalculateGeneralStandings(members, picks, seasonId: 1, uptoWeekNumber: 7).Single();

        // Assert
        row.PreviousRank.Should().BeNull();
        row.RankDelta.Should().BeNull();
    }

    [Fact]
    public void CalculateGeneralStandings_SegundaJornadaConWeekNumber8_TieneDeltas()
    {
        // Arrange: mismo caso, pero ya existe una jornada calificada anterior (7)
        var engine = new ScoringEngine();
        var members = new List<QuinielaMember> { new() { Id = 1, Alias = "Alex" } };
        var picks = new List<Pick> { PickInWeek(weekNumber: 7, memberId: 1, isHit: true) };

        // Act
        var row = engine.CalculateGeneralStandings(members, picks, seasonId: 1, uptoWeekNumber: 8).Single();

        // Assert
        row.PreviousRank.Should().Be(1);
        row.RankDelta.Should().Be(0);
    }

    private static Pick PickInWeek(int weekNumber, int memberId, bool isHit)
    {
        var week = new Week { Id = weekNumber, SeasonId = 1, WeekNumber = weekNumber };
        var match = new M { Id = weekNumber, StatusState = "post", WinnerAbbr = "X", Week = week, WeekId = week.Id };
        return new Pick { MemberId = memberId, MatchId = match.Id, Match = match, IsHit = isHit };
    }

    // ---------- 5. Texto procedural y prompt de esports ----------

    [Fact]
    public void GenerateProceduralChronicle_Esports_NoMencionaGolesNiSilbatazos_YUsaLaEtiqueta()
    {
        // Arrange: serie de LoL con humillado (aunque en esports no debería existir), etiqueta "Semana 1" y siguiente jornada
        var ctx = new BulletinNarrativeContextDto
        {
            WeekNumber = 1,
            WeekLabel = "Semana 1",
            NextWeekNumber = 2,
            NextWeekLabel = "Semana 2",
            NextWeekMatchSummaries = new List<string> { "Team Liquid vs G2 Esports" },
            IsEsports = true,
            SeasonName = "Split de Verano",
            CommunityAccuracyPct = 50m,
            Podium = new List<PodiumMemberDto> { new() { Position = 1, Alias = "Dani", Hits = 3 } },
            Humillado = new List<BulletinWinnerDto> { new() { Alias = "Fer", Value = "1" } }
        };

        // Act
        var result = GeminiBulletinNarrativeService.GenerateProceduralChronicle(ctx, "Test");

        // Assert
        var texto = result.Chronicle.ToLowerInvariant();
        texto.Should().NotContain("gol");
        texto.Should().NotContain("silbatazo");
        texto.Should().NotContain("goleada");
        result.Chronicle.Should().Contain("cada mapa cambió destinos");
        result.Chronicle.Should().Contain("La **Semana 1** de la quiniela");
        result.Chronicle.Should().Contain("### 🔭 A tener en cuenta para la Semana 2:" + Environment.NewLine + Environment.NewLine);
        result.Chronicle.Should().Contain("antes de que arranque la primera serie");
        result.Headline.Should().Contain("Semana 1");
    }

    [Fact]
    public void GenerateProceduralChronicle_Esports_CuartosUsaLosConArticulo()
    {
        // Arrange: fase de eliminatorias de PandaScore
        var ctx = new BulletinNarrativeContextDto
        {
            WeekNumber = 9,
            WeekLabel = "Cuartos de final inferior",
            IsEsports = true,
            SeasonName = "Worlds",
            Podium = new List<PodiumMemberDto> { new() { Position = 1, Alias = "Dani", Hits = 2 } }
        };

        // Act
        var result = GeminiBulletinNarrativeService.GenerateProceduralChronicle(ctx, "Test");

        // Assert
        result.Headline.Should().Contain("los Cuartos de final inferior");
        result.Chronicle.Should().Contain("Los **Cuartos de final inferior** de la quiniela");
    }

    [Fact]
    public void GenerateProceduralChronicle_LigaMx_ConservaLosTextosDeSiempre()
    {
        // Arrange: sin etiqueta ni esports: el contexto por defecto es el de la Liga MX
        var ctx = new BulletinNarrativeContextDto
        {
            WeekNumber = 8,
            NextWeekNumber = 9,
            NextWeekMatchSummaries = new List<string> { "América vs Chivas" },
            SeasonName = "Apertura 2026",
            CommunityAccuracyPct = 42.5m,
            Podium = new List<PodiumMemberDto> { new() { Position = 1, Alias = "Dani", Hits = 7 } }
        };

        // Act
        var result = GeminiBulletinNarrativeService.GenerateProceduralChronicle(ctx, "Test");

        // Assert
        result.Headline.Should().Contain("en la Jornada 8");
        result.Chronicle.Should().Contain("La **Jornada 8** de la quiniela");
        result.Chronicle.Should().Contain("cada gol cambió destinos");
        result.Chronicle.Should().Contain("### 🔭 A tener en cuenta para la Jornada 9:");
        result.Chronicle.Should().Contain("antes del silbatazo inicial del primer encuentro");
    }
}
