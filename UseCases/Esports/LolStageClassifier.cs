using System.Text.RegularExpressions;
using Domain.Common;
using DTO.Providers;
using Interface.Providers;

namespace UseCases.Esports;

/// <summary>
/// Clasifica una etapa de League of Legends en el código canónico de <see cref="StageKinds"/>.
/// </summary>
public class LolStageClassifier : ILolStageClassifier
{
    private static readonly Regex SwissRoundPrefixRegex = new(
        @"^\s*Round\s+\d+\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <inheritdoc />
    public string Classify(string tournamentName, bool hasBracket, IReadOnlyList<ProviderMatchDto> matches)
    {
        var name = (tournamentName ?? string.Empty).Trim();

        if (name.Contains("play-in", StringComparison.OrdinalIgnoreCase))
            return StageKinds.PlayIn;

        if (hasBracket)
        {
            var hasLowerBracket = matches is not null && matches.Any(m =>
                !string.IsNullOrEmpty(m.Name) &&
                m.Name.Contains("lower bracket", StringComparison.OrdinalIgnoreCase));

            return hasLowerBracket ? StageKinds.DoubleElim : StageKinds.SingleElim;
        }

        if (name.Contains("group", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(name, "Group Stage", StringComparison.OrdinalIgnoreCase))
        {
            return StageKinds.Groups;
        }

        if (matches is not null && matches.Count > 0)
        {
            var swissMatchesCount = matches.Count(m =>
                !string.IsNullOrEmpty(m.Name) && SwissRoundPrefixRegex.IsMatch(m.Name));

            if (swissMatchesCount * 2 >= matches.Count)
                return StageKinds.Swiss;
        }

        return StageKinds.RoundRobin;
    }
}
