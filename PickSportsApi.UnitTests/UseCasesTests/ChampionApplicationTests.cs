using Common;
using Domain.Entities;
using Domain.Common;
using DTO.Champions;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Champions;
using UseCases.Scoring;
using Xunit;
using MatchEntity = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-024: Salon de Campeones, anuncios idempotentes, podios con empate y copa del campeon.</summary>
public class ChampionApplicationTests
{
    private const int QuinielaId = 4;
    private const int SeasonId = 50;
    private const int LeagueId = 5;
    private const int ChampionUserId = 11;
    private const int RivalUserId = 12;
    private const int ThirdUserId = 13;
    private const int ChampionMemberId = 101;
    private const int RivalMemberId = 102;
    private const int ThirdMemberId = 103;

    private sealed class Ctx
    {
        public readonly Mock<IUnitOfWork> Uow = new();
        public readonly Mock<IQuinielaRepository> Quinielas = new();
        public readonly Mock<ISeasonRepository> Seasons = new();
        public readonly Mock<IQuinielaMemberRepository> Members = new();
        public readonly Mock<IPickRepository> Picks = new();
        public readonly Mock<IWeeklyAwardRepository> Awards = new();
        public readonly Mock<IWeekRepository> Weeks = new();
        public readonly Mock<IDuelRepository> Duels = new();
        public readonly Mock<IChampionAnnouncementRepository> Announcements = new();
        public readonly Mock<IQuinielaChampionCupRepository> Cups = new();
        public readonly Mock<INotificationDispatcher> Push = new();
        public readonly Mock<IAppLogger<ChampionApplication>> Logger = new();

        public readonly Quiniela Quiniela = new()
        {
            Id = QuinielaId, Name = "Amigos", LeagueId = LeagueId, SeasonId = SeasonId,
            GamificationEnabled = true, IsActive = true
        };
        public readonly Season Season = new()
        {
            Id = SeasonId, LeagueId = LeagueId, Name = "Clausura 2027", IsFinished = true,
            EndDate = new DateTime(2027, 5, 31)
        };
        public readonly List<QuinielaMember> MemberList;
        public readonly List<Week> WeekList = new()
        {
            new Week { Id = 70, SeasonId = SeasonId, WeekNumber = 1, Name = "Jornada 1", Active = true },
            new Week { Id = 71, SeasonId = SeasonId, WeekNumber = 2, Name = "Jornada 2", Active = true }
        };
        public readonly List<Pick> PickList = new();
        public readonly List<WeeklyAward> AwardList = new();
        public readonly List<DuelFixture> FixtureList = new();
        public QuinielaDuelSeason? DuelInfo;
        private int _nextMatchId = 5000;

        public Ctx()
        {
            MemberList = new List<QuinielaMember>
            {
                new() { Id = ChampionMemberId, QuinielaId = QuinielaId, UserId = ChampionUserId, Alias = "Alex", TotalHits = 5, TotalUpsets = 2, Active = true, User = new User { Id = ChampionUserId, DisplayName = "Alejandro", AvatarUrl = "https://img/alex.png" } },
                new() { Id = RivalMemberId, QuinielaId = QuinielaId, UserId = RivalUserId, Alias = "Beto", TotalHits = 2, Active = true, User = new User { Id = RivalUserId, DisplayName = "Roberto" } },
                new() { Id = ThirdMemberId, QuinielaId = QuinielaId, UserId = ThirdUserId, Alias = "Caro", TotalHits = 1, Active = true, User = new User { Id = ThirdUserId, DisplayName = "Carolina" } }
            };

            Uow.Setup(u => u.Quinielas).Returns(Quinielas.Object);
            Uow.Setup(u => u.Seasons).Returns(Seasons.Object);
            Uow.Setup(u => u.QuinielaMembers).Returns(Members.Object);
            Uow.Setup(u => u.Picks).Returns(Picks.Object);
            Uow.Setup(u => u.WeeklyAwards).Returns(Awards.Object);
            Uow.Setup(u => u.Weeks).Returns(Weeks.Object);
            Uow.Setup(u => u.Duels).Returns(Duels.Object);
            Uow.Setup(u => u.ChampionAnnouncements).Returns(Announcements.Object);
            Uow.Setup(u => u.ChampionCups).Returns(Cups.Object);
            Uow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);

            Quinielas.Setup(q => q.GetAsync(QuinielaId)).ReturnsAsync(() => Quiniela);
            Quinielas.Setup(q => q.GetUserQuinielasAsync(It.IsAny<int>())).ReturnsAsync(new List<Quiniela>());
            Quinielas.Setup(q => q.GetByLeagueIdAsync(LeagueId)).ReturnsAsync(new List<Quiniela>());
            Seasons.Setup(s => s.GetAsync(SeasonId)).ReturnsAsync(() => Season);
            Members.Setup(m => m.GetMembersAsync(QuinielaId)).ReturnsAsync(() => MemberList);
            Picks.Setup(p => p.GetAllPicksForQuinielaAsync(QuinielaId)).ReturnsAsync(() => PickList);
            Awards.Setup(a => a.GetAllAwardsForQuinielaAsync(QuinielaId)).ReturnsAsync(() => AwardList);
            Weeks.Setup(w => w.GetBySeasonIdAsync(SeasonId)).ReturnsAsync(() => WeekList);
            Duels.Setup(d => d.GetSeasonInfoAsync(QuinielaId)).ReturnsAsync(() => DuelInfo);
            Duels.Setup(d => d.GetFixturesAsync(QuinielaId)).ReturnsAsync(() => FixtureList);
            Announcements.Setup(r => r.GetAsync(QuinielaId, SeasonId, It.IsAny<string>()))
                .ReturnsAsync((ChampionAnnouncement?)null);
            Announcements.Setup(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>())).ReturnsAsync(true);
            Announcements.Setup(r => r.UpdateAsync(It.IsAny<ChampionAnnouncement>())).ReturnsAsync(true);
            Cups.Setup(r => r.GetAsync(QuinielaId, SeasonId)).ReturnsAsync((QuinielaChampionCup?)null);
            Cups.Setup(r => r.InsertAsync(It.IsAny<QuinielaChampionCup>())).ReturnsAsync(true);
            Cups.Setup(r => r.UpdateAsync(It.IsAny<QuinielaChampionCup>())).ReturnsAsync(true);

            // Cada despacho personal entrega a un dispositivo: el anuncio suma 1 por usuario.
            Push.Setup(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        }

        public ChampionApplication Sut => new(Uow.Object, new ScoringEngine(), Push.Object, Logger.Object);

        public Week Week(int number) => WeekList.First(w => w.WeekNumber == number);

        public void AddPicks(int memberId, int weekNumber, int hits, int upsets = 0, int humillaciones = 0)
        {
            var week = Week(weekNumber);
            for (var i = 0; i < hits; i++)
            {
                var id = _nextMatchId++;
                PickList.Add(new Pick
                {
                    QuinielaId = QuinielaId,
                    MemberId = memberId,
                    MatchId = id,
                    PickAbbr = "LOC",
                    IsHit = true,
                    IsUpsetHit = i < upsets,
                    Match = new MatchEntity { Id = id, WeekId = week.Id, Week = week }
                });
            }
            for (var i = 0; i < humillaciones; i++)
            {
                var id = _nextMatchId++;
                PickList.Add(new Pick
                {
                    QuinielaId = QuinielaId,
                    MemberId = memberId,
                    MatchId = id,
                    PickAbbr = "LOC",
                    IsHit = false,
                    IsHumillacion = true,
                    Match = new MatchEntity { Id = id, WeekId = week.Id, Week = week }
                });
            }
        }

        public void AddMvp(int memberId, int weekNumber)
        {
            AwardList.Add(new WeeklyAward
            {
                QuinielaId = QuinielaId,
                WeekId = Week(weekNumber).Id,
                MemberId = memberId,
                AwardType = "MVP",
                AwardValue1 = "1",
                Week = Week(weekNumber)
            });
        }

        public void SetupStandardQuinielaRace()
        {
            AddPicks(ChampionMemberId, 1, hits: 2, upsets: 1);
            AddPicks(ChampionMemberId, 2, hits: 1);
            AddPicks(RivalMemberId, 1, hits: 1);
            AddPicks(RivalMemberId, 2, hits: 1);
            AddPicks(ThirdMemberId, 1, hits: 0);
            AddPicks(ThirdMemberId, 2, hits: 1);
        }

        public void SetupClosedDuels(string? cupName = "Copa de Oro")
        {
            DuelInfo = new QuinielaDuelSeason
            {
                QuinielaId = QuinielaId,
                Seed = 1,
                GeneratedAt = DateTime.UtcNow,
                ChampionMemberId = ChampionMemberId,
                ClosedAt = DateTime.UtcNow,
                CupName = cupName,
                PunishmentText = "Paga la cena"
            };
            FixtureList.Add(new DuelFixture
            {
                Id = 1, QuinielaId = QuinielaId, WeekNumber = 1, Round = 1, Leg = 1,
                HomeMemberId = ChampionMemberId, AwayMemberId = RivalMemberId,
                Result = "HOME", HomeHits = 6, AwayHits = 2
            });
            FixtureList.Add(new DuelFixture
            {
                Id = 2, QuinielaId = QuinielaId, WeekNumber = 2, Round = 2, Leg = 1,
                HomeMemberId = RivalMemberId, AwayMemberId = ChampionMemberId,
                Result = "AWAY", HomeHits = 3, AwayHits = 5
            });
            FixtureList.Add(new DuelFixture
            {
                Id = 3, QuinielaId = QuinielaId, WeekNumber = 3, Round = 3, Leg = 1,
                HomeMemberId = ChampionMemberId, AwayMemberId = RivalMemberId,
                Result = "DRAW", HomeHits = 4, AwayHits = 4
            });
        }
    }

    // ---------------------------------------------------------------- Escenario: anuncio de duelos una sola vez

    [Fact]
    public async Task AnnounceDuelChampion_CuandoSeCorona_EnviaPushUnaSolaVezYRegistraAnuncio()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupClosedDuels();
        var saves = 0;
        var savesAtPush = -1;
        ctx.Uow.Setup(u => u.Save(It.IsAny<CancellationToken>()))
            .Callback(() => saves++)
            .ReturnsAsync(1);
        ChampionAnnouncement? inserted = null;
        ctx.Announcements.Setup(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()))
            .Callback<ChampionAnnouncement>(a => inserted = a)
            .ReturnsAsync(true);
        ctx.Push.Setup(p => p.DispatchToUserAsync(It.Is<NotificationRequest>(r => r.UserId == ChampionUserId), It.IsAny<CancellationToken>()))
            .Callback(() => savesAtPush = saves)
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));

        // Act: primera calificacion y recalificacion de la misma jornada
        await ctx.Sut.AnnounceDuelChampionAsync(QuinielaId, SeasonId);
        ctx.Announcements.Setup(r => r.GetAsync(QuinielaId, SeasonId, "DUEL_CHAMPION")).ReturnsAsync(() => inserted);
        await ctx.Sut.AnnounceDuelChampionAsync(QuinielaId, SeasonId);

        // Assert
        inserted.Should().NotBeNull();
        inserted!.QuinielaId.Should().Be(QuinielaId);
        inserted.SeasonId.Should().Be(SeasonId);
        inserted.Kind.Should().Be("DUEL_CHAMPION");
        inserted.ChampionMemberId.Should().Be(ChampionMemberId);
        inserted.Active.Should().BeTrue();
        inserted.Recipients.Should().Be(3);
        savesAtPush.Should().BeGreaterThan(0, "el anuncio debe guardarse antes de enviar el push");

        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                r.UserId == ChampionUserId &&
                r.Content.Message == "¡Ganaste los duelos de Amigos! Define tu copa y el castigo." &&
                r.Content.Url == "/standings?tab=champions" &&
                r.Content.Category == NotificationCategories.Standings),
            It.IsAny<CancellationToken>()), Times.Once);
        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                (r.UserId == RivalUserId || r.UserId == ThirdUserId) &&
                r.Content.Message == "¡Ya hay campeón de los duelos! Alex se lleva Copa de Oro en Amigos." &&
                r.Content.Url == "/standings?tab=champions"),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
        ctx.Announcements.Verify(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()), Times.Once);
        ctx.Announcements.Verify(r => r.UpdateAsync(It.IsAny<ChampionAnnouncement>()), Times.Never);
    }

    [Fact]
    public async Task AnnounceDuelChampion_SinCopa_UsaLaCoronaEnElMensaje()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupClosedDuels(cupName: null);

        // Act
        await ctx.Sut.AnnounceDuelChampionAsync(QuinielaId, SeasonId);

        // Assert
        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.Content.Message == "¡Ya hay campeón de los duelos! Alex se lleva la corona en Amigos."),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task AnnounceDuelChampion_ConGamificacionApagada_NoAnuncia()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Quiniela.GamificationEnabled = false;
        ctx.SetupClosedDuels();

        // Act
        await ctx.Sut.AnnounceDuelChampionAsync(QuinielaId, SeasonId);

        // Assert
        ctx.Announcements.Verify(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()), Times.Never);
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------- Escenario: campeon de quiniela al cerrar

    [Fact]
    public async Task AnnounceQuinielaChampion_AlFinalizarTemporada_CoronaAlPrimeroYEnviaAviso()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        ctx.AddMvp(ChampionMemberId, 1);
        ChampionAnnouncement? inserted = null;
        ctx.Announcements.Setup(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()))
            .Callback<ChampionAnnouncement>(a => inserted = a)
            .ReturnsAsync(true);

        // Act
        await ctx.Sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        inserted.Should().NotBeNull();
        inserted!.Kind.Should().Be("QUINIELA_CHAMPION");
        inserted.ChampionMemberId.Should().Be(ChampionMemberId);
        inserted.Active.Should().BeTrue();
        inserted.Recipients.Should().Be(3);
        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == ChampionUserId && r.Content.Message == "¡Campeón de Amigos! Tu carta ya está en el Salón de Campeones."),
            It.IsAny<CancellationToken>()), Times.Once);
        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                (r.UserId == RivalUserId || r.UserId == ThirdUserId) &&
                r.Content.Message == "¡Tenemos campeón de Amigos! Alex gana la temporada con 3 aciertos."),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_TemporadaNoFinalizada_NoAnuncia()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Season.IsFinished = false;
        ctx.SetupStandardQuinielaRace();

        // Act
        await ctx.Sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        ctx.Announcements.Verify(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()), Times.Never);
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_TemporadaFinalizadaSinPicksCalificados_NoAnunciaNiEnvia()
    {
        // Arrange: temporada finalizada pero ningun pick calificado (primer lugar con 0 aciertos).
        var ctx = new Ctx();

        // Act
        await ctx.Sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        ctx.Announcements.Verify(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()), Times.Never);
        ctx.Announcements.Verify(r => r.UpdateAsync(It.IsAny<ChampionAnnouncement>()), Times.Never);
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetChampionsHall_TemporadaFinalizadaSinPicksCalificados_SinPodioNiCarta()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(ChampionUserId)).ReturnsAsync(new List<Quiniela> { ctx.Quiniela });

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(ChampionUserId);

        // Assert
        var season = result.Data.Seasons.Should().ContainSingle().Subject;
        season.QuinielaPodium.Should().BeEmpty();
        season.QuinielaChampion.Should().BeNull();
    }

    [Fact]
    public async Task UpdateQuinielaCup_TemporadaFinalizadaSinPicksCalificados_FallaComoNoCampeon()
    {
        // Arrange
        var ctx = new Ctx();

        // Act
        var result = await ctx.Sut.UpdateQuinielaCupAsync(QuinielaId, ChampionUserId, new UpdateQuinielaCupDto
        {
            SeasonId = SeasonId,
            CupName = "Copa"
        });

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Solo el campeón puede editar la copa.");
        ctx.Cups.Verify(r => r.InsertAsync(It.IsAny<QuinielaChampionCup>()), Times.Never);
        ctx.Cups.Verify(r => r.UpdateAsync(It.IsAny<QuinielaChampionCup>()), Times.Never);
    }

    // ---------------------------------------------------------------- Escenario: podio con empate

    [Fact]
    public async Task GetChampionsHall_PodioConEmpateAbsoluto_CompartenLugarYElSiguienteEsTercero()
    {
        // Arrange: Alex y Beto empatan en aciertos, sorpresas, humillaciones, MVP y distribucion por jornada.
        var ctx = new Ctx();
        ctx.AddPicks(ChampionMemberId, 1, hits: 2, upsets: 1, humillaciones: 1);
        ctx.AddPicks(RivalMemberId, 1, hits: 2, upsets: 1, humillaciones: 1);
        ctx.AddPicks(ThirdMemberId, 1, hits: 1);
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(ChampionUserId)).ReturnsAsync(new List<Quiniela> { ctx.Quiniela });

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(ChampionUserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        var season = result.Data.Seasons.Should().ContainSingle().Subject;
        season.QuinielaPodium.Should().HaveCount(3);
        season.QuinielaPodium.Select(p => p.Place).Should().Equal(1, 1, 3);
        season.QuinielaPodium[0].Hits.Should().Be(2);
        season.QuinielaPodium[1].Hits.Should().Be(2);
        season.QuinielaPodium[2].Hits.Should().Be(1);
        season.QuinielaChampion.Should().NotBeNull();
        season.QuinielaChampion!.LeadOverSecond.Should().Be(0);
    }

    [Fact]
    public async Task GetChampionsHall_PodioDeDuelosConEmpateAbsoluto_CompartenLugarYElSiguienteEsTercero()
    {
        // Arrange: Alex y Beto empatan en puntos, victorias y aciertos de temporada; Caro queda debajo.
        var ctx = new Ctx();
        ctx.Season.IsFinished = false;
        ctx.MemberList.First(m => m.Id == ChampionMemberId).TotalHits = 4;
        ctx.MemberList.First(m => m.Id == RivalMemberId).TotalHits = 4;
        ctx.MemberList.First(m => m.Id == ThirdMemberId).TotalHits = 1;
        ctx.DuelInfo = new QuinielaDuelSeason
        {
            QuinielaId = QuinielaId, Seed = 1, GeneratedAt = DateTime.UtcNow,
            ChampionMemberId = ChampionMemberId, ClosedAt = DateTime.UtcNow
        };
        ctx.FixtureList.AddRange(new[]
        {
            new DuelFixture
            {
                Id = 1, QuinielaId = QuinielaId, WeekNumber = 1, Round = 1, Leg = 1,
                HomeMemberId = ChampionMemberId, AwayMemberId = RivalMemberId,
                Result = "DRAW", HomeHits = 2, AwayHits = 2
            },
            new DuelFixture
            {
                Id = 2, QuinielaId = QuinielaId, WeekNumber = 2, Round = 2, Leg = 1,
                HomeMemberId = ChampionMemberId, AwayMemberId = ThirdMemberId,
                Result = "HOME", HomeHits = 3, AwayHits = 1
            },
            new DuelFixture
            {
                Id = 3, QuinielaId = QuinielaId, WeekNumber = 3, Round = 3, Leg = 1,
                HomeMemberId = RivalMemberId, AwayMemberId = ThirdMemberId,
                Result = "HOME", HomeHits = 3, AwayHits = 1
            }
        });
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(ChampionUserId)).ReturnsAsync(new List<Quiniela> { ctx.Quiniela });

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(ChampionUserId);

        // Assert
        var season = result.Data.Seasons.Should().ContainSingle().Subject;
        season.DuelPodium.Should().HaveCount(3);
        season.DuelPodium.Select(p => p.Place).Should().Equal(1, 1, 3);
    }

    [Fact]
    public async Task GetChampionsHall_PodioGeneralConMismoRendimientoPeroDistintosMvp_NoCompartenLugar()
    {
        // Arrange: Alex y Beto empatan en aciertos, sorpresas, humillaciones y distribucion por jornada; Beto tiene 1 MVP.
        var ctx = new Ctx();
        ctx.AddPicks(ChampionMemberId, 1, hits: 2, upsets: 1, humillaciones: 1);
        ctx.AddPicks(RivalMemberId, 1, hits: 2, upsets: 1, humillaciones: 1);
        ctx.AddPicks(ThirdMemberId, 1, hits: 1);
        ctx.AddMvp(RivalMemberId, 1);
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(ChampionUserId)).ReturnsAsync(new List<Quiniela> { ctx.Quiniela });

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(ChampionUserId);

        // Assert
        var season = result.Data.Seasons.Should().ContainSingle().Subject;
        season.QuinielaPodium.Should().HaveCount(3);
        season.QuinielaPodium.Select(p => p.Place).Should().Equal(1, 2, 3);
        season.QuinielaPodium[0].MemberId.Should().Be(RivalMemberId);
        season.QuinielaPodium[1].MemberId.Should().Be(ChampionMemberId);
    }

    // ---------------------------------------------------------------- Escenario: fallo del push no bloquea

    [Fact]
    public async Task AnnounceQuinielaChampion_SiElPushLanzaExcepcion_NoPropagaYRegistraError()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        ctx.Push.Setup(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("push caido"));

        // Act
        var act = () => ctx.Sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        await act.Should().NotThrowAsync();
        // Un error por cada destinatario que falla (campeon y dos miembros); el anuncio se guarda igual
        // antes del envio y al cerrar (Recipients con lo entregado).
        ctx.Logger.Verify(l => l.LogError(It.IsAny<string>(), It.IsAny<object[]>()), Times.Exactly(3));
        ctx.Announcements.Verify(r => r.InsertAsync(It.Is<ChampionAnnouncement>(a => a.Kind == "QUINIELA_CHAMPION")), Times.Once);
        ctx.Uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_SiFallaElPushDeUnMiembro_LosDemasRecibenElAvisoYSeGuardaElConteo()
    {
        // Arrange: el segundo destinatario (Beto) lanza; el campeon y Caro deben recibir igual.
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        ChampionAnnouncement? inserted = null;
        ctx.Announcements.Setup(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()))
            .Callback<ChampionAnnouncement>(a => inserted = a)
            .ReturnsAsync(true);
        ctx.Push.Setup(p => p.DispatchToUserAsync(It.Is<NotificationRequest>(r => r.UserId == RivalUserId), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("push caido para Beto"));

        // Act
        var act = () => ctx.Sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        await act.Should().NotThrowAsync();
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.Is<NotificationRequest>(r => r.UserId == ChampionUserId), It.IsAny<CancellationToken>()), Times.Once);
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.Is<NotificationRequest>(r => r.UserId == ThirdUserId), It.IsAny<CancellationToken>()), Times.Once);
        ctx.Logger.Verify(l => l.LogError(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
        inserted.Should().NotBeNull();
        inserted!.Recipients.Should().Be(2);
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_EnviaCategoriaStandingsYClaveDeGrupoDelCampeon()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        var groupKey = $"CHAMPION:QUINIELA_CHAMPION:q{QuinielaId}:s{SeasonId}:m{ChampionMemberId}";

        // Act
        await ctx.Sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert: todos los avisos del anuncio van en la categoria Standings con la misma GroupKey
        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                r.UserId == ChampionUserId &&
                r.Content.Category == NotificationCategories.Standings &&
                r.Content.GroupKey == groupKey),
            It.IsAny<CancellationToken>()), Times.Once);
        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                (r.UserId == RivalUserId || r.UserId == ThirdUserId) &&
                r.Content.Category == NotificationCategories.Standings &&
                r.Content.GroupKey == groupKey),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_OtroMiembroConElMismoUsuarioDelCampeon_NoRecibeElAvisoGeneral()
    {
        // Arrange: un segundo miembro comparte UserId con el campeon; ese usuario no debe recibir el general.
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        ctx.MemberList.Add(new QuinielaMember
        {
            Id = 104, QuinielaId = QuinielaId, UserId = ChampionUserId, Alias = "Alex2", Active = true
        });

        // Act
        await ctx.Sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert: el usuario del campeon recibe solo su aviso personal; los otros dos reciben el general
        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == ChampionUserId && r.Content.Message.StartsWith("¡Campeón de Amigos!")),
            It.IsAny<CancellationToken>()), Times.Once);
        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == ChampionUserId && r.Content.Message.StartsWith("¡Tenemos campeón")),
            It.IsAny<CancellationToken>()), Times.Never);
        ctx.Push.Verify(p => p.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => (r.UserId == RivalUserId || r.UserId == ThirdUserId) && r.Content.Message.StartsWith("¡Tenemos campeón")),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // ---------------------------------------------------------------- Escenario: reabrir y cerrar sin cambio

    [Fact]
    public async Task AnnounceQuinielaChampion_YaAnunciadoConElMismoCampeon_NoReenviaNiGuarda()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        var existing = new ChampionAnnouncement
        {
            QuinielaId = QuinielaId, SeasonId = SeasonId, Kind = "QUINIELA_CHAMPION",
            ChampionMemberId = ChampionMemberId, AnnouncedAt = DateTime.UtcNow, Recipients = 3, Active = true
        };
        ctx.Announcements.Setup(r => r.GetAsync(QuinielaId, SeasonId, "QUINIELA_CHAMPION")).ReturnsAsync(existing);

        // Act
        await ctx.Sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        ctx.Announcements.Verify(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()), Times.Never);
        ctx.Announcements.Verify(r => r.UpdateAsync(It.IsAny<ChampionAnnouncement>()), Times.Never);
        ctx.Uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_CambioDeCampeon_ReemplazaRegistroYAnunciaAlNuevo()
    {
        // Arrange: el registro previo era de Beto, ahora el primer lugar es Alex.
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        var existing = new ChampionAnnouncement
        {
            QuinielaId = QuinielaId, SeasonId = SeasonId, Kind = "QUINIELA_CHAMPION",
            ChampionMemberId = RivalMemberId, AnnouncedAt = DateTime.UtcNow, Recipients = 3, Active = true
        };
        ctx.Announcements.Setup(r => r.GetAsync(QuinielaId, SeasonId, "QUINIELA_CHAMPION")).ReturnsAsync(existing);

        // Act
        await ctx.Sut.AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        existing.ChampionMemberId.Should().Be(ChampionMemberId);
        existing.Recipients.Should().Be(3);
        ctx.Announcements.Verify(r => r.UpdateAsync(existing), Times.Once);
        ctx.Announcements.Verify(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()), Times.Never);
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.Is<NotificationRequest>(r => r.UserId == ChampionUserId), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetChampionsHall_TemporadaReabierta_OcultaCampeonDeQuiniela()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Season.IsFinished = false;
        ctx.SetupStandardQuinielaRace();
        ctx.SetupClosedDuels();
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(ChampionUserId)).ReturnsAsync(new List<Quiniela> { ctx.Quiniela });

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(ChampionUserId);

        // Assert
        var season = result.Data.Seasons.Should().ContainSingle().Subject;
        season.QuinielaChampion.Should().BeNull();
        season.QuinielaPodium.Should().BeEmpty();
        season.DuelChampion.Should().NotBeNull();
    }

    // ---------------------------------------------------------------- Escenario: usuario ajeno

    [Fact]
    public async Task GetChampionsHall_UsuarioAjeno_NoVeLaTemporada()
    {
        // Arrange: el repositorio solo devuelve quinielas donde el usuario es miembro activo.
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        const int foreignUserId = 999;
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(foreignUserId)).ReturnsAsync(new List<Quiniela>());

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(foreignUserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.Seasons.Should().BeEmpty();
        ctx.Quinielas.Verify(q => q.GetUserQuinielasAsync(foreignUserId), Times.Once);
    }

    // ---------------------------------------------------------------- Salon: contenido, duelos y gamificacion

    [Fact]
    public async Task GetChampionsHall_ConDuelosCerrados_IncluyePodioDueloYCartaDelCampeon()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Season.IsFinished = false;
        ctx.SetupClosedDuels();
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(ChampionUserId)).ReturnsAsync(new List<Quiniela> { ctx.Quiniela });

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(ChampionUserId);

        // Assert
        var season = result.Data.Seasons.Should().ContainSingle().Subject;
        season.QuinielaId.Should().Be(QuinielaId);
        season.QuinielaName.Should().Be("Amigos");
        season.SeasonId.Should().Be(SeasonId);
        season.SeasonName.Should().Be("Clausura 2027");
        season.DuelPodium.Select(p => p.Place).Should().Equal(1, 2);
        season.DuelPodium[0].MemberId.Should().Be(ChampionMemberId);
        season.DuelPodium[0].Points.Should().Be(7);
        season.DuelPodium[0].Hits.Should().Be(5);
        season.QuinielaChampion.Should().BeNull();

        var card = season.DuelChampion!;
        card.Should().NotBeNull();
        card.MemberId.Should().Be(ChampionMemberId);
        card.UserId.Should().Be(ChampionUserId);
        card.Alias.Should().Be("Alex");
        card.DisplayName.Should().Be("Alejandro");
        card.Points.Should().Be(7);
        card.TotalHits.Should().Be(5);
        card.TotalUpsets.Should().Be(2);
        card.BestWeekHits.Should().Be(6);
        card.BestWeekNumber.Should().Be(1);
        card.BestStreak.Should().Be(2);
        card.LeadOverSecond.Should().Be(6);
        card.Record.Should().Be("2-1-0");
        card.CupName.Should().Be("Copa de Oro");
        card.PunishmentText.Should().Be("Paga la cena");
        card.CanEditCup.Should().BeTrue();
    }

    [Fact]
    public async Task GetChampionsHall_TemporadaFinalizada_IncluyeCartaCompletaDelCampeonDeQuiniela()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        ctx.AddMvp(ChampionMemberId, 1);
        var cup = new QuinielaChampionCup
        {
            QuinielaId = QuinielaId, SeasonId = SeasonId, CupName = "Copa del Salon",
            PunishmentText = "Trae la pizza", Active = true
        };
        ctx.Cups.Setup(r => r.GetAsync(QuinielaId, SeasonId)).ReturnsAsync(cup);
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(ChampionUserId)).ReturnsAsync(new List<Quiniela> { ctx.Quiniela });

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(ChampionUserId);

        // Assert
        var season = result.Data.Seasons.Should().ContainSingle().Subject;
        season.DuelPodium.Should().BeEmpty();
        season.DuelChampion.Should().BeNull();
        var card = season.QuinielaChampion!;
        card.MemberId.Should().Be(ChampionMemberId);
        card.UserId.Should().Be(ChampionUserId);
        card.Alias.Should().Be("Alex");
        card.DisplayName.Should().Be("Alejandro");
        card.AvatarUrl.Should().Be("https://img/alex.png");
        card.Points.Should().Be(3);
        card.TotalHits.Should().Be(3);
        card.TotalUpsets.Should().Be(1);
        card.WeeklyWins.Should().Be(1);
        card.BestWeekHits.Should().Be(2);
        card.BestWeekNumber.Should().Be(1);
        card.BestStreak.Should().Be(3);
        card.LeadOverSecond.Should().Be(1);
        card.Record.Should().BeNull();
        card.CupName.Should().Be("Copa del Salon");
        card.PunishmentText.Should().Be("Trae la pizza");
        card.CanEditCup.Should().BeTrue();
    }

    [Fact]
    public async Task GetChampionsHall_GamificacionApagada_SoloMuestraPodioDeQuiniela()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Quiniela.GamificationEnabled = false;
        ctx.SetupStandardQuinielaRace();
        ctx.SetupClosedDuels();
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(ChampionUserId)).ReturnsAsync(new List<Quiniela> { ctx.Quiniela });

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(ChampionUserId);

        // Assert
        var season = result.Data.Seasons.Should().ContainSingle().Subject;
        season.DuelPodium.Should().BeEmpty();
        season.DuelChampion.Should().BeNull();
        season.QuinielaPodium.Should().NotBeEmpty();
        season.QuinielaChampion.Should().NotBeNull();
    }

    [Fact]
    public async Task GetChampionsHall_TemporadaEnCursoSinDuelosCerrados_NoMuestraLaTemporada()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Season.IsFinished = false;
        ctx.SetupStandardQuinielaRace();
        ctx.Quinielas.Setup(q => q.GetUserQuinielasAsync(ChampionUserId)).ReturnsAsync(new List<Quiniela> { ctx.Quiniela });

        // Act
        var result = await ctx.Sut.GetChampionsHallAsync(ChampionUserId);

        // Assert
        result.Data.Seasons.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- Copa del campeon de la quiniela

    [Fact]
    public async Task UpdateQuinielaCup_ElCampeonDefineCopaYCastigo_GuardaActivoYDevuelveCarta()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        QuinielaChampionCup? inserted = null;
        ctx.Cups.Setup(r => r.InsertAsync(It.IsAny<QuinielaChampionCup>()))
            .Callback<QuinielaChampionCup>(c => inserted = c)
            .ReturnsAsync(true);

        // Act
        var result = await ctx.Sut.UpdateQuinielaCupAsync(QuinielaId, ChampionUserId, new UpdateQuinielaCupDto
        {
            SeasonId = SeasonId,
            CupName = "  Copa de Campeones  ",
            PunishmentText = "  Paga la cena  "
        });

        // Assert
        result.isSuccess.Should().BeTrue();
        inserted.Should().NotBeNull();
        inserted!.Active.Should().BeTrue();
        inserted.CupName.Should().Be("Copa de Campeones");
        inserted.PunishmentText.Should().Be("Paga la cena");
        result.Data.CupName.Should().Be("Copa de Campeones");
        result.Data.PunishmentText.Should().Be("Paga la cena");
        result.Data.CanEditCup.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateQuinielaCup_NoCampeon_FallaConMensajeDelContrato()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();

        // Act
        var result = await ctx.Sut.UpdateQuinielaCupAsync(QuinielaId, RivalUserId, new UpdateQuinielaCupDto
        {
            SeasonId = SeasonId,
            CupName = "Copa"
        });

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Solo el campeón puede editar la copa.");
        ctx.Cups.Verify(r => r.InsertAsync(It.IsAny<QuinielaChampionCup>()), Times.Never);
    }

    [Fact]
    public async Task UpdateQuinielaCup_TemporadaInexistente_FallaConTemporadaNoEncontrada()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Seasons.Setup(s => s.GetAsync(999)).ReturnsAsync((Season?)null);

        // Act
        var result = await ctx.Sut.UpdateQuinielaCupAsync(QuinielaId, ChampionUserId, new UpdateQuinielaCupDto
        {
            SeasonId = 999,
            CupName = "Copa"
        });

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Temporada no encontrada.");
    }

    [Fact]
    public async Task UpdateQuinielaCup_TemporadaNoFinalizada_FallaConMensajeDelContrato()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Season.IsFinished = false;
        ctx.SetupStandardQuinielaRace();

        // Act
        var result = await ctx.Sut.UpdateQuinielaCupAsync(QuinielaId, ChampionUserId, new UpdateQuinielaCupDto
        {
            SeasonId = SeasonId,
            CupName = "Copa"
        });

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("La temporada aún no ha finalizado.");
    }

    [Fact]
    public async Task UpdateQuinielaCup_CopaDemasiadoLarga_FallaConMensajeDelContrato()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();

        // Act
        var result = await ctx.Sut.UpdateQuinielaCupAsync(QuinielaId, ChampionUserId, new UpdateQuinielaCupDto
        {
            SeasonId = SeasonId,
            CupName = new string('C', 61)
        });

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("El nombre de la copa no puede pasar de 60 caracteres.");
        ctx.Cups.Verify(r => r.InsertAsync(It.IsAny<QuinielaChampionCup>()), Times.Never);
    }

    [Fact]
    public async Task UpdateQuinielaCup_CastigoDemasiadoLargo_FallaConMensajeDelContrato()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();

        // Act
        var result = await ctx.Sut.UpdateQuinielaCupAsync(QuinielaId, ChampionUserId, new UpdateQuinielaCupDto
        {
            SeasonId = SeasonId,
            CupName = "Copa",
            PunishmentText = new string('P', 201)
        });

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("El castigo no puede pasar de 200 caracteres.");
        ctx.Cups.Verify(r => r.InsertAsync(It.IsAny<QuinielaChampionCup>()), Times.Never);
    }

    [Fact]
    public async Task UpdateQuinielaCup_CopaExistente_ActualizaElRegistro()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardQuinielaRace();
        var existing = new QuinielaChampionCup
        {
            QuinielaId = QuinielaId, SeasonId = SeasonId, CupName = "Vieja", PunishmentText = "Viejo", Active = true
        };
        ctx.Cups.Setup(r => r.GetAsync(QuinielaId, SeasonId)).ReturnsAsync(existing);

        // Act
        var result = await ctx.Sut.UpdateQuinielaCupAsync(QuinielaId, ChampionUserId, new UpdateQuinielaCupDto
        {
            SeasonId = SeasonId,
            CupName = "Nueva",
            PunishmentText = null
        });

        // Assert
        result.isSuccess.Should().BeTrue();
        existing.CupName.Should().Be("Nueva");
        existing.PunishmentText.Should().BeNull();
        ctx.Cups.Verify(r => r.UpdateAsync(existing), Times.Once);
        ctx.Cups.Verify(r => r.InsertAsync(It.IsAny<QuinielaChampionCup>()), Times.Never);
    }
}
