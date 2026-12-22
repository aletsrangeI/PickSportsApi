namespace Domain.Common;

/// <summary>Códigos de formato de eliminatoria (League.KnockoutFormatCode). Única fuente de verdad: no repetir los literales.</summary>
public static class KnockoutFormatCodes
{
    public const string FmfLiguilla = "FMF_LIGUILLA";
    public const string NhlBestOf7 = "NHL_BEST_OF_7";
    public const string NflReseededSingleGame = "NFL_RESEEDED_SINGLE_GAME";
    public const string UefaTwoLeg = "UEFA_TWO_LEG";
    /// <summary>SPEC-028 Fase 2: llave de League of Legends con grafo (doble eliminacion: LEC, LCS, LCK, MSI).</summary>
    public const string LolDoubleElim = "LOL_DOUBLE_ELIM";
    /// <summary>SPEC-028 Fase 2: llave de League of Legends con grafo (eliminacion simple: Worlds).</summary>
    public const string LolSingleElim = "LOL_SINGLE_ELIM";
}
