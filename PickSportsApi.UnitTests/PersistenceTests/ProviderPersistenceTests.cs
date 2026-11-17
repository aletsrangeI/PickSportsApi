using Domain.Common;
using Domain.Entities;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Persistence.Context;
using Persistence.Initialization;
using Persistence.Interceptors;
using Persistence.Repositories;
using Xunit;

namespace PickSportsApi.UnitTests.PersistenceTests;

public class ProviderPersistenceTests : IDisposable
{
    private const string Provider = "PANDASCORE";
    private const long LckProviderLeagueId = 293;
    private const long SerieLckProviderSerieId = 10419;

    private readonly ApplicationDbContext _context;
    private readonly UnitOfWork _unitOfWork;

    public ProviderPersistenceTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        var interceptor = new AuditableEntitySaveChangesInterceptor();
        _context = new ApplicationDbContext(options, interceptor);
        _unitOfWork = new UnitOfWork(_context);
    }

    [Fact]
    public async Task GetBySeasonAsync_CuandoLaEtapaSeCreaConElConstructor_LaDevuelvePorqueQuedaActiva()
    {
        // Arrange
        await SeedAsync();
        var temporada = await CrearTemporadaLckAsync();

        var etapa = new CompetitionStage
        {
            SeasonId = temporada.Id,
            ProviderTournamentId = 12345,
            Name = "Rounds 1-2",
            Kind = StageKinds.RoundRobin,
            Order = 1
        };

        // Act
        _context.CompetitionStages.Add(etapa);
        await _context.SaveChangesAsync();

        var resultado = await _unitOfWork.Stages.GetBySeasonAsync(temporada.Id);

        // Assert
        etapa.Active.Should().BeTrue();
        resultado.Should().ContainSingle();
        resultado[0].ProviderTournamentId.Should().Be(12345);
        resultado[0].Name.Should().Be("Rounds 1-2");
        resultado[0].Kind.Should().Be(StageKinds.RoundRobin);
    }

    [Fact]
    public async Task GetBySeasonAsync_DebeDevolverLasEtapasOrdenadasPorOrder()
    {
        // Arrange
        await SeedAsync();
        var temporada = await CrearTemporadaLckAsync();

        _context.CompetitionStages.AddRange(
            new CompetitionStage
            {
                SeasonId = temporada.Id,
                ProviderTournamentId = 3003,
                Name = "Playoffs",
                Kind = StageKinds.DoubleElim,
                Order = 3
            },
            new CompetitionStage
            {
                SeasonId = temporada.Id,
                ProviderTournamentId = 3001,
                Name = "Rounds 1-2",
                Kind = StageKinds.RoundRobin,
                Order = 1
            },
            new CompetitionStage
            {
                SeasonId = temporada.Id,
                ProviderTournamentId = 3002,
                Name = "Road to MSI",
                Kind = StageKinds.SingleElim,
                Order = 2
            });
        await _context.SaveChangesAsync();

        // Act
        var resultado = await _unitOfWork.Stages.GetBySeasonAsync(temporada.Id);

        // Assert
        resultado.Should().HaveCount(3);
        resultado.Select(e => e.Order).Should().Equal(1, 2, 3);
        resultado.Select(e => e.ProviderTournamentId).Should().Equal(3001L, 3002L, 3003L);
    }

    [Fact]
    public async Task GetByProviderLeagueIdAsync_DebeEncontrarLaLigaSembradaYDevolverNullParaUnaDesconocida()
    {
        // Arrange
        await SeedAsync();

        // Act
        var liga = await _unitOfWork.Leagues.GetByProviderLeagueIdAsync(LckProviderLeagueId);
        var inexistente = await _unitOfWork.Leagues.GetByProviderLeagueIdAsync(999999);

        // Assert
        liga.Should().NotBeNull();
        liga!.Code.Should().Be("lck");
        liga.Name.Should().Be("LCK");
        liga.Provider.Should().Be(Provider);
        liga.ProviderLeagueId.Should().Be(LckProviderLeagueId);
        liga.WeeksCount.Should().Be(0);
        inexistente.Should().BeNull();
    }

    [Fact]
    public async Task GetByProviderSerieIdAsync_DebeEncontrarLaTemporadaDeSuLigaYNoLaDeOtraLiga()
    {
        // Arrange
        await SeedAsync();
        var temporada = await CrearTemporadaLckAsync();

        var lck = await _unitOfWork.Leagues.GetByCodeAsync("lck");
        var lec = await _unitOfWork.Leagues.GetByCodeAsync("lec");
        lck.Should().NotBeNull();
        lec.Should().NotBeNull();

        // Act
        var encontrada = await _unitOfWork.Seasons
            .GetByProviderSerieIdAsync(lck!.Id, SerieLckProviderSerieId);
        var deOtraLiga = await _unitOfWork.Seasons
            .GetByProviderSerieIdAsync(lec!.Id, SerieLckProviderSerieId);

        // Assert
        encontrada.Should().NotBeNull();
        encontrada!.Id.Should().Be(temporada.Id);
        encontrada.ProviderSerieId.Should().Be(SerieLckProviderSerieId);
        deOtraLiga.Should().BeNull();
    }

    [Fact]
    public async Task ProviderSyncStates_GetAsync_DebeDevolverNullSinFilaActivaYLaFilaDespuesDeCrearla()
    {
        // Arrange
        await SeedAsync();

        // Act: sin ninguna fila
        var sinFila = await _unitOfWork.ProviderSyncStates.GetAsync(Provider);

        // Assert
        sinFila.Should().BeNull();

        // Arrange: una fila inactiva del mismo proveedor no debe devolverse
        _context.ProviderSyncStates.Add(new ProviderSyncState
        {
            Provider = Provider,
            LastRunUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            Active = false
        });
        await _context.SaveChangesAsync();

        // Act
        var filaInactiva = await _unitOfWork.ProviderSyncStates.GetAsync(Provider);

        // Assert
        filaInactiva.Should().BeNull();

        // Arrange: la fila activa
        var corte = new DateTime(2026, 11, 17, 6, 0, 0, DateTimeKind.Utc);
        _context.ProviderSyncStates.Add(new ProviderSyncState
        {
            Provider = Provider,
            LastModifiedCutoffUtc = corte,
            LastRunUtc = corte
        });
        await _context.SaveChangesAsync();

        // Act
        var fila = await _unitOfWork.ProviderSyncStates.GetAsync(Provider);

        // Assert
        fila.Should().NotBeNull();
        fila!.Provider.Should().Be(Provider);
        fila.LastModifiedCutoffUtc.Should().Be(corte);
        fila.Active.Should().BeTrue();
    }

    [Fact]
    public async Task GetByEspnTeamIdAsync_DebeEncontrarElEquipoEnSuLigaYNoEnOtra()
    {
        // Arrange
        await SeedAsync();
        var lck = await _unitOfWork.Leagues.GetByCodeAsync("lck");
        var lec = await _unitOfWork.Leagues.GetByCodeAsync("lec");
        lck.Should().NotBeNull();
        lec.Should().NotBeNull();

        _context.Teams.Add(new Team
        {
            LeagueId = lck!.Id,
            EspnTeamId = "ps:115",
            Name = "T1",
            Abbreviation = "T1",
            DisplayName = "T1",
            Active = true
        });
        await _context.SaveChangesAsync();

        // Act
        var deLaLiga = await _unitOfWork.Teams.GetByEspnTeamIdAsync(lck.Id, "ps:115");
        var deOtraLiga = await _unitOfWork.Teams.GetByEspnTeamIdAsync(lec!.Id, "ps:115");

        // Assert
        deLaLiga.Should().NotBeNull();
        deLaLiga!.DisplayName.Should().Be("T1");
        deOtraLiga.Should().BeNull();
    }

    [Fact]
    public async Task GetByEspnGameIdsAsync_DebeDevolverSoloLosPartidosPedidosConSusEquipos()
    {
        // Arrange
        await SeedAsync();
        var lck = await _unitOfWork.Leagues.GetByCodeAsync("lck");
        lck.Should().NotBeNull();

        var temporada = await CrearTemporadaLckAsync();
        var semana = new Week
        {
            SeasonId = temporada.Id,
            WeekNumber = 1,
            Name = "Semana 1",
            StartDate = new DateTime(2026, 1, 14, 0, 0, 0, DateTimeKind.Utc),
            EndDate = new DateTime(2026, 1, 20, 0, 0, 0, DateTimeKind.Utc),
            Active = true
        };
        _context.Weeks.Add(semana);
        await _context.SaveChangesAsync();

        var t1 = new Team
        {
            LeagueId = lck!.Id,
            EspnTeamId = "ps:115",
            Name = "T1",
            Abbreviation = "T1",
            DisplayName = "T1",
            Active = true
        };
        var gen = new Team
        {
            LeagueId = lck.Id,
            EspnTeamId = "ps:1322",
            Name = "Gen.G",
            Abbreviation = "GEN",
            DisplayName = "Gen.G",
            Active = true
        };
        _context.Teams.AddRange(t1, gen);
        await _context.SaveChangesAsync();

        _context.Matches.AddRange(
            new Match
            {
                WeekId = semana.Id,
                EspnGameId = "ps:1",
                DateUtc = new DateTime(2026, 1, 14, 10, 0, 0, DateTimeKind.Utc),
                HomeTeamId = t1.Id,
                AwayTeamId = gen.Id,
                BestOf = 3,
                Active = true
            },
            new Match
            {
                WeekId = semana.Id,
                EspnGameId = "ps:2",
                DateUtc = new DateTime(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc),
                HomeTeamId = t1.Id,
                AwayTeamId = gen.Id,
                BestOf = 3,
                Active = true
            },
            new Match
            {
                WeekId = semana.Id,
                EspnGameId = "ps:3",
                DateUtc = new DateTime(2026, 1, 16, 10, 0, 0, DateTimeKind.Utc),
                HomeTeamId = gen.Id,
                AwayTeamId = t1.Id,
                BestOf = 3,
                Active = true
            });
        await _context.SaveChangesAsync();

        // Act
        var resultado = await _unitOfWork.Matches
            .GetByEspnGameIdsAsync(new[] { "ps:1", "ps:3" });

        // Assert
        resultado.Should().HaveCount(2);
        resultado.Select(m => m.EspnGameId).Should().BeEquivalentTo(new[] { "ps:1", "ps:3" });
        resultado.Should().OnlyContain(m => m.HomeTeam != null && m.AwayTeam != null);
    }

    [Fact]
    public void ModeloDeSeasons_ElIndiceUnicoPorAnioSoloAplicaLasTemporadasSinProveedor()
    {
        // Arrange: EF InMemory no aplica índices únicos, así que se inspecciona el modelo construido
        var temporada = _context.Model.FindEntityType(typeof(Season));
        temporada.Should().NotBeNull();

        // Act
        var indicePorAnio = temporada!.GetIndexes().Single(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "LeagueId", "Year", "SeasonType" }));
        var indicePorSerie = temporada.GetIndexes().Single(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "LeagueId", "ProviderSerieId" }));

        // Assert: sin el filtro, dos series del mismo año (Versus/Spring/Summer 2026) violarían el índice
        indicePorAnio.IsUnique.Should().BeTrue();
        indicePorAnio.GetFilter().Should().Be("\"ProviderSerieId\" IS NULL");
        indicePorSerie.IsUnique.Should().BeTrue();
        indicePorSerie.GetFilter().Should().Be("\"ProviderSerieId\" IS NOT NULL");
    }

    [Fact]
    public void ModeloDeWeeks_ElIndiceUnicoPorEtapaYEtiquetaSoloAplicaLasJornadasConEtapa()
    {
        // Arrange: EF InMemory no aplica índices únicos, así que se inspecciona el modelo construido
        var semanas = _context.Model.FindEntityType(typeof(Week));
        semanas.Should().NotBeNull();

        // Act
        var indicePorEtiqueta = semanas!.GetIndexes().Single(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "SeasonId", "StageId", "Label" }));

        // Assert: sin filtro, las jornadas de ESPN (StageId nulo) chocarían entre sí
        indicePorEtiqueta.IsUnique.Should().BeTrue();
        indicePorEtiqueta.GetFilter().Should().Be("\"StageId\" IS NOT NULL");
    }

    private async Task SeedAsync()
    {
        var initializer = new DatabaseInitializer(_context, new NullLogger<DatabaseInitializer>());
        await initializer.SeedAsync();
    }

    private async Task<Season> CrearTemporadaLckAsync()
    {
        var lck = await _unitOfWork.Leagues.GetByCodeAsync("lck");
        lck.Should().NotBeNull();

        var temporada = new Season
        {
            LeagueId = lck!.Id,
            Year = 2026,
            SeasonType = 1,
            Name = "LCK 2026",
            IsCurrent = true,
            ProviderSerieId = SerieLckProviderSerieId,
            Active = true
        };
        _context.Seasons.Add(temporada);
        await _context.SaveChangesAsync();

        return temporada;
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }
}
