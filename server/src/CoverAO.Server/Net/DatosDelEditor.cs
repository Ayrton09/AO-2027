using System.Text;
using System.Text.Json;

namespace CoverAO.Server.Net;

/// <summary>
/// LO QUE EL EDITOR DE MAPAS NECESITA Y EL CLIENTE NO TIENE. El <c>mapN.json</c> del cliente trae los gráficos, los bloqueos,
/// las salidas y las criaturas, pero de los objetos del mundo sólo el gráfico (no qué objeto es ni cuántos), de los triggers
/// sólo las baldosas bajo techo, las criaturas sin las que se agregaron después en la data, y de la ficha del mapa sólo el nombre y la zona. Esto lo saca de los JSON de la data
/// (<c>MapObjects</c>, <c>MapTriggers</c>, <c>MapSpawns</c>, <c>MapInfo</c>) tal como están en disco, que es lo mismo que escribe la herramienta
/// que aplica un mapa editado (<c>client-web/tools/mapas/aplicar-mapa.mjs</c>): así lo que se abre es lo que se va a guardar.
///
/// <para>Es de sólo lectura y no pide permiso: con la data que vino con el server es la misma del repositorio público. Con
/// mapas propios o la data cambiada ya no lo es, y el que no quiera mostrarla lo apaga con <c>[INIT] EditorDeMapas=0</c>
/// (<see cref="SiSeContestan"/>). Se lee la primera vez que alguien abre el editor y queda en memoria (son unos pocos MB).</para>
/// </summary>
public sealed class DatosDelEditor
{
    private readonly string? _dir;
    private readonly object _candado = new();
    private Dictionary<string, string>? _objetos, _triggers, _criaturas, _info;
    private string? _indice;
    private readonly IReadOnlyList<int> _propios;

    /// <param name="propios">Los mapas propios del server (<see cref="Data.MapasPropios"/>): el editor pide el dibujo de esos
    /// por <c>api/mapas/</c> y no por los archivos del cliente, que traen el mapa de siempre.</param>
    public DatosDelEditor(string? carpetaDeLaData, IReadOnlyList<int>? propios = null)
    {
        _dir = carpetaDeLaData;
        _propios = propios ?? Array.Empty<int>();
    }

    /// <summary>Los datos del editor si el server los contesta (<c>[INIT] EditorDeMapas</c>), o null: sin ellos
    /// <c>api/editor/</c> responde 404.</summary>
    public static DatosDelEditor? SiSeContestan(bool editorDeMapas, string? carpetaDeLaData, IReadOnlyList<int>? propios = null) =>
        editorDeMapas ? new DatosDelEditor(carpetaDeLaData, propios) : null;

    /// <summary>Los objetos, los triggers y la ficha del mapa <paramref name="numero"/>, o null si el mapa no existe.</summary>
    public string? Mapa(int numero)
    {
        if (!Cargar()) return null;
        string k = numero.ToString();
        if (!_info!.ContainsKey(k)) return null;
        return "{\"numero\":" + k
            + ",\"objetos\":" + _objetos!.GetValueOrDefault(k, "[]")
            + ",\"triggers\":" + _triggers!.GetValueOrDefault(k, "[]")
            + ",\"criaturas\":" + _criaturas!.GetValueOrDefault(k, "[]")
            + ",\"info\":" + _info[k] + "}";
    }

    /// <summary>La lista de los mapas que hay, con su nombre y zona, y el primer número libre para uno nuevo.</summary>
    public string? Indice()
    {
        if (!Cargar()) return null;
        return _indice;
    }

    private bool Cargar()
    {
        if (_dir is null) return false;
        lock (_candado)
        {
            if (_info is not null) return true;
            try
            {
                var info = Leer("MapInfo.json");
                if (info.Count == 0) return false;   // sin la ficha de los mapas no hay nada que editar
                _objetos = Leer("MapObjects.json");
                _triggers = Leer("MapTriggers.json");
                _criaturas = Leer("MapSpawns.json");
                var sb = new StringBuilder("{\"mapas\":[");
                int maximo = 0;
                bool primero = true;
                foreach (var (k, crudo) in info.OrderBy((e) => int.TryParse(e.Key, out var n) ? n : int.MaxValue))
                {
                    if (!int.TryParse(k, out var n)) continue;
                    maximo = Math.Max(maximo, n);
                    using var doc = JsonDocument.Parse(crudo);
                    string nombre = doc.RootElement.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
                    string zona = doc.RootElement.TryGetProperty("zone", out var zn) ? zn.GetString() ?? "" : "";
                    if (!primero) sb.Append(',');
                    primero = false;
                    sb.Append("{\"n\":").Append(n).Append(",\"nombre\":").Append(JsonSerializer.Serialize(nombre))
                      .Append(",\"zona\":").Append(JsonSerializer.Serialize(zona)).Append('}');
                }
                sb.Append("],\"siguiente\":").Append(maximo + 1)
                  .Append(",\"propios\":").Append(JsonSerializer.Serialize(_propios)).Append('}');
                _indice = sb.ToString();
                _info = info;
                return true;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[editor] no se pudo leer la data de los mapas: {e.Message}");
                return false;
            }
        }
    }

    /// <summary>Un JSON de la forma <c>{"N": valor}</c>, con cada valor guardado como texto crudo.</summary>
    private Dictionary<string, string> Leer(string archivo)
    {
        var ruta = Path.Combine(_dir!, archivo);
        var r = new Dictionary<string, string>();
        if (!File.Exists(ruta)) return r;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(ruta));
        foreach (var p in doc.RootElement.EnumerateObject())
            if (p.Name != "meta") r[p.Name] = p.Value.GetRawText();
        return r;
    }
}
