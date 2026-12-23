using Domain.Common;
using DTO.Providers;
using Interface.Persistence;
using Interface.Providers;
using Interface.UseCases;
using Microsoft.Extensions.Options;
using UseCases.Esports;

namespace UseCases.Providers;

/// <summary>
/// SPEC-035 (R8): estado de ESPN y PandaScore para el panel de administración.
/// Solo lee la base y la última cuota conocida del cliente; no llama a ningún proveedor.
/// </summary>
public class ProviderStatusApplication : IProviderStatusApplication
{
    private const string StatusOk = "OK";
    private const string StatusError = "ERROR";
    private const string StatusIdle = "IDLE";
    private const string StatusDisabled = "DISABLED";
    private static readonly TimeSpan RecentWindow = TimeSpan.FromHours(24);

    private readonly IUnitOfWork _unitOfWork;
    private readonly IEsportsProviderClient _providerClient;
    private readonly IOptions<PandaScoreOptions> _options;
    private readonly TimeProvider _timeProvider;

    public ProviderStatusApplication(
        IUnitOfWork unitOfWork,
        IEsportsProviderClient providerClient,
        IOptions<PandaScoreOptions> options,
        TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _providerClient = providerClient;
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Devuelve siempre dos elementos, en orden fijo: ESPN y PANDASCORE.</summary>
    public async Task<IReadOnlyList<ProviderStatusDto>> GetAllAsync(CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var espn = await BuildEspnAsync(now, ct);
        var pandaScore = await BuildPandaScoreAsync(now, ct);

        return new List<ProviderStatusDto> { espn, pandaScore };
    }

    private async Task<ProviderStatusDto> BuildEspnAsync(DateTime now, CancellationToken ct)
    {
        var summary = await _unitOfWork.EspnHealthLogs.GetSummarySinceAsync(now - RecentWindow, ct);

        string status;
        if (summary.Calls == 0)
            status = StatusIdle;
        else if (summary.LastFailureAtUtc >= summary.LastCheckedAtUtc)
            status = StatusError;
        else
            status = StatusOk;

        return new ProviderStatusDto(
            Provider: ProviderCodes.Espn,
            Enabled: true,
            Status: status,
            LastRunUtc: AsUtc(summary.LastCheckedAtUtc),
            Calls24h: summary.Calls,
            Failures24h: summary.Failures,
            LastError: summary.Failures > 0 ? summary.LastError : null,
            QuotaRemaining: null);
    }

    private async Task<ProviderStatusDto> BuildPandaScoreAsync(DateTime now, CancellationToken ct)
    {
        var options = _options.Value;
        var state = await _unitOfWork.ProviderSyncStates.GetAsync(ProviderCodes.PandaScore);
        var lastError = string.IsNullOrWhiteSpace(state?.LastError) ? null : state!.LastError;
        var enabled = options.Enabled && !string.IsNullOrWhiteSpace(options.Token);

        string status;
        if (!enabled)
            status = StatusDisabled;
        else if (lastError != null)
            status = StatusError;
        else if (state?.LastRunUtc == null || state!.LastRunUtc!.Value < now - RecentWindow)
            status = StatusIdle;
        else
            status = StatusOk;

        return new ProviderStatusDto(
            Provider: ProviderCodes.PandaScore,
            Enabled: enabled,
            Status: status,
            LastRunUtc: AsUtc(state?.LastRunUtc),
            Calls24h: null,
            Failures24h: null,
            LastError: lastError,
            QuotaRemaining: _providerClient.RateLimitRemaining);
    }

    private static DateTime? AsUtc(DateTime? value) =>
        value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
}
