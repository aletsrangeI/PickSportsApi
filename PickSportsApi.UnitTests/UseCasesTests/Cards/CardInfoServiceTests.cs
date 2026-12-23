using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Moq;
using UseCases.Cards;
using Match = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests.Cards;

/// <summary>SPEC-032, entrega 2 (§6.5): textos exactos de los efectos de información.</summary>
public class CardInfoServiceTests
{
    private const int Me = 1;
    private const int Leader = 2;
    private const int QuinielaId = 7;

    private static readonly DateTime KickOff = new(2027, 1, 10, 18, 0, 0, DateTimeKind.Utc);

    private readonly Team _ame = MakeTeam(101, "AME", "América");
    private readonly Team _gdl = MakeTeam(102, "GDL", "Guadalajara");
    private readonly Team _zzz = MakeTeam(302, "ZZZ", "Equipo Z");
    private readonly Team _yyy = MakeTeam(303, "YYY", "Equipo Y");
    private readonly Team _aaa = MakeTeam(301, "AAA", "Equipo A");

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<ICardUseRepository> _cardUses = new();
    private readonly List<Match> _finished = new();

    public CardInfoServiceTests()
    {
        _uow.SetupGet(u => u.CardUses).Returns(_cardUses.Object);
        _cardUses.Setup(c => c.GetFinishedMatchesOfTeamsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _finished.ToList());
    }

    private CardInfoService Service() => new(_uow.Object);

    private static Team MakeTeam(int id, string abbr, string name) =>
        new() { Id = id, Abbreviation = abbr, Name = name, DisplayName = name, EspnTeamId = abbr, LeagueId = 3, Active = true };

    private Match Mt(int id, Team home, Team away, string? winner = null, string state = "post") => new()
    {
        Id = id, WeekId = 50, HomeTeamId = home.Id, AwayTeamId = away.Id, HomeTeam = home, AwayTeam = away,
        DateUtc = KickOff.AddDays(-7).AddMinutes(id), StatusState = state, WinnerAbbr = winner, Active = true,
        EspnGameId = id.ToString()
    };

    private Match Today() => Mt(1001, _ame, _gdl, state: "pre");

    private Pick Pk(int memberId, int matchId, string abbr) => new()
    {
        MemberId = memberId, MatchId = matchId, PickAbbr = abbr, QuinielaId = QuinielaId, Active = true
    };

    private static CardInfoContext Context(IReadOnlyList<Pick> picks, int? leader = Leader, string? alias = "Beto") =>
        new(Me, leader, alias, picks);

    // ---------------- Chisme ----------------

    [Fact]
    public async Task Chisme_CuentaLosPicksDeLosOtrosSinContarAlQueUsaLaCarta()
    {
        var match = Today();
        var picks = new List<Pick>
        {
            Pk(Me, match.Id, "AME"),
            Pk(3, match.Id, "AME"), Pk(4, match.Id, "AME"),
            Pk(5, match.Id, "EMPATE"),
            Pk(6, match.Id, "GDL"), Pk(7, match.Id, "GDL"), Pk(8, match.Id, "GDL"),
            Pk(9, 999, "GDL")
        };

        var lines = await Service().BuildAsync("chisme", new[] { match }, Context(picks));

        lines.Should().Equal("América: 2", "Empate: 1", "Guadalajara: 3");
    }

    [Fact]
    public async Task Chisme_SinPicksDeOtros_DaCeros()
    {
        var match = Today();

        var lines = await Service().BuildAsync("chisme", new[] { match }, Context(new List<Pick> { Pk(Me, match.Id, "AME") }));

        lines.Should().Equal("América: 0", "Empate: 0", "Guadalajara: 0");
    }

    // ---------------- Espía ----------------

    [Fact]
    public async Task Espia_DiceLoQueEligioElLiderEnTresFormas()
    {
        var match = Today();
        var picks = new List<Pick> { Pk(Leader, match.Id, "AME") };
        var local = await Service().BuildAsync("espia", new[] { match }, Context(picks));

        picks[0].PickAbbr = "GDL";
        var visitante = await Service().BuildAsync("espia", new[] { match }, Context(picks));

        picks[0].PickAbbr = "EMPATE";
        var empate = await Service().BuildAsync("espia", new[] { match }, Context(picks));

        local.Should().Equal("Beto eligió Local.");
        visitante.Should().Equal("Beto eligió Visitante.");
        empate.Should().Equal("Beto eligió Empate.");
    }

    [Fact]
    public async Task Espia_NuncaRevelaAlPropioUsuario()
    {
        var match = Today();
        var picks = new List<Pick> { Pk(Me, match.Id, "AME") };

        var lines = await Service().BuildAsync("espia", new[] { match }, Context(picks, leader: Me, alias: "Ana"));

        lines.Should().BeEmpty();
    }

    [Fact]
    public async Task Espia_SinPickDelLiderOSinLider_NoRevelaNada()
    {
        var match = Today();

        var sinPick = await Service().BuildAsync("espia", new[] { match }, Context(new List<Pick>()));
        var sinLider = await Service().BuildAsync("espia", new[] { match }, Context(new List<Pick> { Pk(Leader, match.Id, "AME") }, leader: null, alias: null));

        sinPick.Should().BeEmpty();
        sinLider.Should().BeEmpty();
    }

    // ---------------- Stats ----------------

    [Fact]
    public async Task Stats_UltimosCincoDelMasRecienteAlMasAntiguo()
    {
        _finished.AddRange(new[]
        {
            Mt(1, _ame, _zzz, winner: "AME"),
            Mt(2, _zzz, _ame, winner: "EMPATE"),
            Mt(3, _ame, _yyy, winner: "YYY"),
            Mt(4, _ame, _zzz, winner: "AME"),
            Mt(5, _aaa, _ame, winner: "AME"),
            Mt(6, _aaa, _ame, winner: "AAA")
        });
        var match = Today();

        var lines = await Service().BuildAsync("stats", new[] { match }, Context(new List<Pick>()));

        lines.Should().Equal(
            "América: G E P G G en sus últimos 5 partidos.",
            "Guadalajara: sin partidos anteriores.",
            "Entre ellos: sin partidos anteriores.");
    }

    [Fact]
    public async Task Stats_HistorialEntreLosDosEquipos()
    {
        _finished.AddRange(new[]
        {
            Mt(1, _ame, _gdl, winner: "AME"),
            Mt(2, _gdl, _ame, winner: "EMPATE"),
            Mt(3, _ame, _gdl, winner: "GDL")
        });
        var match = Today();

        var lines = await Service().BuildAsync("stats", new[] { match }, Context(new List<Pick>()));

        lines.Should().Contain("Entre ellos: 1 de América, 1 empates, 1 de Guadalajara.");
        lines[0].Should().Be("América: G E P en sus últimos 3 partidos.");
        lines[1].Should().Be("Guadalajara: P E G en sus últimos 3 partidos.");
    }

    // ---------------- Oráculo ----------------

    [Fact]
    public async Task Oraculo_VentajaDeTresODeMasSugiereLocal()
    {
        for (var i = 0; i < 5; i++) _finished.Add(Mt(10 + i, _ame, _zzz, winner: "AME"));

        var lines = await Service().BuildAsync("oraculo", new[] { Today() }, Context(new List<Pick>()));

        lines.Should().Equal("América vs Guadalajara: Local");
    }

    [Fact]
    public async Task Oraculo_VentajaDeMenosTresSugiereVisitante()
    {
        for (var i = 0; i < 5; i++) _finished.Add(Mt(10 + i, _zzz, _gdl, winner: "GDL"));

        var lines = await Service().BuildAsync("oraculo", new[] { Today() }, Context(new List<Pick>()));

        lines.Should().Equal("América vs Guadalajara: Visitante");
    }

    [Fact]
    public async Task Oraculo_SinDatosEmpateConLaVentajaDelLocal()
    {
        var lines = await Service().BuildAsync("oraculo", new[] { Today() }, Context(new List<Pick>()));

        lines.Should().Equal("América vs Guadalajara: Empate");
    }

    // ---------------- Otros ----------------

    [Theory]
    [InlineData("var")]
    [InlineData("paraguas")]
    [InlineData("comodin")]
    public async Task EfectoSinInformacion_NoDaLineas(string effectKey)
    {
        var lines = await Service().BuildAsync(effectKey, new[] { Today() }, Context(new List<Pick>()));

        lines.Should().BeEmpty();
        CardInfoService.IsInfoEffect(effectKey).Should().BeFalse();
    }

    [Theory]
    [InlineData("chisme", true)]
    [InlineData("espia", true)]
    [InlineData("stats", true)]
    [InlineData("oraculo", true)]
    [InlineData("var", false)]
    public void IsInfoEffect_SoloLosCuatroDeInformacion(string effectKey, bool expected)
    {
        CardInfoService.IsInfoEffect(effectKey).Should().Be(expected);
    }

    [Fact]
    public async Task SinRepositorioDeUsos_StatsDiceSinPartidosAnteriores()
    {
        _uow.SetupGet(u => u.CardUses).Returns((ICardUseRepository?)null!);

        var lines = await Service().BuildAsync("stats", new[] { Today() }, Context(new List<Pick>()));

        lines.Should().Equal(
            "América: sin partidos anteriores.",
            "Guadalajara: sin partidos anteriores.",
            "Entre ellos: sin partidos anteriores.");
    }
}
