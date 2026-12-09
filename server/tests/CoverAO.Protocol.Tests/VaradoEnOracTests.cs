using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// VARADO DONDE NO LO ATIENDE NADIE (base del tester de la 1.1.21, 07/12): Rocío, ciudadana sin runa y con 300 monedas, en Orac, donde al
/// ciudadano no le vende nadie y el pase a Rinkel cuesta 12.000. El bot no compra un pase a una tierra así, y si queda varado el
/// pirata lo cruza gratis.
/// </summary>
public sealed class VaradoEnOracTests
{
    [Fact]
    public void A_la_ciudadana_en_Orac_no_la_atiende_nadie_y_en_Rinkel_y_Tiama_si()
    {
        var datos = GameData.Load();
        var ini = ServerIni.Cargar(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo"));
        Assert.True(Bot.TierraQueNoLoAtiende(datos, ini, 180, Player.StatusCiudadano));
        Assert.True(Bot.TierraQueNoLoAtiende(datos, ini, 181, Player.StatusCiudadano));
        Assert.False(Bot.TierraQueNoLoAtiende(datos, ini, 20, Player.StatusCiudadano));
        Assert.False(Bot.TierraQueNoLoAtiende(datos, ini, 218, Player.StatusCiudadano));
        // El pase del pirata de Orac a Rinkel lo deja donde la atienden.
        Assert.True(datos.Obj(34) is { ObjType: 36, PasajeHastaMap: var h } && !Bot.TierraQueNoLoAtiende(datos, ini, h, Player.StatusCiudadano));
    }

    [Fact]
    public void En_el_oceano_abierto_la_runa_no_saca_al_varado_y_en_Tiama_si()
    {
        var datos = GameData.Load();
        // Petra en `arreglo0712j`: "varado en m400 donde no lo atienden: usa la runa", tres veces, sin moverse.
        Assert.False(Bot.LaRunaLoSacaDe(datos, 400, (91, 93), vivo: true));
        Assert.False(Bot.LaRunaLoSacaDe(datos, 401, (50, 50), vivo: true));
        Assert.True(Bot.LaRunaLoSacaDe(datos, 218, (63, 67), vivo: true));
        Assert.True(Bot.LaRunaLoSacaDe(datos, 400, (91, 93), vivo: false));
    }

    [Fact]
    public void En_Tiama_no_hay_presa_con_menos_de_200_de_vida_y_alrededor_de_Rinkel_si()
    {
        var datos = GameData.Load();
        var ini = ServerIni.Cargar(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo"));
        // Duna (198) e Ilse (179) en la base del tester; Mirta (211) y Enzo (231) sí cazan Lobos Invernales.
        Assert.True(Bot.NadaQueCazarEnSuTierra(datos, ini, 218, 20, 198));
        Assert.True(Bot.NadaQueCazarEnSuTierra(datos, ini, 218, 20, 179));
        Assert.False(Bot.NadaQueCazarEnSuTierra(datos, ini, 218, 20, 211));
        Assert.False(Bot.NadaQueCazarEnSuTierra(datos, ini, 20, 20, 179));
        Assert.False(Bot.NadaQueCazarEnSuTierra(datos, ini, 99, 20, 198));
    }

    [Fact]
    public void Rocio_encerrada_en_la_casa_de_Orac_llega_al_pirata_abriendo_una_puerta()
    {
        var datos = GameData.Load();
        var mapas = new Navegante(datos);
        Assert.Null(mapas.PuertaHacia(180, 181, (18, 67)));   // premisa: con las puertas cerradas no llega
        Assert.Contains(new (byte, byte)[] { (18, 75), (20, 75), (23, 75), (25, 75) },
                        p => mapas.AbrirlaDaSalidaHacia(180, (18, 67), p, 181, null, null));
    }
}
