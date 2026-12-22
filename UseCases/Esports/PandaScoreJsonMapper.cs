using System.Globalization;
using System.Text.Json;
using DTO.Providers;

namespace UseCases.Esports;

/// <summary>
/// Mapeador tolerante de respuestas JSON de PandaScore hacia los DTOs del proveedor.
/// </summary>
public static class PandaScoreJsonMapper
{
    private static readonly DateTime DefaultUtc = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);

    /// <summary>Parsea una lista JSON de partidos de PandaScore.</summary>
    public static IReadOnlyList<ProviderMatchDto> ParseMatches(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<ProviderMatchDto>();

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return Array.Empty<ProviderMatchDto>();

        var result = new List<ProviderMatchDto>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
                continue;

            result.Add(MapMatch(el));
        }

        return result;
    }

    /// <summary>Parsea una lista JSON de torneos (etapas) de PandaScore.</summary>
    public static IReadOnlyList<ProviderTournamentDto> ParseTournaments(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<ProviderTournamentDto>();

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return Array.Empty<ProviderTournamentDto>();

        var result = new List<ProviderTournamentDto>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
                continue;

            result.Add(new ProviderTournamentDto(
                Id: GetInt64(el, "id"),
                Name: GetString(el, "name"),
                SerieId: GetInt64(el, "serie_id"),
                HasBracket: GetBool(el, "has_bracket"),
                BeginAtUtc: GetNullableUtcDateTime(el, "begin_at"),
                EndAtUtc: GetNullableUtcDateTime(el, "end_at")));
        }

        return result;
    }

    /// <summary>Parsea una lista JSON de posiciones (standings) de un torneo de PandaScore.</summary>
    public static IReadOnlyList<ProviderStandingDto> ParseStandings(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<ProviderStandingDto>();

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return Array.Empty<ProviderStandingDto>();

        var result = new List<ProviderStandingDto>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
                continue;

            long teamId = 0;
            var acronym = string.Empty;
            if (el.TryGetProperty("team", out var teamEl) && teamEl.ValueKind == JsonValueKind.Object)
            {
                teamId = GetInt64(teamEl, "id");
                acronym = GetString(teamEl, "acronym");
            }

            result.Add(new ProviderStandingDto(
                Rank: GetInt32(el, "rank"),
                TeamId: teamId,
                Acronym: acronym,
                Wins: GetInt32(el, "wins"),
                Losses: GetInt32(el, "losses")));
        }

        return result;
    }

    /// <summary>Parsea una lista JSON de series (temporadas) de PandaScore.</summary>
    public static IReadOnlyList<ProviderSerieDto> ParseSeries(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<ProviderSerieDto>();

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return Array.Empty<ProviderSerieDto>();

        var result = new List<ProviderSerieDto>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
                continue;

            result.Add(new ProviderSerieDto(
                Id: GetInt64(el, "id"),
                LeagueId: GetInt64(el, "league_id"),
                FullName: GetString(el, "full_name"),
                Year: GetNullableInt32(el, "year"),
                Season: GetNullableString(el, "season"),
                BeginAtUtc: GetNullableUtcDateTime(el, "begin_at"),
                EndAtUtc: GetNullableUtcDateTime(el, "end_at")));
        }

        return result;
    }

    private static ProviderMatchDto MapMatch(JsonElement el)
    {
        return new ProviderMatchDto(
            Id: GetInt64(el, "id"),
            Name: GetString(el, "name"),
            ScheduledAtUtc: GetNullableUtcDateTime(el, "scheduled_at"),
            Status: GetString(el, "status"),
            NumberOfGames: GetInt32(el, "number_of_games"),
            TournamentId: GetInt64(el, "tournament_id"),
            SerieId: GetInt64(el, "serie_id"),
            LeagueId: GetInt64(el, "league_id"),
            Opponents: ParseOpponents(el),
            Results: ParseResults(el),
            WinnerTeamId: GetNullableInt64(el, "winner_id"),
            PreviousMatches: ParsePreviousMatches(el),
            Forfeit: GetBool(el, "forfeit"),
            ModifiedAtUtc: GetNullableUtcDateTime(el, "modified_at") ?? DefaultUtc);
    }

    private static IReadOnlyList<ProviderOpponentDto> ParseOpponents(JsonElement el)
    {
        if (!el.TryGetProperty("opponents", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<ProviderOpponentDto>();

        var opponents = new List<ProviderOpponentDto>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            if (!item.TryGetProperty("opponent", out var opp) || opp.ValueKind != JsonValueKind.Object)
                continue;

            opponents.Add(new ProviderOpponentDto(
                TeamId: GetInt64(opp, "id"),
                Acronym: GetString(opp, "acronym"),
                Name: GetString(opp, "name"),
                ImageUrl: GetNullableString(opp, "image_url")));
        }

        return opponents;
    }

    private static IReadOnlyList<ProviderResultDto> ParseResults(JsonElement el)
    {
        if (!el.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<ProviderResultDto>();

        var results = new List<ProviderResultDto>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            results.Add(new ProviderResultDto(
                TeamId: GetInt64(item, "team_id"),
                Score: GetInt32(item, "score")));
        }

        return results;
    }

    private static IReadOnlyList<ProviderPrevMatchDto> ParsePreviousMatches(JsonElement el)
    {
        if (!el.TryGetProperty("previous_matches", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<ProviderPrevMatchDto>();

        var prevMatches = new List<ProviderPrevMatchDto>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            prevMatches.Add(new ProviderPrevMatchDto(
                MatchId: GetInt64(item, "match_id"),
                Type: GetString(item, "type")));
        }

        return prevMatches;
    }

    private static string GetString(JsonElement el, string name)
    {
        if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static string? GetNullableString(JsonElement el, string name)
    {
        if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString();
        return null;
    }

    private static long GetInt64(JsonElement el, string name)
    {
        if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var val))
            return val;
        return 0;
    }

    private static long? GetNullableInt64(JsonElement el, string name)
    {
        if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var val))
            return val;
        return null;
    }

    private static int GetInt32(JsonElement el, string name)
    {
        if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val))
            return val;
        return 0;
    }

    private static int? GetNullableInt32(JsonElement el, string name)
    {
        if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val))
            return val;
        return null;
    }

    private static bool GetBool(JsonElement el, string name)
    {
        if (el.TryGetProperty(name, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.True) return true;
            if (prop.ValueKind == JsonValueKind.False) return false;
        }
        return false;
    }

    private static DateTime? GetNullableUtcDateTime(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
            return null;

        var raw = prop.GetString();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            return DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Utc);

        return null;
    }
}
