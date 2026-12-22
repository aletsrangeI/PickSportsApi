using Common;
using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Bulletin;
using UseCases.Gamification;
using UseCases.Wrapped;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-024: ganchos de coronacion en la calificacion y en el cierre de temporada.</summary>
public class ChampionHooksTests
{
    private const int QuinielaId = 10;
    private const int SeasonId = 50;
    private const int LeagueId = 5;
    private const int WeekId = 3;
    private const int AdminUserId = 999;

    // ---------------------------------------------------------------- GamificationApplication

    private static (Mock<IUnitOfWork> Uow, Mock<IAchievementApplication> Achievements,
        Mock<IDuelApplication> Duels, Mock<IChampionApplication> Champion) BuildGamification()
    {
        var uow = new Mock<IUnitOfWork> { DefaultValue = DefaultValue.Mock };
        uow.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela
        {
            Id = QuinielaId, LeagueId = LeagueId, SeasonId = SeasonId, GamificationEnabled = true
        });
        uow.Setup(u => u.Weeks.GetAsync(WeekId)).ReturnsAsync(new Week
        {
            Id = WeekId, WeekNumber = 5, SeasonId = SeasonId
        });
        uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(new League { Id = LeagueId, WeeksCount = 17 });
        return (uow, new Mock<IAchievementApplication>(), new Mock<IDuelApplication>(), new Mock<IChampionApplication>());
    }

    [Fact]
    public async Task ResolveWeek_TrasResolverDuelos_AnunciaCampeonDeDuelosDeLaTemporada()
    {
        // Arrange
        var (uow, achievements, duels, champion) = BuildGamification();
        var sut = new GamificationApplication(uow.Object, achievements.Object, null, duels.Object, champion.Object);

        // Act
        await sut.ResolveWeekAsync(QuinielaId, WeekId);

        // Assert
        duels.Verify(d => d.ResolveWeekAsync(QuinielaId, WeekId), Times.Once);
        champion.Verify(c => c.AnnounceDuelChampionAsync(QuinielaId, SeasonId), Times.Once);
    }

    [Fact]
    public async Task ResolveWeek_SiElAnuncioDeDuelosFalla_NoPropagaYRegistraError()
    {
        // Arrange
        var (uow, achievements, duels, champion) = BuildGamification();
        champion.Setup(c => c.AnnounceDuelChampionAsync(QuinielaId, SeasonId))
            .ThrowsAsync(new InvalidOperationException("anuncio caido"));
        var logger = new Mock<IAppLogger<GamificationApplication>>();
        var sut = new GamificationApplication(uow.Object, achievements.Object, logger.Object, duels.Object, champion.Object);

        // Act
        var act = () => sut.ResolveWeekAsync(QuinielaId, WeekId);

        // Assert
        await act.Should().NotThrowAsync();
        achievements.Verify(a => a.EvaluateWeekAsync(QuinielaId, WeekId), Times.Once);
        duels.Verify(d => d.ResolveWeekAsync(QuinielaId, WeekId), Times.Once);
        logger.Verify(l => l.LogError(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    // ---------------------------------------------------------------- WrappedApplication

    private static (Mock<IUnitOfWork> Uow, Season Season, List<Quiniela> Quinielas,
        Mock<IChampionApplication> Champion) BuildWrapped(bool isFinished = false)
    {
        var uow = new Mock<IUnitOfWork> { DefaultValue = DefaultValue.Mock };
        var season = new Season
        {
            Id = SeasonId, LeagueId = LeagueId, Name = "Clausura 2027", IsFinished = isFinished
        };
        var quinielas = new List<Quiniela>
        {
            new() { Id = 41, Name = "Amigos", LeagueId = LeagueId, SeasonId = SeasonId, IsActive = true },
            new() { Id = 42, Name = "Oficina", LeagueId = LeagueId, SeasonId = SeasonId, IsActive = true }
        };
        uow.Setup(u => u.Users.GetAsync(AdminUserId))
            .ReturnsAsync(new User { Id = AdminUserId, Role = "ADMIN", DisplayName = "Root" });
        uow.Setup(u => u.Seasons.GetAsync(SeasonId)).ReturnsAsync(season);
        uow.Setup(u => u.Seasons.UpdateAsync(It.IsAny<Season>())).ReturnsAsync(true);
        uow.Setup(u => u.Quinielas.GetAllAsync()).ReturnsAsync(quinielas);
        uow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        return (uow, season, quinielas, new Mock<IChampionApplication>());
    }

    [Fact]
    public async Task SetSeasonFinished_AlFinalizar_AnunciaCampeonDeCadaQuinielaDeLaTemporada()
    {
        // Arrange
        var (uow, season, quinielas, champion) = BuildWrapped();
        var sut = new WrappedApplication(uow.Object, new SeasonWrappedEngine(), new LeagueDerbyDetector(), champion.Object);

        // Act
        var result = await sut.SetSeasonFinishedAsync(SeasonId, true, AdminUserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        season.IsFinished.Should().BeTrue();
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(quinielas[0].Id, SeasonId), Times.Once);
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(quinielas[1].Id, SeasonId), Times.Once);
    }

    [Fact]
    public async Task SetSeasonFinished_AnunciaSoloQuinielasActivasOArchivadasDeLaTemporadaYLaLiga()
    {
        // Arrange
        var uow = new Mock<IUnitOfWork> { DefaultValue = DefaultValue.Mock };
        var season = new Season
        {
            Id = SeasonId, LeagueId = LeagueId, Name = "Clausura 2027", IsFinished = false
        };
        var activa = new Quiniela
        {
            Id = 101, Name = "Activa", LeagueId = LeagueId, SeasonId = SeasonId,
            IsActive = true, ArchivedAt = null
        };
        var archivada = new Quiniela
        {
            Id = 102, Name = "Archivada", LeagueId = LeagueId, SeasonId = SeasonId,
            IsActive = false, ArchivedAt = DateTime.UtcNow
        };
        var borrada = new Quiniela
        {
            Id = 103, Name = "Borrada", LeagueId = LeagueId, SeasonId = SeasonId,
            IsActive = false, ArchivedAt = null
        };
        var otraTemporada = new Quiniela
        {
            Id = 104, Name = "Otra temporada", LeagueId = LeagueId, SeasonId = SeasonId + 1,
            IsActive = true, ArchivedAt = null
        };
        var otraLiga = new Quiniela
        {
            Id = 105, Name = "Otra liga", LeagueId = LeagueId + 1, SeasonId = SeasonId,
            IsActive = true, ArchivedAt = null
        };
        uow.Setup(u => u.Users.GetAsync(AdminUserId))
            .ReturnsAsync(new User { Id = AdminUserId, Role = "ADMIN", DisplayName = "Root" });
        uow.Setup(u => u.Seasons.GetAsync(SeasonId)).ReturnsAsync(season);
        uow.Setup(u => u.Seasons.UpdateAsync(It.IsAny<Season>())).ReturnsAsync(true);
        uow.Setup(u => u.Quinielas.GetAllAsync())
            .ReturnsAsync(new List<Quiniela> { activa, archivada, borrada, otraTemporada, otraLiga });
        uow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var champion = new Mock<IChampionApplication>();
        var sut = new WrappedApplication(uow.Object, new SeasonWrappedEngine(), new LeagueDerbyDetector(), champion.Object);

        // Act
        var result = await sut.SetSeasonFinishedAsync(SeasonId, true, AdminUserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(activa.Id, SeasonId), Times.Once);
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(archivada.Id, SeasonId), Times.Once);
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(borrada.Id, It.IsAny<int>()), Times.Never);
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(otraTemporada.Id, It.IsAny<int>()), Times.Never);
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(otraLiga.Id, It.IsAny<int>()), Times.Never);
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Exactly(2));
    }

    [Fact]
    public async Task SetSeasonFinished_SiUnAnuncioFalla_ElCierreTerminaBienYRegistraElError()
    {
        // Arrange
        var (uow, _, quinielas, champion) = BuildWrapped();
        champion.Setup(c => c.AnnounceQuinielaChampionAsync(quinielas[0].Id, SeasonId))
            .ThrowsAsync(new InvalidOperationException("push caido"));
        var logger = new Mock<IAppLogger<WrappedApplication>>();
        var sut = new WrappedApplication(uow.Object, new SeasonWrappedEngine(), new LeagueDerbyDetector(), champion.Object, logger.Object);

        // Act
        var result = await sut.SetSeasonFinishedAsync(SeasonId, true, AdminUserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.Should().BeTrue();
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(quinielas[1].Id, SeasonId), Times.Once);
        logger.Verify(l => l.LogError(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task SetSeasonFinished_Silencioso_NoAnunciaCampeonDeNingunaQuiniela()
    {
        // Arrange: las dos quinielas de la temporada si se anunciarian sin silencio.
        var (uow, season, quinielas, champion) = BuildWrapped();
        var sut = new WrappedApplication(uow.Object, new SeasonWrappedEngine(), new LeagueDerbyDetector(), champion.Object);

        // Act
        var result = await sut.SetSeasonFinishedAsync(SeasonId, true, AdminUserId, silent: true);

        // Assert
        result.isSuccess.Should().BeTrue();
        season.IsFinished.Should().BeTrue();
        season.FinishedSilently.Should().BeTrue();
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(quinielas[0].Id, SeasonId), Times.Never);
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(quinielas[1].Id, SeasonId), Times.Never);
    }

    [Fact]
    public async Task SetSeasonFinished_SinSilencio_AnunciaYNoMarcaSilencio()
    {
        // Arrange
        var (uow, season, quinielas, champion) = BuildWrapped();
        var sut = new WrappedApplication(uow.Object, new SeasonWrappedEngine(), new LeagueDerbyDetector(), champion.Object);

        // Act
        var result = await sut.SetSeasonFinishedAsync(SeasonId, true, AdminUserId, silent: false);

        // Assert
        result.isSuccess.Should().BeTrue();
        season.FinishedSilently.Should().BeFalse();
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(quinielas[0].Id, SeasonId), Times.Once);
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(quinielas[1].Id, SeasonId), Times.Once);
    }

    [Fact]
    public async Task SetSeasonFinished_ReabrirYFinalizarSinSilencio_Anuncia()
    {
        // Arrange: temporada cerrada en silencio.
        var (uow, season, quinielas, champion) = BuildWrapped(isFinished: true);
        season.FinishedSilently = true;
        var sut = new WrappedApplication(uow.Object, new SeasonWrappedEngine(), new LeagueDerbyDetector(), champion.Object);

        // Act
        await sut.SetSeasonFinishedAsync(SeasonId, false, AdminUserId);
        var finished = await sut.SetSeasonFinishedAsync(SeasonId, true, AdminUserId, silent: false);

        // Assert
        finished.isSuccess.Should().BeTrue();
        season.FinishedSilently.Should().BeFalse();
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(quinielas[0].Id, SeasonId), Times.Once);
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(quinielas[1].Id, SeasonId), Times.Once);
    }

    [Fact]
    public async Task SetSeasonFinished_AlReabrir_NoAnunciaCampeon()
    {
        // Arrange
        var (uow, season, _, champion) = BuildWrapped(isFinished: true);
        var sut = new WrappedApplication(uow.Object, new SeasonWrappedEngine(), new LeagueDerbyDetector(), champion.Object);

        // Act
        var result = await sut.SetSeasonFinishedAsync(SeasonId, false, AdminUserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        season.IsFinished.Should().BeFalse();
        champion.Verify(c => c.AnnounceQuinielaChampionAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }
}
