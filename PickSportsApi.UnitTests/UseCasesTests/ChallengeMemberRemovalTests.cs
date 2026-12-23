using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Challenges;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-036 R10: retos abiertos del integrante eliminado, sin avisos.</summary>
public class ChallengeMemberRemovalTests
{
    private const int QuinielaId = 10, Removed = 2;

    private sealed class Ctx
    {
        public readonly Mock<IUnitOfWork> Uow = new();
        public readonly Mock<IChallengeRepository> Challenges = new();
        public readonly Mock<INotificationDispatcher> Dispatcher = new(MockBehavior.Strict);
        public readonly List<QuinielaChallenge> Open = new();

        public Ctx()
        {
            Uow.Setup(u => u.Challenges).Returns(Challenges.Object);
            Challenges.Setup(r => r.GetOpenChallengesByMemberAsync(QuinielaId, Removed, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Open);
        }

        public ChallengeApplication Sut => new(Uow.Object, dispatcher: Dispatcher.Object);

        /// <summary>El primer participante es el creador del reto.</summary>
        public QuinielaChallenge Add(string status, params (int memberId, string status)[] participants)
        {
            var challenge = new QuinielaChallenge
            {
                Id = Open.Count + 5,
                QuinielaId = QuinielaId,
                CreatorMemberId = participants[0].memberId,
                Status = status,
                Participants = participants
                    .Select(p => new QuinielaChallengeParticipant { MemberId = p.memberId, Status = p.status })
                    .ToList(),
            };
            Open.Add(challenge);
            return challenge;
        }

        public void VerifyRemovedOnly(QuinielaChallenge challenge)
        {
            var mine = challenge.Participants.Single(p => p.MemberId == Removed);
            Challenges.Verify(r => r.RemoveParticipantAsync(mine, It.IsAny<CancellationToken>()), Times.Once);
            Challenges.Verify(r => r.RemoveParticipantAsync(It.IsAny<QuinielaChallengeParticipant>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        public void VerifyKept(QuinielaChallenge challenge, string status)
        {
            challenge.Status.Should().Be(status);
            VerifyRemovedOnly(challenge);
            Challenges.Verify(r => r.UpdateAsync(It.IsAny<QuinielaChallenge>()), Times.Never);
            Dispatcher.VerifyNoOtherCalls();
        }

        public void VerifyCancelled(QuinielaChallenge challenge)
        {
            challenge.Status.Should().Be("CANCELLED");
            VerifyRemovedOnly(challenge);
            Challenges.Verify(r => r.UpdateAsync(challenge), Times.Once);
            challenge.Participants.Should().NotContain(p => p.Status == "DECLINED");
            Dispatcher.VerifyNoOtherCalls();
        }
    }

    [Fact]
    public async Task OnlyPendingInvitee_CancelsChallenge()
    {
        // Arrange
        var ctx = new Ctx();
        var challenge = ctx.Add("PENDING_ACCEPTANCE", (1, "ACCEPTED"), (Removed, "PENDING"));

        // Act
        await ctx.Sut.RemoveMemberFromOpenChallengesAsync(QuinielaId, Removed);

        // Assert
        ctx.VerifyCancelled(challenge);
    }

    [Fact]
    public async Task PendingInviteeWithOtherPending_KeepsChallenge()
    {
        // Arrange
        var ctx = new Ctx();
        var challenge = ctx.Add("PENDING_ACCEPTANCE", (1, "ACCEPTED"), (Removed, "PENDING"), (3, "PENDING"));

        // Act
        await ctx.Sut.RemoveMemberFromOpenChallengesAsync(QuinielaId, Removed);

        // Assert
        ctx.VerifyKept(challenge, "PENDING_ACCEPTANCE");
    }

    [Fact]
    public async Task PendingInviteeOfActiveChallenge_KeepsChallenge()
    {
        // Arrange
        var ctx = new Ctx();
        var challenge = ctx.Add("ACTIVE", (1, "ACCEPTED"), (3, "ACCEPTED"), (Removed, "PENDING"));

        // Act
        await ctx.Sut.RemoveMemberFromOpenChallengesAsync(QuinielaId, Removed);

        // Assert
        ctx.VerifyKept(challenge, "ACTIVE");
    }

    [Fact]
    public async Task AcceptedWithTwoAcceptedRemaining_KeepsChallenge()
    {
        // Arrange
        var ctx = new Ctx();
        var challenge = ctx.Add("ACTIVE", (1, "ACCEPTED"), (Removed, "ACCEPTED"), (3, "ACCEPTED"));

        // Act
        await ctx.Sut.RemoveMemberFromOpenChallengesAsync(QuinielaId, Removed);

        // Assert
        ctx.VerifyKept(challenge, "ACTIVE");
    }

    [Fact]
    public async Task AcceptedWithOneAcceptedRemaining_CancelsEvenWithPendingOthers()
    {
        // Arrange
        var ctx = new Ctx();
        var challenge = ctx.Add("ACTIVE", (1, "ACCEPTED"), (Removed, "ACCEPTED"), (3, "PENDING"));

        // Act
        await ctx.Sut.RemoveMemberFromOpenChallengesAsync(QuinielaId, Removed);

        // Assert
        ctx.VerifyCancelled(challenge);
    }

    [Fact]
    public async Task CreatorWithOnlyPendingInvitees_CancelsChallenge()
    {
        // Arrange
        var ctx = new Ctx();
        var challenge = ctx.Add("PENDING_ACCEPTANCE", (Removed, "ACCEPTED"), (1, "PENDING"), (3, "PENDING"));

        // Act
        await ctx.Sut.RemoveMemberFromOpenChallengesAsync(QuinielaId, Removed);

        // Assert
        ctx.VerifyCancelled(challenge);
    }

    [Fact]
    public async Task CreatorWithTwoAcceptedRemaining_KeepsChallenge()
    {
        // Arrange
        var ctx = new Ctx();
        var challenge = ctx.Add("ACTIVE", (Removed, "ACCEPTED"), (1, "ACCEPTED"), (3, "ACCEPTED"));

        // Act
        await ctx.Sut.RemoveMemberFromOpenChallengesAsync(QuinielaId, Removed);

        // Assert
        ctx.VerifyKept(challenge, "ACTIVE");
    }
}
