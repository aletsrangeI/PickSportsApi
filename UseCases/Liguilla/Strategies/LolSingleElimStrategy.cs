using Domain.Common;

namespace UseCases.Liguilla.Strategies;

/// <summary>Llave de eliminación simple de League of Legends (Worlds). Toda la lógica vive en la base de grafo.</summary>
public class LolSingleElimStrategy : LolGraphKnockoutStrategyBase
{
    public const string Code = KnockoutFormatCodes.LolSingleElim;

    public override string FormatCode => Code;
}
