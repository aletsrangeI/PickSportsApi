using Domain.Common;

namespace UseCases.Liguilla.Strategies;

/// <summary>Llave de doble eliminación de League of Legends (LEC, LCS, LCK, MSI). Toda la lógica vive en la base de grafo.</summary>
public class LolDoubleElimStrategy : LolGraphKnockoutStrategyBase
{
    public const string Code = KnockoutFormatCodes.LolDoubleElim;

    public override string FormatCode => Code;
}
