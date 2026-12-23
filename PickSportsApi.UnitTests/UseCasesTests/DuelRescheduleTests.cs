using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Duels;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-036 R9: nuevo sorteo de duelos sin el integrante eliminado.</summary>
public class DuelRescheduleTests
{
    private const int QuinielaId = 10, LeagueId = 5, Excluded = 2;

    private sealed class Ctx
    {
        public readonly Mock<IUnitOfWork> Uow = new() { DefaultValue = DefaultValue.Mock };
        public readonly Mock<IDuelRepository> Duels = new();
        public Quiniela Quiniela = new() { Id = QuinielaId, SeasonId = 7, LeagueId = LeagueId, GamificationEnabled = true };
        public League League = new() { Id = LeagueId, WeeksCount = 17 };
        public List<DuelFixture> Existing = new() { new DuelFixture { HomeMemberId = 1, AwayMemberId = Excluded } };
        public List<QuinielaMember> Members = new();
        public QuinielaDuelSeason? SeasonInfo = new()
        {
            QuinielaId = QuinielaId, CupName = "La Copa", PunishmentText = "Invita los tacos",
        };
        public List<DuelFixture>? Inserted;
        public QuinielaDuelSeason? Upserted;
        public readonly List<string> Steps = new();

        public Ctx(params int[] memberIds)
        {
            // GetMembersAsync sigue devolviendo al excluido: el filtro tiene que ser del caso de uso.
            Members = memberIds.Select(id => new QuinielaMember { Id = id, QuinielaId = QuinielaId, Alias = $"M{id}" }).ToList();

            Uow.Setup(u => u.Duels).Returns(Duels.Object);
            Uow.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(() => Quiniela);
            Uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(() => League);
            Uow.Setup(u => u.QuinielaMembers.GetMembersAsync(QuinielaId)).ReturnsAsync(() => Members);
            Duels.Setup(d => d.GetFixturesAsync(QuinielaId)).ReturnsAsync(() => Existing);
            Duels.Setup(d => d.AnyResolvedAsync(QuinielaId)).ReturnsAsync(false);
            Duels.Setup(d => d.GetSeasonInfoAsync(QuinielaId)).ReturnsAsync(() => SeasonInfo);
            Duels.Setup(d => d.DeleteFixturesAsync(QuinielaId))
                .Callback(() => Steps.Add("delete")).Returns(Task.CompletedTask);
            Duels.Setup(d => d.InsertFixturesAsync(It.IsAny<IEnumerable<DuelFixture>>()))
                .Callback<IEnumerable<DuelFixture>>(f => { Steps.Add("insert"); Inserted = f.ToList(); }).ReturnsAsync(true);
            Duels.Setup(d => d.UpsertSeasonInfoAsync(It.IsAny<QuinielaDuelSeason>()))
                .Callback<QuinielaDuelSeason>(i => { Steps.Add("upsert"); Upserted = i; }).ReturnsAsync(true);
        }

        public DuelApplication Sut => new(Uow.Object, Mock.Of<IAchievementApplication>());
    }

    private static IEnumerable<int> Participants(IEnumerable<DuelFixture> fixtures) => fixtures
        .SelectMany(f => f.AwayMemberId.HasValue ? new[] { f.HomeMemberId, f.AwayMemberId.Value } : new[] { f.HomeMemberId })
        .Distinct();

    [Fact]
    public async Task Reschedule_WithoutCalendar_DoesNothing()
    {
        // Arrange
        var ctx = new Ctx(1, 2, 3) { Existing = new List<DuelFixture>() };

        // Act
        await ctx.Sut.RescheduleWithoutMemberAsync(QuinielaId, Excluded);

        // Assert
        ctx.Steps.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reschedule_WithAtLeastTwoRemaining_RedrawsWithoutExcludedKeepingCup(bool gamificationEnabled)
    {
        // Arrange
        var ctx = new Ctx(1, 2, 3, 4);
        ctx.Quiniela.GamificationEnabled = gamificationEnabled;

        // Act
        await ctx.Sut.RescheduleWithoutMemberAsync(QuinielaId, Excluded);

        // Assert
        ctx.Steps.Should().Equal("delete", "insert", "upsert");
        Participants(ctx.Inserted!).Should().BeEquivalentTo(new[] { 1, 3, 4 });
        ctx.Inserted!.Should().OnlyContain(f => f.QuinielaId == QuinielaId);
        ctx.Upserted!.CupName.Should().Be("La Copa");
        ctx.Upserted.PunishmentText.Should().Be("Invita los tacos");
        ctx.Upserted.ChampionMemberId.Should().BeNull();
        ctx.Upserted.ClosedAt.Should().BeNull();
    }

    [Fact]
    public async Task Reschedule_DoesNotManageTransaction()
    {
        // Arrange
        var ctx = new Ctx(1, 2, 3);

        // Act
        await ctx.Sut.RescheduleWithoutMemberAsync(QuinielaId, Excluded);

        // Assert
        ctx.Uow.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        ctx.Uow.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Reschedule_WithOneRemaining_OnlyDeletesFixtures()
    {
        // Arrange
        var ctx = new Ctx(1, 2);

        // Act
        await ctx.Sut.RescheduleWithoutMemberAsync(QuinielaId, Excluded);

        // Assert: la fila de temporada (copa y castigo) no se toca.
        ctx.Steps.Should().Equal("delete");
    }

    [Fact]
    public async Task Reschedule_LeagueWithoutRegularWeeks_OnlyDeletesFixtures()
    {
        // Arrange
        var ctx = new Ctx(1, 2, 3);
        ctx.League.WeeksCount = 0;

        // Act
        await ctx.Sut.RescheduleWithoutMemberAsync(QuinielaId, Excluded);

        // Assert
        ctx.Steps.Should().Equal("delete");
    }

    [Fact]
    public async Task Reschedule_WithResolvedDuels_ThrowsAndChangesNothing()
    {
        // Arrange
        var ctx = new Ctx(1, 2, 3);
        ctx.Duels.Setup(d => d.AnyResolvedAsync(QuinielaId)).ReturnsAsync(true);

        // Act
        var act = () => ctx.Sut.RescheduleWithoutMemberAsync(QuinielaId, Excluded);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        ctx.Steps.Should().BeEmpty();
    }
}
