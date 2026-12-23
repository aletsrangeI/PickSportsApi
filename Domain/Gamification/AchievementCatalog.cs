namespace Domain.Gamification;

/// <summary>Familia de trofeos por niveles (SPEC-025).</summary>
/// <param name="Metric">Que cuenta la familia, en texto para el usuario.</param>
/// <param name="Unit">Unidad para la barra de progreso ("7 de 10 sorpresas").</param>
public record AchievementFamily(string Key, string Name, string Metric, string Unit);

public record AchievementDefinition(
    string Code,
    string Name,
    string Description,
    string Tier,          // BRONZE | SILVER | GOLD | PLATINUM
    int Gamerscore,
    string? TitleName,    // titulo equipable que otorga (solo Oro/Platino)
    string? Family,       // null en los trofeos unicos
    int? Target);         // valor de la familia que otorga el nivel; null en los trofeos unicos

/// <summary>SPEC-025: catalogo de trofeos por niveles (definido en codigo) y niveles de Cazador.</summary>
public static class AchievementCatalog
{
    public const string Bronze = "BRONZE";
    public const string Silver = "SILVER";
    public const string Gold = "GOLD";
    public const string Platinum = "PLATINUM";

    // Familias por niveles.
    public const string RachaDeFuego = "RACHA_DE_FUEGO";
    public const string CazadorDeSorpresas = "CAZADOR_DE_SORPRESAS";
    public const string Punteria = "PUNTERIA";
    public const string SoloYoLoVi = "SOLO_YO_LO_VI";
    public const string ReyDeLaJornada = "REY_DE_LA_JORNADA";
    public const string EnElPodio = "EN_EL_PODIO";
    public const string JornadaGrande = "JORNADA_GRANDE";
    public const string Constancia = "CONSTANCIA";

    // Trofeos unicos (Platino).
    public const string CampeonDeQuiniela = "CAMPEON_DE_QUINIELA";
    public const string CampeonDeDuelos = "CAMPEON_DE_DUELOS";
    public const string Coleccionista = "COLECCIONISTA";

    public static readonly IReadOnlyList<AchievementFamily> Families = new List<AchievementFamily>
    {
        new(RachaDeFuego, "Racha de Fuego", "Mejor racha de aciertos seguidos en una jornada", "aciertos seguidos"),
        new(CazadorDeSorpresas, "Cazador de Sorpresas", "Aciertos en partidos sorpresa", "sorpresas"),
        new(Punteria, "Puntería", "Aciertos en la temporada", "aciertos"),
        new(SoloYoLoVi, "Solo Yo Lo Vi", "Partidos que nadie más acertó", "partidos"),
        new(ReyDeLaJornada, "Rey de la Jornada", "Veces MVP de la jornada", "MVP"),
        new(EnElPodio, "En el Podio", "Jornadas en el Top 3", "jornadas"),
        new(JornadaGrande, "Jornada Grande", "Más aciertos en una sola jornada", "aciertos"),
        new(Constancia, "Constancia", "Jornadas completas pronosticadas a mano", "jornadas"),
    };

    public static readonly IReadOnlyList<AchievementDefinition> All = new List<AchievementDefinition>
    {
        Level(RachaDeFuego, Bronze, 5, "Acierta 5 partidos seguidos en una jornada.", null),
        Level(RachaDeFuego, Silver, 6, "Acierta 6 partidos seguidos en una jornada.", null),
        Level(RachaDeFuego, Gold, 7, "Acierta 7 partidos seguidos en una jornada.", "En Llamas"),
        Level(RachaDeFuego, Platinum, 8, "Acierta 8 partidos seguidos en una jornada.", "Imparable"),
        Level(CazadorDeSorpresas, Bronze, 4, "Acierta 4 partidos sorpresa en la temporada.", null),
        Level(CazadorDeSorpresas, Silver, 7, "Acierta 7 partidos sorpresa en la temporada.", null),
        Level(CazadorDeSorpresas, Gold, 10, "Acierta 10 partidos sorpresa en la temporada.", "Olfato Fino"),
        Level(CazadorDeSorpresas, Platinum, 13, "Acierta 13 partidos sorpresa en la temporada.", "Profeta"),
        Level(Punteria, Bronze, 55, "Suma 55 aciertos en la temporada.", null),
        Level(Punteria, Silver, 65, "Suma 65 aciertos en la temporada.", null),
        Level(Punteria, Gold, 75, "Suma 75 aciertos en la temporada.", "Francotirador"),
        Level(Punteria, Platinum, 80, "Suma 80 aciertos en la temporada.", "Ojo Clínico"),
        Level(SoloYoLoVi, Bronze, 1, "Sé el único que acierta un partido (con 4 o más miembros).", null),
        Level(SoloYoLoVi, Silver, 3, "Sé el único que acierta un partido 3 veces (con 4 o más miembros).", null),
        Level(SoloYoLoVi, Gold, 5, "Sé el único que acierta un partido 5 veces (con 4 o más miembros).", "Ojo de Halcón"),
        Level(SoloYoLoVi, Platinum, 7, "Sé el único que acierta un partido 7 veces (con 4 o más miembros).", "Visionario"),
        Level(ReyDeLaJornada, Bronze, 1, "Sé MVP de una jornada (con 4 o más miembros).", null),
        Level(ReyDeLaJornada, Silver, 3, "Sé MVP de la jornada 3 veces (con 4 o más miembros).", null),
        Level(ReyDeLaJornada, Gold, 5, "Sé MVP de la jornada 5 veces (con 4 o más miembros).", "Pentacampeón"),
        Level(ReyDeLaJornada, Platinum, 6, "Sé MVP de la jornada 6 veces (con 4 o más miembros).", "Dueño de la Jornada"),
        Level(EnElPodio, Bronze, 5, "Termina 5 jornadas en el Top 3 (con 4 o más miembros).", null),
        Level(EnElPodio, Silver, 8, "Termina 8 jornadas en el Top 3 (con 4 o más miembros).", null),
        Level(EnElPodio, Gold, 11, "Termina 11 jornadas en el Top 3 (con 4 o más miembros).", "Habitual del Podio"),
        Level(EnElPodio, Platinum, 13, "Termina 13 jornadas en el Top 3 (con 4 o más miembros).", "Intocable"),
        Level(JornadaGrande, Bronze, 6, "Acierta 6 partidos en una sola jornada.", null),
        Level(JornadaGrande, Silver, 7, "Acierta 7 partidos en una sola jornada.", null),
        Level(JornadaGrande, Gold, 8, "Acierta 8 partidos en una sola jornada.", "Casi Perfecto"),
        Level(JornadaGrande, Platinum, 9, "Acierta todos los partidos de una jornada (mínimo 9).", "Jornada Perfecta"),
        Level(Constancia, Bronze, 5, "Pronostica a mano 5 jornadas completas.", null),
        Level(Constancia, Silver, 10, "Pronostica a mano 10 jornadas completas.", null),
        Level(Constancia, Gold, 17, "Pronostica a mano 17 jornadas completas.", "De Hierro"),
        new(CampeonDeQuiniela, "Campeón de la Quiniela", "Termina la temporada en el primer lugar de la Tabla General.", Platinum, 200, "Campeón", null, null),
        new(CampeonDeDuelos, "Campeón de Duelos", "Gana la temporada de duelos.", Platinum, 200, "Rey de los Duelos", null, null),
        new(Coleccionista, "Coleccionista", "Reúne todos los trofeos de Bronce y de Plata de la temporada.", Platinum, 150, "Coleccionista", null, null),
    };

    /// <summary>Codigo del nivel de una familia, p. ej. RACHA_DE_FUEGO_SILVER.</summary>
    public static string LevelCode(string familyKey, string tier) => $"{familyKey}_{tier}";

    public static AchievementDefinition? Find(string code) =>
        All.FirstOrDefault(a => string.Equals(a.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>Niveles de la familia, del mas facil al mas dificil.</summary>
    public static IReadOnlyList<AchievementDefinition> LevelsOf(string familyKey) =>
        All.Where(a => a.Family == familyKey).OrderBy(a => a.Target).ToList();

    /// <summary>Lo que exige COLECCIONISTA: todos los niveles de Bronce y de Plata.</summary>
    public static IReadOnlyList<AchievementDefinition> CollectorRequirements =>
        All.Where(a => a.Tier == Bronze || a.Tier == Silver).ToList();

    private static AchievementDefinition Level(string familyKey, string tier, int target, string description, string? title) =>
        new(LevelCode(familyKey, tier), Families.First(f => f.Key == familyKey).Name, description, tier, GamerscoreFor(tier), title, familyKey, target);

    private static int GamerscoreFor(string tier) => tier switch
    {
        Bronze => 10,
        Silver => 25,
        Gold => 60,
        _ => 150
    };

    private static readonly (int MinGamerscore, string Name)[] Levels =
    {
        (0, "Novato"), (50, "Aprendiz"), (150, "Cazador"),
        (300, "Cazador Experto"), (600, "Maestro Cazador"), (1000, "Leyenda"),
    };

    public static string LevelFor(int gamerscore) =>
        Levels.Last(l => gamerscore >= l.MinGamerscore).Name;

    /// <summary>Gamerscore que falta para el siguiente nivel, o null si ya es el maximo.</summary>
    public static int? NextLevelAt(int gamerscore) =>
        Levels.Where(l => l.MinGamerscore > gamerscore).Select(l => (int?)l.MinGamerscore).FirstOrDefault();
}
