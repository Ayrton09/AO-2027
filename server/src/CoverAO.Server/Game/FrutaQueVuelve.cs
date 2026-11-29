using CoverAO.Server.Data;

namespace CoverAO.Server.Game;

/// <summary>
/// LA FRUTA DEL BOSQUE VUELVE (pedido del tester, 28/11, decidido por el autor). Las manzanas, las sandías y las bananas que trae el mapa
/// (<c>MapObjects.json</c>) se juntan y siguen en el piso: el que las levanta se lleva lo que hay, y la baldosa no vuelve a dar hasta
/// pasados <see cref="MinutosParaVolver"/> minutos. En el original se levantaban y desaparecían hasta que se reiniciaba el servidor. Lo
/// que tira un jugador sigue como siempre: sólo cuenta la comida que está en la baldosa donde la puso el mapa.
/// </summary>
public sealed class FrutaQueVuelve
{
    /// <summary>Cuánto tarda en volver la fruta de una baldosa después de juntarla.</summary>
    public const int MinutosParaVolver = 10;

    private readonly HashSet<(short Mapa, byte X, byte Y, short Obj)> _delMapa = new();
    private readonly Dictionary<WorldPos, long> _vuelveEn = new();

    public FrutaQueVuelve(GameData datos)
    {
        foreach (var (mapa, objetos) in datos.MapObjects)
            foreach (var o in objetos)
                if (datos.Obj(o.ObjIndex) is { IsFood: true, IsPickable: true })
                    _delMapa.Add(((short)mapa, (byte)o.X, (byte)o.Y, (short)o.ObjIndex));
    }

    /// <summary>Cuántas baldosas con fruta trae el mapa.</summary>
    public int Baldosas => _delMapa.Count;

    /// <summary>¿Es la fruta que puso el mapa en esa baldosa?</summary>
    public bool EsDelMapa(WorldPos donde, short obj) => _delMapa.Contains((donde.Map, donde.X, donde.Y, obj));

    /// <summary>¿Ya volvió la fruta de esa baldosa? <paramref name="ahora"/> en milisegundos (<c>Environment.TickCount64</c>).</summary>
    public bool HayParaJuntar(WorldPos donde, long ahora) => !_vuelveEn.TryGetValue(donde, out var cuando) || ahora >= cuando;

    /// <summary>La fruta de esa baldosa se juntó: vuelve en <see cref="MinutosParaVolver"/> minutos.</summary>
    public void Juntada(WorldPos donde, long ahora) => _vuelveEn[donde] = ahora + MinutosParaVolver * 60_000L;
}
