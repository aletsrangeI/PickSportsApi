using Interface.Providers;

namespace UseCases.Esports;

/// <summary>
/// Traduce los estados de partido de PandaScore al estado interno de PickSports.
/// </summary>
public class ProviderStatusMapper : IProviderStatusMapper
{
    /// <inheritdoc />
    public string ToStatusState(string providerStatus)
    {
        if (string.IsNullOrWhiteSpace(providerStatus))
            return "pre";

        return providerStatus.Trim().ToLowerInvariant() switch
        {
            "not_started" => "pre",
            "running" => "in",
            "finished" => "post",
            "postponed" => "postponed",
            "canceled" => "postponed",
            _ => "pre"
        };
    }
}
