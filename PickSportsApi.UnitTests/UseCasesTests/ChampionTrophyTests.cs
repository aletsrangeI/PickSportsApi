using Common;
using Domain.Entities;
using Domain.Common;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Champions;
using UseCases.Scoring;
using Xunit;
using MatchEntity = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-025 R-7: Campeón de la Quiniela se otorga al cerrar la temporada, solo con gamificación activa.</summary>
public class ChampionTrophyTests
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
    private const string TrophyCode = "CAMPEON_DE_QUINIELA";

    private sealed class Ctx
    {
        public readonly Mock<IUnitOfWork> Uow = new();
        public readonly Mock<IQuinielaRepository> Quinielas = new();
        public readonly Mock<ISeasonRepository> Seasons = new();
        public readonly Mock<IQuinielaMemberRepository> Members = new();
        public readonly Mock<IPickRepository> Picks = new();
        public readonly Mock<IWeeklyAwardRepository> Awards = new();
        public readonly Mock<IWeekRepository> Weeks = new();
        public readonly Mock<IChampionAnnouncementRepository> Announcements = new();
        public readonly Mock<INotificationDispatcher> Push = new();
        public readonly Mock<IAppLogger<ChampionApplication>> Logger = new();
        public readonly Mock<IAchievementApplication> Achievements = new();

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
        private int _nextMatchId = 7000;

        public Ctx()
        {
            MemberList = new List<QuinielaMember>
            {
                new() { Id = ChampionMemberId, QuinielaId = QuinielaId, UserId = ChampionUserId, Alias = "Alex", Active = true, User = new User { Id = ChampionUserId, DisplayName = "Alejandro" } },
                new() { Id = RivalMemberId, QuinielaId = QuinielaId, UserId = RivalUserId, Alias = "Beto", Active = true, User = new User { Id = RivalUserId, DisplayName = "Roberto" } },
                new() { Id = ThirdMemberId, QuinielaId = QuinielaId, UserId = ThirdUserId, Alias = "Caro", Active = true, User = new User { Id = ThirdUserId, DisplayName = "Carolina" } }
            };

            Uow.Setup(u => u.Quinielas).Returns(Quinielas.Object);
            Uow.Setup(u => u.Seasons).Returns(Seasons.Object);
            Uow.Setup(u => u.QuinielaMembers).Returns(Members.Object);
            Uow.Setup(u => u.Picks).Returns(Picks.Object);
            Uow.Setup(u => u.WeeklyAwards).Returns(Awards.Object);
            Uow.Setup(u => u.Weeks).Returns(Weeks.Object);
            Uow.Setup(u => u.ChampionAnnouncements).Returns(Announcements.Object);
            Uow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);

            Quinielas.Setup(q => q.GetAsync(QuinielaId)).ReturnsAsync(() => Quiniela);
            Seasons.Setup(s => s.GetAsync(SeasonId)).ReturnsAsync(() => Season);
            Members.Setup(m => m.GetMembersAsync(QuinielaId)).ReturnsAsync(() => MemberList);
            Picks.Setup(p => p.GetAllPicksForQuinielaAsync(QuinielaId)).ReturnsAsync(() => PickList);
            Awards.Setup(a => a.GetAllAwardsForQuinielaAsync(QuinielaId)).ReturnsAsync(() => AwardList);
            Weeks.Setup(w => w.GetBySeasonIdAsync(SeasonId)).ReturnsAsync(() => WeekList);
            Announcements.Setup(r => r.GetAsync(QuinielaId, SeasonId, It.IsAny<string>()))
                .ReturnsAsync((ChampionAnnouncement?)null);
            Announcements.Setup(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>())).ReturnsAsync(true);
            Announcements.Setup(r => r.UpdateAsync(It.IsAny<ChampionAnnouncement>())).ReturnsAsync(true);

            Push.Setup(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        }

        public ChampionApplication CreateSut(bool withAchievements = true)
            => new(Uow.Object, new ScoringEngine(), Push.Object, Logger.Object,
                withAchievements ? Achievements.Object : null);

        public Week Week(int number) => WeekList.First(w => w.WeekNumber == number);

        public void AddPicks(int memberId, int weekNumber, int hits)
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
                    Match = new MatchEntity { Id = id, WeekId = week.Id, Week = week }
                });
            }
        }

        /// <summary>Campeón con 3 aciertos, Beto con 2 y Caro con 1.</summary>
        public void SetupStandardRace()
        {
            AddPicks(ChampionMemberId, 1, hits: 2);
            AddPicks(ChampionMemberId, 2, hits: 1);
            AddPicks(RivalMemberId, 1, hits: 1);
            AddPicks(RivalMemberId, 2, hits: 1);
            AddPicks(ThirdMemberId, 2, hits: 1);
        }
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_ConGamificacion_OtorgaCampeonAlUserIdDelPrimerLugar()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardRace();

        // Act
        await ctx.CreateSut().AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert: se usa el UserId (11), no el MemberId (101)
        ctx.Achievements.Verify(a => a.GrantAsync(ChampionUserId, TrophyCode, QuinielaId, SeasonId), Times.Once);
        ctx.Achievements.Verify(a => a.GrantAsync(ChampionMemberId, It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_SinGamificacion_NoOtorgaPeroSiAnuncia()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Quiniela.GamificationEnabled = false;
        ctx.SetupStandardRace();

        // Act
        await ctx.CreateSut().AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        ctx.Achievements.Verify(a => a.GrantAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        ctx.Announcements.Verify(r => r.InsertAsync(It.Is<ChampionAnnouncement>(a => a.Kind == "QUINIELA_CHAMPION")), Times.Once);
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_TemporadaSinFinalizar_NoOtorga()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Season.IsFinished = false;
        ctx.SetupStandardRace();

        // Act
        await ctx.CreateSut().AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        ctx.Achievements.Verify(a => a.GrantAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_CampeonSinAciertos_NoOtorga()
    {
        // Arrange: temporada finalizada sin picks calificados.
        var ctx = new Ctx();

        // Act
        await ctx.CreateSut().AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        ctx.Achievements.Verify(a => a.GrantAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_YaAnunciadoConElMismoCampeon_IntentaOtorgarIgual()
    {
        // Arrange: el anuncio ya existe para el mismo campeón; el trofeo podría faltar.
        var ctx = new Ctx();
        ctx.SetupStandardRace();
        ctx.Announcements.Setup(r => r.GetAsync(QuinielaId, SeasonId, "QUINIELA_CHAMPION")).ReturnsAsync(new ChampionAnnouncement
        {
            QuinielaId = QuinielaId, SeasonId = SeasonId, Kind = "QUINIELA_CHAMPION",
            ChampionMemberId = ChampionMemberId, AnnouncedAt = DateTime.UtcNow, Recipients = 3, Active = true
        });

        // Act
        await ctx.CreateSut().AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert: se intenta otorgar, pero el anuncio no se reenvía
        ctx.Achievements.Verify(a => a.GrantAsync(ChampionUserId, TrophyCode, QuinielaId, SeasonId), Times.Once);
        ctx.Announcements.Verify(r => r.InsertAsync(It.IsAny<ChampionAnnouncement>()), Times.Never);
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_SiOtorgaYSeGuardaElTrofeo_LlamaSaveAntesDelAnuncio()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardRace();
        ctx.Achievements.Setup(a => a.GrantAsync(ChampionUserId, TrophyCode, QuinielaId, SeasonId)).ReturnsAsync(true);

        // Act
        await ctx.CreateSut().AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert: el anuncio se crea y el guardado extra del trofeo ocurre (dos guardados en total: trofeo y anuncio)
        ctx.Announcements.Verify(r => r.InsertAsync(It.Is<ChampionAnnouncement>(a => a.Kind == "QUINIELA_CHAMPION")), Times.Once);
        ctx.Uow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_SiGrantAsyncLanza_ElAnuncioSeCreaIgualYSeRegistraElError()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardRace();
        ctx.Achievements.Setup(a => a.GrantAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>()))
            .ThrowsAsync(new InvalidOperationException("trofeos caidos"));

        // Act
        var act = () => ctx.CreateSut().AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        await act.Should().NotThrowAsync();
        ctx.Announcements.Verify(r => r.InsertAsync(It.Is<ChampionAnnouncement>(a => a.Kind == "QUINIELA_CHAMPION")), Times.Once);
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.Is<NotificationRequest>(r => r.UserId == ChampionUserId), It.IsAny<CancellationToken>()), Times.Once);
        ctx.Logger.Verify(l => l.LogError(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task AnnounceQuinielaChampion_SinIAchievementApplication_AnunciaIgual()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.SetupStandardRace();

        // Act
        await ctx.CreateSut(withAchievements: false).AnnounceQuinielaChampionAsync(QuinielaId, SeasonId);

        // Assert
        ctx.Announcements.Verify(r => r.InsertAsync(It.Is<ChampionAnnouncement>(a => a.Kind == "QUINIELA_CHAMPION")), Times.Once);
        ctx.Push.Verify(p => p.DispatchToUserAsync(It.Is<NotificationRequest>(r => r.UserId == ChampionUserId), It.IsAny<CancellationToken>()), Times.Once);
    }
}
