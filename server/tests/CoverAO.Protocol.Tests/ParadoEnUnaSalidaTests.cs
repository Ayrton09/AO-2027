using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// PARADO EN UNA SALIDA (base del tester de la 1.1.21, 07/12): Petra entró al mundo en (9,7) de Tiama, la esquina donde las salidas al
/// 222 de arriba y de la izquierda se cruzan, y no llegaba a ningún lado: "no llega al banquero de m218" toda la corrida.
/// </summary>
public sealed class ParadoEnUnaSalidaTests
{
    [Fact]
    public void En_la_esquina_de_las_salidas_de_Tiama_esta_encerrado_y_pisa_una_salida()
    {
        var datos = GameData.Load();
        var mapas = new Navegante(datos);
        Assert.Null(mapas.Camino(218, (9, 7), (46, 35)));   // premisa: de ahí no hay camino
        byte rumbo = mapas.RumboParaSalirDeUnaSalida(218, (9, 7));
        Assert.NotEqual(0, rumbo);
        var (dx, dy) = SentidosDelBot.Paso(rumbo);
        Assert.True(datos.MapExits.ContainsKey((218, 9 + dx, 7 + dy)));
        // En una salida con piso al lado, o fuera de una salida, no está encerrado.
        Assert.Equal(0, mapas.RumboParaSalirDeUnaSalida(218, (10, 7)));
        Assert.Equal(0, mapas.RumboParaSalirDeUnaSalida(218, (46, 35)));
    }
}
