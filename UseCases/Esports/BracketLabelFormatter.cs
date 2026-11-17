using System.Text.RegularExpressions;

namespace UseCases.Esports;

/// <summary>
/// Normaliza el nombre de un partido de llave eliminatoria a una etiqueta de ronda legible en español.
/// </summary>
public static class BracketLabelFormatter
{
    private static readonly Regex RoundRegex = new(
        @"^round\s+(\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TrailingNumberRegex = new(
        @"\s+\d+$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Convierte el nombre completo del partido entregado por el proveedor en la etiqueta de ronda correspondiente.
    /// </summary>
    public static string Format(string providerMatchName)
    {
        if (string.IsNullOrWhiteSpace(providerMatchName))
            return string.Empty;

        var colonIndex = providerMatchName.IndexOf(':');
        var raw = (colonIndex >= 0 ? providerMatchName[..colonIndex] : providerMatchName).Trim();
        if (raw.Length == 0)
            return string.Empty;

        // "Grand final" tiene prioridad sobre cualquier otra coincidencia parcial con "final".
        if (raw.Contains("grand final", StringComparison.OrdinalIgnoreCase))
            return "Gran final";

        string? side = null;
        var working = raw;

        if (ContainsToken(working, "upper bracket"))
        {
            side = "superior";
            working = RemoveIgnoreCase(working, "upper bracket");
        }
        else if (ContainsToken(working, "lower bracket"))
        {
            side = "inferior";
            working = RemoveIgnoreCase(working, "lower bracket");
        }

        var translatedRound = TranslateRound(working);
        var combined = side is null
            ? translatedRound
            : string.IsNullOrEmpty(translatedRound)
                ? side
                : $"{translatedRound} {side}";

        if (combined.Length == 0)
            return string.Empty;

        return char.ToUpperInvariant(combined[0]) + combined[1..];
    }

    private static string TranslateRound(string roundText)
    {
        var trimmed = roundText.Trim();
        if (trimmed.Length == 0)
            return string.Empty;

        var roundMatch = RoundRegex.Match(trimmed);
        if (roundMatch.Success)
            return $"ronda {roundMatch.Groups[1].Value}";

        var withoutTrailingNumber = TrailingNumberRegex.Replace(trimmed, string.Empty).Trim();
        return withoutTrailingNumber.ToLowerInvariant() switch
        {
            "quarterfinal" => "cuartos de final",
            "semifinal" => "semifinal",
            "final" => "final",
            _ => withoutTrailingNumber
        };
    }

    private static bool ContainsToken(string source, string token) =>
        source.Contains(token, StringComparison.OrdinalIgnoreCase);

    private static string RemoveIgnoreCase(string source, string token)
    {
        var idx = source.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return source;

        return (source[..idx] + source[(idx + token.Length)..]).Trim();
    }
}
