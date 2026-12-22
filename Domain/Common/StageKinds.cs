namespace Domain.Common;

/// <summary>
/// Códigos canónicos de tipo de etapa de competición para proveedores externos.
/// </summary>
public static class StageKinds
{
    /// <summary>Fase de todos contra todos (liga regular).</summary>
    public const string RoundRobin = "ROUND_ROBIN";

    /// <summary>Fase de grupos.</summary>
    public const string Groups = "GROUPS";

    /// <summary>Fase en formato suizo.</summary>
    public const string Swiss = "SWISS";

    /// <summary>Eliminación directa simple.</summary>
    public const string SingleElim = "SINGLE_ELIM";

    /// <summary>Llave de doble eliminación.</summary>
    public const string DoubleElim = "DOUBLE_ELIM";

    /// <summary>Fase previa de clasificación (Play-In).</summary>
    public const string PlayIn = "PLAY_IN";

    /// <summary>
    /// Verdadera para las etapas de eliminación directa (<see cref="PlayIn"/>, <see cref="SingleElim"/> y <see cref="DoubleElim"/>).
    /// </summary>
    public static bool IsKnockout(string? kind) =>
        string.Equals(kind, PlayIn, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(kind, SingleElim, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(kind, DoubleElim, StringComparison.OrdinalIgnoreCase);
}
