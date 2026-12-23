using Domain.Entities;
using Domain.Enums;

namespace UseCases.Quinielas;

/// <summary>SPEC-036 R1-R3: ventana para eliminar integrantes. Función pura.</summary>
public static class MemberRemovalWindow
{
    /// <param name="weeks">Jornadas de la temporada con sus partidos (IWeekRepository.GetBySeasonAsync).</param>
    public static bool IsOpen(Quiniela quiniela, Season? season, IEnumerable<Week> weeks, DateTime nowUtc)
    {
        if (quiniela.QuinielaType == QuinielaType.CustomEvents) return false;
        if (!quiniela.IsActive || quiniela.SeasonId == null) return false;
        if (season == null || season.IsFinished) return false;

        return weeks.All(week => !HasStarted(week, nowUtc));
    }

    /// <summary>Una jornada ya arrancó si está bloqueada o calificada, o si alguno de sus partidos comenzó.</summary>
    private static bool HasStarted(Week week, DateTime nowUtc)
        => week.Status is "LOCKED" or "SCORED"
           || (week.FirstGameUtc.HasValue && week.FirstGameUtc.Value <= nowUtc)
           || week.Matches.Any(m => m.DateUtc <= nowUtc || m.StatusState is "in" or "post");
}