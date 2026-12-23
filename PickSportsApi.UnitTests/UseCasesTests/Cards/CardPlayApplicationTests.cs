using System.Text.Json;
using Common;
using Domain.Cards;
using Domain.Entities;
using DTO.Cards;
using FluentAssertions;
using Interface.Persistence;
using Moq;
using UseCases.Cards;
using UseCases.Scoring;
using static UseCases.Cards.CardPlayMessages;
using Match = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests.Cards;

/// <summary>
/// SPEC-032, entrega 2: orden de comprobación (casos 1 a 23), reglas propias, visibilidad, bitácora y comodín.
/// El reloj es falso; los repositorios son mocks con listas que cada prueba modifica antes de actuar.
/// </summary>
public class CardPlayApplicationTests
{
    private const int QuinielaId = 7;
    private const int UserId = 100;
    private const int MeId = 1;
    private const int LeaderId = 2;
    private const int LeagueId = 3;
    private const int SeasonId = 9;
    private const int WeekId = 50;
    private const int PastWeekId = 40;
    private const int Week3Id = 30;

    private static readonly DateTime Before = new(2027, 1, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Start = new(2027, 1, 10, 18, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IQuinielaRepository> _quinielas = new();
    private readonly Mock<IQuinielaMemberRepository> _memberRepo = new();
    private readonly Mock<ILeagueRepository> _leagues = new();
    private readonly Mock<IWeekRepository> _weeks = new();
    private readonly Mock<IMatchRepository> _matches = new();
    private readonly Mock<IPickRepository> _picks = new();
    private readonly Mock<IWeeklyAwardRepository> _awards = new();
    private readonly Mock<ICardRepository> _cards = new();
    private readonly Mock<ICardUseRepository> _cardUses = new();

    private readonly CardPlayTestClock _clock = new() { Now = Before };
    private readonly Team _ame, _gdl, _cru, _tig, _hist1, _hist2, _aaa, _zzz, _yyy;
    private readonly QuinielaMember _memberAna, _memberBeto;
    private readonly Week _week3, _week4, _week5;
    private readonly List<Week> _weekList;
    private readonly List<Match> _weekMatches = new();
    private readonly List<Match> _histMatches = new();
    private readonly List<Pick> _histPicks = new();
    private readonly List<Pick> _weekPicks = new();
    private readonly List<Pick> _extraPicks = new();
    private readonly List<MemberCard> _copies = new();
    private readonly List<CardUse> _memberUses = new();
    private readonly List<CardUse> _weekUses = new();
    private readonly List<CardUse> _added = new();
    private readonly List<CardPointEntry> _cardPoints = new();
    private readonly List<PickAuditLog> _audit = new();
    private readonly List<(int Id, string Json, PickAuditLog Log)> _updates = new();
    private readonly List<Match> _allMatches = new();
    private bool _tryAddResult = true;
    private int _seq;

    private Quiniela _quiniela;
    private League _league;
    private QuinielaMember? _me;

    public CardPlayApplicationTests()
    {
        _ame = MakeTeam(101, "AME", "América");
        _gdl = MakeTeam(102, "GDL", "Guadalajara");
        _cru = MakeTeam(103, "CRU", "Cruz Azul");
        _tig = MakeTeam(104, "TIG", "Tigres");
        _hist1 = MakeTeam(201, "HI1", "Hist 1");
        _hist2 = MakeTeam(202, "HI2", "Hist 2");
        _aaa = MakeTeam(301, "AAA", "Equipo A");
        _zzz = MakeTeam(302, "ZZZ", "Equipo Z");
        _yyy = MakeTeam(303, "YYY", "Equipo Y");

        _quiniela = new Quiniela
        {
            Id = QuinielaId, Name = "Liga MX", QuinielaType = Domain.Enums.QuinielaType.Sports, LeagueId = LeagueId,
            SeasonId = SeasonId, OwnerId = 1, IsActive = true, CardsEnabled = true, Active = true
        };
        _league = new League { Id = LeagueId, Code = CardCatalog.LeagueCode, WeeksCount = 17, Active = true };

        _memberAna = Member(MeId, UserId, "Ana");
        _memberBeto = Member(LeaderId, UserId + 100, "Beto");
        _me = _memberAna;

        _week3 = new Week { Id = Week3Id, WeekNumber = 3, SeasonId = SeasonId, Status = "SCORED", Name = string.Empty, Active = true };
        _week4 = new Week { Id = PastWeekId, WeekNumber = 4, SeasonId = SeasonId, Status = "SCORED", Name = string.Empty, Active = true };
        _week5 = new Week { Id = WeekId, WeekNumber = 5, SeasonId = SeasonId, Status = "PUBLISHED", Name = string.Empty, Active = true };
        _weekList = new List<Week> { _week4, _week5 };

        // Jornada 5: M1 AME-GDL a las 18:00 UTC y M2 CRU-TIG a las 18:30 UTC.
        _weekMatches.Add(Mt(1001, _ame, _gdl, Start));
        _weekMatches.Add(Mt(1002, _cru, _tig, Start.AddMinutes(30)));
        _weekPicks.Add(Pk(MeId, 1001, "AME"));
        _weekPicks.Add(Pk(MeId, 1002, "CRU"));
        _weekPicks.Add(Pk(LeaderId, 1001, "GDL"));
        _weekPicks.Add(Pk(LeaderId, 1002, "TIG"));

        BuildHistory(30, 0);

        SetupMocks();
    }

    // ---------------- Escenario ----------------

    private void SetupMocks()
    {
        _uow.SetupGet(u => u.Quinielas).Returns(_quinielas.Object);
        _uow.SetupGet(u => u.QuinielaMembers).Returns(_memberRepo.Object);
        _uow.SetupGet(u => u.Leagues).Returns(_leagues.Object);
        _uow.SetupGet(u => u.Weeks).Returns(_weeks.Object);
        _uow.SetupGet(u => u.Matches).Returns(_matches.Object);
        _uow.SetupGet(u => u.Picks).Returns(_picks.Object);
        _uow.SetupGet(u => u.WeeklyAwards).Returns(_awards.Object);
        _uow.SetupGet(u => u.Cards).Returns(_cards.Object);
        _uow.SetupGet(u => u.CardUses).Returns(_cardUses.Object);

        _quinielas.Setup(q => q.GetAsync(QuinielaId)).ReturnsAsync(() => _quiniela);
        _leagues.Setup(l => l.GetAsync(LeagueId)).ReturnsAsync(() => _league);
        _memberRepo.Setup(m => m.GetMembershipAsync(QuinielaId, UserId)).ReturnsAsync(() => _me);
        _memberRepo.Setup(m => m.GetMembersAsync(QuinielaId)).ReturnsAsync(() => new List<QuinielaMember> { _memberAna, _memberBeto });

        _weeks.Setup(w => w.GetBySeasonIdAsync(SeasonId)).ReturnsAsync(() => _weekList.ToList());
        _matches.Setup(m => m.GetByWeekIdAsync(It.IsAny<int>())).ReturnsAsync((int weekId) =>
            weekId == WeekId ? _weekMatches.ToList()
            : weekId == PastWeekId ? _histMatches.ToList()
            : new List<Match>());
        _matches.Setup(m => m.GetByIdWithTeamsAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => _allMatches.Concat(_weekMatches).Concat(_histMatches).FirstOrDefault(m => m.Id == id));

        _picks.Setup(p => p.GetAllPicksForWeekAsync(QuinielaId, It.IsAny<int>())).ReturnsAsync(() => _weekPicks.ToList());
        _picks.Setup(p => p.GetAllPicksForQuinielaAsync(QuinielaId))
            .ReturnsAsync(() => _histPicks.Concat(_extraPicks).Concat(_weekPicks).ToList());
        _awards.Setup(a => a.GetAllAwardsForQuinielaAsync(QuinielaId)).ReturnsAsync(() => new List<WeeklyAward>());

        _cards.Setup(c => c.GetQuinielaCardsAsync(QuinielaId, It.IsAny<CancellationToken>())).ReturnsAsync(() => _copies.ToList());

        _cardUses.Setup(c => c.GetMemberUsesAsync(QuinielaId, MeId, It.IsAny<CancellationToken>())).ReturnsAsync(() => _memberUses.ToList());
        _cardUses.Setup(c => c.GetWeekUsesAsync(QuinielaId, WeekId, It.IsAny<CancellationToken>())).ReturnsAsync(() => _weekUses.ToList());
        _cardUses.Setup(c => c.GetSeasonPointsAsync(QuinielaId, SeasonId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _cardPoints.ToList());
        _cardUses.Setup(c => c.GetFinishedMatchesOfTeamsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new List<Match>());
        _cardUses.Setup(c => c.TryAddAsync(It.IsAny<CardUse>(), It.IsAny<IReadOnlyList<PickAuditLog>>(), It.IsAny<CancellationToken>()))
            .Callback<CardUse, IReadOnlyList<PickAuditLog>, CancellationToken>((use, logs, _) =>
            {
                if (!_tryAddResult) return;
                _added.Add(use);
                _audit.AddRange(logs);
            })
            .ReturnsAsync(() => _tryAddResult);
        _cardUses.Setup(c => c.UpdateSelectionAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<PickAuditLog>(), It.IsAny<CancellationToken>()))
            .Callback<int, string, PickAuditLog, CancellationToken>((id, json, log, _) => _updates.Add((id, json, log)))
            .Returns(Task.CompletedTask);
    }

    /// <summary>Historial de la temporada en la jornada 4: el líder acierta <paramref name="leaderHits"/> y Ana <paramref name="anaHits"/>.</summary>
    private void BuildHistory(int leaderHits, int anaHits, int matchCount = 30)
    {
        _histPicks.Clear();
        _histMatches.Clear();
        for (var i = 0; i < matchCount; i++)
        {
            var match = Mt(2000 + i, _hist1, _hist2, Before.AddDays(-7).AddMinutes(i), "post", _week4);
            _histMatches.Add(match);
            _histPicks.Add(Pk(LeaderId, match.Id, "HI1", hit: i < leaderHits, match: match));
            _histPicks.Add(Pk(MeId, match.Id, "HI2", hit: i < anaHits, match: match));
        }
    }

    /// <summary>Partido con inicio antes de la jornada abierta, para las cartas de «durante la jornada».</summary>
    private void SetupAfterLockWeek()
    {
        _weekMatches.Clear();
        _weekPicks.Clear();
        _weekMatches.Add(Mt(1000, _cru, _tig, Start.AddHours(-1), "in"));
        _weekMatches.Add(Mt(1011, _ame, _gdl, Start.AddHours(2)));
        _weekMatches.Add(Mt(1012, _cru, _tig, Start.AddHours(3)));
        _weekPicks.Add(Pk(MeId, 1011, "AME"));
        _weekPicks.Add(Pk(MeId, 1012, "CRU"));
        _weekPicks.Add(Pk(LeaderId, 1011, "GDL"));
        _weekPicks.Add(Pk(LeaderId, 1012, "TIG"));
        _clock.Now = Start;
    }

    private CardPlayApplication App() =>
        new(_uow.Object, new ScoringEngine(), new CardInfoService(_uow.Object), _clock);

    private void AssertRejected(Response<CardUseDto> response, string message)
    {
        response.isSuccess.Should().BeFalse();
        response.Message.Should().Be(message);
        _cardUses.Verify(c => c.TryAddAsync(It.IsAny<CardUse>(), It.IsAny<IReadOnlyList<PickAuditLog>>(), It.IsAny<CancellationToken>()), Times.Never);
        _added.Should().BeEmpty();
    }

    private void AssertAccepted(Response<CardUseDto> response)
    {
        response.isSuccess.Should().BeTrue(because: response.Message);
        _added.Should().HaveCount(1);
    }

    private MemberCard Copy(string effectKey)
    {
        var copy = new MemberCard
        {
            Id = ++_seq, CardNumber = Number(effectKey), CardPackId = 1, Slot = 1,
            QuinielaId = QuinielaId, MemberId = MeId, Active = true
        };
        _copies.Add(copy);
        return copy;
    }

    private CardUse U(string effectKey, int weekId, MemberCard card, int memberId = MeId, int id = 0, int? matchId = null, string selection = "[]")
    {
        var use = new CardUse
        {
            Id = id == 0 ? ++_seq : id, QuinielaId = QuinielaId, MemberId = memberId, WeekId = weekId,
            MemberCardId = card.Id, MemberCard = card, EffectKey = effectKey, MatchId = matchId,
            Member = memberId == MeId ? _memberAna : _memberBeto,
            SelectionJson = selection, GapAtUse = 30, UsedAtUtc = Before, Active = true
        };
        return use;
    }

    private static UseCardRequestDto Use(string effectKey, params (int MatchId, string? PickAbbr)[] items) =>
        new()
        {
            WeekId = WeekId,
            CardNumber = Number(effectKey),
            Items = items.Select(i => new UseCardItemDto { MatchId = i.MatchId, PickAbbr = i.PickAbbr }).ToList()
        };

    private static int Number(string effectKey) =>
        CardCatalog.All.First(d => d.EffectKey == effectKey).Number;

    private static Team MakeTeam(int id, string abbr, string name) =>
        new() { Id = id, Abbreviation = abbr, Name = name, DisplayName = name, EspnTeamId = abbr, LeagueId = LeagueId, Active = true };

    private static QuinielaMember Member(int id, int userId, string alias) => new()
    {
        Id = id, QuinielaId = QuinielaId, UserId = userId, Alias = alias, Role = "MEMBER", Active = true,
        User = new User { Id = userId, Role = "USER", Active = true }
    };

    private Match Mt(int id, Team home, Team away, DateTime utc, string state = "pre", Week? week = null) => new()
    {
        Id = id, WeekId = (week ?? _week5).Id, HomeTeamId = home.Id, AwayTeamId = away.Id, HomeTeam = home, AwayTeam = away,
        DateUtc = utc, StatusState = state, EspnGameId = id.ToString(), Active = true, Week = week ?? _week5
    };

    private Pick Pk(int memberId, int matchId, string abbr, bool auto = false, bool? hit = null, Match? match = null)
    {
        var target = match ?? _weekMatches.FirstOrDefault(m => m.Id == matchId) ?? _histMatches.First(m => m.Id == matchId);
        return new Pick
        {
            Id = ++_seq, QuinielaId = QuinielaId, MemberId = memberId, MatchId = matchId, Match = target,
            PickAbbr = abbr, IsAutoFilled = auto, IsHit = hit, Active = true,
            Member = memberId == MeId ? _memberAna : _memberBeto
        };
    }

    // ---------------- Casos 1 a 9: orden de comprobación ----------------

    [Fact]
    public async Task Caso1_QuinielaInexistente_RechazaSinGastarCopia()
    {
        Copy("paraguas");

        var result = await App().UseAsync(999, UserId, Use("paraguas"));

        AssertRejected(result, QuinielaNotFound);
    }

    [Fact]
    public async Task Caso2_NoEresMiembro_Rechaza()
    {
        Copy("paraguas");
        _me = null;

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, NotMember);
    }

    [Fact]
    public async Task Caso2_MiembroInactivo_Rechaza()
    {
        Copy("paraguas");
        _memberAna.Active = false;

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, NotMember);
    }

    [Fact]
    public async Task Caso3_CartasApagadas_Rechaza()
    {
        Copy("paraguas");
        _quiniela.CardsEnabled = false;

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, CardsOff);
    }

    [Fact]
    public async Task Caso3_LigaNoElegible_Rechaza()
    {
        Copy("paraguas");
        _league.Code = "otra.liga";

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, CardsOff);
    }

    [Fact]
    public async Task Caso3_ApagadasYArchivadas_GanaElMensajeDeApagadas()
    {
        Copy("paraguas");
        _quiniela.CardsEnabled = false;
        _quiniela.IsActive = false;
        _quiniela.ArchivedAt = Before;

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, CardsOff);
    }

    [Fact]
    public async Task Caso4_QuinielaArchivada_Rechaza()
    {
        Copy("paraguas");
        _quiniela.IsActive = false;
        _quiniela.ArchivedAt = Before;

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, Archived);
    }

    [Fact]
    public async Task Caso5_JornadaDeOtraTemporada_Rechaza()
    {
        Copy("paraguas");
        _week5.SeasonId = 99;

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, WeekNotInQuiniela);
    }

    [Fact]
    public async Task Caso5_JornadaDeLiguilla_Rechaza()
    {
        Copy("paraguas");
        _week5.WeekNumber = 18;

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, WeekNotInQuiniela);
    }

    [Fact]
    public async Task Caso5_JornadaInexistente_Rechaza()
    {
        Copy("paraguas");
        var request = Use("paraguas");
        request.WeekId = 999;

        var result = await App().UseAsync(QuinielaId, UserId, request);

        AssertRejected(result, WeekNotInQuiniela);
    }

    [Theory]
    [InlineData("SCORED")]
    [InlineData("DRAFT")]
    public async Task Caso6_JornadaCerrada_Rechaza(string status)
    {
        Copy("paraguas");
        _week5.Status = status;

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, WeekClosed);
    }

    [Fact]
    public async Task Caso6_JornadaSinPartidosActivos_RechazaYNoGastaLaCopia()
    {
        _weekMatches.Clear();
        _weekPicks.Clear();
        Copy("paraguas");

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, WeekClosed);
    }

    [Fact]
    public async Task Estado_JornadaSinPartidosActivos_EsCerradaYNoPuedeJugar()
    {
        _weekMatches.Clear();
        _weekPicks.Clear();
        Copy("paraguas");

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.isSuccess.Should().BeTrue();
        state.Data!.Phase.Should().Be("CLOSED");
        state.Data.CanPlay.Should().BeFalse();
        state.Data.Reason.Should().Be(WeekClosed);
    }

    [Fact]
    public async Task Distancia_PuntosDeCartasSubenDeCincoASeis_Acepta()
    {
        BuildHistory(30, 25);
        _cardPoints.Add(new CardPointEntry(MeId, 4, -1));
        Copy("paraguas");

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertAccepted(result);
    }

    [Fact]
    public async Task Distancia_PuntosDeCartasBajanDeSeisACinco_Rechaza()
    {
        BuildHistory(30, 24);
        _cardPoints.Add(new CardPointEntry(MeId, 4, 1));
        Copy("paraguas");

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, "Necesitas estar a 6 puntos o más del líder. Estás a 5.");
    }

    [Fact]
    public async Task Distancia_PuntosDeLaJornadaActualNoCuentan()
    {
        BuildHistory(30, 24);
        _cardPoints.Add(new CardPointEntry(MeId, 5, 10));
        Copy("paraguas");

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertAccepted(result);
    }

    [Fact]
    public async Task Caso7_CartaFueraDelCatalogo_Rechaza()
    {
        Copy("paraguas");
        var request = Use("paraguas");
        request.CardNumber = 9999;

        var result = await App().UseAsync(QuinielaId, UserId, request);

        AssertRejected(result, NoCard);
    }

    [Fact]
    public async Task Caso7_SinCopiaDeEsaCarta_Rechaza()
    {
        Copy("var");
        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, NoCard);
    }

    [Fact]
    public async Task Caso8_TodasLasCopiasUsadas_Rechaza()
    {
        var copy = Copy("paraguas");
        _memberUses.Add(U("var", PastWeekId, Copy("var")));
        _memberUses.Add(U("paraguas", PastWeekId, copy));

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, NoFreeCopies);
    }

    [Fact]
    public async Task Caso9_EfectoNoDisponible_Rechaza()
    {
        Copy("cambio");

        var result = await App().UseAsync(QuinielaId, UserId, Use("cambio", (1001, "GDL")));

        AssertRejected(result, Unavailable);
    }

    // ---------------- Casos 10 a 23 ----------------

    [Fact]
    public async Task Caso10_YaUsoCartaEnLaJornada_Rechaza()
    {
        Copy("paraguas");
        _memberUses.Add(U("var", WeekId, Copy("var")));

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, AlreadyUsedInWeek);
    }

    [Fact]
    public async Task Caso11_TercerUsoDelMismoEfecto_Rechaza()
    {
        Copy("paraguas");
        _memberUses.Add(U("paraguas", Week3Id, Copy("paraguas")));
        _memberUses.Add(U("paraguas", PastWeekId, Copy("paraguas")));

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, EffectCap);
    }

    [Fact]
    public async Task Caso11_SegundoUsoDelMismoEfecto_Acepta()
    {
        Copy("paraguas");
        _memberUses.Add(U("paraguas", PastWeekId, Copy("paraguas")));

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertAccepted(result);
    }

    [Fact]
    public async Task Caso11_DosCamisetasSoloUnaVez_Rechaza()
    {
        Copy("dobleop");
        _memberUses.Add(U("dobleop", PastWeekId, Copy("dobleop")));

        var result = await App().UseAsync(QuinielaId, UserId, Use("dobleop", (1001, "GDL")));

        AssertRejected(result, EffectCap);
    }

    [Fact]
    public async Task Caso12_SinJornadaCalificada_Rechaza()
    {
        BuildHistory(0, 0, matchCount: 0);
        Copy("paraguas");

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, NoBaseline);
    }

    [Fact]
    public async Task Caso13_DistanciaDeCinco_Rechaza()
    {
        BuildHistory(30, 25);
        Copy("paraguas");

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, "Necesitas estar a 6 puntos o más del líder. Estás a 5.");
    }

    [Fact]
    public async Task Caso13_DistanciaDeSeis_Acepta()
    {
        BuildHistory(30, 24);
        Copy("paraguas");

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertAccepted(result);
    }

    [Fact]
    public async Task Caso13_ModoLiguillaADoce_RechazaConMinimoDoce()
    {
        BuildHistory(30, 19);
        Copy("liguilla");

        var result = await App().UseAsync(QuinielaId, UserId, Use("liguilla", (1001, "AME")));

        AssertRejected(result, "Necesitas estar a 12 puntos o más del líder. Estás a 11.");
    }

    [Fact]
    public async Task Caso13_ModoLiguillaADoceAcepta()
    {
        BuildHistory(30, 18);
        Copy("liguilla");

        var result = await App().UseAsync(QuinielaId, UserId, Use("liguilla", (1001, "AME")));

        AssertAccepted(result);
    }

    [Fact]
    public async Task Caso14_CartaAntesDelCierreYaEmpezo_Rechaza()
    {
        _clock.Now = Start;
        Copy("paraguas");

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertRejected(result, OnlyBeforeLock);
    }

    [Fact]
    public async Task Caso15_CartaDespuesDelCierreEnJornadaAbierta_Rechaza()
    {
        Copy("var");

        var result = await App().UseAsync(QuinielaId, UserId, Use("var", (1002, "TIG")));

        AssertRejected(result, OnlyAfterLock);
    }

    [Fact]
    public async Task Caso16_Ultimo_A31MinutosRechaza()
    {
        _clock.Now = Start.AddMinutes(31);
        Copy("ultimo");

        var result = await App().UseAsync(QuinielaId, UserId, Use("ultimo", (1002, "TIG")));

        AssertRejected(result, OnlyFirstHalfHour);
    }

    [Fact]
    public async Task Caso16_Ultimo_A29MinutosAcepta()
    {
        _clock.Now = Start.AddMinutes(29);
        Copy("ultimo");

        var result = await App().UseAsync(QuinielaId, UserId, Use("ultimo", (1002, "TIG")));

        AssertAccepted(result);
    }

    [Fact]
    public async Task Caso16_Ultimo_EnMinuto30YaNoAcepta()
    {
        _clock.Now = Start.AddMinutes(30);
        Copy("ultimo");

        var result = await App().UseAsync(QuinielaId, UserId, Use("ultimo", (1002, "TIG")));

        AssertRejected(result, OnlyFirstHalfHour);
    }

    [Fact]
    public async Task Caso17_JornadaAutollenadaDurante_Rechaza()
    {
        _clock.Now = Start.AddMinutes(5);
        foreach (var pick in _weekPicks.Where(p => p.MemberId == MeId)) pick.IsAutoFilled = true;
        Copy("var");

        var result = await App().UseAsync(QuinielaId, UserId, Use("var", (1002, "TIG")));

        AssertRejected(result, AutoFilledWeek);
    }

    [Fact]
    public async Task Caso18_CeroPartidosEnVar_DiceEligeUno()
    {
        _clock.Now = Start.AddMinutes(5);
        Copy("var");

        var result = await App().UseAsync(QuinielaId, UserId, Use("var"));

        AssertRejected(result, "Elige 1 partido.");
    }

    [Fact]
    public async Task Caso18_CeroPartidosEnUltimo_DiceRango()
    {
        _clock.Now = Start.AddMinutes(10);
        Copy("ultimo");

        var result = await App().UseAsync(QuinielaId, UserId, Use("ultimo"));

        AssertRejected(result, "Elige de 1 a 20 partidos.");
    }

    [Fact]
    public async Task Caso18_UnPartidoEnEnroque_DiceEligeDos()
    {
        SetupAfterLockWeek();
        Copy("enroque");

        var result = await App().UseAsync(QuinielaId, UserId, Use("enroque", (1011, null)));

        AssertRejected(result, "Elige 2 partidos.");
    }

    [Fact]
    public async Task Caso19_PartidoRepetido_Rechaza()
    {
        _clock.Now = Start.AddMinutes(10);
        Copy("ultimo");

        var result = await App().UseAsync(QuinielaId, UserId, Use("ultimo", (1002, "TIG"), (1002, "TIG")));

        AssertRejected(result, InvalidMatches);
    }

    [Fact]
    public async Task Caso19_PartidoDeOtraJornada_Rechaza()
    {
        _clock.Now = Start.AddMinutes(10);
        Copy("ultimo");

        var result = await App().UseAsync(QuinielaId, UserId, Use("ultimo", (9999, "TIG")));

        AssertRejected(result, InvalidMatches);
    }

    [Fact]
    public async Task Caso20_PartidoYaEmpezo_Rechaza()
    {
        _clock.Now = Start.AddMinutes(10);
        Copy("ultimo");

        var result = await App().UseAsync(QuinielaId, UserId, Use("ultimo", (1001, "GDL")));

        AssertRejected(result, MatchStarted);
    }

    [Theory]
    [InlineData("EMPATE")]
    [InlineData("XYZ")]
    public async Task Caso21_EquipoInvalidoEnCapitan_Rechaza(string pick)
    {
        Copy("capitan");

        var result = await App().UseAsync(QuinielaId, UserId, Use("capitan", (1001, pick)));

        AssertRejected(result, InvalidPick);
    }

    [Fact]
    public async Task Caso21_ResultadoInvalidoEnVar_Rechaza()
    {
        _clock.Now = Start.AddMinutes(5);
        Copy("var");

        var result = await App().UseAsync(QuinielaId, UserId, Use("var", (1002, "XYZ")));

        AssertRejected(result, InvalidPick);
    }

    [Fact]
    public async Task Caso22_CambioSinPickGuardado_Rechaza()
    {
        _clock.Now = Start.AddMinutes(5);
        _weekPicks.RemoveAll(p => p.MemberId == MeId && p.MatchId == 1002);
        Copy("var");

        var result = await App().UseAsync(QuinielaId, UserId, Use("var", (1002, "TIG")));

        AssertRejected(result, PicksNotSaved);
    }

    [Fact]
    public async Task Caso22_CambioAlMismoResultado_Rechaza()
    {
        _clock.Now = Start.AddMinutes(5);
        Copy("var");

        var result = await App().UseAsync(QuinielaId, UserId, Use("var", (1002, "CRU")));

        AssertRejected(result, ChooseDifferent);
    }

    [Fact]
    public async Task Caso22_EnroqueDelMismoTipo_Rechaza()
    {
        SetupAfterLockWeek();
        Copy("enroque");

        var result = await App().UseAsync(QuinielaId, UserId, Use("enroque", (1011, null), (1012, null)));

        AssertRejected(result, SameTypeSwap);
    }

    [Fact]
    public async Task Caso22_DobleOpSinPickGuardado_Rechaza()
    {
        _weekPicks.RemoveAll(p => p.MemberId == MeId && p.MatchId == 1001);
        Copy("dobleop");

        var result = await App().UseAsync(QuinielaId, UserId, Use("dobleop", (1001, "GDL")));

        AssertRejected(result, SaveFirst);
    }

    [Fact]
    public async Task Caso22_DobleOpConElMismoResultado_Rechaza()
    {
        Copy("dobleop");

        var result = await App().UseAsync(QuinielaId, UserId, Use("dobleop", (1001, "AME")));

        AssertRejected(result, ChooseDifferent);
    }

    [Fact]
    public async Task Caso22_DobleOpConOtroResultado_Acepta()
    {
        Copy("dobleop");

        var result = await App().UseAsync(QuinielaId, UserId, Use("dobleop", (1001, "GDL")));

        AssertAccepted(result);
    }

    [Fact]
    public async Task Caso21_EnroqueConPickGuardadoInvalido_RechazaComoInvalido()
    {
        SetupAfterLockWeek();
        _weekPicks.First(p => p.MemberId == MeId && p.MatchId == 1011).PickAbbr = "XYZ";
        Copy("enroque");

        var result = await App().UseAsync(QuinielaId, UserId, Use("enroque", (1011, null), (1012, null)));

        AssertRejected(result, InvalidPick);
    }

    [Fact]
    public async Task Caso22_EspiaSinPickDelLider_Rechaza()
    {
        _weekPicks.RemoveAll(p => p.MemberId == LeaderId && p.MatchId == 1001);
        Copy("espia");

        var result = await App().UseAsync(QuinielaId, UserId, Use("espia", (1001, null)));

        AssertRejected(result, LeaderNoPick);
    }

    [Fact]
    public async Task Caso23_TryAddRechazado_DiceYaUsoCarta()
    {
        Copy("paraguas");
        _tryAddResult = false;

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(AlreadyUsedInWeek);
        _cardUses.Verify(c => c.TryAddAsync(It.IsAny<CardUse>(), It.IsAny<IReadOnlyList<PickAuditLog>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UsoValido_GuardaElUsoConLaDistanciaYElReloj()
    {
        Copy("paraguas");

        var result = await App().UseAsync(QuinielaId, UserId, Use("paraguas"));

        AssertAccepted(result);
        var use = _added[0];
        use.MemberId.Should().Be(MeId);
        use.WeekId.Should().Be(WeekId);
        use.EffectKey.Should().Be("paraguas");
        use.MatchId.Should().BeNull();
        use.SelectionJson.Should().Be("[]");
        use.GapAtUse.Should().Be(30);
        use.UsedAtUtc.Should().Be(Before);
        use.Active.Should().BeTrue();
        use.InfoJson.Should().BeNull();
    }

    // ---------------- Reglas propias (§6.2) ----------------

    [Theory]
    [InlineData("AME", "EMPATE", "EMPATE", "CRU")]
    [InlineData("GDL", "CRU", "AME", "TIG")]
    [InlineData("EMPATE", "TIG", "GDL", "EMPATE")]
    public async Task Enroque_CruzaLasPosicionesEntreLosDosPartidos(string savedA, string savedB, string expectedA, string expectedB)
    {
        SetupAfterLockWeek();
        _weekPicks.First(p => p.MemberId == MeId && p.MatchId == 1011).PickAbbr = savedA;
        _weekPicks.First(p => p.MemberId == MeId && p.MatchId == 1012).PickAbbr = savedB;
        Copy("enroque");

        var result = await App().UseAsync(QuinielaId, UserId, Use("enroque", (1011, null), (1012, null)));

        AssertAccepted(result);
        var selections = CardSelection.Parse(_added[0].SelectionJson);
        selections.Should().Equal(new CardSelection(1011, expectedA), new CardSelection(1012, expectedB));
        _audit.Should().HaveCount(2);
        _audit.Should().OnlyContain(l => l.Source == "CARD" && l.Action == "card-enroque" && l.Active);
    }

    [Fact]
    public async Task Var_GuardaBitacoraConElCambio()
    {
        _clock.Now = Start.AddMinutes(5);
        Copy("var");

        var result = await App().UseAsync(QuinielaId, UserId, Use("var", (1002, "TIG")));

        AssertAccepted(result);
        _audit.Should().ContainSingle();
        var log = _audit[0];
        log.Source.Should().Be("CARD");
        log.Action.Should().Be("card-var");
        log.MatchId.Should().Be(1002);
        log.PickAbbr.Should().Be("TIG");
        log.Active.Should().BeTrue();
        log.MemberId.Should().Be(MeId);
        log.WeekId.Should().Be(WeekId);
        log.QuinielaId.Should().Be(QuinielaId);
    }

    [Fact]
    public async Task Refuerzo_EnDomingoCercaDeMedianocheUtc_AceptaElDomingoYRechazaElSabado()
    {
        // Sábado 23:50 en México (05:50 UTC) y domingo 00:30 (06:30 UTC). Hora de México = UTC - 6.
        _weekMatches.Clear();
        _weekPicks.Clear();
        _weekMatches.Add(Mt(1000, _cru, _tig, new DateTime(2027, 1, 10, 5, 30, 0, DateTimeKind.Utc), "in"));
        _weekMatches.Add(Mt(1003, _cru, _tig, new DateTime(2027, 1, 10, 5, 50, 0, DateTimeKind.Utc)));
        _weekMatches.Add(Mt(1001, _ame, _gdl, new DateTime(2027, 1, 10, 6, 30, 0, DateTimeKind.Utc)));
        _weekPicks.Add(Pk(MeId, 1003, "CRU"));
        _weekPicks.Add(Pk(MeId, 1001, "AME"));
        _clock.Now = new DateTime(2027, 1, 10, 5, 45, 0, DateTimeKind.Utc);
        Copy("refuerzo");
        Copy("refuerzo");

        var rejected = await App().UseAsync(QuinielaId, UserId, Use("refuerzo", (1003, "TIG")));
        AssertRejected(rejected, SundayOnly);

        var accepted = await App().UseAsync(QuinielaId, UserId, Use("refuerzo", (1001, "GDL")));
        AssertAccepted(accepted);
    }

    [Fact]
    public async Task Estado_JornadaSinDomingo_SoloCuentaElUltimoDia()
    {
        _weekMatches.Clear();
        _weekPicks.Clear();
        _weekMatches.Add(Mt(1021, _ame, _gdl, new DateTime(2027, 1, 11, 18, 0, 0, DateTimeKind.Utc)));
        _weekMatches.Add(Mt(1022, _cru, _tig, new DateTime(2027, 1, 12, 18, 0, 0, DateTimeKind.Utc)));

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.isSuccess.Should().BeTrue();
        state.Data!.Matches.Single(m => m.MatchId == 1021).IsSunday.Should().BeFalse();
        state.Data.Matches.Single(m => m.MatchId == 1022).IsSunday.Should().BeTrue();
    }

    [Fact]
    public async Task Estado_DomingoCercaDeMedianoche_EsDomingoSoloDespuesDeLasSeisUtc()
    {
        _weekMatches.Clear();
        _weekPicks.Clear();
        _weekMatches.Add(Mt(1001, _ame, _gdl, new DateTime(2027, 1, 10, 6, 0, 0, DateTimeKind.Utc)));
        _weekMatches.Add(Mt(1002, _cru, _tig, new DateTime(2027, 1, 10, 5, 59, 0, DateTimeKind.Utc)));
        _clock.Now = Before;

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.Data!.Matches.Single(m => m.MatchId == 1001).IsSunday.Should().BeTrue();
        state.Data.Matches.Single(m => m.MatchId == 1002).IsSunday.Should().BeFalse();
    }

    // Cábala (gafete): el mejor resultado sale de los picks acertados del miembro en jornadas anteriores.

    private void AddPastWins(Team home, Team away, string pick, bool hit, int id)
    {
        var match = Mt(id, home, away, Before.AddDays(-14).AddMinutes(id), "post", _week3);
        _extraPicks.Add(Pk(MeId, id, pick, hit: hit, match: match));
    }

    [Fact]
    public async Task Gafete_ElMejorResultadoLocalSeRepite_Acepta()
    {
        // AME: gana dos veces (W=2) y pierde una (L=1). Su mejor resultado es ganar.
        AddPastWins(_ame, _zzz, "AME", true, 2101);
        AddPastWins(_ame, _yyy, "AME", true, 2102);
        AddPastWins(_aaa, _ame, "AAA", true, 2103);
        _clock.Now = Before;
        Copy("gafete");

        var result = await App().UseAsync(QuinielaId, UserId, Use("gafete", (1001, null)));

        AssertAccepted(result);
        CardSelection.Parse(_added[0].SelectionJson).Should().ContainSingle()
            .Which.PickAbbr.Should().Be("AME");
    }

    [Fact]
    public async Task Gafete_ElPickNoRepiteElMejorResultado_Rechaza()
    {
        AddPastWins(_ame, _zzz, "AME", true, 2101);
        AddPastWins(_ame, _yyy, "AME", true, 2102);
        AddPastWins(_aaa, _ame, "AAA", true, 2103);
        _weekPicks.First(p => p.MemberId == MeId && p.MatchId == 1001).PickAbbr = "GDL";
        Copy("gafete");

        var result = await App().UseAsync(QuinielaId, UserId, Use("gafete", (1001, null)));

        AssertRejected(result, NotBestRepeat);
    }

    [Fact]
    public async Task Gafete_EmpateDeMaximos_CualquieraDeLosDosTiposVale()
    {
        // AME: una victoria (W=1) y una derrota (L=1): ambos tipos son su mejor resultado.
        AddPastWins(_ame, _zzz, "AME", true, 2101);
        AddPastWins(_aaa, _ame, "AAA", true, 2103);
        _weekPicks.First(p => p.MemberId == MeId && p.MatchId == 1001).PickAbbr = "GDL";
        Copy("gafete");

        var result = await App().UseAsync(QuinielaId, UserId, Use("gafete", (1001, null)));

        AssertAccepted(result);
    }

    [Fact]
    public async Task Gafete_VisitanteConVictoriaComoVisitante_Acepta()
    {
        // TIG gana cuando juega de visitante: el pick «TIG» en CRU-TIG repite su mejor resultado.
        AddPastWins(_aaa, _tig, "TIG", true, 2104);
        _weekPicks.First(p => p.MemberId == MeId && p.MatchId == 1002).PickAbbr = "TIG";
        Copy("gafete");

        var result = await App().UseAsync(QuinielaId, UserId, Use("gafete", (1002, null)));

        AssertAccepted(result);
    }

    [Fact]
    public async Task Espia_GuardaElPickDelLiderYLoRevelaSoloAEl()
    {
        _clock.Now = Before;
        Copy("espia");

        var result = await App().UseAsync(QuinielaId, UserId, Use("espia", (1001, null)));

        AssertAccepted(result);
        result.Data!.Info.Should().Equal("Beto eligió Visitante.");
        JsonSerializer.Deserialize<List<string>>(_added[0].InfoJson!).Should().Equal("Beto eligió Visitante.");
    }

    // ---------------- Comodín (§6.1 y §6.4) ----------------

    [Fact]
    public async Task Comodin_SeReservaYSeCambiaHastaQueEmpiece()
    {
        _clock.Now = Before;
        Copy("comodin");
        var use = U("comodin", WeekId, Copy("comodin"), id: 500, matchId: 1001, selection: "[{\"MatchId\":1001,\"PickAbbr\":null}]");
        _memberUses.Add(use);

        var first = await App().ChooseReservedPickAsync(QuinielaId, UserId, 500, "GDL");
        var second = await App().ChooseReservedPickAsync(QuinielaId, UserId, 500, "AME");

        first.isSuccess.Should().BeTrue(because: first.Message);
        second.isSuccess.Should().BeTrue(because: second.Message);
        _updates.Should().HaveCount(2);
        CardSelection.Parse(_updates[1].Json).Should().ContainSingle()
            .Which.Should().Be(new CardSelection(1001, "AME"));
        _updates[0].Log.Action.Should().Be("card-comodin");
        _updates[0].Log.Source.Should().Be("CARD");
        _updates[0].Log.PickAbbr.Should().Be("GDL");
        _updates[0].Log.MatchId.Should().Be(1001);
        first.Data!.CanChoosePick.Should().BeTrue();
    }

    [Fact]
    public async Task Comodin_PickInvalido_Rechaza()
    {
        _clock.Now = Before;
        _memberUses.Add(U("comodin", WeekId, Copy("comodin"), id: 500, matchId: 1001, selection: "[{\"MatchId\":1001,\"PickAbbr\":null}]"));

        var result = await App().ChooseReservedPickAsync(QuinielaId, UserId, 500, "ZZZ");

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(InvalidPick);
        _cardUses.Verify(c => c.UpdateSelectionAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<PickAuditLog>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Comodin_PartidoYaEmpezo_Rechaza()
    {
        _clock.Now = Start.AddMinutes(5);
        _memberUses.Add(U("comodin", WeekId, Copy("comodin"), id: 500, matchId: 1001, selection: "[{\"MatchId\":1001,\"PickAbbr\":null}]"));

        var result = await App().ChooseReservedPickAsync(QuinielaId, UserId, 500, "GDL");

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be(MatchStarted);
    }

    [Fact]
    public async Task Comodin_UsoInexistenteOQueNoEsComodin_DiceLaCartaNoExiste()
    {
        _clock.Now = Before;
        _memberUses.Add(U("var", WeekId, Copy("var"), id: 501, matchId: 1001));

        var missing = await App().ChooseReservedPickAsync(QuinielaId, UserId, 999, "GDL");
        var notComodin = await App().ChooseReservedPickAsync(QuinielaId, UserId, 501, "GDL");

        missing.Message.Should().Be(NoCardHere);
        notComodin.Message.Should().Be(NoCardHere);
        missing.isSuccess.Should().BeFalse();
        notComodin.isSuccess.Should().BeFalse();
    }

    // ---------------- Estado (GetStateAsync) ----------------

    [Fact]
    public async Task Estado_CartasApagadas_FallaComoRechazo()
    {
        _quiniela.CardsEnabled = false;

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.isSuccess.Should().BeFalse();
        state.Message.Should().Be(CardsOff);
    }

    [Fact]
    public async Task Estado_QuinielaArchivada_NoFallaYNoDejaJugar()
    {
        Copy("paraguas");
        _quiniela.IsActive = false;
        _quiniela.ArchivedAt = Before;

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.isSuccess.Should().BeTrue();
        state.Data!.CanPlay.Should().BeFalse();
        state.Data.Reason.Should().Be(Archived);
    }

    [Fact]
    public async Task Estado_YaUsoCartaEnLaJornada_NoPuedeJugarYMuestraSuCarta()
    {
        Copy("paraguas");
        var mine = U("var", WeekId, Copy("var"), id: 700, matchId: 1002, selection: "[{\"MatchId\":1002,\"PickAbbr\":\"TIG\"}]");
        _memberUses.Add(mine);
        _weekUses.Add(mine);

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.Data!.CanPlay.Should().BeFalse();
        state.Data.Reason.Should().Be(AlreadyUsedInWeek);
        state.Data.MyUse.Should().NotBeNull();
        state.Data.MyUse!.Items.Should().ContainSingle().Which.CardPick.Should().Be("TIG");
    }

    [Fact]
    public async Task Estado_DistanciaCinco_NoPuedeJugarConElMensajeDeSeis()
    {
        BuildHistory(30, 25);
        Copy("paraguas");

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.Data!.CanPlay.Should().BeFalse();
        state.Data.Gap.Should().Be(5);
        state.Data.MinGap.Should().Be(6);
        state.Data.Reason.Should().Be("Necesitas estar a 6 puntos o más del líder. Estás a 5.");
        state.Data.LeaderAlias.Should().Be("Beto");
    }

    [Fact]
    public async Task Estado_EfectosConCopiasYUsosRestantes()
    {
        Copy("paraguas");
        Copy("paraguas");
        Copy("cambio");
        _memberUses.Add(U("paraguas", PastWeekId, Copy("paraguas")));

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        var paraguas = state.Data!.Effects.Single(e => e.EffectKey == "paraguas");
        paraguas.UsesLeft.Should().Be(1);
        paraguas.CanUse.Should().BeTrue();
        paraguas.Cards.Should().ContainSingle().Which.AvailableCopies.Should().Be(2);
        var cambio = state.Data.Effects.Single(e => e.EffectKey == "cambio");
        cambio.CanUse.Should().BeFalse();
        cambio.Reason.Should().Be(Unavailable);
    }

    [Fact]
    public async Task Estado_SinJornadaIndicada_EligeLaVigente()
    {
        var state = await App().GetStateAsync(QuinielaId, null, UserId);

        state.isSuccess.Should().BeTrue();
        state.Data!.WeekId.Should().Be(WeekId);
        state.Data.Phase.Should().Be("BEFORE");
    }

    [Fact]
    public async Task Estado_JornadaConPartidosMarcadosYAbiertos()
    {
        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        var match = state.Data!.Matches.Single(m => m.MatchId == 1001);
        match.MyPick.Should().Be("AME");
        match.IsOpen.Should().BeTrue();
        match.HomeAbbr.Should().Be("AME");
        match.AwayName.Should().Be("Guadalajara");
    }

    // ---------------- Visibilidad (§6.6 y R7) ----------------

    [Fact]
    public async Task Visibilidad_AntesDeEmpezarNadaDeOtroMiembro()
    {
        _weekUses.Add(U("paraguas", WeekId, Copy("paraguas"), memberId: LeaderId));
        _weekUses.Add(U("ultimo", WeekId, Copy("ultimo"), memberId: LeaderId, matchId: 1002, selection: "[{\"MatchId\":1002,\"PickAbbr\":\"TIG\"}]"));

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.Data!.OtherUses.Should().BeEmpty();
    }

    [Fact]
    public async Task Visibilidad_ItemsSoloDePartidosYaEmpezados_YSinInfoNiCambioDePick()
    {
        _clock.Now = Start.AddMinutes(5);
        var beto = U("espia", WeekId, Copy("espia"), memberId: LeaderId, matchId: 1001,
            selection: "[{\"MatchId\":1001,\"PickAbbr\":null},{\"MatchId\":1002,\"PickAbbr\":\"TIG\"}]");
        beto.InfoJson = "[\"Ana eligió Local.\"]";
        _weekUses.Add(beto);

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        var visible = state.Data!.OtherUses.Should().ContainSingle().Subject;
        visible.Alias.Should().Be("Beto");
        visible.Items.Should().ContainSingle().Which.MatchId.Should().Be(1001);
        visible.Items[0].OriginalPick.Should().Be("GDL");
        visible.Info.Should().BeEmpty();
        visible.CanChoosePick.Should().BeFalse();
    }

    [Fact]
    public async Task Visibilidad_CartaDeJornadaSeRevelaAlEmpezarLaJornada()
    {
        _weekUses.Add(U("paraguas", WeekId, Copy("paraguas"), memberId: LeaderId));
        _clock.Now = Start;

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.Data!.OtherUses.Should().ContainSingle().Which.EffectKey.Should().Be("paraguas");
    }

    [Fact]
    public async Task Visibilidad_UsoConPartidoSinEmpezar_NoSeRevela()
    {
        _clock.Now = Start.AddMinutes(5);
        _weekUses.Add(U("ultimo", WeekId, Copy("ultimo"), memberId: LeaderId, matchId: 1002, selection: "[{\"MatchId\":1002,\"PickAbbr\":\"TIG\"}]"));

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.Data!.OtherUses.Should().BeEmpty();
    }

    [Fact]
    public async Task Visibilidad_MiPropioUsoVaCompletoConInfo()
    {
        _clock.Now = Start.AddMinutes(5);
        var mine = U("espia", WeekId, Copy("espia"), matchId: 1001, selection: "[{\"MatchId\":1001,\"PickAbbr\":null}]");
        mine.InfoJson = "[\"Beto eligió Visitante.\"]";
        _memberUses.Add(mine);
        _weekUses.Add(mine);

        var state = await App().GetStateAsync(QuinielaId, WeekId, UserId);

        state.Data!.MyUse!.Info.Should().Equal("Beto eligió Visitante.");
        state.Data.MyUse.Items.Should().ContainSingle().Which.OriginalPick.Should().Be("AME");
        state.Data.OtherUses.Should().BeEmpty();
    }

    // ---------------- Auxiliares ----------------

    private sealed class CardPlayTestClock : TimeProvider
    {
        public DateTime Now { get; set; }

        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
    }
}
