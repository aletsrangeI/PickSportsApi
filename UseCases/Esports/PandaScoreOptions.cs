namespace UseCases.Esports;

/// <summary>
/// Opciones de configuración para el cliente HTTP de PandaScore.
/// </summary>
public class PandaScoreOptions
{
    /// <summary>Nombre de la sección de configuración en appsettings / variables de entorno.</summary>
    public const string SectionName = "PandaScore";

    /// <summary>URL base de la API de PandaScore.</summary>
    public string BaseUrl { get; set; } = "https://api.pandascore.co";

    /// <summary>Token Bearer de autenticación para PandaScore.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>Indica si la integración con PandaScore está habilitada.</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>Cantidad de elementos por página en solicitudes paginadas.</summary>
    public int PerPage { get; set; } = 100;

    /// <summary>
    /// Días hacia atrás que el descubrimiento diario acepta para series ya terminadas. Sirve para cargar
    /// una serie pasada a mano (validación o recuperación de datos) sin tocar el código.
    /// </summary>
    public int DiscoveryLookbackDays { get; set; } = 3;

    /// <summary>
    /// Días hacia adelante que el descubrimiento diario acepta para series aún no empezadas. En temporada
    /// baja ampliarlo permite que la próxima serie entre en la ventana.
    /// </summary>
    public int DiscoveryLookaheadDays { get; set; } = 60;
}
