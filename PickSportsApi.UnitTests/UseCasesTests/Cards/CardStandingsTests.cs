using Common;
using Domain.Cards;
using DTO.Bulletin;
using UseCases.Bulletin;
using Domain.Entities;
using DTO.Scoring;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Cards;
using UseCases.Champions;
using UseCases.Scoring;
using Match = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests.Cards;

/// <summary>SPEC-032, entrega 2: tablas con puntos de cartas, PreviousRank/RankDelta, empates, MVP, lectura y calificar dos veces.</summary>
public class CardStandingsTests
{
    private const int SeasonId = 1;
    private const string Home = "MEX";
    private const string Away = "USA";

    private static QuinielaMember Member(int id, string alias) => new() { Id = id, UserId = id, Alias = alias };

    private static Week Wk(int weekNumber) => new() { Id = weekNumber, SeasonId = SeasonId, WeekNumber = weekNumber, Name = $"J{weekNumber}" };

    // Partido terminado de una jornada; gana el local salvo que se indique otro ganador.
    private static Match Fin(int id, Week week, string winner = Home, bool upset = false) => new()
    {
        Id = id,
        WeekId = week.Id,
        Week = week,
        StatusState = "post",
        WinnerAbbr = winner,
        IsUpset = upset,
        HomeTeam = new Team { Abbreviation = Home, Name = "Local" },
        AwayTeam = new Team { Abbreviation = Away, Name = "Visita" }
    };

    // Pick ya calificado: IsHit fijado, Match con su jornada para las tablas generales.
    private static Pick Pk(int memberId, Match match, bool hit, bool upsetHit = false) => new()
    {
        MemberId = memberId,
        MatchId = match.Id,
        Match = match,
        PickAbbr = hit ? match.WinnerAbbr : Away,
        IsHit = hit,
        IsUpsetHit = upsetHit
    };

    // ---------------------------------------------------------------- tabla semanal

    [Fact]
    public void Semanal_OrdenaPorPuntosConCartas()
    {
        // A: 2 aciertos. B: 1 acierto + 2 de cartas = 3 puntos.
        var week = Wk(1);
        var m1 = Fin(1, week);
        var m2 = Fin(2, week);
        var m3 = Fin(3, week);
        var picks = new List<Pick> { Pk(1, m1, true), Pk(1, m2, true), Pk(1, m3, false), Pk(2, m1, true), Pk(2, m2, false), Pk(2, m3, false) };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };

        var standings = new ScoringEngine().CalculateWeeklyStandings(
            members, picks, new[] { m1, m2, m3 }, cardPointsByMember: new Dictionary<int, int> { [2] = 2 });

        standings[0].MemberId.Should().Be(2);
        standings[0].Points.Should().Be(3);
        standings[0].CardPoints.Should().Be(2);
        standings[1].MemberId.Should().Be(1);
        standings[1].Rank.Should().Be(2);
    }

    [Fact]
    public void Semanal_SinCartasLaTablaQuedaComoAntes()
    {
        var week = Wk(1);
        var m1 = Fin(1, week);
        var picks = new List<Pick> { Pk(1, m1, false), Pk(2, m1, true) };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };

        var standings = new ScoringEngine().CalculateWeeklyStandings(members, picks, new[] { m1 });

        standings[0].MemberId.Should().Be(2);
        standings.Should().OnlyContain(s => s.CardPoints == 0 && s.Points == s.Hits);
    }

    [Fact]
    public void Semanal_EmpateEnPuntosSeDesempataConSorpresas()
    {
        // A: 2 aciertos, 0 sorpresas. B: 1 acierto + 1 de cartas = 2 puntos, con 1 sorpresa.
        var week = Wk(1);
        var m1 = Fin(1, week);
        var m2 = Fin(2, week, winner: Away, upset: true);
        var picks = new List<Pick>
        {
            Pk(1, m1, true), Pk(1, m2, true),
            Pk(2, m1, false), Pk(2, m2, true, upsetHit: true)
        };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };

        var standings = new ScoringEngine().CalculateWeeklyStandings(
            members, picks, new[] { m1, m2 }, cardPointsByMember: new Dictionary<int, int> { [2] = 1 });

        standings[0].MemberId.Should().Be(2, "los puntos empatan y la sorpresa desempata");
        standings[0].Points.Should().Be(2);
        standings[1].Points.Should().Be(2);
    }

    [Fact]
    public void Semanal_PuntosNegativosRestanParaElOrden()
    {
        var week = Wk(1);
        var m1 = Fin(1, week);
        var m2 = Fin(2, week);
        var picks = new List<Pick> { Pk(1, m1, true), Pk(1, m2, true), Pk(2, m1, true), Pk(2, m2, false) };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };

        var standings = new ScoringEngine().CalculateWeeklyStandings(
            members, picks, new[] { m1, m2 }, cardPointsByMember: new Dictionary<int, int> { [1] = -2 });

        standings[0].MemberId.Should().Be(2);
        standings[0].Points.Should().Be(1);
        standings[1].Points.Should().Be(0);
    }

    // ---------------------------------------------------------------- tabla general

    [Fact]
    public void General_SumaPuntosDeCartasSoloHastaLaJornadaIndicada()
    {
        // Jornada 1: A 1 acierto. B 0. Cartas: A +2 en J1; B +5 en J2 (no cuenta al calcular hasta J1).
        var w1 = Wk(1);
        var w2 = Wk(2);
        var picks = new List<Pick> { Pk(1, Fin(1, w1), true), Pk(2, Fin(1, w1), false), Pk(2, Fin(2, w2), false) };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };
        var cards = new List<CardPointEntry> { new(1, 1, 2), new(2, 2, 5) };

        var standings = new ScoringEngine().CalculateGeneralStandings(members, picks, SeasonId, 1, cardPoints: cards);

        var ana = standings.Single(s => s.MemberId == 1);
        var beto = standings.Single(s => s.MemberId == 2);
        ana.Points.Should().Be(3);
        ana.Rank.Should().Be(1);
        beto.CardPoints.Should().Be(0);
        beto.Rank.Should().Be(2);
    }

    [Fact]
    public void General_SumaLaJornadaDosCuandoYaEstaCalificada()
    {
        var w1 = Wk(1);
        var w2 = Wk(2);
        var picks = new List<Pick> { Pk(1, Fin(1, w1), true), Pk(2, Fin(1, w1), false), Pk(2, Fin(2, w2), false) };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };
        var cards = new List<CardPointEntry> { new(1, 1, 2), new(2, 2, 5) };

        var standings = new ScoringEngine().CalculateGeneralStandings(members, picks, SeasonId, 2, cardPoints: cards);

        standings[0].MemberId.Should().Be(2);
        standings[0].Points.Should().Be(5);
        standings[1].Points.Should().Be(3);
    }

    [Fact]
    public void General_PreviousRankYDeltaUsanLosPuntosDeLaJornadaAnterior()
    {
        // J1: A 1 acierto, B 0. J2: A 0, B 1 acierto + 2 de cartas (solo en J2).
        var w1 = Wk(1);
        var w2 = Wk(2);
        var picks = new List<Pick>
        {
            Pk(1, Fin(1, w1), true), Pk(2, Fin(1, w1), false),
            Pk(1, Fin(2, w2), false), Pk(2, Fin(2, w2), true)
        };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };
        var cards = new List<CardPointEntry> { new(2, 2, 2) };

        var standings = new ScoringEngine().CalculateGeneralStandings(members, picks, SeasonId, 2, cardPoints: cards);

        var beto = standings.Single(s => s.MemberId == 2);
        beto.Rank.Should().Be(1);
        beto.PreviousRank.Should().Be(2);
        beto.RankDelta.Should().Be(1);
        var ana = standings.Single(s => s.MemberId == 1);
        ana.PreviousRank.Should().Be(1);
        ana.RankDelta.Should().Be(-1);
    }

    [Fact]
    public void GeneralConEmpates_MismosAciertosYMismasCartasEmpatanAbsoluto()
    {
        var w1 = Wk(1);
        var picks = new List<Pick> { Pk(1, Fin(1, w1), true), Pk(2, Fin(1, w1), true) };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };
        var cards = new List<CardPointEntry> { new(1, 1, 1), new(2, 1, 1) };

        var standings = new ScoringEngine().CalculateGeneralStandingsWithTies(members, picks, SeasonId, 1, cardPoints: cards);

        standings.Should().OnlyContain(s => s.Rank == 1);
    }

    [Fact]
    public void GeneralConEmpates_MismosPuntosPeroDistintosAciertosNoEmpatan()
    {
        // A: 2 aciertos, 0 cartas. B: 1 acierto + 1 de cartas = 2 puntos. Desempata la jornada más reciente (A).
        var w1 = Wk(1);
        var picks = new List<Pick> { Pk(1, Fin(1, w1), true), Pk(1, Fin(2, Wk(1)), true), Pk(2, Fin(1, w1), true) };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };
        var cards = new List<CardPointEntry> { new(2, 1, 1) };

        var standings = new ScoringEngine().CalculateGeneralStandingsWithTies(members, picks, SeasonId, 1, cardPoints: cards);

        standings.Select(s => s.Rank).Should().Equal(1, 2);
        standings[0].MemberId.Should().Be(1);
    }

    [Fact]
    public void GeneralConEmpates_PuntosDeCartasDiferentesNoEmpatan()
    {
        var w1 = Wk(1);
        var picks = new List<Pick> { Pk(1, Fin(1, w1), true), Pk(2, Fin(1, w1), true) };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };
        var cards = new List<CardPointEntry> { new(2, 1, 1) };

        var standings = new ScoringEngine().CalculateGeneralStandingsWithTies(members, picks, SeasonId, 1, cardPoints: cards);

        standings.Single(s => s.MemberId == 2).Rank.Should().Be(1);
        standings.Single(s => s.MemberId == 1).Rank.Should().Be(2);
    }

    // ---------------------------------------------------------------- MVP

    [Fact]
    public void Mvp_SeGanaConPuntosDeCartasAunSinAciertos()
    {
        var standings = new List<MemberStandingDto>
        {
            new() { MemberId = 1, Alias = "Ana", Hits = 0, CardPoints = 1, TotalPicks = 4, AccuracyPct = 0m, Rank = 1 }
        };

        var awards = new ScoringEngine().CalculateAwards(10, 1, standings, new List<Match>(), new List<Pick>());

        var mvp = awards.Should().ContainSingle(a => a.AwardType == "MVP").Subject;
        mvp.AwardValue1.Should().Be("1");
        mvp.Notes.Should().Contain("0 aciertos y +1 de cartas");
    }

    [Fact]
    public void Mvp_NoSeEntregaSiLosPuntosSonCero()
    {
        var standings = new List<MemberStandingDto>
        {
            new() { MemberId = 1, Alias = "Ana", Hits = 0, CardPoints = 0, TotalPicks = 4, Rank = 1 }
        };

        var awards = new ScoringEngine().CalculateAwards(10, 1, standings, new List<Match>(), new List<Pick>());

        awards.Should().NotContain(a => a.AwardType == "MVP");
    }

    [Fact]
    public void Mvp_PuntosNegativosNoSeEntregan()
    {
        var standings = new List<MemberStandingDto>
        {
            new() { MemberId = 1, Alias = "Ana", Hits = 1, CardPoints = -1, TotalPicks = 4, Rank = 1 }
        };

        var awards = new ScoringEngine().CalculateAwards(10, 1, standings, new List<Match>(), new List<Pick>());

        awards.Should().NotContain(a => a.AwardType == "MVP");
    }

    [Fact]
    public void Mvp_SinCartasConservaLaNotaDeSiempre()
    {
        var standings = new List<MemberStandingDto>
        {
            new() { MemberId = 1, Alias = "Ana", Hits = 3, CardPoints = 0, TotalPicks = 5, AccuracyPct = 60.0m, Rank = 1 }
        };

        var mvp = new ScoringEngine().CalculateAwards(10, 1, standings, new List<Match>(), new List<Pick>())
            .Single(a => a.AwardType == "MVP");

        mvp.Notes.Should().Be("Líder semanal con 3 aciertos de 5 pronósticos (60.0%)");
    }

    // ---------------------------------------------------------------- CardPoints (lectura y agregados)

    [Fact]
    public void CardPoints_ForWeekSoloSumaLaJornadaPedida()
    {
        var entries = new List<CardPointEntry> { new(1, 1, 2), new(1, 1, -1), new(1, 2, 5), new(2, 1, 3) };

        CardPoints.ForWeek(entries, 1).Should().BeEquivalentTo(new Dictionary<int, int> { [1] = 1, [2] = 3 });
        CardPoints.ForWeek(entries, 2).Should().BeEquivalentTo(new Dictionary<int, int> { [1] = 5 });
        CardPoints.ForWeek(entries, 3).Should().BeEmpty();
    }

    [Fact]
    public void CardPoints_ForWeekToleraEntradasNulas()
    {
        CardPoints.ForWeek(null, 1).Should().BeEmpty();
    }

    [Fact]
    public async Task CardPoints_SinRepositorioDeCartasNoHayPuntos()
    {
        var unitOfWork = new Mock<IUnitOfWork>();

        (await CardPoints.LoadWeekUsesAsync(unitOfWork.Object, 10, 1)).Should().BeEmpty();
        (await CardPoints.LoadSeasonAsync(unitOfWork.Object, 10, SeasonId)).Should().BeEmpty();
    }

    [Fact]
    public async Task CardPoints_ResultadoNuloDelRepositorioNoHayPuntos()
    {
        var repository = new Mock<ICardUseRepository>();
        repository.Setup(r => r.GetWeekUsesAsync(10, 1, default)).ReturnsAsync((IReadOnlyList<CardUse>?)null);
        repository.Setup(r => r.GetSeasonPointsAsync(10, SeasonId, default)).ReturnsAsync((IReadOnlyList<CardPointEntry>?)null);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(u => u.CardUses).Returns(repository.Object);

        (await CardPoints.LoadWeekUsesAsync(unitOfWork.Object, 10, 1)).Should().BeEmpty();
        (await CardPoints.LoadSeasonAsync(unitOfWork.Object, 10, SeasonId)).Should().BeEmpty();
    }

    [Fact]
    public void CardPoints_ByMemberSumaLosPuntosDeCadaUso()
    {
        var uses = new List<CardUse>
        {
            new() { Id = 1, MemberId = 1 },
            new() { Id = 2, MemberId = 1 },
            new() { Id = 3, MemberId = 2 }
        };
        var scores = new Dictionary<int, int> { [1] = 2, [2] = -1, [3] = 1 };

        CardPoints.ByMember(uses, scores).Should().BeEquivalentTo(new Dictionary<int, int> { [1] = 1, [2] = 1 });
    }

    // ---------------------------------------------------------------- ScoringApplication: calificar dos veces y tabla en vivo

    private const int QuinielaId = 10;
    private const int AdminUserId = 99;

    // Jornada 2 de la temporada 1. Ana (miembro 1) acierta con MEX y lleva «doble» (+1); Beto (miembro 2) falla con USA.
    private static (Mock<IUnitOfWork> Uow, Week Week, Match Match, List<Pick> Picks, List<QuinielaMember> Members, CardUse Use) BuildWeekWithDoble()
    {
        var week = new Week { Id = 2, SeasonId = SeasonId, WeekNumber = 2, Name = "Jornada 2", Status = "LOCKED" };
        var match = new Match
        {
            Id = 1,
            WeekId = week.Id,
            Week = week,
            StatusState = "post",
            WinnerAbbr = Home,
            HomeScore = 2,
            AwayScore = 0,
            HomeTeam = new Team { Abbreviation = Home, Name = "Local" },
            AwayTeam = new Team { Abbreviation = Away, Name = "Visita" },
            DateUtc = new DateTime(2026, 9, 20, 0, 0, 0, DateTimeKind.Utc)
        };
        var picks = new List<Pick>
        {
            new() { QuinielaId = QuinielaId, MemberId = 1, MatchId = match.Id, Match = match, PickAbbr = Home },
            new() { QuinielaId = QuinielaId, MemberId = 2, MatchId = match.Id, Match = match, PickAbbr = Away }
        };
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };
        var use = new CardUse
        {
            Id = 5,
            QuinielaId = QuinielaId,
            MemberId = 1,
            WeekId = week.Id,
            EffectKey = "doble",
            SelectionJson = CardSelection.Serialize(new[] { new CardSelection(match.Id) })
        };

        var uow = new Mock<IUnitOfWork> { DefaultValue = DefaultValue.Mock };
        uow.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId });
        uow.Setup(u => u.QuinielaMembers.GetMembershipAsync(QuinielaId, AdminUserId)).ReturnsAsync(new QuinielaMember { Id = 50, Role = "ADMIN" });
        uow.Setup(u => u.QuinielaMembers.GetMembersAsync(QuinielaId)).ReturnsAsync(members);
        uow.Setup(u => u.Weeks.GetAsync(week.Id)).ReturnsAsync(week);
        uow.Setup(u => u.Matches.GetByWeekIdAsync(week.Id)).ReturnsAsync(new List<Match> { match });
        uow.Setup(u => u.Picks.GetAllPicksForWeekAsync(QuinielaId, week.Id)).ReturnsAsync(picks);
        uow.Setup(u => u.Picks.GetAllPicksForQuinielaAsync(QuinielaId)).ReturnsAsync(picks);
        uow.Setup(u => u.CardUses.GetWeekUsesAsync(QuinielaId, week.Id, default)).ReturnsAsync(new List<CardUse> { use });
        return (uow, week, match, picks, members, use);
    }

    [Fact]
    public async Task ScoreWeekAsync_CalificarDosVecesDaLoMismo()
    {
        var (uow, week, _, _, members, _) = BuildWeekWithDoble();
        var saved = new List<IReadOnlyDictionary<int, int>>();
        uow.Setup(u => u.CardUses.SavePointsAsync(It.IsAny<IReadOnlyDictionary<int, int>>(), default))
            .Callback<IReadOnlyDictionary<int, int>, CancellationToken>((points, _) => saved.Add(new Dictionary<int, int>(points)))
            .Returns(Task.CompletedTask);
        var application = new ScoringApplication(uow.Object, new ScoringEngine());

        var first = await application.ScoreWeekAsync(QuinielaId, week.Id, AdminUserId);
        var firstTotal = members[0].TotalPoints;
        var second = await application.ScoreWeekAsync(QuinielaId, week.Id, AdminUserId);

        first.isSuccess.Should().BeTrue();
        second.isSuccess.Should().BeTrue();
        saved.Should().HaveCount(2);
        saved[0].Should().BeEquivalentTo(new Dictionary<int, int> { [5] = 1 });
        saved[1].Should().BeEquivalentTo(saved[0]);
        firstTotal.Should().Be(2, "1 acierto más 1 punto de la carta");
        members[0].TotalPoints.Should().Be(firstTotal);
    }

    [Fact]
    public async Task GetStandingsAsync_TablaSemanalEnVivoIncluyeLosPuntosDeCartas()
    {
        var (uow, week, _, _, _, _) = BuildWeekWithDoble();
        var application = new ScoringApplication(uow.Object, new ScoringEngine());

        var result = await application.GetStandingsAsync(QuinielaId, week.Id);

        var weekly = result.Data!.WeeklyStandings;
        weekly[0].MemberId.Should().Be(1);
        weekly[0].Hits.Should().Be(1);
        weekly[0].CardPoints.Should().Be(1);
        weekly[0].Points.Should().Be(2);
        weekly[1].CardPoints.Should().Be(0);
    }

    [Fact]
    public async Task ScoreWeekAsync_Remontada_UsaSoloLosAciertosDeLaTemporadaAnterior()
    {
        // Temporada 1, jornada 2. Ana acierta 3 (MEX). Su jornada 1 de la temporada 1 tiene 0 aciertos.
        // La temporada 2 tiene una jornada 1 con 1 acierto: no debe contar, o la remontada (3 >= 1 + 3) fallaría.
        var week1 = new Week { Id = 1, SeasonId = SeasonId, WeekNumber = 1, Name = "J1", Status = "SCORED" };
        var week2 = new Week { Id = 2, SeasonId = SeasonId, WeekNumber = 2, Name = "J2", Status = "LOCKED" };
        var otherSeasonWeek = new Week { Id = 3, SeasonId = 2, WeekNumber = 1, Name = "T2J1", Status = "SCORED" };
        var matches = new List<Match> { Fin(1, week2), Fin(2, week2), Fin(3, week2) };
        var pastMatch = Fin(4, week1);
        var otherMatch = Fin(5, otherSeasonWeek);
        var weekPicks = new List<Pick>
        {
            Pk(1, matches[0], true), Pk(1, matches[1], true), Pk(1, matches[2], true),
            Pk(2, matches[0], false), Pk(2, matches[1], false), Pk(2, matches[2], false)
        };
        var history = new List<Pick>
        {
            Pk(1, pastMatch, false),
            new() { MemberId = 1, MatchId = 5, Match = otherMatch, PickAbbr = Home, IsHit = true }
        };
        history.AddRange(weekPicks);
        var members = new List<QuinielaMember> { Member(1, "Ana"), Member(2, "Beto") };
        var use = new CardUse { Id = 9, QuinielaId = QuinielaId, MemberId = 1, WeekId = week2.Id, EffectKey = "remontada", SelectionJson = "[]" };

        var saved = new Dictionary<int, int>();
        var uow = new Mock<IUnitOfWork>();
        var quinielas = new Mock<IQuinielaRepository>();
        quinielas.Setup(q => q.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId });
        var memberRepo = new Mock<IQuinielaMemberRepository>();
        memberRepo.Setup(m => m.GetMembershipAsync(QuinielaId, AdminUserId)).ReturnsAsync(new QuinielaMember { Id = 50, Role = "ADMIN" });
        memberRepo.Setup(m => m.GetMembersAsync(QuinielaId)).ReturnsAsync(members);
        var weeks = new Mock<IWeekRepository>();
        weeks.Setup(w => w.GetAsync(week2.Id)).ReturnsAsync(week2);
        var matchRepo = new Mock<IMatchRepository>();
        matchRepo.Setup(m => m.GetByWeekIdAsync(week2.Id)).ReturnsAsync(matches);
        var picks = new Mock<IPickRepository>();
        picks.Setup(p => p.GetAllPicksForWeekAsync(QuinielaId, week2.Id)).ReturnsAsync(weekPicks);
        picks.Setup(p => p.GetAllPicksForQuinielaAsync(QuinielaId)).ReturnsAsync(history);
        var cardRepo = new Mock<ICardUseRepository>();
        cardRepo.Setup(c => c.GetWeekUsesAsync(QuinielaId, week2.Id, default)).ReturnsAsync(new List<CardUse> { use });
        cardRepo.Setup(c => c.SavePointsAsync(It.IsAny<IReadOnlyDictionary<int, int>>(), default))
            .Callback<IReadOnlyDictionary<int, int>, CancellationToken>((points, _) => saved = new Dictionary<int, int>(points))
            .Returns(Task.CompletedTask);
        uow.Setup(u => u.Quinielas).Returns(quinielas.Object);
        uow.Setup(u => u.QuinielaMembers).Returns(memberRepo.Object);
        uow.Setup(u => u.Weeks).Returns(weeks.Object);
        uow.Setup(u => u.Matches).Returns(matchRepo.Object);
        uow.Setup(u => u.Picks).Returns(picks.Object);
        uow.Setup(u => u.WeeklyAwards).Returns(new Mock<IWeeklyAwardRepository>().Object);
        uow.Setup(u => u.CardUses).Returns(cardRepo.Object);
        var application = new ScoringApplication(uow.Object, new ScoringEngine());

        var result = await application.ScoreWeekAsync(QuinielaId, week2.Id, AdminUserId);

        result.isSuccess.Should().BeTrue();
        saved.Should().BeEquivalentTo(new Dictionary<int, int> { [9] = 1 });
    }

    // ---------------------------------------------------------------- aviso de campeón de la quiniela

    // Temporada 1 terminada. Alex (miembro 1) con aciertos y puntos de cartas; Beto (miembro 2) con 2 aciertos.
    private static (Mock<IUnitOfWork> Uow, Mock<INotificationDispatcher> Push, ChampionApplication Sut) BuildFinishedSeason(
        int alexHits, int alexCards, int betoHits)
    {
        var week = Wk(1);
        var members = new List<QuinielaMember> { Member(1, "Alex"), Member(2, "Beto") };
        var picks = new List<Pick>();
        for (var i = 0; i < alexHits; i++) picks.Add(Pk(1, Fin(100 + i, week), true));
        for (var i = 0; i < betoHits; i++) picks.Add(Pk(2, Fin(200 + i, week), true));
        var cards = new List<CardPointEntry>();
        if (alexCards != 0) cards.Add(new CardPointEntry(1, 1, alexCards));

        var quinielas = new Mock<IQuinielaRepository>();
        quinielas.Setup(q => q.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId, Name = "Amigos", LeagueId = 5, SeasonId = SeasonId, IsActive = true });
        var seasons = new Mock<ISeasonRepository>();
        seasons.Setup(s => s.GetAsync(SeasonId)).ReturnsAsync(new Season { Id = SeasonId, LeagueId = 5, Name = "Clausura", IsFinished = true, EndDate = new DateTime(2027, 5, 31) });
        var memberRepo = new Mock<IQuinielaMemberRepository>();
        memberRepo.Setup(m => m.GetMembersAsync(QuinielaId)).ReturnsAsync(members);
        var pickRepo = new Mock<IPickRepository>();
        pickRepo.Setup(p => p.GetAllPicksForQuinielaAsync(QuinielaId)).ReturnsAsync(picks);
        var awards = new Mock<IWeeklyAwardRepository>();
        awards.Setup(a => a.GetAllAwardsForQuinielaAsync(QuinielaId)).ReturnsAsync(new List<WeeklyAward>());
        var weeks = new Mock<IWeekRepository>();
        weeks.Setup(w => w.GetBySeasonIdAsync(SeasonId)).ReturnsAsync(new List<Week> { week });
        var announcements = new Mock<IChampionAnnouncementRepository>();
        announcements.Setup(r => r.GetAsync(QuinielaId, SeasonId, It.IsAny<string>())).ReturnsAsync((ChampionAnnouncement?)null);
        announcements.Setup(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>())).ReturnsAsync(true);
        var cardRepo = new Mock<ICardUseRepository>();
        cardRepo.Setup(c => c.GetSeasonPointsAsync(QuinielaId, SeasonId, default)).ReturnsAsync(cards);

        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.Quinielas).Returns(quinielas.Object);
        uow.Setup(u => u.Seasons).Returns(seasons.Object);
        uow.Setup(u => u.QuinielaMembers).Returns(memberRepo.Object);
        uow.Setup(u => u.Picks).Returns(pickRepo.Object);
        uow.Setup(u => u.WeeklyAwards).Returns(awards.Object);
        uow.Setup(u => u.Weeks).Returns(weeks.Object);
        uow.Setup(u => u.ChampionAnnouncements).Returns(announcements.Object);
        uow.Setup(u => u.CardUses).Returns(cardRepo.Object);

        var push = new Mock<INotificationDispatcher>();
        push.Setup(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        var sut = new ChampionApplication(uow.Object, new ScoringEngine(), push.Object, new Mock<IAppLogger<ChampionApplication>>().Object);
        return (uow, push, sut);
    }

    [Fact]
    public async Task AvisoDeCampeon_ConCartas_CuentaPuntos()
    {
        var (_, push, sut) = BuildFinishedSeason(alexHits: 1, alexCards: 2, betoHits: 2);

        await sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == 2 && r.Content.Message == "¡Tenemos campeón de Amigos! Alex gana la temporada con 3 puntos."),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AvisoDeCampeon_SinCartas_CuentaAciertos()
    {
        var (_, push, sut) = BuildFinishedSeason(alexHits: 3, alexCards: 0, betoHits: 2);

        await sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == 2 && r.Content.Message == "¡Tenemos campeón de Amigos! Alex gana la temporada con 3 aciertos."),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AvisoDeCampeon_SinAciertosPeroConPuntosDeCartas_SiAnuncia()
    {
        // La puerta es Points > 0: 0 aciertos + 2 de cartas sí es campeón.
        var (_, push, sut) = BuildFinishedSeason(alexHits: 0, alexCards: 2, betoHits: 0);

        await sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == 1 && r.Content.Message.StartsWith("¡Campeón de Amigos!")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------------------------------------------------------------- crónica de respaldo (sin red)

    private static BulletinNarrativeContextDto NarrativeContext(int hits, int cardPoints) => new()
    {
        WeekNumber = 2,
        SeasonName = "Clausura",
        CommunityAccuracyPct = 50m,
        Podium = new List<PodiumMemberDto>
        {
            new() { Position = 1, MemberId = 1, Alias = "Ana", Hits = hits, CardPoints = cardPoints, TotalPicks = 5, AccuracyPct = 60m },
            new() { Position = 2, MemberId = 2, Alias = "Beto", Hits = 2, TotalPicks = 5, AccuracyPct = 40m }
        }
    };

    [Fact]
    public void CronicaDeRespaldo_SinCartas_DiceSoloAciertos()
    {
        var result = GeminiBulletinNarrativeService.GenerateProceduralChronicle(NarrativeContext(hits: 3, cardPoints: 0), "test");

        result.Chronicle.Should().Contain("una cosecha de **3 aciertos**.");
        result.Chronicle.Should().NotContain("de cartas");
    }

    [Fact]
    public void CronicaDeRespaldo_ConCartas_DiceAciertosYPuntosDeCartas()
    {
        var result = GeminiBulletinNarrativeService.GenerateProceduralChronicle(NarrativeContext(hits: 1, cardPoints: 2), "test");

        result.Chronicle.Should().Contain("una cosecha de **1 aciertos y +2 de cartas**.");
    }
}
