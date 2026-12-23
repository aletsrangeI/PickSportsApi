using Domain.Entities;
using DTO.Quiniela;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Quinielas;
using Match = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-036: baja silenciosa de un integrante.</summary>
public class MemberRemovalApplicationTests
{
    private const int QuinielaId = 10, SeasonId = 7, OwnerUserId = 100, MemberId = 42, MemberUserId = 200;

    private const string NotFoundMessage = "Miembro no encontrado en esta quiniela.";
    private const string NotOwnerMessage = "Solo el dueño puede eliminar integrantes.";
    private const string SelfMessage = "No puedes eliminarte de tu propia quiniela.";
    private const string WindowMessage = "Solo puedes eliminar integrantes entre torneos, antes del primer partido.";
    private const string FailedMessage = "No se pudo eliminar al integrante. No se modificó nada.";

    private sealed class Ctx
    {
        public readonly Mock<IUnitOfWork> Uow = new();
        public readonly Mock<IQuinielaRepository> Quinielas = new();
        public readonly Mock<IQuinielaMemberRepository> Members = new();
        public readonly Mock<ISeasonRepository> Seasons = new();
        public readonly Mock<IWeekRepository> Weeks = new();
        public readonly Mock<IPickRepository> Picks = new();
        public readonly Mock<ICardUseRepository> CardUses = new();
        public readonly Mock<IDuelApplication> Duels = new();
        public readonly Mock<IChallengeApplication> Challenges = new();

        /// <summary>Orden de las escrituras y de la transacción.</summary>
        public readonly List<string> Steps = new();

        public Quiniela? Quiniela = new() { Id = QuinielaId, OwnerId = OwnerUserId, SeasonId = SeasonId, IsActive = true };
        public QuinielaMember? Member = new()
        {
            Id = MemberId, QuinielaId = QuinielaId, UserId = MemberUserId, Alias = "Beto", Active = true,
        };
        public List<Week> WeekList = new()
        {
            new Week { SeasonId = SeasonId, Status = "PUBLISHED", Matches = new List<Match> { new() { DateUtc = DateTime.UtcNow.AddDays(2) } } },
        };

        public Ctx()
        {
            Uow.Setup(u => u.Quinielas).Returns(Quinielas.Object);
            Uow.Setup(u => u.QuinielaMembers).Returns(Members.Object);
            Uow.Setup(u => u.Seasons).Returns(Seasons.Object);
            Uow.Setup(u => u.Weeks).Returns(Weeks.Object);
            Uow.Setup(u => u.Picks).Returns(Picks.Object);
            Uow.Setup(u => u.CardUses).Returns(CardUses.Object);

            Quinielas.Setup(r => r.GetAsync(QuinielaId)).ReturnsAsync(() => Quiniela!);
            Members.Setup(r => r.GetAsync(MemberId)).ReturnsAsync(() => Member!);
            Seasons.Setup(r => r.GetAsync(SeasonId)).ReturnsAsync(new Season { Id = SeasonId });
            Weeks.Setup(r => r.GetBySeasonAsync(SeasonId)).ReturnsAsync(() => WeekList);

            Uow.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()))
                .Callback(() => Steps.Add("begin")).Returns(Task.CompletedTask);
            Members.Setup(r => r.UpdateAsync(It.IsAny<QuinielaMember>()))
                .Callback(() => Steps.Add("member")).ReturnsAsync(true);
            Picks.Setup(r => r.DeleteByMemberAsync(QuinielaId, MemberId))
                .Callback(() => Steps.Add("picks")).Returns(Task.CompletedTask);
            CardUses.Setup(r => r.DeleteByMemberAsync(QuinielaId, MemberId, It.IsAny<CancellationToken>()))
                .Callback(() => Steps.Add("cards")).Returns(Task.CompletedTask);
            Duels.Setup(d => d.RescheduleWithoutMemberAsync(QuinielaId, MemberId))
                .Callback(() => Steps.Add("duels")).Returns(Task.CompletedTask);
            Challenges.Setup(c => c.RemoveMemberFromOpenChallengesAsync(QuinielaId, MemberId, It.IsAny<CancellationToken>()))
                .Callback(() => Steps.Add("challenges")).Returns(Task.CompletedTask);
            Uow.Setup(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()))
                .Callback(() => Steps.Add("commit")).Returns(Task.CompletedTask);
            Uow.Setup(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()))
                .Callback(() => Steps.Add("rollback")).Returns(Task.CompletedTask);
        }

        public MemberRemovalApplication Sut => new(Uow.Object, Duels.Object, Challenges.Object);
    }

    private static void AssertRejected(Ctx ctx, Common.Response<RemoveMemberStatus> response, RemoveMemberStatus status, string message)
    {
        response.isSuccess.Should().BeFalse();
        response.Data.Should().Be(status);
        response.Message.Should().Be(message);
        ctx.Steps.Should().BeEmpty("un rechazo no abre transacción ni escribe nada");
        if (ctx.Member != null) ctx.Member.Active.Should().BeTrue();
    }

    [Fact]
    public async Task RemoveAsync_ByOwnerInsideWindow_RemovesEverythingInOneTransaction()
    {
        // Arrange
        var ctx = new Ctx();

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId);

        // Assert
        response.isSuccess.Should().BeTrue();
        response.Data.Should().Be(RemoveMemberStatus.Removed);
        response.Message.Should().Be("Integrante eliminado.");
        ctx.Member!.Active.Should().BeFalse();
        ctx.Member.LastModifiedBy.Should().Be($"user:{OwnerUserId}");
        ctx.Steps.Should().Equal("begin", "member", "picks", "cards", "duels", "challenges", "commit");
    }

    [Fact]
    public async Task RemoveAsync_QuinielaMissing_ReturnsNotFound()
    {
        // Arrange
        var ctx = new Ctx { Quiniela = null };

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId);

        // Assert
        AssertRejected(ctx, response, RemoveMemberStatus.NotFound, NotFoundMessage);
    }

    [Fact]
    public async Task RemoveAsync_NotOwner_ReturnsNotOwner()
    {
        // Arrange
        var ctx = new Ctx();

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId + 1);

        // Assert
        AssertRejected(ctx, response, RemoveMemberStatus.NotOwner, NotOwnerMessage);
        ctx.Members.Verify(r => r.GetAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task RemoveAsync_MemberMissing_ReturnsNotFound()
    {
        // Arrange
        var ctx = new Ctx { Member = null };

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId);

        // Assert
        AssertRejected(ctx, response, RemoveMemberStatus.NotFound, NotFoundMessage);
    }

    [Fact]
    public async Task RemoveAsync_MemberAlreadyInactive_ReturnsNotFound()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Member!.Active = false;

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId);

        // Assert
        response.Data.Should().Be(RemoveMemberStatus.NotFound);
        response.Message.Should().Be(NotFoundMessage);
        ctx.Steps.Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveAsync_MemberFromOtherQuiniela_ReturnsNotFound()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Member!.QuinielaId = QuinielaId + 1;

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId);

        // Assert
        AssertRejected(ctx, response, RemoveMemberStatus.NotFound, NotFoundMessage);
    }

    [Fact]
    public async Task RemoveAsync_OwnerRemovingSelf_ReturnsSelfRemoval()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Member!.UserId = OwnerUserId;

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId);

        // Assert
        AssertRejected(ctx, response, RemoveMemberStatus.SelfRemoval, SelfMessage);
    }

    [Fact]
    public async Task RemoveAsync_MatchStartedInPublishedWeek_ReturnsOutsideWindow()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.WeekList[0].Matches.Add(new Match { DateUtc = DateTime.UtcNow.AddMinutes(-1) });

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId);

        // Assert
        AssertRejected(ctx, response, RemoveMemberStatus.OutsideWindow, WindowMessage);
    }

    [Fact]
    public async Task RemoveAsync_QuinielaWithoutSeason_ReturnsOutsideWindowWithoutQueryingSeason()
    {
        // Arrange
        var ctx = new Ctx();
        ctx.Quiniela!.SeasonId = null;

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId);

        // Assert
        AssertRejected(ctx, response, RemoveMemberStatus.OutsideWindow, WindowMessage);
        ctx.Seasons.Verify(r => r.GetAsync(It.IsAny<int>()), Times.Never);
        ctx.Weeks.Verify(r => r.GetBySeasonAsync(It.IsAny<int>()), Times.Never);
    }

    [Theory]
    [InlineData("member")]
    [InlineData("member-false")]
    [InlineData("picks")]
    [InlineData("cards")]
    [InlineData("duels")]
    [InlineData("challenges")]
    [InlineData("commit")]
    public async Task RemoveAsync_AnyStepFails_RollsBackWithoutCommitting(string failingStep)
    {
        // Arrange
        var ctx = new Ctx();
        var boom = new InvalidOperationException("boom");
        switch (failingStep)
        {
            case "member":
                ctx.Members.Setup(r => r.UpdateAsync(It.IsAny<QuinielaMember>())).ThrowsAsync(boom);
                break;
            case "member-false":
                ctx.Members.Setup(r => r.UpdateAsync(It.IsAny<QuinielaMember>())).ReturnsAsync(false);
                break;
            case "picks":
                ctx.Picks.Setup(r => r.DeleteByMemberAsync(QuinielaId, MemberId)).ThrowsAsync(boom);
                break;
            case "cards":
                ctx.CardUses.Setup(r => r.DeleteByMemberAsync(QuinielaId, MemberId, It.IsAny<CancellationToken>())).ThrowsAsync(boom);
                break;
            case "duels":
                ctx.Duels.Setup(d => d.RescheduleWithoutMemberAsync(QuinielaId, MemberId)).ThrowsAsync(boom);
                break;
            case "challenges":
                ctx.Challenges.Setup(c => c.RemoveMemberFromOpenChallengesAsync(QuinielaId, MemberId, It.IsAny<CancellationToken>()))
                    .ThrowsAsync(boom);
                break;
            case "commit":
                ctx.Uow.Setup(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>())).ThrowsAsync(boom);
                break;
        }

        // Act
        var response = await ctx.Sut.RemoveAsync(QuinielaId, MemberId, OwnerUserId);

        // Assert
        response.isSuccess.Should().BeFalse();
        response.Data.Should().Be(RemoveMemberStatus.Failed);
        response.Message.Should().Be(FailedMessage);
        ctx.Steps.Should().StartWith("begin").And.EndWith("rollback").And.NotContain("commit");
    }
}
