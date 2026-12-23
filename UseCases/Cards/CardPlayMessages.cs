namespace UseCases.Cards;

/// <summary>SPEC-032, entrega 2: textos exactos de las validaciones de uso de cartas.</summary>
public static class CardPlayMessages
{
    public const string QuinielaNotFound = "La quiniela no existe.";
    public const string NotMember = "No eres miembro de esta quiniela.";
    public const string CardsOff = "Las cartas no están activadas en esta quiniela.";
    public const string Archived = "La quiniela está archivada.";
    public const string WeekNotInQuiniela = "La jornada no existe en esta quiniela.";
    public const string WeekClosed = "Esta jornada ya no admite cartas.";
    public const string NoCard = "No tienes esta carta.";
    public const string NoFreeCopies = "Ya usaste todas tus copias de esta carta.";
    public const string Unavailable = "Este efecto estará disponible próximamente.";
    public const string AlreadyUsedInWeek = "Ya usaste una carta en esta jornada.";
    public const string EffectCap = "Ya usaste este efecto el máximo de veces en esta quiniela.";
    public const string NoBaseline = "Las cartas se podrán usar cuando haya una jornada calificada.";
    public const string OnlyBeforeLock = "Esta carta se usa antes del primer partido de la jornada.";
    public const string OnlyAfterLock = "Esta carta se usa cuando ya empezó la jornada.";
    public const string OnlyFirstHalfHour = "Esta carta solo se usa en los primeros 30 minutos de la jornada.";
    public const string AutoFilledWeek = "No puedes usar cartas en una jornada que se autollenó completa.";
    public const string InvalidMatches = "Los partidos elegidos no son válidos.";
    public const string MatchStarted = "Uno de los partidos ya empezó.";
    public const string InvalidPick = "El resultado elegido no es válido para ese partido.";
    public const string PicksNotSaved = "Tus picks de esta jornada aún se están guardando. Intenta en un momento.";
    public const string ChooseDifferent = "Elige un resultado distinto al que ya tienes.";
    public const string SundayOnly = "Refuerzo de invierno solo cambia partidos del domingo.";
    public const string SameTypeSwap = "Los dos partidos tienen el mismo tipo de pick: no habría cambio.";
    public const string SaveFirst = "Primero guarda tu pick de ese partido.";
    public const string NotBestRepeat = "Ese pick no repite tu mejor resultado con ninguno de los dos equipos.";
    public const string LeaderNoPick = "El líder todavía no guarda su pick de ese partido.";
    public const string NoCardHere = "La carta no existe.";
    public const string CardUsed = "Carta usada.";
    public const string PickSaved = "Pick elegido.";

    /// <summary>«Elige 1 partido.», «Elige 2 partidos.» o «Elige de 1 a 20 partidos.».</summary>
    public static string MatchCount(int min, int max)
    {
        if (min != max) return $"Elige de {min} a {max} partidos.";
        return min == 1 ? "Elige 1 partido." : $"Elige {min} partidos.";
    }

    /// <summary>«Necesitas estar a 6 puntos o más del líder. Estás a 5.»</summary>
    public static string GapTooSmall(int minGap, int gap) =>
        $"Necesitas estar a {minGap} puntos o más del líder. Estás a {gap}.";
}
