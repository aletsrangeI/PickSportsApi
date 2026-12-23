using System.Text.Json;

namespace Domain.Cards;

/// <summary>
/// Partido elegido al usar una carta. <paramref name="PickAbbr"/> es el resultado o equipo elegido (abreviatura o
/// "EMPATE"); null si el efecto no lo pide o, en «comodin», si aún no se elige.
/// </summary>
public sealed record CardSelection(int MatchId, string? PickAbbr = null)
{
    public static string Serialize(IEnumerable<CardSelection> items) => JsonSerializer.Serialize(items);

    public static IReadOnlyList<CardSelection> Parse(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? Array.Empty<CardSelection>()
            : JsonSerializer.Deserialize<List<CardSelection>>(json) ?? new List<CardSelection>();
}