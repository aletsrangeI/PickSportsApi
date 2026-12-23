using Domain.Entities;
using Interface.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using Xunit;

namespace PickSportsApi.UnitTests.PersistenceTests;

public class CardRepositoryTests : IDisposable
{
    private const int Quiniela = 1;
    private const int Member = 10;
    private const int Season = 3;
    private const int MaxWeek = 17;

    private readonly ApplicationDbContext _context;
    private readonly CardRepository _repository;

    public CardRepositoryTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new ApplicationDbContext(options, new AuditableEntitySaveChangesInterceptor());
        _repository = new CardRepository(_context);
    }

    private async Task<Week> AddWeekAsync(int weekNumber, string status = "LOCKED", int seasonId = Season)
    {
        var week = new Week
        {
            SeasonId = seasonId, WeekNumber = weekNumber, Name = $"Jornada {weekNumber}", Status = status, Active = true
        };
        _context.Weeks.Add(week);
        await _context.SaveChangesAsync();
        return week;
    }

    private async Task<Match> AddMatchAsync(Week week, bool active = true)
    {
        var match = new Match { WeekId = week.Id, EspnGameId = Guid.NewGuid().ToString(), Active = active };
        _context.Matches.Add(match);
        await _context.SaveChangesAsync();
        return match;
    }

    private async Task AddPickAsync(Match match, bool autoFilled = false, int member = Member)
    {
        _context.Picks.Add(new Pick
        {
            QuinielaId = Quiniela, MemberId = member, MatchId = match.Id, PickAbbr = "LOC",
            IsAutoFilled = autoFilled, Active = true
        });
        await _context.SaveChangesAsync();
    }

    /// <summary>Jornada con partidos activos y pick manual del miembro en todos ellos.</summary>
    private async Task<Week> AddCompleteWeekAsync(int weekNumber, string status = "LOCKED", int matches = 2)
    {
        var week = await AddWeekAsync(weekNumber, status);
        for (var i = 0; i < matches; i++)
        {
            var match = await AddMatchAsync(week);
            await AddPickAsync(match);
        }

        return week;
    }

    private async Task<CardPack> AddPackAsync(Week week, int member = Member, string kind = CardPack.KindWeek)
    {
        var pack = new CardPack
        {
            QuinielaId = Quiniela, MemberId = member, WeekId = week.Id, SetCode = "LMX1", Kind = kind, Active = true
        };
        _context.CardPacks.Add(pack);
        await _context.SaveChangesAsync();
        return pack;
    }

    private async Task<CardUse> AddUseAsync(Week week, string effectKey, int? matchId = null, int member = Member, bool active = true)
    {
        var use = new CardUse
        {
            QuinielaId = Quiniela, MemberId = member, WeekId = week.Id, MemberCardId = 1, EffectKey = effectKey,
            MatchId = matchId, SelectionJson = "[]", UsedAtUtc = DateTime.UtcNow, Active = active
        };
        _context.CardUses.Add(use);
        await _context.SaveChangesAsync();
        return use;
    }

    private async Task AddAwardAsync(Week week, string awardType = "MVP", int member = Member)
    {
        _context.WeeklyAwards.Add(new WeeklyAward
        {
            QuinielaId = Quiniela, WeekId = week.Id, MemberId = member, AwardType = awardType, AwardValue1 = "1", Active = true
        });
        await _context.SaveChangesAsync();
    }

    private static List<MemberCard> FiveCards(int quinielaId = Quiniela, int member = Member) =>
        Enumerable.Range(1, 5)
            .Select(slot => new MemberCard
            {
                Slot = slot, QuinielaId = quinielaId, MemberId = member, CardNumber = slot, IsNew = true, Active = true
            })
            .ToList();

    // ---------- Jornadas que ganan sobre ----------

    [Fact]
    public async Task GetWeekIdsEarningPack_JornadaLlenaAMano_GanaSobre()
    {
        // Arrange
        var week = await AddCompleteWeekAsync(1);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().Equal(week.Id);
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_JornadaSCORED_GanaSobre()
    {
        // Arrange
        var week = await AddCompleteWeekAsync(1, status: "SCORED");

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().Equal(week.Id);
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_JornadaDadaDeBaja_NoGanaSobreAunqueEstéLlena()
    {
        // Arrange: jornada sobrante de ESPN (borrado lógico) con picks manuales completos
        var week = await AddCompleteWeekAsync(1);
        week.Active = false;
        await _context.SaveChangesAsync();

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_PickAutollenado_NoGanaSobre()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        var match = await AddMatchAsync(week);
        await AddPickAsync(match, autoFilled: true);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_FaltaUnPick_NoGanaSobre()
    {
        // Arrange: dos partidos, solo uno con pick manual
        var week = await AddWeekAsync(1);
        var conPick = await AddMatchAsync(week);
        await AddMatchAsync(week);
        await AddPickAsync(conPick);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_JornadaPublicada_NoGanaSobre()
    {
        // Arrange
        await AddCompleteWeekAsync(1, status: "PUBLISHED");

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_JornadaMayorQueElMaximo_NoGanaSobre()
    {
        // Arrange: la jornada 5 llena, pero el máximo permitido es 4
        await AddCompleteWeekAsync(5);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, maxWeekNumber: 4);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_JornadaSinPartidos_NoGanaSobre()
    {
        // Arrange
        await AddWeekAsync(1);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_JornadaDeOtraTemporada_NoGanaSobre()
    {
        // Arrange
        var week = await AddWeekAsync(1, seasonId: Season + 1);
        var match = await AddMatchAsync(week);
        await AddPickAsync(match);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_JornadaQueYaTieneSobre_NoSeRepite()
    {
        // Arrange
        var week = await AddCompleteWeekAsync(1);
        await AddPackAsync(week);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_PartidoInactivoSinPick_NoImpideElSobre()
    {
        // Arrange: el partido inactivo no tiene pick y no debe contar
        var week = await AddWeekAsync(1);
        var activo = await AddMatchAsync(week);
        await AddPickAsync(activo);
        await AddMatchAsync(week, active: false);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().Equal(week.Id);
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_PickDeOtroMiembro_NoCuenta()
    {
        // Arrange: el pick manual pertenece a otro miembro
        var week = await AddWeekAsync(1);
        var match = await AddMatchAsync(week);
        await AddPickAsync(match, member: Member + 1);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    // ---------- Comodín y tipo de sobre ----------

    [Fact]
    public async Task GetWeekIdsEarningPack_ComodinSobrePartidoSinPick_CuentaComoLlenado()
    {
        // Arrange: un partido con pick manual y otro sin pick pero con «comodin» activo
        var week = await AddWeekAsync(1);
        var conPick = await AddMatchAsync(week);
        await AddPickAsync(conPick);
        var reservado = await AddMatchAsync(week);
        await AddUseAsync(week, "comodin", matchId: reservado.Id);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().Equal(week.Id);
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_ComodinDadoDeBaja_NoCuentaComoLlenado()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        var conPick = await AddMatchAsync(week);
        await AddPickAsync(conPick);
        var reservado = await AddMatchAsync(week);
        await AddUseAsync(week, "comodin", matchId: reservado.Id, active: false);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_ComodinDeOtroMiembro_NoCuenta()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        var conPick = await AddMatchAsync(week);
        await AddPickAsync(conPick);
        var reservado = await AddMatchAsync(week);
        await AddUseAsync(week, "comodin", matchId: reservado.Id, member: Member + 1);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_OtroEfectoEnElPartido_NoCuenta()
    {
        // Arrange: el partido sin pick tiene una carta «var», no «comodin»
        var week = await AddWeekAsync(1);
        var conPick = await AddMatchAsync(week);
        await AddPickAsync(conPick);
        var sinPick = await AddMatchAsync(week);
        await AddUseAsync(week, "var", matchId: sinPick.Id);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_ComodinDeOtroPartido_NoCuentaElPartidoSinPick()
    {
        // Arrange: el «comodin» apunta a otro partido; el que no tiene pick queda vacío
        var week = await AddWeekAsync(1);
        var conPick = await AddMatchAsync(week);
        await AddPickAsync(conPick);
        await AddMatchAsync(week);
        await AddUseAsync(week, "comodin", matchId: conPick.Id);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_SobreMvpNoBloqueaSobreSemanal()
    {
        // Arrange: jornada llena con sobre MVP ya dado, pero sin sobre WEEK
        var week = await AddCompleteWeekAsync(1, status: "SCORED");
        await AddPackAsync(week, kind: CardPack.KindMvp);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().Equal(week.Id);
    }

    [Fact]
    public async Task GetWeekIdsEarningPack_SobreSemanalYaDado_NoSeRepiteAunqueHayaMvp()
    {
        // Arrange
        var week = await AddCompleteWeekAsync(1, status: "SCORED");
        await AddPackAsync(week, kind: CardPack.KindWeek);

        // Act
        var ids = await _repository.GetWeekIdsEarningPackAsync(Quiniela, Member, Season, MaxWeek);

        // Assert
        ids.Should().BeEmpty();
    }

    // ---------- Sobre MVP («Figura de la jornada») ----------

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_UsoMvpYGalardonMvp_GanaSobre()
    {
        // Arrange
        var week = await AddWeekAsync(1, status: "SCORED");
        await AddUseAsync(week, "mvp");
        await AddAwardAsync(week);

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().Equal(week.Id);
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_SinUsoMvp_NoGanaSobre()
    {
        // Arrange: galardón MVP, pero el miembro no usó «mvp»
        var week = await AddWeekAsync(1, status: "SCORED");
        await AddUseAsync(week, "var", matchId: null);
        await AddAwardAsync(week);

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_UsoMvpDadoDeBaja_NoGanaSobre()
    {
        // Arrange
        var week = await AddWeekAsync(1, status: "SCORED");
        await AddUseAsync(week, "mvp", active: false);
        await AddAwardAsync(week);

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_UsoMvpDeOtroMiembro_NoGanaSobre()
    {
        // Arrange: el uso «mvp» es de otro miembro y el galardón también
        var week = await AddWeekAsync(1, status: "SCORED");
        await AddUseAsync(week, "mvp", member: Member + 1);
        await AddAwardAsync(week, member: Member + 1);

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_GalardonDeOtroTipo_NoGanaSobre()
    {
        // Arrange: uso «mvp» y galardón distinto de MVP
        var week = await AddWeekAsync(1, status: "SCORED");
        await AddUseAsync(week, "mvp");
        await AddAwardAsync(week, awardType: "REY_SORPRESAS");

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_GalardonDeOtroMiembro_NoGanaSobre()
    {
        // Arrange: el galardón MVP es de otro miembro
        var week = await AddWeekAsync(1, status: "SCORED");
        await AddUseAsync(week, "mvp");
        await AddAwardAsync(week, member: Member + 1);

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_JornadaNoCalificada_NoGanaSobre()
    {
        // Arrange: la jornada sigue LOCKED
        var week = await AddWeekAsync(1, status: "LOCKED");
        await AddUseAsync(week, "mvp");
        await AddAwardAsync(week);

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_YaTieneSobreMvp_NoSeRepite()
    {
        // Arrange
        var week = await AddWeekAsync(1, status: "SCORED");
        await AddUseAsync(week, "mvp");
        await AddAwardAsync(week);
        await AddPackAsync(week, kind: CardPack.KindMvp);

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_SobreSemanalNoImpideElMvp()
    {
        // Arrange: ya tiene el sobre WEEK de la jornada; el MVP es otro sobre
        var week = await AddWeekAsync(1, status: "SCORED");
        await AddUseAsync(week, "mvp");
        await AddAwardAsync(week);
        await AddPackAsync(week, kind: CardPack.KindWeek);

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().Equal(week.Id);
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_JornadaDeOtraTemporada_NoGanaSobre()
    {
        // Arrange
        var week = await AddWeekAsync(1, status: "SCORED", seasonId: Season + 1);
        await AddUseAsync(week, "mvp");
        await AddAwardAsync(week);

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekIdsEarningMvpPack_VariasJornadas_OrdenadasPorNumero()
    {
        // Arrange: se insertan al revés para comprobar el orden
        var tercera = await AddWeekAsync(3, status: "SCORED");
        var segunda = await AddWeekAsync(2, status: "SCORED");
        foreach (var week in new[] { tercera, segunda })
        {
            await AddUseAsync(week, "mvp");
            await AddAwardAsync(week);
        }

        // Act
        var ids = await _repository.GetWeekIdsEarningMvpPackAsync(Quiniela, Member, Season);

        // Assert
        ids.Should().Equal(segunda.Id, tercera.Id);
    }

    // ---------- Apertura ----------

    [Fact]
    public async Task TryOpenPack_CincoCartas_AbreElSobreYLasGuarda()
    {
        // Arrange
        var week = await AddCompleteWeekAsync(1);
        var pack = await AddPackAsync(week);

        // Act
        var ok = await _repository.TryOpenPackAsync(pack.Id, DateTime.UtcNow, FiveCards());

        // Assert
        ok.Should().BeTrue();
        var stored = await _context.CardPacks.AsNoTracking().SingleAsync(p => p.Id == pack.Id);
        stored.OpenedAt.Should().NotBeNull();
        (await _context.MemberCards.CountAsync(c => c.CardPackId == pack.Id)).Should().Be(5);
    }

    [Fact]
    public async Task TryOpenPack_AbiertoDosVeces_DevuelveFalseYConservaLasCinco()
    {
        // Arrange
        var week = await AddCompleteWeekAsync(1);
        var pack = await AddPackAsync(week);
        await _repository.TryOpenPackAsync(pack.Id, DateTime.UtcNow, FiveCards());

        // Act
        var segundaVez = await _repository.TryOpenPackAsync(pack.Id, DateTime.UtcNow, FiveCards());

        // Assert
        segundaVez.Should().BeFalse();
        (await _context.MemberCards.CountAsync(c => c.CardPackId == pack.Id)).Should().Be(5);
    }

    [Fact]
    public async Task TryOpenPack_SobreInexistente_DevuelveFalse()
    {
        // Act
        var ok = await _repository.TryOpenPackAsync(packId: 999, DateTime.UtcNow, FiveCards());

        // Assert
        ok.Should().BeFalse();
        (await _context.MemberCards.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task GetQuinielaCards_SoloDevuelveCopiasActivas()
    {
        // Arrange
        var week = await AddCompleteWeekAsync(1);
        var pack = await AddPackAsync(week);
        var cartas = FiveCards();
        cartas[0].Active = false;
        await _repository.TryOpenPackAsync(pack.Id, DateTime.UtcNow, cartas);

        // Act
        var copias = await _repository.GetQuinielaCardsAsync(Quiniela);

        // Assert
        copias.Should().HaveCount(4);
    }

    // ---------- Imágenes ----------

    [Fact]
    public async Task GetImageInfos_DevuelveDatosSinBytes()
    {
        // Arrange
        _context.CardImages.Add(new CardImage
        {
            CardNumber = 5, ContentType = "image/webp", Data = new byte[] { 1, 2, 3 }, ThumbData = new byte[] { 9 },
            Author = "Autor", License = "CC BY-SA 4.0", SourceUrl = "https://ejemplo.test/5"
        });
        await _context.SaveChangesAsync();

        // Act
        var infos = await _repository.GetImageInfosAsync();

        // Assert
        infos.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new CardImageInfo(5, "Autor", "CC BY-SA 4.0", "https://ejemplo.test/5"));
    }

    [Fact]
    public async Task GetImage_MiniaturaYCompleta_DevuelvenSuPropioContenido()
    {
        // Arrange
        _context.CardImages.Add(new CardImage
        {
            CardNumber = 5, ContentType = "image/webp", Data = new byte[] { 1, 2, 3 }, ThumbData = new byte[] { 9, 8 }
        });
        await _context.SaveChangesAsync();

        // Act
        var miniatura = await _repository.GetImageAsync(5, thumbnail: true);
        var completa = await _repository.GetImageAsync(5, thumbnail: false);

        // Assert
        miniatura.Should().NotBeNull();
        miniatura!.Data.Should().Equal(9, 8);
        completa.Should().NotBeNull();
        completa!.Data.Should().Equal(1, 2, 3);
        completa.ContentType.Should().Be("image/webp");
    }

    [Fact]
    public async Task GetImage_SinImagenPropia_DevuelveNull()
    {
        // Act
        var imagen = await _repository.GetImageAsync(cardNumber: 77, thumbnail: false);

        // Assert
        imagen.Should().BeNull();
    }

    // ---------- Índices del modelo (InMemory no los aplica) ----------

    [Fact]
    public void Model_TieneLosIndicesUnicosDeSobresCartasEImagenes()
    {
        // Arrange
        var sobres = _context.Model.FindEntityType(typeof(CardPack))!;
        var cartas = _context.Model.FindEntityType(typeof(MemberCard))!;
        var imagenes = _context.Model.FindEntityType(typeof(CardImage))!;

        // Assert
        sobres.GetIndexes().Should().Contain(i => i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "QuinielaId", "MemberId", "WeekId", "Kind" }));
        cartas.GetIndexes().Should().Contain(i => i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "CardPackId", "Slot" }));
        cartas.GetIndexes().Should().Contain(i => !i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "QuinielaId", "MemberId" }));
        imagenes.GetIndexes().Should().Contain(i => i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "CardNumber" }));
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }
}
