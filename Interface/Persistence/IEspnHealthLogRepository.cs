using Domain.Entities;

namespace Interface.Persistence;

public interface IEspnHealthLogRepository : IGenericRepository<EspnHealthLog>
{
    Task<EspnHealthLog?> GetLatestHealthStatusAsync();

    /// <summary>SPEC-035: resumen de las consultas a ESPN con CheckedAt mayor o igual a <paramref name="sinceUtc"/>.</summary>
    Task<EspnHealthSummary> GetSummarySinceAsync(DateTime sinceUtc, CancellationToken ct = default);
}

/// <summary>Consultas y fallos de ESPN en un periodo. LastError es el mensaje del fallo más reciente del periodo.</summary>
public record EspnHealthSummary(
    int Calls,
    int Failures,
    DateTime? LastCheckedAtUtc,
    DateTime? LastFailureAtUtc,
    string? LastError);
