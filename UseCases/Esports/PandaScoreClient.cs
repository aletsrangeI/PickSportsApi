using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using DTO.Providers;
using Interface.Providers;
using Microsoft.Extensions.Options;

namespace UseCases.Esports;

/// <summary>
/// Cliente HTTP para consumir la API de PandaScore con paginación, control de cuota y reintentos.
/// </summary>
public class PandaScoreClient : IEsportsProviderClient
{
    private const int MaxPages = 20;
    private const int MaxRetryAfterSeconds = 30;
    private const int Max5xxRetries = 2;

    private readonly HttpClient _httpClient;
    private readonly PandaScoreOptions _options;
    private int _requestsUsed;

    // Se comparte entre instancias porque AddHttpClient registra PandaScoreClient como transitorio:
    // el worker que sincroniza y el controlador que consulta el estado usan instancias distintas.
    private static int _rateLimitRemaining = -1;

    public PandaScoreClient(HttpClient httpClient, IOptions<PandaScoreOptions> options)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
    }

    /// <inheritdoc />
    public int RequestsUsed => Volatile.Read(ref _requestsUsed);

    /// <inheritdoc />
    public int? RateLimitRemaining
    {
        get
        {
            var value = Volatile.Read(ref _rateLimitRemaining);
            return value >= 0 ? value : (int?)null;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ProviderMatchDto>> GetModifiedMatchesAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken ct = default)
    {
        EnsureEnabledAndConfigured();
        var path = $"/lol/matches?range[modified_at]={FormatUtc(sinceUtc)},{FormatUtc(untilUtc)}&sort=modified_at";
        return FetchPaginatedAsync(path, PandaScoreJsonMapper.ParseMatches, MaxPages, ct);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ProviderTournamentDto>> GetSerieTournamentsAsync(
        long serieId,
        CancellationToken ct = default)
    {
        EnsureEnabledAndConfigured();
        var path = $"/series/{serieId}/tournaments?sort=begin_at";
        return FetchPaginatedAsync(path, PandaScoreJsonMapper.ParseTournaments, MaxPages, ct);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ProviderMatchDto>> GetBracketAsync(
        long tournamentId,
        CancellationToken ct = default)
    {
        EnsureEnabledAndConfigured();
        var path = $"/tournaments/{tournamentId}/brackets";
        return FetchPaginatedAsync(path, PandaScoreJsonMapper.ParseMatches, MaxPages, ct);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ProviderStandingDto>> GetStandingsAsync(
        long tournamentId,
        CancellationToken ct = default)
    {
        EnsureEnabledAndConfigured();
        var path = $"/tournaments/{tournamentId}/standings";
        return FetchPaginatedAsync(path, PandaScoreJsonMapper.ParseStandings, MaxPages, ct);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ProviderSerieDto>> GetLeagueSeriesAsync(
        long leagueId,
        CancellationToken ct = default)
    {
        EnsureEnabledAndConfigured();
        var path = $"/leagues/{leagueId}/series?sort=-begin_at";
        return FetchPaginatedAsync(path, PandaScoreJsonMapper.ParseSeries, maxPages: 1, ct);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ProviderMatchDto>> GetTournamentMatchesAsync(
        long tournamentId,
        CancellationToken ct = default)
    {
        EnsureEnabledAndConfigured();
        var path = $"/tournaments/{tournamentId}/matches?sort=scheduled_at";
        return FetchPaginatedAsync(path, PandaScoreJsonMapper.ParseMatches, MaxPages, ct);
    }

    private void EnsureEnabledAndConfigured()
    {
        if (!_options.Enabled || string.IsNullOrWhiteSpace(_options.Token))
        {
            throw new InvalidOperationException("PandaScore no está habilitado o no tiene token");
        }
    }

    private async Task<IReadOnlyList<T>> FetchPaginatedAsync<T>(
        string basePath,
        Func<string, IReadOnlyList<T>> parser,
        int maxPages,
        CancellationToken ct)
    {
        var perPage = _options.PerPage > 0 ? _options.PerPage : 100;
        var allItems = new List<T>();

        for (var page = 1; page <= maxPages; page++)
        {
            ct.ThrowIfCancellationRequested();

            var separator = basePath.Contains('?') ? "&" : "?";
            var pagedPath = $"{basePath}{separator}per_page={perPage}&page={page}";
            var json = await SendGetWithRetryAsync(pagedPath, ct);
            var pageItems = parser(json);

            allItems.AddRange(pageItems);

            if (pageItems.Count < perPage)
                break;
        }

        return allItems;
    }

    private async Task<string> SendGetWithRetryAsync(string relativePathAndQuery, CancellationToken ct)
    {
        var requestUri = BuildRequestUri(relativePathAndQuery);
        var retried429 = false;
        var retries5xx = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.Token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            Interlocked.Increment(ref _requestsUsed);
            using var response = await _httpClient.SendAsync(request, ct);
            UpdateRateLimitRemaining(response);

            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadAsStringAsync(ct);
            }

            var statusCode = (int)response.StatusCode;

            if (response.StatusCode == HttpStatusCode.TooManyRequests && !retried429)
            {
                retried429 = true;
                var delay = GetRetryAfterDelay(response);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, ct);
                continue;
            }

            if (statusCode >= 500 && statusCode <= 599 && retries5xx < Max5xxRetries)
            {
                var delay = retries5xx == 0 ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(3);
                retries5xx++;
                await Task.Delay(delay, ct);
                continue;
            }

            throw new HttpRequestException(
                $"Error HTTP {statusCode} al consultar PandaScore en '{relativePathAndQuery}'.",
                null,
                response.StatusCode);
        }
    }

    private Uri BuildRequestUri(string relativePathAndQuery)
    {
        if (_httpClient.BaseAddress != null)
        {
            return new Uri(_httpClient.BaseAddress, relativePathAndQuery.TrimStart('/'));
        }

        var baseUrl = string.IsNullOrWhiteSpace(_options.BaseUrl)
            ? "https://api.pandascore.co"
            : _options.BaseUrl.TrimEnd('/');

        return new Uri($"{baseUrl}{relativePathAndQuery}");
    }

    private static void UpdateRateLimitRemaining(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("X-Rate-Limit-Remaining", out var values))
            return;

        var raw = values.FirstOrDefault();
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var remaining) && remaining >= 0)
        {
            Interlocked.Exchange(ref _rateLimitRemaining, remaining);
        }
    }

    private static TimeSpan GetRetryAfterDelay(HttpResponseMessage response)
    {
        TimeSpan? delay = null;

        if (response.Headers.RetryAfter != null)
        {
            if (response.Headers.RetryAfter.Delta.HasValue)
            {
                delay = response.Headers.RetryAfter.Delta.Value;
            }
            else if (response.Headers.RetryAfter.Date.HasValue)
            {
                delay = response.Headers.RetryAfter.Date.Value - DateTimeOffset.UtcNow;
            }
        }
        else if (response.Headers.TryGetValues("Retry-After", out var rawValues) &&
                 double.TryParse(rawValues.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            delay = TimeSpan.FromSeconds(seconds);
        }

        if (!delay.HasValue)
            return TimeSpan.FromSeconds(1);

        if (delay.Value < TimeSpan.Zero)
            return TimeSpan.Zero;

        var max = TimeSpan.FromSeconds(MaxRetryAfterSeconds);
        return delay.Value > max ? max : delay.Value;
    }

    private static string FormatUtc(DateTime dt)
    {
        var utc = dt.Kind == DateTimeKind.Local
            ? dt.ToUniversalTime()
            : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        return utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    }
}
