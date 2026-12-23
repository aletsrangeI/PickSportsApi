namespace Domain.Cards;

/// <summary>Rarezas de la más común a la más difícil. El orden numérico se usa para comparar.</summary>
public enum CardRarity
{
    Common = 0,
    FullArt = 1,
    SpecialIllustration = 2,
    Mega = 3,
    Gold = 4
}

/// <summary>Efecto impreso en la carta. Sus condiciones de uso están en CardEffectRules.</summary>
public sealed record CardEffect(string Key, string Name, string Text);

/// <summary>
/// Carta del set. <paramref name="BaseNumber"/> es la carta común a la que pertenece (ella misma si es común).
/// <paramref name="Shout"/> es el grito vertical de las cartas Mega ataque.
/// </summary>
public sealed record CardDefinition(
    int Number, int BaseNumber, string Name, string EffectKey, string Flavor, CardRarity Rarity, string? Shout = null);

/// <summary>
/// SPEC-032: set LMX1 (Clausura 2027). Este archivo es la única fuente del contenido: para corregir un nombre,
/// una frase o un efecto basta editarlo aquí. Los números no deben cambiar una vez repartidos los primeros sobres.
/// </summary>
public static class CardCatalog
{
    public const string SetCode = "LMX1";
    public const string SetName = "Clausura 2027";
    public const string LeagueCode = "mex.1";
    public const int BaseTotal = 60;

    public static readonly IReadOnlyList<CardEffect> Effects = new List<CardEffect>
    {
        new("var", "VAR", "Cambia tu pick de un partido que no ha empezado."),
        new("cambio", "Cambio de último minuto", "Cambia un pick hasta el minuto 15 si el partido sigue 0-0."),
        new("medio", "Charla de medio tiempo", "En el medio tiempo, cambia un pick a EMPATE."),
        new("enroque", "Enroque", "Intercambia tus picks entre dos partidos que no han empezado."),
        new("refuerzo", "Refuerzo de invierno", "Rehaz hasta 3 picks del domingo después de ver viernes y sábado."),
        new("comodin", "Lesionado en el calentamiento", "Deja un partido sin pick y elige antes de que empiece."),
        new("empate", "Prohibido cruzazulear", "En un partido marcado, el empate también cuenta como acierto."),
        new("paraguas", "Paraguas", "Con 2 aciertos o menos en la jornada, sumas 1."),
        new("doble", "Doblete", "Marca un partido: si aciertas, vale 2."),
        new("tanda", "Volado en penales", "Marca un partido: acertar vale 2, fallar resta 1."),
        new("sorpresa", "Matagigantes", "Si aciertas un partido sorpresa marcado, vale 3."),
        new("combo", "Hat-trick", "Marca 3 partidos: si aciertas los 3, sumas 2."),
        new("cero", "Portería en cero", "Predice un 0-0: si sucede, sumas 1."),
        new("chisme", "Micrófono abierto", "Ve cuántos eligieron cada resultado de un partido, sin nombres."),
        new("espia", "Visoría", "Ve el pick del líder en un partido."),
        new("stats", "Libreta del profe", "Consulta la forma y el historial de los dos equipos."),
        new("ultimo", "Ojo de águila", "Cierra tus picks 30 minutos después que los demás."),
        new("oraculo", "Te lo dije", "La app te sugiere el pick de 3 partidos."),
        new("dobleop", "Dos camisetas", "Elige dos resultados en un mismo partido."),
        new("local", "Afición local", "Tu pick por el local también gana si hay empate."),
        new("parejo", "Ni tú ni yo", "En un partido, elige «no gana el local»."),
        new("liguilla", "Modo Liguilla", "A 12 o más del líder, elige tu partido estelar: si aciertas, vale 2."),
        new("mvp", "Figura de la jornada", "Si ganas la jornada, te llevas un sobre extra."),
        new("remontada", "La remontada", "Si mejoras tu jornada anterior por 3 aciertos, sumas 1."),
        new("capitan", "Gafete de capitán", "Elige tu equipo: si lo pusiste y gana, vale 2."),
        new("gafete", "Cábala", "Repite el pick que más te ha funcionado con un equipo: si aciertas, sumas 1.")
    };

    private static readonly List<CardDefinition> Commons = new()
    {
        Common(1, "Paco Chacón", "var", "Un día salió a pitar sin tarjetas."),
        Common(2, "Arturo Brizio", "var", "Dos Mundiales con el silbato: 1994 y 1998."),
        Common(3, "La cabina del VAR", "var", "Unos segundos de silencio y todo puede cambiar."),
        Common(4, "Víctor Guzmán", "cambio", "Final de 2016, minuto 93: Pachuca campeón en Monterrey."),
        Common(5, "Aquivaldo Mosquera", "cambio", "Al 89 de la final de 2013 encendió la noche del Azteca."),
        Common(6, "Maradona en Dorados", "medio", "Llegó en 2018 y llevó a Culiacán a dos finales seguidas."),
        Common(7, "Comerciales eternos", "medio", "Volvemos… y ya había caído el gol."),
        Common(8, "Cuauhtémoc Blanco", "enroque", "Francia 98: donde había uno, aparece el otro."),
        Common(9, "Benjamín Galindo", "enroque", "Derecha o izquierda: el Maestro pegaba igual."),
        Common(10, "Bofo Bautista", "enroque", "Con el 100 en la espalda y ninguna prisa."),
        Common(11, "Ronaldinho", "refuerzo", "En 2014 llegó a Querétaro y la Corregidora se quedó chica."),
        Common(12, "André-Pierre Gignac", "refuerzo", "Llegó a Tigres en 2015 y ya no se quiso ir."),
        Common(13, "La baja de última hora", "comodin", "La alineación ya estaba impresa."),
        Common(14, "Jarochito", "comodin", "2019: el tlacuache no venía en la alineación y jugó igual."),
        Common(15, "Cabecita Rodríguez", "empate", "Su gol cerró 23 años de espera en 2021."),
        Common(16, "Joel Huiqui", "empate", "De interino a bicampeón en 2026. El verbo, en pausa."),
        Common(17, "La noche del diluvio", "paraguas", "Azteca, final de 2013: nadie se movió de su butaca."),
        Common(18, "Don Beto", "paraguas", "¡C.U., C.U., Pumas! Primero la abuchearon; después la copiaron."),
        Common(19, "Ya, Gonzalo", "paraguas", "Todos hemos sido Gonzalo alguna vez."),
        Common(20, "José Cardozo", "doble", "29 goles en el Apertura 2002."),
        Common(21, "Hugo Sánchez", "doble", "Bicampeón con Pumas en 2004, desde la banca."),
        Common(22, "Miguel Layún", "tanda", "El último penal de la final de 2013: se resbaló y entró."),
        Common(23, "Nahuel Guzmán", "tanda", "Antes del penal, él ya empezó otro partido."),
        Common(24, "Toros Neza 1997", "sorpresa", "Cabello pintado, futbol alegre y una final."),
        Common(25, "Jared Borgetti", "combo", "Si el centro iba arriba, iba para adentro."),
        Common(26, "Cabinho", "combo", "Ocho veces campeón de goleo."),
        Common(27, "El Conejo Pérez", "cero", "Jugó en Primera hasta los 46 años."),
        Common(28, "Hernán Cristante", "cero", "En Toluca, el cero también se celebra."),
        Common(29, "Christian Martinoli", "chisme", "En 2026 juraron que narraba desde el baño."),
        Common(30, "Luis García", "chisme", "El Doctor no pide la palabra: la toma."),
        Common(31, "Raúl Orvañanos", "chisme", "«Si la mete, es gol». Ciencia exacta."),
        Common(32, "El visor", "espia", "Libreta, gorra y la butaca de hasta arriba."),
        Common(33, "El Perro Bermúdez", "espia", "«La tenía, era suya y la dejó ir»."),
        Common(34, "El utilero", "espia", "Lo sabe todo y no dice nada."),
        Common(35, "Tuca Ferretti", "stats", "Cinco títulos con Tigres y ninguna sonrisa de más."),
        Common(36, "Ricardo La Volpe", "stats", "Su salida de tres se estudió hasta en Europa."),
        Common(37, "Manuel Lapuente", "stats", "Boina, paciencia y bicampeonato con Necaxa."),
        Common(38, "Los Tiburones quietos", "ultimo", "2019: sonó el silbato y Veracruz no se movió."),
        Common(39, "Chava Iglesias", "ultimo", "El presidente de los Cuervos decide tarde, pero con estilo."),
        Common(40, "David Faitelson", "oraculo", "Lo dijo antes, durante y después."),
        Common(41, "José Ramón Fernández", "oraculo", "Décadas de opinar primero."),
        Common(42, "El compadre que sí sabe", "oraculo", "Nunca llena la quiniela, pero ya la ganó tres veces."),
        Common(43, "Jorge Campos", "dobleop", "Portero y delantero, a veces en el mismo partido."),
        Common(44, "El Volcán", "local", "Cuando ruge San Nicolás, el visitante lo siente."),
        Common(45, "La Bombonera de Toluca", "local", "El mediodía y la altura también juegan."),
        Common(46, "Estadio Azteca", "local", "Tres Mundiales: 1970, 1986 y 2026."),
        Common(47, "El pacto de caballeros", "parejo", "Nadie lo firmó y todos lo conocen."),
        Common(48, "El 4-0 de Pumas", "remontada", "2020: perdió 4-0 la ida, ganó 4-0 la vuelta y pasó."),
        Common(49, "Atlas 2021", "liguilla", "Setenta años después, campeón."),
        Common(50, "Aleco Irarragorri", "liguilla", "Cantó «Color Esperanza» entre derrotas y la afición acabó cantándola."),
        Common(51, "El festejo ante La Volpe", "mvp", "Cuauhtémoc, recostado en el césped frente a la banca del Atlas."),
        Common(52, "Alexis Vega", "mvp", "Dos títulos con Toluca en 2025."),
        Common(53, "Moisés Muñoz", "remontada", "Final de 2013: el portero subió a rematar de cabeza."),
        Common(54, "Guido Pizarro", "remontada", "Perdían 2-0 en Guadalajara; acabaron 3-2. Final de 2023."),
        Common(55, "Rafael Márquez", "capitan", "Capitán en cinco Mundiales."),
        Common(56, "Claudio Suárez", "capitan", "El Emperador: 177 partidos con el Tri."),
        Common(57, "Gerardo Torrado", "capitan", "El Borrego nunca pidió permiso para barrerse."),
        Common(58, "Turco Mohamed", "gafete", "Campeón con cuatro equipos. Que nadie le mueva la cábala."),
        Common(59, "La camiseta sin lavar", "gafete", "Funcionó una vez. No se toca."),
        Common(60, "Piojo Herrera", "gafete", "Gol en el Azteca: primero el grito, luego la transformación.")
    };

    public static readonly IReadOnlyList<CardDefinition> All = BuildAll();

    private static readonly IReadOnlyDictionary<int, CardDefinition> ByNumber = All.ToDictionary(c => c.Number);
    private static readonly IReadOnlyDictionary<string, CardEffect> EffectsByKey = Effects.ToDictionary(e => e.Key);

    public static CardDefinition Get(int number) => ByNumber[number];
    public static bool Exists(int number) => ByNumber.ContainsKey(number);
    public static CardEffect GetEffect(string key) => EffectsByKey[key];

    /// <summary>Código estable de la rareza para la API y la base de datos.</summary>
    public static string RarityCode(CardRarity rarity) => rarity switch
    {
        CardRarity.FullArt => "FULL_ART",
        CardRarity.SpecialIllustration => "SPECIAL_ILLUSTRATION",
        CardRarity.Mega => "MEGA",
        CardRarity.Gold => "GOLD",
        _ => "COMMON"
    };

    private static CardDefinition Common(int number, string name, string effectKey, string flavor) =>
        new(number, number, name, effectKey, flavor, CardRarity.Common);

    private static List<CardDefinition> BuildAll()
    {
        var all = new List<CardDefinition>(Commons);
        var next = BaseTotal + 1;

        void Add(CardRarity rarity, params (int Base, string? Shout)[] versions)
        {
            foreach (var (baseNumber, shout) in versions)
            {
                var common = Commons[baseNumber - 1];
                all.Add(common with { Number = next++, Rarity = rarity, Shout = shout });
            }
        }

        // 061–076
        Add(CardRarity.FullArt, (8, null), (11, null), (12, null), (20, null), (22, null), (23, null), (24, null), (27, null),
            (29, null), (35, null), (43, null), (44, null), (46, null), (49, null), (53, null), (55, null));
        // 077–084
        Add(CardRarity.SpecialIllustration, (6, null), (8, null), (11, null), (20, null), (21, null), (36, null), (43, null), (53, null));
        // 085–088
        Add(CardRarity.Mega, (8, "¡CUAUHTEMIÑA!"), (12, "¡GIGNAC!"), (43, "¡INMORTAL!"), (53, "¡DE CABEZA!"));
        // 089–091
        Add(CardRarity.Gold, (8, null), (43, null), (46, null));

        return all;
    }
}
