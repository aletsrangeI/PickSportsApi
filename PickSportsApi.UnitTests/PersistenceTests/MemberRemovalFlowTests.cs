using Domain.Entities;
using DTO.Quiniela;
using FluentAssertions;
using Interface.UseCases;
using Microsoft.EntityFrameworkCore;
using Moq;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using UseCases.Challenges;
using UseCases.Common.Mapping;
using UseCases.Duels;
using UseCases.Quinielas;
using Validator.Quiniela;
using Xunit;

namespace PickSportsApi.UnitTests.PersistenceTests;

/// <summary>
/// SPEC-036 de punta a punta con repositorios y casos de uso reales: cada paso usa su propio contexto, como en cada petición.
/// </summary>
public class MemberRemovalFlowTests
{
    private const int QuinielaId = 4;
    private const int OwnerUserId = 7;
    private const int RemovedUserId = 8;
    private const int RemovedMemberId = 2;

    private readonly string _databaseName = Guid.NewGuid().ToString();

    private ApplicationDbContext NewContext() => new(
        new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(_databaseName).Options,
        new AuditableEntitySaveChangesInterceptor());

    private static MemberRemovalApplication NewRemoval(UnitOfWork uow) => new(
        uow,
        new DuelApplication(uow, Mock.Of<IAchievementApplication>()),
        new ChallengeApplication(uow, dispatcher: new Mock<INotificationDispatcher>(MockBehavior.Strict).Object));

    private static QuinielaApplication NewQuinielas(UnitOfWork uow) => new(
        uow, new AppMapper(), new CreateQuinielaDtoValidator(), new JoinQuinielaDtoValidator());

    private async Task SeedAsync(DateTime firstMatchUtc)
    {
        using var context = NewContext();
        context.Sports.Add(new Sport { Id = 1, Code = "soccer", Name = "Fútbol", Active = true });
        context.Leagues.Add(new League { Id = 10, SportId = 1, Code = "mex.1", Name = "Liga MX", EspnApiPath = "x", WeeksCount = 17, Active = true });
        context.Seasons.Add(new Season { Id = 20, LeagueId = 10, Year = 2027, Name = "Clausura 2027", IsCurrent = true, Active = true });
        context.Teams.AddRange(
            new Team { Id = 1, LeagueId = 10, Name = "América", DisplayName = "América", Abbreviation = "AME", EspnTeamId = "1", Active = true },
            new Team { Id = 2, LeagueId = 10, Name = "Toluca", DisplayName = "Toluca", Abbreviation = "TOL", EspnTeamId = "2", Active = true });
        context.Weeks.Add(new Week { Id = 30, SeasonId = 20, WeekNumber = 1, Name = "Jornada 1", Status = "PUBLISHED", Active = true });
        context.Matches.Add(new Domain.Entities.Match { Id = 40, WeekId = 30, EspnGameId = "g1", DateUtc = firstMatchUtc, HomeTeamId = 1, AwayTeamId = 2, Active = true });

        for (var i = 0; i < 4; i++)
        {
            context.Users.Add(new User { Id = 7 + i, Username = $"u{i}", Email = $"u{i}@x", PasswordHash = "x", DisplayName = $"U{i}", Active = true });
            context.QuinielaMembers.Add(new QuinielaMember
            {
                Id = 1 + i, QuinielaId = QuinielaId, UserId = 7 + i, Alias = $"U{i}",
                Role = i == 0 ? "OWNER" : "MEMBER", PaidFee = true, Active = true
            });
            context.Picks.Add(new Pick { QuinielaId = QuinielaId, MemberId = 1 + i, MatchId = 40, PickAbbr = "AME", Active = true });
        }

        context.Quinielas.Add(new Quiniela
        {
            Id = QuinielaId, Name = "Clausura", LeagueId = 10, SeasonId = 20, OwnerId = OwnerUserId,
            InviteCode = "MX-2027-AB", GamificationEnabled = true, IsActive = true, Active = true
        });
        context.Set<QuinielaDuelSeason>().Add(new QuinielaDuelSeason
        {
            QuinielaId = QuinielaId, CupName = "Copa Tacos", PunishmentText = "Paga la cena", GeneratedAt = DateTime.UtcNow, Active = true
        });
        context.DuelFixtures.AddRange(
            new DuelFixture { QuinielaId = QuinielaId, WeekNumber = 1, Round = 1, Leg = 1, HomeMemberId = 1, AwayMemberId = 2, Active = true },
            new DuelFixture { QuinielaId = QuinielaId, WeekNumber = 1, Round = 1, Leg = 1, HomeMemberId = 3, AwayMemberId = 4, Active = true });

        // Reto 50: solo invitada la persona eliminada. Reto 51: ella y otros dos ya aceptaron.
        context.Set<QuinielaChallenge>().AddRange(
            NewChallenge(50, "PENDING_ACCEPTANCE", (1, "ACCEPTED"), (2, "PENDING")),
            NewChallenge(51, "ACTIVE", (1, "ACCEPTED"), (2, "ACCEPTED"), (3, "ACCEPTED")));
        await context.SaveChangesAsync();
    }

    private static QuinielaChallenge NewChallenge(int id, string status, params (int MemberId, string Status)[] participants) => new()
    {
        Id = id, QuinielaId = QuinielaId, WeekId = 30, CreatorMemberId = 1, ChallengeType = "WEEKLY_RANK",
        StakesDescription = "Unos tacos", Status = status, Active = true,
        Participants = participants
            .Select(p => new QuinielaChallengeParticipant { MemberId = p.MemberId, Status = p.Status, Active = true })
            .ToList()
    };

    [Fact]
    public async Task Eliminar_AntesDelTorneo_LimpiaTodoSinAvisos_YLaPersonaPuedeVolver()
    {
        // Arrange
        await SeedAsync(DateTime.UtcNow.AddDays(5));

        // Act: el dueño elimina
        using (var context = NewContext())
        {
            var result = await NewRemoval(new UnitOfWork(context)).RemoveAsync(QuinielaId, RemovedMemberId, OwnerUserId);
            result.isSuccess.Should().BeTrue(result.Message);
        }

        // Assert: estado guardado
        using (var context = NewContext())
        {
            var member = await context.QuinielaMembers.SingleAsync(m => m.Id == RemovedMemberId);
            member.Active.Should().BeFalse();
            member.LastModifiedBy.Should().Be("user:7");

            (await context.Picks.Select(p => p.MemberId).ToListAsync()).Should().BeEquivalentTo(new[] { 1, 3, 4 });

            var fixtures = await context.DuelFixtures.ToListAsync();
            fixtures.Should().NotBeEmpty();
            fixtures.Should().OnlyContain(f => f.HomeMemberId != RemovedMemberId && f.AwayMemberId != RemovedMemberId);
            fixtures.Should().Contain(f => f.WeekNumber == 17, "el calendario se volvió a sortear completo");

            var info = await context.Set<QuinielaDuelSeason>().SingleAsync();
            info.CupName.Should().Be("Copa Tacos");
            info.PunishmentText.Should().Be("Paga la cena");

            var challenges = await context.Set<QuinielaChallenge>().Include(c => c.Participants).ToDictionaryAsync(c => c.Id);
            challenges[50].Status.Should().Be("CANCELLED");
            challenges[51].Status.Should().Be("ACTIVE");
            challenges.Values.SelectMany(c => c.Participants).Should().NotContain(p => p.MemberId == RemovedMemberId);

            (await context.Set<NotificationInboxItem>().AnyAsync()).Should().BeFalse();
            (await NewQuinielas(new UnitOfWork(context)).GetUserQuinielasAsync(RemovedUserId)).Data.Should().BeEmpty();
        }

        // Act: la persona vuelve con el código
        using (var context = NewContext())
        {
            var joined = await NewQuinielas(new UnitOfWork(context))
                .JoinAsync(RemovedUserId, new JoinQuinielaDto { InviteCode = "MX-2027-AB", Alias = "Regresé" });
            joined.isSuccess.Should().BeTrue(joined.Message);
        }

        // Assert: misma fila, sin duplicarse
        using (var context = NewContext())
        {
            var rows = await context.QuinielaMembers.Where(m => m.UserId == RemovedUserId).ToListAsync();
            rows.Should().ContainSingle();
            rows[0].Id.Should().Be(RemovedMemberId);
            rows[0].Active.Should().BeTrue();
            rows[0].PaidFee.Should().BeFalse();
            rows[0].Alias.Should().Be("Regresé");
            rows[0].LastModifiedBy.Should().Be("system");
        }
    }

    [Fact]
    public async Task Eliminar_ConElPrimerPartidoComenzado_NoCambiaNada()
    {
        // Arrange: la jornada sigue PUBLISHED
        await SeedAsync(DateTime.UtcNow.AddMinutes(-1));

        // Act
        using (var context = NewContext())
        {
            var uow = new UnitOfWork(context);
            var result = await NewRemoval(uow).RemoveAsync(QuinielaId, RemovedMemberId, OwnerUserId);
            result.Data.Should().Be(RemoveMemberStatus.OutsideWindow);
            (await NewQuinielas(uow).GetByIdAsync(QuinielaId, OwnerUserId)).Data.CanRemoveMembers.Should().BeFalse();
        }

        // Assert
        using (var context = NewContext())
        {
            (await context.QuinielaMembers.CountAsync(m => m.Active)).Should().Be(4);
            (await context.Picks.CountAsync()).Should().Be(4);
            (await context.DuelFixtures.CountAsync()).Should().Be(2);
        }
    }
}
