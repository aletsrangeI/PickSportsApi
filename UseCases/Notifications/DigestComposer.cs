using System.Text.Json;
using System.Text.Json.Serialization;
using Domain.Common;
using Domain.Entities;
using DTO.Notifications;

namespace UseCases.Notifications;

/// <summary>
/// SPEC-030 (spec 3.6): compone el push de resumen a partir de los items pendientes del usuario.
/// Puro y estatico: sin IUnitOfWork; los nombres de quiniela llegan por parametro. Jamas lanza
/// por DataJson invalido (cuenta como fallo en esa quiniela).
/// </summary>
public static class DigestComposer
{
    private const string ResultsTitle = "📊 Resultados de tus quinielas";
    private const string MixedTitle = "🔔 Tienes {0} novedades";
    private const string DigestTag = "DIGEST";
    private const string DigestUrlStandings = "/standings";
    private const string DigestUrlInbox = "/notifications";
    private const string DefaultQuinielaName = "tu quiniela";

    private sealed class ResultItemData
    {
        [JsonPropertyName("quinielaId")]
        public int? QuinielaId { get; set; }

        [JsonPropertyName("isHit")]
        public bool? IsHit { get; set; }
    }

    /// <summary>Clave de agrupacion: int? no sirve como TKey (CS8714); un struct lo envuelve.</summary>
    private readonly record struct QuinielaKey(int? Id);

    private sealed class QuinielaStat
    {
        public int Hits { get; set; }
        public int Total { get; set; }
    }

    /// <summary>
    /// 0 items -> null. 1 item -> titulo, mensaje y url originales del item.
    /// 2+ items todos RESULT -> aciertos por quiniela (hasta 2 nombres y "y N más"). Mezcla -> conteo por categoria.
    /// Siempre Tag = "DIGEST" y Data = { type = "digest", count = N }.
    /// </summary>
    public static PushNotificationPayload? Compose(
        IReadOnlyList<NotificationInboxItem> pending,
        IReadOnlyDictionary<int, string> quinielaNames)
    {
        if (pending.Count == 0)
        {
            return null;
        }

        if (pending.Count == 1)
        {
            var single = pending[0];
            return Build(single.Title, single.Message, single.Url, 1);
        }

        return pending.All(item => item.Category == NotificationCategories.Result)
            ? ComposeResults(pending, quinielaNames)
            : ComposeMixed(pending);
    }

    /// <summary>Resumen de resultados: "{aciertos} de {total} aciertos · {Q1} {a1}/{t1} · {Q2} {a2}/{t2} [y N más]".</summary>
    private static PushNotificationPayload ComposeResults(
        IReadOnlyList<NotificationInboxItem> pending,
        IReadOnlyDictionary<int, string> quinielaNames)
    {
        var stats = new Dictionary<QuinielaKey, QuinielaStat>();
        var hits = 0;

        foreach (var item in pending)
        {
            var (quinielaId, isHit) = ReadResultData(item);
            if (isHit)
            {
                hits++;
            }

            if (!stats.TryGetValue(new QuinielaKey(quinielaId), out var stat))
            {
                stat = new QuinielaStat();
                stats[new QuinielaKey(quinielaId)] = stat;
            }

            stat.Total++;
            if (isHit)
            {
                stat.Hits++;
            }
        }

        // Mas items primero; empate por nombre (id como desempate final para ser determinista).
        var ordered = stats
            .Select(pair => new
            {
                Id = pair.Key.Id,
                Name = ResolveName(pair.Key.Id, quinielaNames),
                pair.Value.Hits,
                pair.Value.Total
            })
            .OrderByDescending(q => q.Total)
            .ThenBy(q => q.Name, StringComparer.InvariantCulture)
            .ThenBy(q => q.Id ?? int.MaxValue)
            .ToList();

        var message = $"{hits} de {pending.Count} aciertos · {string.Join(" · ", ordered.Take(2).Select(q => $"{q.Name} {q.Hits}/{q.Total}"))}";
        if (ordered.Count > 2)
        {
            message += $" y {ordered.Count - 2} más";
        }

        return Build(ResultsTitle, message, DigestUrlStandings, pending.Count);
    }

    /// <summary>Resumen mixto: "🔔 Tienes {N} novedades" + conteo por categoria en el orden en que aparecen.</summary>
    private static PushNotificationPayload ComposeMixed(IReadOnlyList<NotificationInboxItem> pending)
    {
        var counts = new Dictionary<string, int>();
        foreach (var item in pending)
        {
            counts[item.Category] = counts.TryGetValue(item.Category, out var current) ? current + 1 : 1;
        }

        var message = string.Join(", ", counts.Select(pair => DescribeCategory(pair.Key, pair.Value)));

        return Build(string.Format(MixedTitle, pending.Count), message, DigestUrlInbox, pending.Count);
    }

    /// <summary>Conteo en espanol de una categoria; singular si es 1.</summary>
    private static string DescribeCategory(string category, int count)
    {
        var plural = count != 1;
        return category switch
        {
            NotificationCategories.Result => plural ? $"{count} resultados" : $"{count} resultado",
            NotificationCategories.WeekOpen => plural ? $"{count} jornadas" : $"{count} jornada",
            NotificationCategories.Standings => plural ? $"{count} jornadas" : $"{count} jornada",
            NotificationCategories.Roundup => plural ? $"{count} carteleras" : $"{count} cartelera",
            NotificationCategories.Deadline => plural ? $"{count} avisos urgentes" : $"{count} aviso urgente",
            NotificationCategories.Social => plural ? $"{count} novedades sociales" : $"{count} novedad social",
            _ => plural ? $"{count} novedades" : $"{count} novedad"
        };
    }

    /// <summary>Lee {"quinielaId":..,"isHit":true|false}. DataJson nulo o invalido cuenta como fallo y NO lanza.</summary>
    private static (int? QuinielaId, bool IsHit) ReadResultData(NotificationInboxItem item)
    {
        ResultItemData? data = null;
        if (!string.IsNullOrWhiteSpace(item.DataJson))
        {
            try
            {
                data = JsonSerializer.Deserialize<ResultItemData>(item.DataJson);
            }
            catch (JsonException)
            {
                // DataJson invalido: fallo en la quiniela del item.
            }
        }

        return (data?.QuinielaId ?? item.QuinielaId, data?.IsHit ?? false);
    }

    private static string ResolveName(int? quinielaId, IReadOnlyDictionary<int, string> quinielaNames) =>
        quinielaId.HasValue && quinielaNames.TryGetValue(quinielaId.Value, out var name)
            ? name
            : DefaultQuinielaName;

    private static PushNotificationPayload Build(string title, string message, string? url, int count) =>
        new(title, message, url)
        {
            Data = new { type = "digest", count },
            Tag = DigestTag
        };
}
