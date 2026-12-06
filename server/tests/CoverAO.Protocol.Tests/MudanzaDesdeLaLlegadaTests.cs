using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// LA MUDANZA MIDE DESDE LA LLEGADA DE LA CIUDAD, NO DESDE EL SACERDOTE (base del tester de la 1.1.18, 05/12): 22 bots con el hogar en
/// Tiama, parados en la isla. El sacerdote de Rinkel está detrás de puertas cerradas, y desde ahí el navegante no encuentra coto: la
/// cuenta daba 0 y ninguna ciudad le ganaba a Tiama.
/// </summary>
public sealed class MudanzaDesdeLaLlegadaTests
{
    [Fact]
    public void Desde_el_sacerdote_de_Rinkel_no_se_ve_coto_y_desde_la_llegada_si()
    {
        var datos = GameData.Load();
        var mapas = new Navegante(datos);
        var ini = ServerIni.Cargar(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo"));
        const int nivel = 22, vida = 250;
        var cruza = Bot.SeCruzaBuscando(datos, ini, Player.StatusCriminal, nivel, vida, true, true);
        int Rinde(int f) => Bot.EsPresaPara(datos.Npc((short)f), vida, nivel, true, true) ? (int)(datos.Npc((short)f)?.GiveExp ?? 0) : 0;
        var rinkel = Cities.SpawnTile(Cities.Rinkel);
        var cura = datos.MapSpawns[rinkel.Map].First(s => datos.Npc((short)s.NpcIndex)?.NpcType == 1);

        var desdeElSacerdote = mapas.CotoQueMasSuma(rinkel.Map, ((byte)cura.X, (byte)cura.Y), Rinde, 4, cruza);
        var desdeLaLlegada = mapas.CotoQueMasSuma(rinkel.Map, ((byte)rinkel.X, (byte)rinkel.Y), Rinde, 4, cruza);

        Assert.True(desdeElSacerdote is null or { Suma: 0 }, $"premisa: el sacerdote está encerrado ({desdeElSacerdote})");
        Assert.True(desdeLaLlegada is { Suma: > 0 });
    }

    [Fact]
    public void De_Tiama_a_Rinkel_el_pase_que_sirve_es_el_directo_y_nunca_el_que_deja_entre_guardias()
    {
        var datos = GameData.Load();
        var ini = ServerIni.Cargar(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo"));
        Func<int, bool> Guardias(byte bando) => m => Bot.HayGuardiaQueVaPor(m, bando, 20, datos, ini);
        // Los dos son pases de Tiama (217) a la tierra de Rinkel: 1860 desembarca en Ullathorpe y 1008 en Rinkel.
        Assert.True(Bot.EsPaseA(datos, 1860, 217, 20) && Bot.EsPaseA(datos, 1008, 217, 20));
        foreach (byte bando in new[] { Player.StatusCriminal, Player.StatusCiudadano })
        {
            Assert.True(Bot.PaseQueSirve(datos, 1008, 217, 20, Guardias(bando)));
            Assert.False(Bot.PaseQueSirve(datos, 1860, 217, 20, Guardias(bando)));
        }
        // Y para el renegado hay cómo cruzar a la tierra de Rinkel sin desembarcar entre guardias.
        Assert.True(Bot.HayPaseSinGuardias(datos, 218, 20, Guardias(Player.StatusCriminal)));
        // Sin pase directo y con guardias en todos los que hay, ninguno.
        Assert.False(Bot.HayPaseSinGuardias(datos, 218, 20, _ => true));
    }
}
