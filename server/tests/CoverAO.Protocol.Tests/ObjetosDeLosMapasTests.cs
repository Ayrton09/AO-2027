using CoverAO.Server.Data;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// CADA OBJETO QUE UN MAPA TRAE COLOCADO TIENE QUE TENER FICHA EN EL obj.dat.
///
/// <para><c>WorldPopulator.PlaceObjects</c> saltea en silencio un objeto sin ficha, así que una referencia rota en
/// <c>MapObjects.json</c> (un transcode que corre los índices, un obj.dat recortado) deja el mundo sin ese objeto
/// sin un solo aviso. Este test la hace visible.</para>
///
/// <para>El mapa 791 original trae ocho entradas del 492, una ranura vacía sin nombre ni gráfico
/// en los catálogos clásicos. Se omiten en MapObjects.json, igual que al poblar el mundo.</para>
/// </summary>
public class ObjetosDeLosMapasTests
{
    [Fact]
    public void CadaObjetoDeLosMapasTieneFichaEnObjDat()
    {
        var datos = GameData.Load();
        // Sin data el test pasaría sin mirar nada: que falle.
        Assert.True(datos.MapObjects.Count > 400, $"sólo hay objetos en {datos.MapObjects.Count} mapas: no se cargó MapObjects.json");
        Assert.True(datos.ItemCount > 1000, $"sólo hay {datos.ItemCount} objetos: no se cargó obj.json");

        var sinFicha = datos.MapObjects
            .SelectMany(m => m.Value.Select(o => (Mapa: m.Key, o.X, o.Y, Obj: o.ObjIndex)))
            .Where(r => datos.Obj(r.Obj) is null)
            .OrderBy(r => r).ToArray();

        Assert.True(sinFicha.Length == 0,
            "objetos de mapa sin ficha en obj.json (WorldPopulator los saltea en silencio): "
            + string.Join(", ", sinFicha.Select(r => $"mapa {r.Mapa} ({r.X},{r.Y}) obj {r.Obj}")));
    }
}
