using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;
using Persistence.Interceptors;
using Persistence.Repositories;
using Xunit;

namespace PickSportsApi.UnitTests.PersistenceTests;

/// <summary>SPEC-035 (R8): resumen de consultas y fallos de ESPN desde un instante, con EF InMemory.</summary>
public class EspnHealthSummaryTests : IDisposable
{
    // Kind Unspecified en todo: la base devuelve los valores tal cual y así las comparaciones son exactas.
    private static readonly DateTime Since = new(2026, 12, 21, 12, 0, 0);

    private readonly ApplicationDbContext _context;
    private readonly EspnHealthLogRepository _repository;

    public EspnHealthSummaryTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        var interceptor = new AuditableEntitySaveChangesInterceptor();
        _context = new ApplicationDbContext(options, interceptor);
        _repository = new EspnHealthLogRepository(_context);
    }

    public void Dispose()
    {
        _context.Dispose();
        GC.SuppressFinalize(this);
    }

    private static EspnHealthLog Log(DateTime checkedAt, bool success, string? error = null) => new()
    {
        EndpointTested = "https://site.api.espn.com/test",
        HttpStatusCode = success ? 200 : 500,
        IsSuccess = success,
        ErrorMessage = error,
        LatencyMs = 120,
        CheckedAt = checkedAt
    };

    [Fact]
    public async Task GetSummarySinceAsync_SinRegistros_DevuelveCeros()
    {
        // Arrange: la tabla está vacía

        // Act
        var summary = await _repository.GetSummarySinceAsync(Since);

        // Assert
        summary.Should().BeEquivalentTo(new EspnHealthSummary(0, 0, null, null, null));
    }

    [Fact]
    public async Task GetSummarySinceAsync_CuentaSoloLosRegistrosDelPeriodo()
    {
        // Arrange: uno justo antes del periodo, uno en el límite exacto y uno después
        _context.EspnHealthLogs.AddRange(
            Log(Since.AddSeconds(-1), success: true),
            Log(Since, success: true),
            Log(Since.AddHours(2), success: true));
        await _context.SaveChangesAsync();

        // Act
        var summary = await _repository.GetSummarySinceAsync(Since);

        // Assert
        summary.Calls.Should().Be(2);
        summary.Failures.Should().Be(0);
        summary.LastCheckedAtUtc.Should().Be(Since.AddHours(2));
        summary.LastFailureAtUtc.Should().BeNull();
        summary.LastError.Should().BeNull();
    }

    [Fact]
    public async Task GetSummarySinceAsync_FallosFueraDelPeriodo_NoCuentanNiAparecenComoUltimoError()
    {
        // Arrange: fallos antes del periodo y uno dentro; el más reciente del periodo es el que cuenta
        _context.EspnHealthLogs.AddRange(
            Log(Since.AddHours(-5), success: false, error: "HTTP 500 antiguo"),
            Log(Since.AddHours(1), success: false, error: "HTTP 503 dentro"),
            Log(Since.AddHours(3), success: true),
            Log(Since.AddHours(-1), success: false, error: "fuera del periodo"));
        await _context.SaveChangesAsync();

        // Act
        var summary = await _repository.GetSummarySinceAsync(Since);

        // Assert
        summary.Calls.Should().Be(2);
        summary.Failures.Should().Be(1);
        summary.LastFailureAtUtc.Should().Be(Since.AddHours(1));
        summary.LastError.Should().Be("HTTP 503 dentro");
    }

    [Fact]
    public async Task GetSummarySinceAsync_ConFalloMasRecienteAntesDeUnaLecturaBuena_UsaElFalloComoUltimo()
    {
        // Arrange: el último fallo es el más reciente del periodo aunque haya lecturas buenas después
        _context.EspnHealthLogs.AddRange(
            Log(Since.AddHours(1), success: false, error: "HTTP 500"),
            Log(Since.AddHours(4), success: true));
        await _context.SaveChangesAsync();

        // Act
        var summary = await _repository.GetSummarySinceAsync(Since);

        // Assert
        summary.LastCheckedAtUtc.Should().Be(Since.AddHours(4));
        summary.LastFailureAtUtc.Should().Be(Since.AddHours(1));
        summary.LastError.Should().Be("HTTP 500");
    }
}
