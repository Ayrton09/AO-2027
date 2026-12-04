using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// LOS MAPAS PROPIOS DE CADA SERVER (<see cref="MapasPropios"/>): lo que el que hostea pone en <c>mapas/</c> tal cual lo
/// exporta el editor. Se arman los archivos como los arma el editor (el dibujo del cliente más las filas de la data) y se mira:
/// que un mapa sin cambios deje las tablas como estaban; que un cambio llegue a las seis tablas y al dibujo; que el que no
/// cumple las reglas se ignore diciendo por qué; y que el server lo anuncie y lo sirva por su ruta.
/// </summary>
public class MapasPropiosTests : IDisposable
{
    private static readonly GameData Datos = GameData.Load();
    private static readonly string Raiz = Path.GetDirectoryName(Datos.SourceDir!)!;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mapas-propios-" + Guid.NewGuid().ToString("N"));
    private string Carpeta => Path.Combine(_dir, "mapas");
    private string Destino => Path.Combine(_dir, "data", "mundo-con-mapas");

    public MapasPropiosTests() => Directory.CreateDirectory(Carpeta);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>El archivo que exporta el editor para un mapa del juego sin tocar: como lo arma <c>abrirDelJuego</c>.</summary>
    private static JsonObject ComoLoExporta(int n)
    {
        var c = JsonNode.Parse(File.ReadAllText(Path.Combine(Raiz, "client-web", "assets", $"map{n}.json")))!.AsObject();
        var s = JsonNode.Parse(new DatosDelEditor(Datos.SourceDir).Mapa(n)!)!.AsObject();
        JsonNode? De(JsonObject o, string k) => o[k]?.DeepClone() ?? new JsonArray();
        var m = new JsonObject
        {
            ["formato"] = "ao2027-mapa", ["version"] = 1, ["numero"] = n, ["nuevo"] = false,
            ["xmin"] = 1, ["ymin"] = 1, ["w"] = 100, ["h"] = 100, ["ground"] = c["ground"]!.DeepClone(),
            ["objects"] = De(c, "objects"), ["decorations"] = De(c, "decorations"), ["roofs"] = De(c, "roofs"),
            ["blocked"] = De(c, "blocked"), ["exits"] = De(c, "exits"), ["npcs"] = De(s, "criaturas"),
            ["luces"] = De(c, "luces"), ["particulas"] = De(c, "particulas"),
            ["objetos"] = De(s, "objetos"), ["triggers"] = De(s, "triggers"), ["info"] = s["info"]!.DeepClone(),
        };
        if (c["letterGrh"] is JsonNode l) m["letterGrh"] = l.DeepClone();
        return m;
    }

    private void Poner(string nombre, JsonNode m) => File.WriteAllText(Path.Combine(Carpeta, nombre), m.ToJsonString());

    private (MapasPropios? R, string Log) Preparar()
    {
        var log = new StringWriter();
        var r = MapasPropios.Preparar(Datos.SourceDir, new[] { Carpeta }, Destino, log);
        return (r, log.ToString());
    }

    private static JsonNode? Fila(string dir, string tabla, int n) => JsonNode.Parse(File.ReadAllText(Path.Combine(dir, tabla)))![n.ToString()];

    [Fact]
    public void Sin_carpeta_o_vacia_no_hay_mapas_propios_y_se_borra_la_copia_vieja()
    {
        Directory.CreateDirectory(Destino);
        var (r, _) = Preparar();
        Assert.Null(r);
        Assert.False(Directory.Exists(Destino));
        Assert.Null(MapasPropios.Preparar(Datos.SourceDir, new[] { Path.Combine(_dir, "no-existe") }, Destino, TextWriter.Null));
    }

    [Fact]
    public void Un_mapa_sin_cambios_deja_las_tablas_del_servidor_como_estaban()
    {
        foreach (var n in new[] { 1, 34, 37, 113 })
        {
            Directory.Delete(Carpeta, true); Directory.CreateDirectory(Carpeta);
            Poner($"mapa-{n}.json", ComoLoExporta(n));
            var (r, log) = Preparar();
            Assert.True(r is not null, log);
            foreach (var t in new[] { "MapTerrain.json", "MapExits.json", "MapTriggers.json", "MapObjects.json", "MapSpawns.json", "MapInfo.json" })
                Assert.True(JsonNode.DeepEquals(Fila(Datos.SourceDir!, t, n), Fila(r!.DirDeLaData, t, n)), $"mapa {n}, {t}");
            // Y el resto de la data se copió entera.
            Assert.True(File.Exists(Path.Combine(r!.DirDeLaData, "obj.json")));
        }
    }

    [Fact]
    public void Ningun_mapa_del_juego_se_rechaza_tal_como_esta()
    {
        var cat = MapasPropios.Catalogos.De(Datos.SourceDir!);
        var tablas = new[] { "MapObjects.json", "MapSpawns.json", "MapExits.json" }
            .ToDictionary((t) => t, (t) => JsonNode.Parse(File.ReadAllText(Path.Combine(Datos.SourceDir!, t)))!.AsObject());
        var editor = new DatosDelEditor(Datos.SourceDir);
        using var indice = JsonDocument.Parse(editor.Indice()!);
        var malos = new List<string>();
        foreach (var x in indice.RootElement.GetProperty("mapas").EnumerateArray())
        {
            int n = x.GetProperty("n").GetInt32();
            if (!File.Exists(Path.Combine(Raiz, "client-web", "assets", $"map{n}.json"))) continue;
            var errores = MapasPropios.Validar(ComoLoExporta(n), cat, (t) =>
                new HashSet<string>((tablas[t][n.ToString()] as JsonArray ?? new JsonArray()).Select((e) => e!.ToJsonString())));
            if (errores.Count > 0) malos.Add($"{n}: {string.Join("; ", errores)}");
        }
        Assert.Empty(malos);
    }

    [Fact]
    public void Con_EditorDeMapas_en_0_el_dibujo_sale_sin_las_criaturas_y_el_server_las_tiene()
    {
        var m = ComoLoExporta(34);
        m["npcs"]!.AsArray().Add(new JsonArray(75, 75, 51));
        Poner("mapa-34-Nix.json", m);
        var r = MapasPropios.Preparar(Datos.SourceDir, new[] { Carpeta }, Destino, TextWriter.Null, conCriaturas: false);
        Assert.NotNull(r);
        var c = JsonNode.Parse(r!.Cliente[34])!.AsObject();
        Assert.Empty(c["npcs"]!.AsArray());
        Assert.NotEmpty(c["blocked"]!.AsArray());   // lo que el juego dibuja sigue estando
        Assert.Contains(GameData.Load(null, r.DirDeLaData).MapSpawns[34], (s) => s.X == 75 && s.Y == 75 && s.NpcIndex == 51);
    }

    [Fact]
    public void Un_cambio_llega_a_las_tablas_y_al_dibujo()
    {
        var m = ComoLoExporta(34);
        m["blocked"]!.AsArray().Add(new JsonArray(70, 70));
        m["npcs"]!.AsArray().Add(new JsonArray(75, 75, 51));
        m["objetos"]!.AsArray().Add(new JsonArray(77, 78, 8, 1));
        m["triggers"]!.AsArray().Add(new JsonArray(71, 73, 1));
        m["info"]!["battleMode"] = 3;
        Poner("mapa-34-Nix.json", m);
        var (r, log) = Preparar();
        Assert.NotNull(r);
        Assert.Contains("Mapa propio: 34 (Nix)", log);
        Assert.Equal(new[] { 34 }, r!.Numeros);
        var d = GameData.Load(null, r.DirDeLaData);
        Assert.True(d.IsBlockedTile(34, 70, 70));
        Assert.Contains(d.MapSpawns[34], (s) => s.X == 75 && s.Y == 75 && s.NpcIndex == 51);
        Assert.Contains(d.MapObjects[34], (o) => o.X == 77 && o.Y == 78 && o.ObjIndex == 8);
        Assert.Equal(3, Fila(r.DirDeLaData, "MapInfo.json", 34)!["battleMode"]!.GetValue<int>());
        // El dibujo: el bloqueo, la criatura, el gráfico del objeto y la baldosa bajo techo.
        var c = JsonNode.Parse(r.Cliente[34])!.AsObject();
        Assert.Contains(c["blocked"]!.AsArray(), (b) => b!.ToJsonString() == "[70,70]");
        Assert.Contains(c["npcs"]!.AsArray(), (b) => b!.ToJsonString() == "[75,75,51]");
        Assert.Contains(c["bajoTecho"]!.AsArray(), (b) => b!.ToJsonString() == "[71,73]");
        Assert.Contains(c["objs"]!.AsArray(), (b) => b![0]!.GetValue<int>() == 77 && b[1]!.GetValue<int>() == 78);
        Assert.Equal("Nix", c["name"]!.GetValue<string>());
        // Los otros mapas, como estaban.
        Assert.True(JsonNode.DeepEquals(Fila(Datos.SourceDir!, "MapSpawns.json", 1), Fila(r.DirDeLaData, "MapSpawns.json", 1)));
    }

    [Fact]
    public void Un_mapa_nuevo_entra_y_existe_para_el_servidor()
    {
        var m = ComoLoExporta(34);
        m["numero"] = 9000; m["nuevo"] = true;
        m["info"]!["name"] = "Isla del Tester";
        Poner("isla.json", m);
        var (r, log) = Preparar();
        Assert.True(r is not null, log);
        var d = GameData.Load(null, r!.DirDeLaData);
        Assert.True(d.MapExists(9000));
        Assert.Equal("Isla del Tester", JsonNode.Parse(r.Cliente[9000])!["name"]!.GetValue<string>());
    }

    [Fact]
    public void El_que_no_cumple_las_reglas_se_ignora_diciendo_por_que()
    {
        File.WriteAllText(Path.Combine(Carpeta, "roto.json"), "{ esto no es json");
        Poner("otro-formato.json", new JsonObject { ["formato"] = "otra-cosa" });
        var sinCriatura = ComoLoExporta(34); sinCriatura["npcs"]!.AsArray().Add(new JsonArray(50, 50, 99999));
        Poner("criatura.json", sinCriatura);
        var fuera = ComoLoExporta(1); fuera["blocked"]!.AsArray().Add(new JsonArray(101, 5));
        Poner("fuera.json", fuera);
        var pisa = ComoLoExporta(1); pisa["nuevo"] = true;
        Poner("pisa.json", pisa);
        var salida = ComoLoExporta(1); salida["exits"]!.AsArray().Add(new JsonArray(50, 50, 0, 50, 50));
        Poner("salida.json", salida);
        var (r, log) = Preparar();
        Assert.Null(r);
        Assert.Contains("mapas/roto.json no se usa: no se pudo leer", log);
        Assert.Contains("mapas/otro-formato.json no se usa: no es un archivo del editor", log);
        Assert.Contains("la criatura 99999 (en 50,50) no existe en el juego", log);
        Assert.Contains("hay bloqueos fuera del mapa (101,5)", log);
        Assert.Contains("dice que es un mapa nuevo, pero el 1 ya existe", log);
        Assert.Contains("una salida en 50,50 no lleva a un lugar válido", log);
    }

    [Fact]
    public void Dos_archivos_del_mismo_mapa_se_usa_el_primero()
    {
        var a = ComoLoExporta(34); a["info"]!["name"] = "Nix A";
        var b = ComoLoExporta(34); b["info"]!["name"] = "Nix B";
        Poner("a.json", a); Poner("b.json", b);
        var (r, log) = Preparar();
        Assert.Equal("Nix A", JsonNode.Parse(r!.Cliente[34])!["name"]!.GetValue<string>());
        Assert.Contains("mapas/b.json no se usa: ya hay otro archivo en la carpeta con el mapa 34", log);
    }

    [Fact]
    public void El_server_los_anuncia_y_el_editor_los_conoce()
    {
        var raiz = Path.Combine(_dir, "web"); Directory.CreateDirectory(raiz);
        var cliente = new Dictionary<int, byte[]> { [34] = Encoding.UTF8.GetBytes("{}"), [7] = Encoding.UTF8.GetBytes("{}") };
        using (var cfg = JsonDocument.Parse(new StaticFileServer(7669, raiz, 7667, mapasPropios: cliente).ConfigJson))
            Assert.Equal(new[] { 7, 34 }, cfg.RootElement.GetProperty("mapasPropios").EnumerateArray().Select((x) => x.GetInt32()));
        using (var cfg = JsonDocument.Parse(new StaticFileServer(7669, raiz, 7667).ConfigJson))
            Assert.Equal(0, cfg.RootElement.GetProperty("mapasPropios").GetArrayLength());
        using var indice = JsonDocument.Parse(new DatosDelEditor(Datos.SourceDir, new[] { 34 }).Indice()!);
        Assert.Equal(new[] { 34 }, indice.RootElement.GetProperty("propios").EnumerateArray().Select((x) => x.GetInt32()));
    }

    [Fact]
    public void Un_archivo_tocado_a_mano_con_una_clave_repetida_se_ignora_y_no_tira_el_arranque()
    {
        // JsonNode lee la clave repetida sin quejarse y salta recién al usarla.
        var texto = ComoLoExporta(34).ToJsonString();
        File.WriteAllText(Path.Combine(Carpeta, "repetida.json"), texto.Replace("\"numero\":34", "\"numero\":34,\"numero\":35"));
        File.WriteAllText(Path.Combine(Carpeta, "info-repetida.json"), texto.Replace("\"name\":\"Nix\"", "\"name\":\"Nix\",\"name\":\"Otro\""));
        Poner("bueno.json", ComoLoExporta(1));
        var (r, log) = Preparar();
        Assert.Equal(new[] { 1 }, r!.Numeros);
        Assert.Contains("mapas/repetida.json no se usa", log);
        Assert.Contains("mapas/info-repetida.json no se usa", log);
    }

    [Fact]
    public void Un_numero_escrito_con_decimales_llega_entero_a_la_data()
    {
        var texto = ComoLoExporta(34).ToJsonString()
            .Replace("\"objetos\":[", "\"objetos\":[[50,50,8.0,1e0],")
            .Replace("\"npcs\":[", "\"npcs\":[[51,51,5.0e1],")
            .Replace("\"exits\":[", "\"exits\":[[52,8,1.0,50,50],")
            .Replace("\"triggers\":[", "\"triggers\":[[53,53,1.0],");
        File.WriteAllText(Path.Combine(Carpeta, "decimales.json"), texto);
        var (r, log) = Preparar();
        Assert.True(r is not null, log);
        var d = GameData.Load(null, r!.DirDeLaData);   // los cargadores leen con GetInt32: un 8.0 los hacía saltar
        Assert.Contains(d.MapObjects[34], (o) => o.X == 50 && o.Y == 50 && o.ObjIndex == 8);
        Assert.Contains(d.MapSpawns[34], (s) => s.X == 51 && s.Y == 51 && s.NpcIndex == 50);
        Assert.Equal((1, 50, 50), d.MapExits[(34, 52, 8)]);
    }

    [Fact]
    public void Una_salida_a_un_mapa_imposible_se_rechaza()
    {
        var m = ComoLoExporta(34); m["exits"]!.AsArray().Add(new JsonArray(52, 8, 40000, 50, 50));
        Poner("lejos.json", m);
        var (r, log) = Preparar();
        Assert.Null(r);
        Assert.Contains("una salida en 52,8 no lleva a un lugar válido", log);
    }

    [Fact]
    public void Con_mapas_propios_los_reload_releen_la_data_de_siempre()
    {
        Poner("nix.json", ComoLoExporta(34));
        var (r, _) = Preparar();
        var d = GameData.Load(null, r!.DirDeLaData);
        Assert.Equal(r.DirDeLaData, d.SourceDir);
        // Se borra el obj.json de la copia: si la recarga leyera de ahí, no encontraría nada.
        File.Delete(Path.Combine(r.DirDeLaData, "obj.json"));
        Assert.Equal(Datos.ItemCount, d.ReloadObjects());
    }
}
