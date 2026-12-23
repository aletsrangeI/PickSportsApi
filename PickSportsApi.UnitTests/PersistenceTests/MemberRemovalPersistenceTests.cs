using Domain.Entities;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using Xunit;

namespace PickSportsApi.UnitTests.PersistenceTests;

/// <summary>SPEC-036: interceptor de auditoría y métodos de repositorio para eliminar y regresar integrantes.</summary>
public class MemberRemovalPersistenceTests : IDisposable
{
    private const int Quiniela = 4;
    private const int OtherQuiniela = 5;

    private readonly string _databaseName = Guid.NewGuid().ToString();
    private readonly ApplicationDbContext _context;

    public MemberRemovalPersistenceTests()
    {
        _context = NewContext();

        _context.Users.AddRange(
            new User { Id = 7, Username = "a", Email = "a@x", PasswordHash = "x", DisplayName = "Alex", Active = true },
            new User { Id = 8, Username = "b", Email = "b@x", PasswordHash = "x", DisplayName = "Omar", Active = true },
            new User { Id = 9, Username = "c", Email = "c@x", PasswordHash = "x", DisplayName = "Caro", Active = true });
        _context.QuinielaMembers.AddRange(
            new QuinielaMember { Id = 1, QuinielaId = Quiniela, UserId = 7, Alias = "Alex", Active = true },
            new QuinielaMember { Id = 2, QuinielaId = Quiniela, UserId = 8, Alias = "Omar", Active = true },
            new QuinielaMember { Id = 3, QuinielaId = Quiniela, UserId = 9, Alias = "Caro", Active = false },
            new QuinielaMember { Id = 4, QuinielaId = OtherQuiniela, UserId = 8, Alias = "Omar 5", Active = true });
        _context.SaveChanges();
    }

    private ApplicationDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options;
        return new ApplicationDbContext(options, new AuditableEntitySaveChangesInterceptor());
    }

    // ---------------- Interceptor ----------------

    [Fact]
    public async Task Interceptor_AutorExplicito_SeRespetaYSeGuarda()
    {
        // Arrange
        var member = await _context.QuinielaMembers.SingleAsync(m => m.Id == 2);
        member.Active = false;
        member.LastModifiedBy = "user:7";

        // Act
        await _context.SaveChangesAsync();

        // Assert: se lee con otro contexto para comprobar lo que quedó guardado
        using var reader = NewContext();
        (await reader.QuinielaMembers.SingleAsync(m => m.Id == 2)).LastModifiedBy.Should().Be("user:7");
    }

    [Fact]
    public async Task Interceptor_AutorSinPrefijoUser_SigueGuardandoSystem()
    {
        // Arrange: Liguilla y eventos personalizados asignan el id suelto; su auditoría no debe cambiar
        var member = await _context.QuinielaMembers.SingleAsync(m => m.Id == 2);
        member.LastModifiedBy = "7";

        // Act
        await _context.SaveChangesAsync();

        // Assert
        using var reader = NewContext();
        (await reader.QuinielaMembers.SingleAsync(m => m.Id == 2)).LastModifiedBy.Should().Be("system");
    }

    [Fact]
    public async Task Interceptor_SinAutorExplicito_EscribeSystemYActualizaLaFecha()
    {
        // Arrange
        var member = await _context.QuinielaMembers.SingleAsync(m => m.Id == 2);
        var before = member.LastModified;
        await Task.Delay(20);
        member.Alias = "Otro";

        // Act
        await _context.SaveChangesAsync();

        // Assert
        using var reader = NewContext();
        var saved = await reader.QuinielaMembers.SingleAsync(m => m.Id == 2);
        saved.LastModifiedBy.Should().Be("system");
        saved.LastModified.Should().BeAfter(before!.Value);
    }

    [Fact]
    public async Task Interceptor_GuardadoPosteriorDeOtraCosa_VuelveASystem()
    {
        // Arrange
        var member = await _context.QuinielaMembers.SingleAsync(m => m.Id == 2);
        member.LastModifiedBy = "user:7";
        await _context.SaveChangesAsync();
        member.PaidFee = true;

        // Act
        await _context.SaveChangesAsync();

        // Assert
        using var reader = NewContext();
        (await reader.QuinielaMembers.SingleAsync(m => m.Id == 2)).LastModifiedBy.Should().Be("system");
    }

    // ---------------- Membresía inactiva ----------------

    [Fact]
    public async Task GetInactiveMembershipAsync_DevuelveSoloLaFilaDadaDeBaja_RastreadaYConUsuario()
    {
        // Arrange
        var repository = new QuinielaMemberRepository(_context);

        // Act
        var inactive = await repository.GetInactiveMembershipAsync(Quiniela, 9);
        var activeMember = await repository.GetInactiveMembershipAsync(Quiniela, 8);
        var otherQuiniela = await repository.GetInactiveMembershipAsync(OtherQuiniela, 9);

        // Assert
        inactive!.Id.Should().Be(3);
        inactive.User.DisplayName.Should().Be("Caro");
        _context.Entry(inactive).State.Should().Be(EntityState.Unchanged);
        activeMember.Should().BeNull();
        otherQuiniela.Should().BeNull();
    }

    [Fact]
    public async Task TransferHistoryAsync_MuevePicksGalardonesYDuelos_SinTocarAOtros()
    {
        // Arrange: 2 es el origen (temporal) y 3 el destino; el destino ya tiene pick del partido 100
        _context.Picks.AddRange(
            NewPick(id: 1, member: 2, match: 100, abbr: "ORIGEN"),
            NewPick(id: 2, member: 2, match: 101, abbr: "ORIGEN"),
            NewPick(id: 3, member: 3, match: 100, abbr: "DESTINO"),
            NewPick(id: 4, member: 1, match: 101, abbr: "OTRO"));
        _context.WeeklyAwards.AddRange(
            new WeeklyAward { Id = 1, QuinielaId = Quiniela, WeekId = 1, MemberId = 2, AwardType = "MVP", AwardValue1 = "9" },
            new WeeklyAward { Id = 2, QuinielaId = Quiniela, WeekId = 1, MemberId = 1, AwardType = "MVP", AwardValue1 = "9" });
        _context.DuelFixtures.AddRange(
            new DuelFixture { Id = 1, QuinielaId = Quiniela, WeekNumber = 1, HomeMemberId = 2, AwayMemberId = 1 },
            new DuelFixture { Id = 2, QuinielaId = Quiniela, WeekNumber = 2, HomeMemberId = 1, AwayMemberId = 2 });
        await _context.SaveChangesAsync();

        // Act
        await new QuinielaMemberRepository(_context).TransferHistoryAsync(2, 3);

        // Assert
        using var reader = NewContext();
        var picks = await reader.Picks.OrderBy(p => p.Id).ToListAsync();
        picks.Select(p => p.MemberId).Should().Equal(2, 3, 3, 1);
        picks.Single(p => p.Id == 3).PickAbbr.Should().Be("DESTINO");

        (await reader.WeeklyAwards.OrderBy(a => a.Id).Select(a => a.MemberId).ToListAsync()).Should().Equal(3, 1);

        var fixtures = await reader.DuelFixtures.OrderBy(f => f.Id).ToListAsync();
        fixtures[0].HomeMemberId.Should().Be(3);
        fixtures[0].AwayMemberId.Should().Be(1);
        fixtures[1].HomeMemberId.Should().Be(1);
        fixtures[1].AwayMemberId.Should().Be(3);
    }

    // ---------------- Borrados ----------------

    [Fact]
    public async Task PickDeleteByMemberAsync_BorraSoloLosDelIntegranteEnEsaQuiniela()
    {
        // Arrange
        var other = NewPick(id: 3, member: 2, match: 102);
        other.QuinielaId = OtherQuiniela;
        _context.Picks.AddRange(NewPick(1, 2, 100), NewPick(2, 1, 100), other, NewPick(4, 2, 101));
        await _context.SaveChangesAsync();

        // Act
        await new PickRepository(_context).DeleteByMemberAsync(Quiniela, 2);

        // Assert
        using var reader = NewContext();
        (await reader.Picks.OrderBy(p => p.Id).Select(p => p.Id).ToListAsync()).Should().Equal(2, 3);
    }

    [Fact]
    public async Task CardUseDeleteByMemberAsync_BorraSoloLosUsosDelIntegrante_YConservaSusCopias()
    {
        // Arrange
        _context.Set<MemberCard>().Add(new MemberCard { Id = 50, QuinielaId = Quiniela, MemberId = 2 });
        _context.CardUses.AddRange(
            NewUse(id: 1, quiniela: Quiniela, member: 2),
            NewUse(id: 2, quiniela: Quiniela, member: 1),
            NewUse(id: 3, quiniela: OtherQuiniela, member: 2));
        await _context.SaveChangesAsync();

        // Act
        await new CardUseRepository(_context).DeleteByMemberAsync(Quiniela, 2);

        // Assert
        using var reader = NewContext();
        (await reader.CardUses.OrderBy(u => u.Id).Select(u => u.Id).ToListAsync()).Should().Equal(2, 3);
        (await reader.Set<MemberCard>().CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task DeleteByMemberAsync_SinFilas_NoFalla()
    {
        // Act
        var picks = () => new PickRepository(_context).DeleteByMemberAsync(Quiniela, 2);
        var uses = () => new CardUseRepository(_context).DeleteByMemberAsync(Quiniela, 2);

        // Assert
        await picks.Should().NotThrowAsync();
        await uses.Should().NotThrowAsync();
    }

    // ---------------- Retos ----------------

    [Fact]
    public async Task GetOpenChallengesByMemberAsync_SoloAbiertosDeEsaQuinielaDondeParticipa()
    {
        // Arrange
        _context.QuinielaChallenges.AddRange(
            NewChallenge(1, Quiniela, "PENDING_ACCEPTANCE", 1, 2),
            NewChallenge(2, Quiniela, "ACTIVE", 2, 1),
            NewChallenge(3, Quiniela, "CANCELLED", 1, 2),
            NewChallenge(4, Quiniela, "ACTIVE", 1),
            NewChallenge(5, OtherQuiniela, "ACTIVE", 2));
        await _context.SaveChangesAsync();
        using var reader = NewContext();

        // Act
        var result = await new ChallengeRepository(reader).GetOpenChallengesByMemberAsync(Quiniela, 2);

        // Assert
        result.Select(c => c.Id).Should().BeEquivalentTo(new[] { 1, 2 });
        result.Should().OnlyContain(c => c.Participants.Count == 2);
        result.Should().OnlyContain(c => reader.Entry(c).State == EntityState.Unchanged);
    }

    [Fact]
    public async Task RemoveParticipantAsync_BorraSoloEsaParticipacion()
    {
        // Arrange
        _context.QuinielaChallenges.AddRange(
            NewChallenge(1, Quiniela, "ACTIVE", 1, 2),
            NewChallenge(2, Quiniela, "ACTIVE", 1, 2));
        await _context.SaveChangesAsync();
        using var writer = NewContext();
        var repository = new ChallengeRepository(writer);
        var challenges = await repository.GetOpenChallengesByMemberAsync(Quiniela, 2);
        var participant = challenges.Single(c => c.Id == 1).Participants.Single(p => p.MemberId == 2);

        // Act
        await repository.RemoveParticipantAsync(participant);

        // Assert
        using var reader = NewContext();
        var rows = await reader.QuinielaChallengeParticipants.ToListAsync();
        rows.Select(p => (p.ChallengeId, p.MemberId)).Should().BeEquivalentTo(new[] { (1, 1), (2, 1), (2, 2) });
        (await reader.QuinielaChallenges.CountAsync()).Should().Be(2);
    }

    private static Pick NewPick(int id, int member, int match, string abbr = "AME") =>
        new() { Id = id, QuinielaId = Quiniela, MemberId = member, MatchId = match, PickAbbr = abbr };

    private static CardUse NewUse(int id, int quiniela, int member) => new()
    {
        Id = id, QuinielaId = quiniela, MemberId = member, WeekId = id, MemberCardId = 50 + id, EffectKey = "var"
    };

    private static QuinielaChallenge NewChallenge(int id, int quiniela, string status, params int[] members) => new()
    {
        Id = id,
        QuinielaId = quiniela,
        WeekId = 1,
        CreatorMemberId = members[0],
        ChallengeType = "WEEKLY_RANK",
        StakesDescription = "Tacos",
        Status = status,
        Participants = members
            .Select(m => new QuinielaChallengeParticipant { ChallengeId = id, MemberId = m, Status = "ACCEPTED" })
            .ToList()
    };

    public void Dispose() => _context.Dispose();
}
