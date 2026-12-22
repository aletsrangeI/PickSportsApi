namespace DTO.Espn;

public class SeasonSummaryDto
{
    public int Id { get; set; }
    public int LeagueId { get; set; }
    public string Name { get; set; } = null!;
    public int Year { get; set; }
    public bool IsCurrent { get; set; }
    public bool IsFinished { get; set; }
    /// <summary>SPEC-033: un administrador la finalizó. IsFinished también es true si solo ya pasó por fecha o año.</summary>
    public bool IsClosed { get; set; }
    /// <summary>SPEC-033: finalizada en silencio.</summary>
    public bool FinishedSilently { get; set; }
    public string Status { get; set; } = "ACTIVE"; // ACTIVE, UPCOMING, FINISHED
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int WeeksCount { get; set; }
}
