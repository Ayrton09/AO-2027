using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CoverAO.Server.Data;

/// <summary>
/// LOS MAPAS PROPIOS DE CADA SERVER. El que hostea pone en la carpeta <c>mapas/</c> (al lado del ejecutable; en Docker,
/// <c>data/mapas/</c>) los archivos que exporta el editor de mapas, tal cual salen, y reinicia. Al arrancar, esto:
/// <list type="bullet">
/// <item>revisa cada archivo con las mismas reglas que <c>client-web/tools/mapas/aplicar-mapa.mjs</c>, y el que no las cumple
/// se ignora diciendo por qué;</item>
/// <item>arma una copia de la data del juego (<c>data/mundo-con-mapas/</c>) con esos mapas puestos en las seis tablas
/// (MapTerrain, MapExits, MapTriggers, MapObjects, MapSpawns, MapInfo), sin tocar la carpeta <c>gamedata</c> que vino con el
/// server: una actualización la reemplaza entera y los mapas propios siguen en su carpeta;</item>
/// <item>deja en memoria el <c>mapN.json</c> del cliente de cada uno, que el server sirve por <c>api/mapas/mapN.json</c>.</item>
/// </list>
///
/// <para>El cliente que sirve el server va FIRMADO por el autor y la app corta el juego si un archivo no es el firmado: así nadie
/// mete trampas en lo que corre en la PC del jugador. Reemplazar <c>webclient/assets/mapN.json</c> a mano cae en eso (el tester,
/// 02/12: "me crashea al entrar a Nix"). El mapa propio va por una ruta aparte que la app no compara con la firma: es dato, no
/// código, y lo que importa para las trampas (por dónde se camina, qué hay en el piso) lo decide el server con sus tablas.</para>
/// </summary>
public sealed class MapasPropios
{
    /// <summary>La copia de la data con los mapas puestos: de acá carga el server.</summary>
    public string DirDeLaData { get; }
    /// <summary>El <c>mapN.json</c> del cliente de cada mapa propio, ya serializado.</summary>
    public IReadOnlyDictionary<int, byte[]> Cliente { get; }
    public IReadOnlyList<int> Numeros { get; }

    private MapasPropios(string dir, Dictionary<int, byte[]> cliente)
    {
        DirDeLaData = dir;
        Cliente = cliente;
        Numeros = cliente.Keys.Order().ToArray();
    }

    public const int Lado = 100;
    /// <summary>Un mapa exportado pesa unos 150 KB; esto es para no leer un archivo cualquiera puesto ahí por error.</summary>
    private const long TopeDelArchivo = 20L * 1024 * 1024;
    // El agua del original (General.bas:138 HayAgua): capa 1 en estos rangos y capa 2 vacía. Igual que aplicar-mapa.mjs.
    private static readonly (int Lo, int Hi)[] RangosDeAgua = { (1505, 1520), (5665, 5680), (13547, 13562) };
    private static bool EsBajoTecho(int t) => t is 1 or 2 or 4 or 7 || t >= 20;
    private static readonly string[] Tablas = { "MapTerrain.json", "MapExits.json", "MapTriggers.json", "MapObjects.json", "MapSpawns.json", "MapInfo.json" };

    /// <summary>Las carpetas donde se buscan, en orden: al lado del ejecutable, y adentro de <c>data/</c> (en Docker es lo
    /// único que se puede escribir).</summary>
    public static string[] Carpetas(string instalacion) => new[] { Path.Combine(instalacion, "mapas"), Path.Combine(instalacion, "data", "mapas") };

    /// <summary>Arma la data con los mapas propios. Devuelve null si no hay ninguno que se pueda usar: el server carga la data
    /// de siempre.</summary>
    /// <param name="conCriaturas">Si el dibujo del cliente lleva dónde nace cada criatura (<c>[INIT] EditorDeMapas</c>). El
    /// juego no lo usa: lo lee el visor de mapas. Sin eso, las criaturas van sólo a la tabla del server.</param>
    public static MapasPropios? Preparar(string? dirData, IEnumerable<string> carpetas, string destino, TextWriter log,
                                         bool conCriaturas = true)
    {
        var archivos = carpetas.Where(Directory.Exists)
            .SelectMany((c) => Directory.GetFiles(c, "*.json").Order(StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (dirData is null || archivos.Count == 0)
        {
            BorrarCopiaVieja(destino);
            return null;
        }

        var tablas = new Dictionary<string, JsonObject>();
        foreach (var t in Tablas)
        {
            var ruta = Path.Combine(dirData, t);
            tablas[t] = File.Exists(ruta) ? JsonNode.Parse(File.ReadAllText(ruta)) as JsonObject ?? new JsonObject() : new JsonObject();
        }
        var cat = Catalogos.De(dirData);
        var cliente = new Dictionary<int, byte[]>();
        foreach (var archivo in archivos)
        {
            string nombre = Path.GetFileName(archivo);
            JsonObject? m;
            try
            {
                if (new FileInfo(archivo).Length > TopeDelArchivo) { log.WriteLine($"AVISO: mapas/{nombre} no se usa: es demasiado grande para ser un mapa."); continue; }
                m = JsonNode.Parse(File.ReadAllText(archivo)) as JsonObject;
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                log.WriteLine($"AVISO: mapas/{nombre} no se usa: no se pudo leer ({e.Message}).");
                continue;
            }
            // Todo lo que sigue, adentro de un try: un archivo armado a mano (una clave repetida, por ejemplo, que JsonNode deja
            // pasar al leer y hace saltar recién al usarlo) se ignora como cualquier otro con problemas, no tira el arranque. Y las
            // tablas se tocan sobre copias: si algo salta a mitad de camino, no queda un mapa aplicado a medias.
            try
            {
                if (m is not null) m = (JsonObject)Normalizar(m);
                int numero = m is not null && Entero(m["numero"]) is int n ? n : 0;
                string k = numero.ToString();
                var errores = Validar(m, cat, (lista) => FilaPrevia(tablas, lista, k));
                if (errores.Count == 0 && cliente.ContainsKey(numero))
                    errores.Add($"ya hay otro archivo en la carpeta con el mapa {numero}");
                if (errores.Count == 0 && m!["nuevo"]?.GetValueKind() == JsonValueKind.True && tablas["MapInfo.json"].ContainsKey(k))
                    errores.Add($"dice que es un mapa nuevo, pero el {numero} ya existe en el juego. Para cambiar ese mapa, abrilo desde el editor en vez de crear uno nuevo");
                if (errores.Count > 0)
                {
                    log.WriteLine($"AVISO: mapas/{nombre} no se usa: {string.Join("; ", errores)}.");
                    continue;
                }
                var copias = tablas.ToDictionary((t) => t.Key, (t) => (JsonObject)t.Value.DeepClone());
                var dibujo = Aplicar(m!, k, copias, cat, conCriaturas);
                foreach (var (t, obj) in copias) tablas[t] = obj;
                cliente[numero] = dibujo;
                log.WriteLine($"Mapa propio: {numero} ({m!["info"]?["name"]?.GetValue<string>()}) desde mapas/{nombre}.");
            }
            catch (Exception e)
            {
                log.WriteLine($"AVISO: mapas/{nombre} no se usa: el archivo no tiene la forma que exporta el editor ({e.Message}).");
            }
        }
        if (cliente.Count == 0)
        {
            BorrarCopiaVieja(destino);
            return null;
        }

        // La copia: toda la data como vino, y encima las seis tablas con los mapas puestos.
        BorrarCopiaVieja(destino);
        Copiar(dirData, destino);
        foreach (var (t, obj) in tablas) EscrituraAtomica.Escribir(Path.Combine(destino, t), obj.ToJsonString(), new UTF8Encoding(false));
        return new MapasPropios(destino, cliente);
    }

    private static void BorrarCopiaVieja(string destino)
    {
        try { if (Directory.Exists(destino)) Directory.Delete(destino, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Copiar(string desde, string hacia)
    {
        Directory.CreateDirectory(hacia);
        foreach (var f in Directory.GetFiles(desde)) File.Copy(f, Path.Combine(hacia, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.GetDirectories(desde)) Copiar(d, Path.Combine(hacia, Path.GetFileName(d)));
    }

    /// <summary>Lo que el juego trae en esa tabla para ese mapa, como texto por elemento: lo que el mapa YA TENÍA se acepta tal cual.</summary>
    private static HashSet<string> FilaPrevia(Dictionary<string, JsonObject> tablas, string tabla, string k)
    {
        var r = new HashSet<string>(StringComparer.Ordinal);
        if (tablas[tabla][k] is JsonArray fila) foreach (var e in fila) if (e is not null) r.Add(e.ToJsonString());
        return r;
    }

    // ── REVISAR ────────────────────────────────────────────────────────────────────────────────────────────────
    internal sealed record Catalogos(HashSet<int> Objetos, HashSet<int> Criaturas, Dictionary<int, int> GrhDe)
    {
        public static Catalogos De(string dirData)
        {
            var objetos = new HashSet<int>();
            var criaturas = new HashSet<int>();
            var grh = new Dictionary<int, int>();
            var rutaObj = Path.Combine(dirData, "obj.json");
            if (File.Exists(rutaObj) && JsonNode.Parse(File.ReadAllText(rutaObj))?["OBJ"] is JsonArray objs)
                foreach (var o in objs)
                {
                    if (Entero(o?["_index"]) is not int i) continue;
                    objetos.Add(i);
                    int g = EnteroAlFrente(o?["GrhIndex"]);
                    if (g > 0) grh[i] = g;
                }
            var rutaNpc = Path.Combine(dirData, "NPCs.json");
            if (File.Exists(rutaNpc) && JsonNode.Parse(File.ReadAllText(rutaNpc)) is JsonObject npcs)
                foreach (var (_, v) in npcs)
                    if (v is JsonArray lista) { foreach (var c in lista) if (Entero(c?["_index"]) is int i) criaturas.Add(i); break; }
            return new Catalogos(objetos, criaturas, grh);
        }
    }

    /// <summary>El primer número de un valor del obj.dat, ignorando el comentario que a veces trae pegado (como decode_map.py).</summary>
    private static int EnteroAlFrente(JsonNode? v)
    {
        if (v is null) return 0;
        string s = v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString();
        int i = 0, r = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        bool alguno = false;
        while (i < s.Length && s[i] is >= '0' and <= '9' && r < 100_000_000) { r = r * 10 + (s[i] - '0'); i++; alguno = true; }
        return alguno ? r : 0;
    }

    /// <summary>Una copia con cada número entero escrito como entero: el editor escribe <c>5</c>, pero un archivo tocado a mano
    /// puede traer <c>5.0</c> o <c>5e0</c>, que la validación acepta y los cargadores de la data (<c>GetInt32</c>) no. El
    /// <c>JSON.stringify</c> de aplicar-mapa.mjs hace lo mismo sin pedirlo.</summary>
    private static JsonNode Normalizar(JsonNode n) => n switch
    {
        JsonObject o => new JsonObject(o.Select((p) => KeyValuePair.Create(p.Key, p.Value is null ? null : Normalizar(p.Value)))),
        JsonArray a => new JsonArray(a.Select((e) => e is null ? null : Normalizar(e)).ToArray()),
        JsonValue v when v.GetValueKind() == JsonValueKind.Number && !v.TryGetValue(out int _) && v.TryGetValue(out double d)
            && d == Math.Floor(d) && Math.Abs(d) < int.MaxValue => JsonValue.Create((int)d),
        _ => n.DeepClone(),
    };

    private static int? Entero(JsonNode? v)
    {
        if (v is null || v.GetValueKind() != JsonValueKind.Number) return null;
        return v.AsValue().TryGetValue(out int i) ? i : v.AsValue().TryGetValue(out double d) && d == Math.Floor(d) && Math.Abs(d) < int.MaxValue ? (int)d : null;
    }

    private static JsonArray Lista(JsonObject m, string clave) => m[clave] as JsonArray ?? new JsonArray();

    /// <summary>Las reglas de <c>validar</c> de aplicar-mapa.mjs. <paramref name="previa"/> da lo que la tabla del juego ya trae
    /// para ese mapa.</summary>
    internal static List<string> Validar(JsonObject? m, Catalogos cat, Func<string, HashSet<string>> previa)
    {
        var errores = new List<string>();
        if (m is null || m["formato"]?.GetValueKind() != JsonValueKind.String || m["formato"]!.GetValue<string>() != "ao2027-mapa")
        {
            errores.Add("no es un archivo del editor de mapas de AO 2027");
            return errores;
        }
        if (Entero(m["numero"]) is not int numero || numero < 1 || numero > 32000) errores.Add("el número de mapa no es válido");
        if (Entero(m["w"]) != Lado || Entero(m["h"]) != Lado || Entero(m["xmin"]) != 1 || Entero(m["ymin"]) != 1)
            errores.Add("el mapa tiene que ser de 100x100 empezando en 1,1");
        if (m["ground"] is not JsonArray suelo || suelo.Count != Lado || suelo.Any((f) => f is not JsonArray fa || fa.Count != Lado))
            errores.Add("la capa del suelo no tiene 100x100 baldosas");
        else if (suelo.Any((f) => ((JsonArray)f!).Any((g) => Entero(g) is not int gi || gi < 0)))
            errores.Add("hay baldosas del suelo con un gráfico que no es un número");
        var info = m["info"] as JsonObject;
        if (info is null || info["name"]?.GetValueKind() != JsonValueKind.String
            || (info["zone"] is JsonNode z && z.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Null)))
            errores.Add("falta la ficha del mapa (nombre, zona…) o tiene valores que no son texto");

        bool Enteros(JsonNode? lista, int n) => lista is null || (lista is JsonArray a && a.All((e) => e is JsonArray ea && ea.Count >= n && ea.Take(n).All((v) => Entero(v) is not null)));
        foreach (var (que, clave, n) in new[] { ("capa 2", "objects", 3), ("capa 3", "decorations", 3), ("techos", "roofs", 3), ("bloqueos", "blocked", 2),
                     ("triggers", "triggers", 3), ("salidas", "exits", 5), ("objetos", "objetos", 4), ("criaturas", "npcs", 3),
                     ("luces", "luces", 2), ("partículas", "particulas", 2) })
            if (!Enteros(m[clave], n)) errores.Add($"hay {que} con datos que no son números");
        if (errores.Count > 0) return errores;

        int V(JsonNode? e, int i) => Entero(((JsonArray)e!)[i])!.Value;
        var objetosPrevios = previa("MapObjects.json");
        var objeto = Lista(m, "objetos").FirstOrDefault((o) => !cat.Objetos.Contains(V(o, 2)) && !objetosPrevios.Contains(o!.ToJsonString()));
        if (objeto is not null) errores.Add($"el objeto {V(objeto, 2)} (en {V(objeto, 0)},{V(objeto, 1)}) no existe en el juego");
        var criaturasPrevias = previa("MapSpawns.json");
        var criatura = Lista(m, "npcs").FirstOrDefault((c) => !cat.Criaturas.Contains(V(c, 2)) && !criaturasPrevias.Contains(c!.ToJsonString()));
        if (criatura is not null) errores.Add($"la criatura {V(criatura, 2)} (en {V(criatura, 0)},{V(criatura, 1)}) no existe en el juego");
        static bool EnRango(int x, int y) => x is >= 1 and <= Lado && y is >= 1 and <= Lado;
        foreach (var (que, clave) in new[] { ("objetos", "objetos"), ("criaturas", "npcs"), ("salidas", "exits"), ("bloqueos", "blocked"), ("triggers", "triggers") })
        {
            var fuera = Lista(m, clave).FirstOrDefault((e) => !EnRango(V(e, 0), V(e, 1)));
            if (fuera is not null) errores.Add($"hay {que} fuera del mapa ({V(fuera, 0)},{V(fuera, 1)})");
        }
        var salidasPrevias = previa("MapExits.json");
        var mala = Lista(m, "exits").FirstOrDefault((e) => !salidasPrevias.Contains(e!.ToJsonString()) && (V(e, 2) is < 1 or > 32000 || !EnRango(V(e, 3), V(e, 4))));
        if (mala is not null) errores.Add($"una salida en {V(mala, 0)},{V(mala, 1)} no lleva a un lugar válido");
        var trigger = Lista(m, "triggers").FirstOrDefault((t) => V(t, 2) is < 0 or > 255);
        if (trigger is not null) errores.Add($"el trigger de {V(trigger, 0)},{V(trigger, 1)} no es válido");
        return errores;
    }

    // ── APLICAR ────────────────────────────────────────────────────────────────────────────────────────────────
    /// <summary>Pone el mapa en las tablas y devuelve su <c>mapN.json</c> del cliente. Lo mismo que <c>aplicar</c> de
    /// aplicar-mapa.mjs.</summary>
    internal static byte[] Aplicar(JsonObject m, string k, Dictionary<string, JsonObject> tablas, Catalogos cat, bool conCriaturas = true)
    {
        int V(JsonNode? e, int i) => Entero(((JsonArray)e!)[i])!.Value;
        JsonArray Copia(string clave) => (JsonArray)Lista(m, clave).DeepClone();
        var info = (JsonObject)m["info"]!;
        var triggers = new JsonArray(Lista(m, "triggers").Where((t) => V(t, 2) != 0).Select((t) => t!.DeepClone()).ToArray());

        var cliente = new JsonObject
        {
            ["xmin"] = 1, ["ymin"] = 1, ["w"] = Lado, ["h"] = Lado,
            ["ground"] = m["ground"]!.DeepClone(),
            ["objects"] = Copia("objects"), ["decorations"] = Copia("decorations"), ["roofs"] = Copia("roofs"),
            ["objs"] = new JsonArray(Lista(m, "objetos").Where((o) => cat.GrhDe.ContainsKey(V(o, 2)))
                .Select((o) => (JsonNode)new JsonArray(V(o, 0), V(o, 1), cat.GrhDe[V(o, 2)])).ToArray()),
            ["bajoTecho"] = new JsonArray(triggers.Where((t) => EsBajoTecho(V(t, 2))).Select((t) => (JsonNode)new JsonArray(V(t, 0), V(t, 1))).ToArray()),
            ["luces"] = Copia("luces"), ["particulas"] = Copia("particulas"),
            ["npcs"] = conCriaturas ? Copia("npcs") : new JsonArray(), ["exits"] = Copia("exits"), ["blocked"] = Copia("blocked"),
            ["name"] = info["name"]!.GetValue<string>(),
            ["zone"] = info["zone"]?.DeepClone(),
            ["baseLight"] = Entero(info["baseLight"]) ?? 0,
            ["music"] = info["music"]?.GetValueKind() == JsonValueKind.String ? info["music"]!.GetValue<string>() : "",
        };
        if (Entero(m["letterGrh"]) is int letra && letra != 0) cliente["letterGrh"] = letra;

        // Las tablas del servidor. Un mapa sin nada en una tabla no tiene fila en ella (así vienen las del juego), salvo
        // MapTerrain: para el servidor un mapa sin fila de terreno NO EXISTE (GameData.MapExists).
        void Poner(string tabla, JsonNode? valor)
        {
            if (valor is null || (valor is JsonArray a && a.Count == 0)) tablas[tabla].Remove(k);
            else tablas[tabla][k] = valor;
        }
        var capa2 = new HashSet<(int, int)>(Lista(m, "objects").Select((o) => (V(o, 0), V(o, 1))));
        var suelo = (JsonArray)m["ground"]!;
        var aguas = new List<(int X, int Y)>();
        for (int gy = 0; gy < Lado; gy++)
            for (int gx = 0; gx < Lado; gx++)
            {
                int g = Entero(((JsonArray)suelo[gy]!)[gx])!.Value;
                if (RangosDeAgua.Any((r) => g >= r.Lo && g <= r.Hi) && !capa2.Contains((gx + 1, gy + 1))) aguas.Add((gx + 1, gy + 1));
            }
        Poner("MapTerrain.json", new JsonObject
        {
            ["w"] = Bits(aguas),
            ["b"] = Bits(Lista(m, "blocked").Select((b) => (V(b, 0), V(b, 1)))),
        });
        Poner("MapExits.json", Copia("exits"));
        Poner("MapTriggers.json", triggers);
        Poner("MapObjects.json", Copia("objetos"));
        Poner("MapSpawns.json", Copia("npcs"));
        Poner("MapInfo.json", new JsonObject
        {
            ["name"] = info["name"]!.GetValue<string>(),
            ["zone"] = info["zone"]?.GetValueKind() == JsonValueKind.String ? info["zone"]!.GetValue<string>() : "CAMPO",
            ["terrain"] = info["terrain"]?.GetValueKind() == JsonValueKind.String ? info["terrain"]!.GetValue<string>() : "BOSQUE",
            ["battleMode"] = Entero(info["battleMode"]) ?? 0,
            ["baseLight"] = Entero(info["baseLight"]) ?? 0,
            ["music"] = info["music"]?.GetValueKind() == JsonValueKind.String ? info["music"]!.GetValue<string>() : "",
            ["pk"] = info["pk"]?.GetValueKind() == JsonValueKind.True,
        });
        return Encoding.UTF8.GetBytes(cliente.ToJsonString());
    }

    private static string Bits(IEnumerable<(int X, int Y)> baldosas)
    {
        var buf = new byte[Lado * Lado / 8];
        foreach (var (x, y) in baldosas)
        {
            int gx = x - 1, gy = y - 1;
            if (gx < 0 || gy < 0 || gx >= Lado || gy >= Lado) continue;
            int i = gy * Lado + gx;
            buf[i >> 3] |= (byte)(1 << (i & 7));
        }
        return Convert.ToBase64String(buf);
    }
}
