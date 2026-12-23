namespace Domain.Cards;

/// <summary>Momento de la jornada en que se puede usar un efecto.</summary>
public enum CardPlayWindow
{
    /// <summary>Todavía no se puede usar (efectos con el partido en vivo).</summary>
    Unavailable,
    /// <summary>Antes del primer partido de la jornada.</summary>
    BeforeLock,
    /// <summary>Con la jornada cerrada, sobre partidos que no han empezado.</summary>
    AfterLock,
    /// <summary>Durante los 30 minutos posteriores al inicio del primer partido, sobre partidos que no han empezado.</summary>
    FirstHalfHour
}

/// <summary>Qué debe elegir el jugador en cada partido, además del partido mismo.</summary>
public enum CardPickMode
{
    None,
    /// <summary>Local, visitante o EMPATE.</summary>
    Outcome,
    /// <summary>Uno de los dos equipos; no admite EMPATE.</summary>
    Team
}

public sealed record CardEffectRule(
    string Key, CardPlayWindow Window, int MinMatches, int MaxMatches,
    CardPickMode PickMode = CardPickMode.None, int MaxUses = 2, int MinGap = CardEffectRules.DefaultMinGap);

/// <summary>SPEC-032, entrega 2: condiciones de uso de cada efecto de <see cref="CardCatalog"/>.</summary>
public static class CardEffectRules
{
    /// <summary>Puntos de distancia con el líder a partir de los cuales se pueden usar cartas.</summary>
    public const int DefaultMinGap = 6;
    public const int LateWindowMinutes = 30;

    public static readonly IReadOnlyList<CardEffectRule> All = new List<CardEffectRule>
    {
        new("var", CardPlayWindow.AfterLock, 1, 1, CardPickMode.Outcome),
        new("cambio", CardPlayWindow.Unavailable, 1, 1, CardPickMode.Outcome),
        new("medio", CardPlayWindow.Unavailable, 1, 1),
        new("enroque", CardPlayWindow.AfterLock, 2, 2),
        new("refuerzo", CardPlayWindow.AfterLock, 1, 3, CardPickMode.Outcome),
        new("comodin", CardPlayWindow.BeforeLock, 1, 1),
        new("empate", CardPlayWindow.BeforeLock, 1, 1),
        new("paraguas", CardPlayWindow.BeforeLock, 0, 0),
        new("doble", CardPlayWindow.BeforeLock, 1, 1),
        new("tanda", CardPlayWindow.BeforeLock, 1, 1),
        new("sorpresa", CardPlayWindow.BeforeLock, 1, 1),
        new("combo", CardPlayWindow.BeforeLock, 3, 3),
        new("cero", CardPlayWindow.BeforeLock, 1, 1),
        new("chisme", CardPlayWindow.BeforeLock, 1, 1),
        new("espia", CardPlayWindow.BeforeLock, 1, 1),
        new("stats", CardPlayWindow.BeforeLock, 1, 1),
        new("ultimo", CardPlayWindow.FirstHalfHour, 1, 20, CardPickMode.Outcome),
        new("oraculo", CardPlayWindow.BeforeLock, 3, 3),
        new("dobleop", CardPlayWindow.BeforeLock, 1, 1, CardPickMode.Outcome, MaxUses: 1),
        new("local", CardPlayWindow.BeforeLock, 1, 1),
        new("parejo", CardPlayWindow.BeforeLock, 1, 1),
        new("liguilla", CardPlayWindow.BeforeLock, 1, 1, MinGap: 12),
        new("mvp", CardPlayWindow.BeforeLock, 0, 0),
        new("remontada", CardPlayWindow.BeforeLock, 0, 0),
        new("capitan", CardPlayWindow.BeforeLock, 1, 1, CardPickMode.Team),
        new("gafete", CardPlayWindow.BeforeLock, 1, 1)
    };

    private static readonly IReadOnlyDictionary<string, CardEffectRule> ByKey = All.ToDictionary(r => r.Key);

    public static CardEffectRule Get(string effectKey) => ByKey[effectKey];
}