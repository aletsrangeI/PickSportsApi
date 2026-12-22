using System.Text.RegularExpressions;
using Domain.Common;
using DTO.Providers;
using Interface.Providers;

namespace UseCases.Esports;

/// <summary>
/// Agrupa los partidos de una etapa de League of Legends en jornadas planificadas según su formato.
/// </summary>
public class LolWeekBuilder : ILolWeekBuilder
{
    private static readonly Regex SwissRoundRegex = new(
        @"^\s*Round\s+(\d+)\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <inheritdoc />
    public IReadOnlyList<WeekPlan> Build(
        string kind,
        IReadOnlyList<ProviderMatchDto> matches,
        IReadOnlyList<ProviderMatchDto>? bracket)
    {
        if (matches is null || matches.Count == 0)
            return Array.Empty<WeekPlan>();

        return kind switch
        {
            StageKinds.RoundRobin or StageKinds.Groups => BuildByDateGap(matches),
            StageKinds.Swiss => BuildSwiss(matches),
            StageKinds.PlayIn or StageKinds.SingleElim or StageKinds.DoubleElim => BuildBracketWeeks(matches, bracket),
            _ => Array.Empty<WeekPlan>()
        };
    }

    private static IReadOnlyList<WeekPlan> BuildByDateGap(IReadOnlyList<ProviderMatchDto> matches)
    {
        var scheduled = matches
            .Where(m => m.ScheduledAtUtc.HasValue)
            .OrderBy(m => m.ScheduledAtUtc!.Value)
            .ThenBy(m => m.Id)
            .ToList();

        if (scheduled.Count == 0)
            return Array.Empty<WeekPlan>();

        var result = new List<WeekPlan>();
        var currentGroup = new List<ProviderMatchDto> { scheduled[0] };
        var previousDate = ToUtcCalendarDate(scheduled[0].ScheduledAtUtc!.Value);

        for (var i = 1; i < scheduled.Count; i++)
        {
            var match = scheduled[i];
            var currentDate = ToUtcCalendarDate(match.ScheduledAtUtc!.Value);

            if ((currentDate - previousDate).Days >= 3)
            {
                if (CreateWeekPlan(result.Count + 1, $"Semana {result.Count + 1}", currentGroup) is { } plan)
                    result.Add(plan);

                currentGroup = new List<ProviderMatchDto>();
            }

            currentGroup.Add(match);
            previousDate = currentDate;
        }

        if (CreateWeekPlan(result.Count + 1, $"Semana {result.Count + 1}", currentGroup) is { } lastPlan)
            result.Add(lastPlan);
        return result;
    }

    private static IReadOnlyList<WeekPlan> BuildSwiss(IReadOnlyList<ProviderMatchDto> matches)
    {
        var grouped = new SortedDictionary<int, List<ProviderMatchDto>>();
        var otherMatches = new List<ProviderMatchDto>();

        foreach (var match in matches)
        {
            if (!string.IsNullOrWhiteSpace(match.Name))
            {
                var regexMatch = SwissRoundRegex.Match(match.Name);
                if (regexMatch.Success)
                {
                    var roundNumber = int.Parse(regexMatch.Groups[1].Value);
                    if (!grouped.TryGetValue(roundNumber, out var list))
                    {
                        list = new List<ProviderMatchDto>();
                        grouped[roundNumber] = list;
                    }

                    list.Add(match);
                    continue;
                }
            }

            if (match.Opponents is { Count: 2 } && match.ScheduledAtUtc.HasValue)
            {
                otherMatches.Add(match);
            }
        }

        var result = new List<WeekPlan>(grouped.Count + (otherMatches.Count > 0 ? 1 : 0));
        foreach (var (roundNumber, groupMatches) in grouped)
        {
            var ordered = OrderChronologically(groupMatches);
            if (CreateWeekPlan(roundNumber, $"Ronda {roundNumber} (suizo)", ordered) is { } plan)
                result.Add(plan);
        }

        if (otherMatches.Count > 0)
        {
            var nextOrder = grouped.Count > 0 ? grouped.Keys.Max() + 1 : 1;
            var orderedOthers = OrderChronologically(otherMatches);
            if (CreateWeekPlan(nextOrder, "Otros (suizo)", orderedOthers) is { } otherPlan)
                result.Add(otherPlan);
        }

        return result;
    }

    private static IReadOnlyList<WeekPlan> BuildBracketWeeks(
        IReadOnlyList<ProviderMatchDto> matches,
        IReadOnlyList<ProviderMatchDto>? bracket)
    {
        Dictionary<long, string>? bracketNamesById = null;
        if (bracket is not null && bracket.Count > 0)
        {
            bracketNamesById = new Dictionary<long, string>(bracket.Count);
            foreach (var b in bracket)
                bracketNamesById.TryAdd(b.Id, b.Name);
        }

        var grouped = new Dictionary<string, List<ProviderMatchDto>>(StringComparer.Ordinal);

        foreach (var match in matches)
        {
            if (match.Opponents is null || match.Opponents.Count != 2)
                continue;
            if (!match.ScheduledAtUtc.HasValue)
                continue;

            var effectiveName = ResolveMatchName(match, bracketNamesById);
            var label = BracketLabelFormatter.Format(effectiveName);
            if (string.IsNullOrWhiteSpace(label))
                continue;

            if (!grouped.TryGetValue(label, out var list))
            {
                list = new List<ProviderMatchDto>();
                grouped[label] = list;
            }

            list.Add(match);
        }

        var orderedGroups = grouped
            .Select(kvp => (Label: kvp.Key, Matches: OrderChronologically(kvp.Value)))
            .OrderBy(g => g.Matches[0].ScheduledAtUtc ?? DateTime.MaxValue)
            .ThenBy(g => g.Matches[0].Id)
            .ToList();

        var result = new List<WeekPlan>(orderedGroups.Count);
        foreach (var (label, groupMatches) in orderedGroups)
        {
            if (CreateWeekPlan(result.Count + 1, label, groupMatches) is { } plan)
                result.Add(plan);
        }

        return result;
    }

    private static string ResolveMatchName(ProviderMatchDto match, Dictionary<long, string>? bracketNamesById)
    {
        if (bracketNamesById is not null &&
            bracketNamesById.TryGetValue(match.Id, out var bracketName) &&
            !string.IsNullOrWhiteSpace(bracketName))
        {
            if (string.IsNullOrWhiteSpace(match.Name) ||
                (!match.Name.Contains(':') && bracketName.Contains(':')))
            {
                return bracketName;
            }
        }

        return match.Name;
    }

    private static List<ProviderMatchDto> OrderChronologically(IEnumerable<ProviderMatchDto> matches) =>
        matches
            .OrderBy(m => m.ScheduledAtUtc ?? DateTime.MaxValue)
            .ThenBy(m => m.Id)
            .ToList();

    private static WeekPlan? CreateWeekPlan(int order, string label, List<ProviderMatchDto> orderedMatches)
    {
        DateTime? minUtc = null;
        DateTime? maxUtc = null;
        var matchIds = new List<long>(orderedMatches.Count);

        foreach (var match in orderedMatches)
        {
            matchIds.Add(match.Id);
            if (match.ScheduledAtUtc.HasValue)
            {
                var dt = match.ScheduledAtUtc.Value;
                if (!minUtc.HasValue || dt < minUtc.Value) minUtc = dt;
                if (!maxUtc.HasValue || dt > maxUtc.Value) maxUtc = dt;
            }
        }

        if (!minUtc.HasValue || !maxUtc.HasValue)
            return null;

        return new WeekPlan(
            Order: order,
            Label: label,
            StartUtc: minUtc.Value,
            EndUtc: maxUtc.Value,
            MatchIds: matchIds);
    }

    private static DateTime ToUtcCalendarDate(DateTime dt) =>
        (dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt).Date;
}
