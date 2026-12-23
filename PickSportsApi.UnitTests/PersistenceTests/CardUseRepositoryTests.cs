using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using Xunit;

namespace PickSportsApi.UnitTests.PersistenceTests;

public class CardUseRepositoryTests : IDisposable
{
    private const int Quiniela = 1;
    private const int Member = 10;
    private const int Season = 3;

    private readonly ApplicationDbContext _context;
    private readonly CardUseRepository _repository;

    public CardUseRepositoryTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new ApplicationDbContext(options, new AuditableEntitySaveChangesInterceptor());
        _repository = new CardUseRepository(_context);
    }

    private async Task<Week> AddWeekAsync(int weekNumber, int seasonId = Season)
    {
        var week = new Week
        {
            SeasonId = seasonId, WeekNumber = weekNumber, Name = $"Jornada {weekNumber}", Status = "SCORED", Active = true
        };
        _context.Weeks.Add(week);
        await _context.SaveChangesAsync();
        return week;
    }

    private async Task<Match> AddMatchAsync(Week week, int home, int away, DateTime dateUtc, string statusState = "post",
        string? winner = "LOC", bool active = true)
    {
        var match = new Match
        {
            WeekId = week.Id, EspnGameId = Guid.NewGuid().ToString(), DateUtc = dateUtc, HomeTeamId = home,
            AwayTeamId = away, StatusState = statusState, WinnerAbbr = winner, Active = active
        };
        await EnsureTeamAsync(home);
        await EnsureTeamAsync(away);
        _context.Matches.Add(match);
        await _context.SaveChangesAsync();
        return match;
    }

    /// <summary>El Include de HomeTeam/AwayTeam es INNER JOIN: el equipo tiene que existir.</summary>
    private async Task EnsureTeamAsync(int teamId)
    {
        if (await _context.Teams.FindAsync(teamId) is not null) return;

        _context.Teams.Add(new Team
        {
            Id = teamId, LeagueId = 1, EspnTeamId = $"espn-{teamId}", Name = $"Equipo {teamId}",
            Abbreviation = $"E{teamId}", DisplayName = $"Equipo {teamId}", Active = true
        });
        await _context.SaveChangesAsync();
    }

    /// <summary>El Include de Member/User es INNER JOIN: el miembro y su usuario tienen que existir.</summary>
    private async Task AddMemberAsync(int memberId)
    {
        if (await _context.QuinielaMembers.FindAsync(memberId) is not null) return;

        _context.QuinielaMembers.Add(new QuinielaMember
        {
            Id = memberId, QuinielaId = Quiniela, UserId = memberId, Alias = $"Jugador {memberId}", Active = true,
            User = new User
            {
                Id = memberId, Username = $"user{memberId}", Email = $"user{memberId}@ejemplo.test",
                PasswordHash = "hash", DisplayName = $"Usuario {memberId}", Active = true
            }
        });
        await _context.SaveChangesAsync();
    }

    private async Task<CardUse> AddUseAsync(
        int memberCardId, int weekId, int quiniela = Quiniela, int member = Member, bool active = true,
        string effectKey = "var", int? matchId = null, int? points = null)
    {
        var use = new CardUse
        {
            QuinielaId = quiniela, MemberId = member, WeekId = weekId, MemberCardId = memberCardId, EffectKey = effectKey,
            MatchId = matchId, SelectionJson = "[]", UsedAtUtc = DateTime.UtcNow, Active = active, Points = points
        };
        if (await _context.MemberCards.FindAsync(memberCardId) is null)
        {
            _context.MemberCards.Add(new MemberCard
            {
                Id = memberCardId, CardNumber = memberCardId, QuinielaId = quiniela, MemberId = member, Active = true
            });
        }

        _context.CardUses.Add(use);
        await _context.SaveChangesAsync();
        return use;
    }

    private static PickAuditLog Log(int quiniela = Quiniela, int week = 1, int member = Member, int match = 1) => new()
    {
        QuinielaId = quiniela, WeekId = week, MemberId = member, MatchId = match, PickAbbr = "LOC",
        Source = "CARD", Action = "card-var", Timestamp = DateTime.UtcNow
    };

    // ---------- Lectura de usos ----------

    [Fact]
    public async Task GetMemberUses_SoloActivosDelMiembroDeLaQuiniela()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        await AddUseAsync(1, week.Id);
        await AddUseAsync(2, week.Id, active: false);
        await AddUseAsync(3, week.Id, member: Member + 1);
        await AddUseAsync(4, week.Id, quiniela: Quiniela + 1);

        // Act
        var usos = await _repository.GetMemberUsesAsync(Quiniela, Member);

        // Assert
        usos.Should().ContainSingle().Which.MemberCardId.Should().Be(1);
    }

    [Fact]
    public async Task GetMemberUses_IncluyeLaCartaDelUso()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        _context.MemberCards.Add(new MemberCard { Id = 7, CardNumber = 42, QuinielaId = Quiniela, MemberId = Member, Active = true });
        await _context.SaveChangesAsync();
        await AddUseAsync(7, week.Id);

        // Act
        var usos = await _repository.GetMemberUsesAsync(Quiniela, Member);

        // Assert
        usos.Should().ContainSingle().Which.MemberCard.CardNumber.Should().Be(42);
    }

    [Fact]
    public async Task GetMemberUses_NoRastreaLasEntidades()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        await AddUseAsync(1, week.Id);
        _context.ChangeTracker.Clear();

        // Act
        await _repository.GetMemberUsesAsync(Quiniela, Member);

        // Assert
        _context.ChangeTracker.Entries<CardUse>().Should().BeEmpty();
    }

    [Fact]
    public async Task GetWeekUses_SoloActivosDeLaJornada()
    {
        // Arrange
        var jornada1 = await AddWeekAsync(1);
        var jornada2 = await AddWeekAsync(2);
        await AddMemberAsync(Member);
        await AddMemberAsync(Member + 1);
        await AddUseAsync(1, jornada1.Id);
        await AddUseAsync(2, jornada1.Id, member: Member + 1);
        await AddUseAsync(3, jornada1.Id, active: false);
        await AddUseAsync(4, jornada2.Id);

        // Act
        var usos = await _repository.GetWeekUsesAsync(Quiniela, jornada1.Id);

        // Assert
        usos.Select(u => u.MemberCardId).Should().BeEquivalentTo(new[] { 1, 2 });
    }

    // ---------- Alta ----------

    [Fact]
    public async Task TryAdd_JornadaLibre_GuardaElUsoYSuBitacora()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        var use = new CardUse
        {
            QuinielaId = Quiniela, MemberId = Member, WeekId = week.Id, MemberCardId = 1, EffectKey = "var",
            SelectionJson = "[]", UsedAtUtc = DateTime.UtcNow, Active = true
        };

        // Act
        var ok = await _repository.TryAddAsync(use, new[] { Log(), Log(match: 2) });

        // Assert
        ok.Should().BeTrue();
        (await _context.CardUses.CountAsync()).Should().Be(1);
        (await _context.PickAuditLogs.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task TryAdd_CopiaYaUsadaEnOtraJornada_DevuelveFalse()
    {
        // Arrange: la misma copia ya se usó en la jornada 1
        var jornada1 = await AddWeekAsync(1);
        var jornada2 = await AddWeekAsync(2);
        await AddUseAsync(memberCardId: 1, weekId: jornada1.Id);
        var segundo = new CardUse
        {
            QuinielaId = Quiniela, MemberId = Member, WeekId = jornada2.Id, MemberCardId = 1, EffectKey = "var",
            SelectionJson = "[]", UsedAtUtc = DateTime.UtcNow, Active = true
        };

        // Act
        var ok = await _repository.TryAddAsync(segundo, Array.Empty<PickAuditLog>());

        // Assert
        ok.Should().BeFalse();
        (await _context.CardUses.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task TryAdd_SegundaCartaDelMismoMiembroEnLaJornada_DevuelveFalse()
    {
        // Arrange: el miembro ya usó otra carta en la jornada
        var week = await AddWeekAsync(1);
        await AddUseAsync(memberCardId: 1, weekId: week.Id);
        var segundo = new CardUse
        {
            QuinielaId = Quiniela, MemberId = Member, WeekId = week.Id, MemberCardId = 2, EffectKey = "doble",
            SelectionJson = "[]", UsedAtUtc = DateTime.UtcNow, Active = true
        };

        // Act
        var ok = await _repository.TryAddAsync(segundo, new[] { Log(week: week.Id) });

        // Assert
        ok.Should().BeFalse();
        (await _context.CardUses.CountAsync()).Should().Be(1);
        (await _context.PickAuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task TryAdd_OtroMiembroEnLaMismaJornada_SiGuarda()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        await AddUseAsync(memberCardId: 1, weekId: week.Id);
        var otro = new CardUse
        {
            QuinielaId = Quiniela, MemberId = Member + 1, WeekId = week.Id, MemberCardId = 2, EffectKey = "var",
            SelectionJson = "[]", UsedAtUtc = DateTime.UtcNow, Active = true
        };

        // Act
        var ok = await _repository.TryAddAsync(otro, Array.Empty<PickAuditLog>());

        // Assert
        ok.Should().BeTrue();
        (await _context.CardUses.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task TryAdd_RechazadoNoDejaEntidadesRastreadas()
    {
        // Arrange: una carta ya usada; después se limpia el rastreador para medir solo el rechazo
        var week = await AddWeekAsync(1);
        await AddUseAsync(memberCardId: 1, weekId: week.Id);
        _context.ChangeTracker.Clear();
        var repetido = new CardUse
        {
            QuinielaId = Quiniela, MemberId = Member + 1, WeekId = week.Id, MemberCardId = 1, EffectKey = "var",
            SelectionJson = "[]", UsedAtUtc = DateTime.UtcNow, Active = true
        };
        var bitacora = Log(member: Member + 1, week: week.Id);

        // Act
        var ok = await _repository.TryAddAsync(repetido, new[] { bitacora });

        // Assert
        ok.Should().BeFalse();
        _context.ChangeTracker.Entries().Should().BeEmpty();
        _context.Entry(repetido).State.Should().Be(EntityState.Detached);
    }

    // ---------- Cambio de selección ----------

    [Fact]
    public async Task UpdateSelection_CambiaLaSeleccionYGuardaLaBitacora()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        var use = await AddUseAsync(1, week.Id, effectKey: "comodin", matchId: 5);

        // Act
        await _repository.UpdateSelectionAsync(use.Id, "[{\"MatchId\":5,\"PickAbbr\":\"VIS\"}]", Log(match: 5));

        // Assert
        var guardado = await _context.CardUses.AsNoTracking().SingleAsync(u => u.Id == use.Id);
        guardado.SelectionJson.Should().Be("[{\"MatchId\":5,\"PickAbbr\":\"VIS\"}]");
        (await _context.PickAuditLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task UpdateSelection_UsoInexistente_NoGuardaBitacora()
    {
        // Act
        await _repository.UpdateSelectionAsync(useId: 999, "[]", Log());

        // Assert
        (await _context.PickAuditLogs.CountAsync()).Should().Be(0);
    }

    // ---------- Puntos ----------

    [Fact]
    public async Task SavePoints_SobrescribeLosPuntosDeCadaUso()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        var primero = await AddUseAsync(1, week.Id, points: 9);
        var segundo = await AddUseAsync(2, week.Id, member: Member + 1, points: null);

        // Act
        await _repository.SavePointsAsync(new Dictionary<int, int> { [primero.Id] = 2, [segundo.Id] = -1 });
        await _repository.SavePointsAsync(new Dictionary<int, int> { [primero.Id] = 3, [segundo.Id] = -1 });

        // Assert: recalificar dos veces deja el mismo resultado final
        var puntos = await _context.CardUses.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Points);
        puntos[primero.Id].Should().Be(3);
        puntos[segundo.Id].Should().Be(-1);
    }

    [Fact]
    public async Task SavePoints_DiccionarioVacio_NoHaceNada()
    {
        // Act
        var ex = await Record.ExceptionAsync(() => _repository.SavePointsAsync(new Dictionary<int, int>()));

        // Assert
        ex.Should().BeNull();
    }

    [Fact]
    public async Task GetSeasonPoints_SoloActivosCalificadosDeLaTemporadaYQuiniela()
    {
        // Arrange
        var jornada = await AddWeekAsync(4);
        var otraTemporada = await AddWeekAsync(4, seasonId: Season + 1);
        await AddUseAsync(1, jornada.Id, points: 2);
        await AddUseAsync(2, jornada.Id, member: Member + 1, points: -1);
        await AddUseAsync(3, jornada.Id, member: Member + 2, points: null);
        await AddUseAsync(4, jornada.Id, member: Member + 3, points: 5, active: false);
        await AddUseAsync(5, otraTemporada.Id, member: Member + 4, points: 7);
        await AddUseAsync(6, jornada.Id, member: Member + 5, quiniela: Quiniela + 1, points: 4);

        // Act
        var entradas = await _repository.GetSeasonPointsAsync(Quiniela, Season);

        // Assert
        entradas.Should().BeEquivalentTo(new[]
        {
            new CardPointEntry(Member, 4, 2),
            new CardPointEntry(Member + 1, 4, -1)
        });
    }

    // ---------- Partidos terminados de los equipos (Cábala) ----------

    [Fact]
    public async Task GetFinishedMatchesOfTeams_SoloTerminadosActivosDeEsosEquiposAntesDeLaFecha()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        var fecha = new DateTime(2026, 11, 10, 20, 0, 0, DateTimeKind.Utc);
        var valido = await AddMatchAsync(week, home: 1, away: 2, fecha.AddDays(-7));
        await AddMatchAsync(week, home: 1, away: 2, fecha.AddDays(-14), statusState: "pre", winner: null);
        await AddMatchAsync(week, home: 1, away: 2, fecha.AddDays(-14), winner: null);
        await AddMatchAsync(week, home: 1, away: 2, fecha.AddDays(-14), winner: "");
        await AddMatchAsync(week, home: 1, away: 2, fecha.AddDays(1));
        await AddMatchAsync(week, home: 1, away: 2, fecha.AddDays(-21), active: false);
        await AddMatchAsync(week, home: 3, away: 4, fecha.AddDays(-21));

        // Act
        var partidos = await _repository.GetFinishedMatchesOfTeamsAsync(new[] { 1 }, fecha);

        // Assert
        partidos.Select(m => m.Id).Should().Equal(valido.Id);
    }

    [Fact]
    public async Task GetFinishedMatchesOfTeams_DelMasRecienteAlMasAntiguo()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        var fecha = new DateTime(2026, 11, 10, 20, 0, 0, DateTimeKind.Utc);
        var antiguo = await AddMatchAsync(week, home: 1, away: 2, fecha.AddDays(-30));
        var reciente = await AddMatchAsync(week, home: 2, away: 1, fecha.AddDays(-2));

        // Act
        var partidos = await _repository.GetFinishedMatchesOfTeamsAsync(new[] { 1, 2 }, fecha);

        // Assert
        partidos.Select(m => m.Id).Should().Equal(reciente.Id, antiguo.Id);
    }

    [Fact]
    public async Task GetFinishedMatchesOfTeams_MaximoSesentaPartidos()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        var fecha = new DateTime(2026, 11, 10, 20, 0, 0, DateTimeKind.Utc);
        for (var i = 1; i <= 61; i++)
        {
            await AddMatchAsync(week, home: 1, away: 2, fecha.AddDays(-i));
        }

        // Act
        var partidos = await _repository.GetFinishedMatchesOfTeamsAsync(new[] { 1 }, fecha);

        // Assert
        partidos.Should().HaveCount(60);
    }

    [Fact]
    public async Task GetFinishedMatchesOfTeams_SinEquipos_DevuelveVacio()
    {
        // Arrange
        var week = await AddWeekAsync(1);
        await AddMatchAsync(week, home: 1, away: 2, DateTime.UtcNow.AddDays(-5));

        // Act
        var partidos = await _repository.GetFinishedMatchesOfTeamsAsync(Array.Empty<int>(), DateTime.UtcNow);

        // Assert
        partidos.Should().BeEmpty();
    }

    // ---------- Índices del modelo (InMemory no los aplica) ----------

    [Fact]
    public void Model_TieneLosIndicesUnicosDeUsosYLaFkDelPartidoSinNavegacion()
    {
        // Arrange
        var usos = _context.Model.FindEntityType(typeof(CardUse))!;

        // Assert
        usos.GetIndexes().Should().Contain(i => i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "MemberCardId" }));
        usos.GetIndexes().Should().Contain(i => i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "QuinielaId", "MemberId", "WeekId" }));
        usos.GetIndexes().Should().Contain(i => !i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "QuinielaId", "WeekId" }));
        usos.GetForeignKeys().Should().Contain(fk => fk.Properties.Any(p => p.Name == "MatchId")
            && fk.PrincipalEntityType.ClrType == typeof(Match) && fk.DeleteBehavior == DeleteBehavior.SetNull);
    }

    [Fact]
    public async Task TryAdd_ErrorAlGuardar_DevuelveFalseSinLanzarNiRastrear()
    {
        // Arrange: la comprobación previa no ve nada, pero el guardado lo rechaza como lo haría el índice real
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        using var contexto = new ContextoQueFallaAlGuardar(options);
        var repositorio = new CardUseRepository(contexto);
        var use = new CardUse
        {
            QuinielaId = Quiniela, MemberId = Member, WeekId = 1, MemberCardId = 1, EffectKey = "var",
            SelectionJson = "[]", UsedAtUtc = DateTime.UtcNow, Active = true
        };
        var bitacora = Log();

        // Act
        var ok = await repositorio.TryAddAsync(use, new[] { bitacora });

        // Assert
        ok.Should().BeFalse();
        contexto.ChangeTracker.Entries().Should().BeEmpty();
        contexto.Entry(use).State.Should().Be(EntityState.Detached);
        contexto.Entry(bitacora).State.Should().Be(EntityState.Detached);
    }

    /// <summary>Contexto de prueba: cualquier guardado falla con DbUpdateException, como un índice único real.</summary>
    private sealed class ContextoQueFallaAlGuardar : ApplicationDbContext
    {
        public ContextoQueFallaAlGuardar(DbContextOptions<ApplicationDbContext> options)
            : base(options, new AuditableEntitySaveChangesInterceptor()) { }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<int>(new DbUpdateException("Violación de índice único (prueba)", (Exception?)null));
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }
}
