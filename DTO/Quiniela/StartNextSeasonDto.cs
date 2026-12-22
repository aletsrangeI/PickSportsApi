namespace DTO.Quiniela;

public class StartNextSeasonDto
{
    /// <summary>Nombre de la quiniela de la nueva temporada. Si viene vacío se conserva el nombre actual.</summary>
    public string? Name { get; set; }

    /// <summary>SPEC-033: activa trofeos y duelos en la nueva quiniela. Null hereda el valor de la actual.</summary>
    public bool? GamificationEnabled { get; set; }
}
