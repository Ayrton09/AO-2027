using System.Text.Json;
using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// QUIÉN ESTÁ JUGANDO Y CÓMO VA CADA UNO, para que se pueda mirar sin entrar al juego.
///
/// <para>Con tres o cuatro amigos, lo que decide si alguien se conecta es saber si hay alguien adentro. El
/// juego tiene <c>/ONLINE</c>, pero para leerlo hay que estar ya conectado, que es justo lo que uno está
/// tratando de decidir. Y de tabla de posiciones no había NADA: los contadores existen y se guardan desde
/// siempre —<c>[MUERTES] UserMuertes</c> y <c>NpcsMuertes</c> son del original (TCP.bas:2166-2167)— y no los
/// mostraba nadie.</para>
///
/// <para>Esto NO toca el juego: no hay paquete nuevo, ni handler, ni nada que el oráculo pueda ver. Es una
/// lectura del mundo y del almacén, servida por el mismo HttpListener que ya reparte el cliente web.</para>
///
/// <para><b>Qué NO sale, y es a propósito.</b> Ni cuentas, ni IPs, ni el MAPA o las coordenadas de nadie:
/// publicar dónde está parado cada uno es regalarle el mapa a quien quiera cazar gente. Sale lo mismo que ya
/// se ve dentro del juego —nombre, nivel, clase, clan— y nada más.</para>
///
/// <para><b>El staff no entra en la tabla.</b> Un GM tiene <c>/CI</c> y se pone el nivel que quiera; con él
/// adentro, la tabla no mide nada. Sí aparece en la lista de conectados, que es información y no
/// competencia.</para>
///
/// <para><b>Cachés, y son la defensa además de la velocidad.</b> Sin ellas, recargar la página en un bucle
/// obliga a barrer el almacén entero por cada request — un amplificador de trabajo servido a cualquiera que
/// alcance el puerto. Con el barrido cacheado, mil pedidos por segundo cuestan lo mismo que uno.</para>
/// </summary>
public sealed class EstadoPublico
{
    private readonly World _world;
    private readonly IAlmacen _almacen;
    private readonly GameLoop _loop;
    private readonly Func<string, bool> _esStaff;
    private readonly string _version;
    private readonly int _tope;

    /// <summary>Lo que dura la foto entera. Corta es a propósito: lo que se viene a mirar es quién está
    /// conectado AHORA, y cinco segundos de atraso no se notan.</summary>
    private const long MsDeFoto = 5_000;

    /// <summary>Lo que dura la tabla de posiciones. Es la parte cara —abre un archivo por personaje— y la que
    /// menos cambia: nadie sube de nivel dos veces por minuto.</summary>
    private const long MsDeRanking = 120_000;
    /// <summary>Si la tabla no se pudo armar, cuánto se espera para volver a probar.</summary>
    private const long MsDeReintento = 30_000;

    private readonly object _puerta = new();
    private string _foto = "";
    private long _fotoHasta;
    private object[] _ranking = Array.Empty<object>();
    private long _rankingHasta;
    /// <summary>Todos los personajes que entran en la tabla (sin el staff), leídos del almacén una vez por
    /// <see cref="MsDeRanking"/>. De acá salen la tabla de la página y cada ranking por orden, clase y raza.</summary>
    private CharacterFile.FilaDeRanking[] _filas = Array.Empty<CharacterFile.FilaDeRanking>();
    /// <summary>Cada ranking ya armado, por orden, clase y raza: son a lo sumo 3 × 19 × 7 y se tiran al releer el almacén.
    /// Sin esto, cada pedido ordenaría todos los personajes otra vez.</summary>
    private readonly Dictionary<(string Orden, int Clase, int Raza), string> _rankings = new();

    /// <summary>Cuántos puestos trae cada ranking pedido por <c>api/ranking.json</c>.</summary>
    public const int PuestosPorRanking = 50;
    /// <summary>Los órdenes: por nivel, por usuarios matados y por criaturas matadas.</summary>
    public static readonly string[] Ordenes = { "nivel", "kills", "farm" };

    /// <param name="esStaff">Quién NO entra en la tabla. Sale del <c>Server.ini</c> vivo y no del personaje,
    /// por lo mismo de siempre: el rango se deriva en cada login y el <c>.chr</c> no manda.</param>
    /// <param name="tope">Cuántos puestos publica la tabla.</param>
    /// <param name="nombre">El nombre del servidor (Server.ini <c>[INIT] Nombre</c>), ya limpio; vacío si no tiene.</param>
    public EstadoPublico(World world, IAlmacen almacen, GameLoop loop, Func<string, bool> esStaff,
                         string version, int tope = 25, string nombre = "")
    {
        _world = world; _almacen = almacen; _loop = loop; _esStaff = esStaff; _version = version; _tope = tope; _nombre = nombre;
    }
    private readonly string _nombre;

    /// <summary>El JSON que se sirve, cacheado. Se puede llamar desde cualquier hilo MENOS el del game loop:
    /// lee el disco.</summary>
    public string Json()
    {
        long ahora = Environment.TickCount64;
        lock (_puerta)
        {
            if (_foto.Length > 0 && ahora < _fotoHasta) return _foto;
            _foto = Armar(ahora);
            _fotoHasta = ahora + MsDeFoto;
            return _foto;
        }
    }

    private string Armar(long ahora)
    {
        // CONECTADOS. `World.Players` es un ConcurrentDictionary: iterarlo desde acá es seguro y no toca el
        // game loop. Ordenado por nivel para que la lista se lea sola.
        var conectados = _world.Players.ToArray()
            .OrderByDescending(p => (int)p.Level).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => (object)new
            {
                nombre = p.Name,
                nivel = (int)p.Level,
                clase = GameLimits.NombreDeClase(p.Class),
                clan = string.IsNullOrWhiteSpace(p.GuildName) ? null : p.GuildName,
                gm = p.IsGm,
            })
            .ToArray();

        RefrescarFilas(ahora);

        var doc = new
        {
            servidor = new
            {
                nombre = _nombre,
                version = _version,
                uptimeSec = _loop.Tick * GameLoop.TickMs / 1000,
                online = conectados.Length,
            },
            online = conectados,
            ranking = _ranking,
        };
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions
        {
            // Sin escapar de más: los nombres de clan y de personaje llevan acentos y la página los muestra
            // tal cual. El JSON viaja como UTF-8 declarado.
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    /// <summary>Relee los personajes del almacén si pasó <see cref="MsDeRanking"/>. Se llama con el candado tomado.
    ///
    /// <para>Un personaje ilegible NO voltea la tabla. Es la diferencia entre "a alguien se le cortó un guardado" y "la
    /// página no anda": el almacén lo saltea y los demás siguen apareciendo.</para></summary>
    private void RefrescarFilas(long ahora)
    {
        if (ahora < _rankingHasta) return;
        // CON LA BASE CAÍDA, LA TABLA DE ANTES (o ninguna) y se vuelve a probar en un rato, no en cada pedido: cada GET
        // reintentaba la consulta bajo el candado y escribía una línea de error (auditoría del 13/10).
        // Vacía (un server nuevo), se vuelve a mirar antes: el primer personaje no espera dos minutos para aparecer.
        try
        {
            _filas = _almacen.FilasDeRanking().Where((f) => !_esStaff(f.Nombre)).ToArray();
            _rankings.Clear();
            _ranking = Puestos(Ordenar(_filas, "nivel", 0, 0, _tope));
            _rankingHasta = ahora + (_filas.Length == 0 ? MsDeReintento : MsDeRanking);
        }
        catch (Exception e)
        {
            _rankingHasta = ahora + MsDeReintento;
            LogDeRed.Linea($"[estado] no se pudo armar la tabla de posiciones: {e.Message}", error: true);
        }
    }

    /// <summary>Los mejores <paramref name="tope"/> por <paramref name="orden"/>, de una clase y una raza (0 = todas). En
    /// kills y farm entra sólo el que mató al menos uno: una tabla llena de ceros no dice nada.</summary>
    internal static CharacterFile.FilaDeRanking[] Ordenar(IEnumerable<CharacterFile.FilaDeRanking> filas, string orden, int clase, int raza, int tope)
    {
        var elegidas = filas.Where((f) => (clase == 0 || f.Clase == clase) && (raza == 0 || f.Raza == raza));
        IOrderedEnumerable<CharacterFile.FilaDeRanking> ordenadas = orden switch
        {
            "kills" => elegidas.Where((f) => f.Usuarios > 0).OrderByDescending((f) => f.Usuarios).ThenByDescending((f) => f.Nivel).ThenByDescending((f) => f.Exp),
            "farm" => elegidas.Where((f) => f.Criaturas > 0).OrderByDescending((f) => f.Criaturas).ThenByDescending((f) => f.Nivel).ThenByDescending((f) => f.Exp),
            _ => elegidas.OrderByDescending((f) => f.Nivel).ThenByDescending((f) => f.Exp),
        };
        return ordenadas.ThenBy((f) => f.Nombre, StringComparer.OrdinalIgnoreCase).Take(tope).ToArray();
    }

    private static object[] Puestos(CharacterFile.FilaDeRanking[] filas) => filas
        .Select((f, i) => (object)new
        {
            puesto = i + 1,
            nombre = f.Nombre,
            nivel = f.Nivel,
            clase = GameLimits.NombreDeClase(f.Clase),
            raza = GameLimits.NombreDeRaza(f.Raza),
            clan = string.IsNullOrWhiteSpace(f.Clan) ? null : f.Clan,
            criaturas = f.Criaturas,
            usuarios = f.Usuarios,
            muertes = f.Muertes,
        })
        .ToArray();

    private static readonly JsonSerializerOptions ComoTexto = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>EL RANKING CON FILTROS (<c>api/ranking.json?orden=nivel|kills|farm&amp;clase=N&amp;raza=N</c>), para la página y
    /// para el panel del juego. Lo que no se entiende vale "todos": no hay pedido que dé error ni que arme algo nuevo, y con
    /// la caché por combinación, pedirlo en un bucle cuesta lo mismo que una vez. Trae también las clases y las razas, para
    /// que los filtros no tengan su propia copia de los nombres.</summary>
    public string RankingJson(string? orden, string? clase, string? raza)
    {
        string o = Ordenes.Contains(orden) ? orden! : "nivel";
        int c = int.TryParse(clase, out var ci) && ci >= 1 && ci <= GameLimits.NombresDeClase.Length ? ci : 0;
        int r = int.TryParse(raza, out var ri) && ri >= 1 && ri <= GameLimits.NombresDeRaza.Length ? ri : 0;
        long ahora = Environment.TickCount64;
        lock (_puerta)
        {
            RefrescarFilas(ahora);
            if (_rankings.TryGetValue((o, c, r), out var hecho)) return hecho;
            var json = JsonSerializer.Serialize(new
            {
                orden = o,
                clase = c,
                raza = r,
                filas = Puestos(Ordenar(_filas, o, c, r, PuestosPorRanking)),
                clases = GameLimits.NombresDeClase.Select((n, i) => new { id = i + 1, nombre = n }),
                razas = GameLimits.NombresDeRaza.Select((n, i) => new { id = i + 1, nombre = n }),
            }, ComoTexto);
            _rankings[(o, c, r)] = json;
            return json;
        }
    }
}
