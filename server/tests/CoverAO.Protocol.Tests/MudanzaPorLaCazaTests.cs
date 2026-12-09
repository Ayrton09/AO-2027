using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// LA MUDANZA POR LA CAZA QUE LE TOCA (base del tester de la 1.1.21, 07/12): 22 bots con el hogar en Tiama y 86 en Rinkel. Por la cuenta
/// de bots nadie se iba de la isla, y ahí casi no cazaban. Se muda si otra ciudad le da el doble de plazas de caza por bot, y la mudanza a
/// la que tiene menos bots no lo lleva adonde le tocan menos.
/// </summary>
public sealed class MudanzaPorLaCazaTests(ITestOutputHelper salida)
{
    [Fact]
    public void Se_muda_adonde_le_tocan_el_doble_de_plazas_aunque_haya_mas_bots()
    {
        var candidatas = new[] { (20, (byte)5, 120), (112, (byte)12, 6) };
        var bots = new Dictionary<byte, int> { [9] = 21, [5] = 86, [12] = 4 };
        // En la suya, 10 plazas para 22: 0,45 por bot. Rinkel, 120 para 87: 1,38. Nueva Esperanza, 6 para 5: 1,2.
        Assert.Equal((20, (byte)5), Bot.CiudadConMasPlazas(candidatas, 9, 10, bots));
        // Con menos del doble, se queda.
        Assert.Null(Bot.CiudadConMasPlazas(candidatas, 9, 30, bots));
        // Sin plazas en ninguna, tampoco.
        Assert.Null(Bot.CiudadConMasPlazas(new[] { (20, (byte)5, 0) }, 9, 0, bots));
        // La suya no cuenta como candidata.
        Assert.Null(Bot.CiudadConMasPlazas(new[] { (218, (byte)9, 500) }, 9, 10, bots));
    }

    [Fact]
    public void La_mudanza_a_la_que_tiene_menos_bots_no_va_adonde_le_tocan_menos_plazas()
    {
        // Desde Rinkel (120 plazas, 86 bots más él) a Tiama (10 plazas, 21 bots): 0,45 contra 1,38, no.
        Assert.False(Bot.NoPierdePlazas(10, 21, 120, 86));
        // A una con más plazas por bot, sí; e iguales, también.
        Assert.True(Bot.NoPierdePlazas(60, 10, 120, 86));
        Assert.True(Bot.NoPierdePlazas(10, 9, 10, 9));
    }

    [Fact]
    public void Alrededor_de_Rinkel_hay_mucha_mas_caza_que_alrededor_de_Tiama()
    {
        var datos = GameData.Load();
        var mapas = new Navegante(datos);
        var ini = ServerIni.Cargar(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo"));
        const int nivel = 22, vida = 250;
        var cruza = Bot.SeCruzaBuscando(datos, ini, Player.StatusCiudadano, nivel, vida, true, true);
        Func<int, bool> esPresa = f => Bot.EsPresaPara(datos.Npc((short)f), vida, nivel, true, true);
        int Plazas(byte ciudad)
        {
            var llegada = Cities.SpawnTile(ciudad);
            return Bot.PlazasDeCaza(datos, mapas, llegada.Map, ((byte)llegada.X, (byte)llegada.Y), esPresa,
                                    m => !Bot.HayGuardiaQueVaPor(m, Player.StatusCiudadano, nivel, datos, ini), cruza, 4);
        }
        int tiama = Plazas(9), rinkel = Plazas(Cities.Rinkel);
        salida.WriteLine($"plazas: Tiama {tiama}, Rinkel {rinkel}");
        Assert.True(tiama > 0, "premisa: en la isla se caza");
        // Con los hogares de la base del tester (21 más en Tiama, 86 más en Rinkel), Rinkel le da el doble por bot.
        Assert.True(Bot.PlazasPorBot(rinkel, 86) >= 2 * Bot.PlazasPorBot(tiama, 21), $"Tiama {tiama}, Rinkel {rinkel}");
    }

    [Fact]
    public void De_Illiandor_a_Suramei_se_llega_a_pie_sin_el_dungeon_de_novatos_pero_lejos()
    {
        var datos = GameData.Load();
        var mapas = new Navegante(datos);
        var ini = ServerIni.Cargar(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo"));
        var illiandor = Cities.SpawnTile(Cities.Illiandor);
        const int suramei = 184;
        Assert.True(datos.MismaTierra(illiandor.Map, suramei), "premisa: la misma tierra, sin pase");
        var camino = mapas.PuertaHacia(illiandor.Map, suramei, ((byte)illiandor.X, (byte)illiandor.Y),
                                       pisable: m => Bot.PuedeEntrar(22, m, datos, ini), topeDeSaltos: Bot.SaltosHastaElHogarNuevo);
        Assert.True(camino is { Saltos: > Navegante.TopeDeMapas }, $"camino: {camino}");
    }

    [Fact]
    public void De_Illiandor_a_Suramei_sin_lo_que_lo_mata_de_dos_golpes_llega_con_201_de_vida_y_no_con_167()
    {
        // `suramei0912a`: Xena (nivel 20, 201 de vida) llegó por la costa y el Bosque de Suramei; Queralt (nivel 17, 167) cortó el viaje en
        // el Sendero del este, a tiro de un Ent. Chela y Flora (nivel 24) llegaron.
        var datos = GameData.Load();
        var mapas = new Navegante(datos);
        var ini = ServerIni.Cargar(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo"));
        var illiandor = Cities.SpawnTile(Cities.Illiandor);
        bool Llega(int nivel, int vida) =>
            Bot.SeLlegaSinPeligro(datos, mapas, illiandor.Map, ((byte)illiandor.X, (byte)illiandor.Y), 184, m => Bot.PuedeEntrar(nivel, m, datos, ini),
                                  Bot.PorElCaminoDeSiempre(datos, m => Bot.PuedeEntrar(nivel, m, datos, ini), _ => true, 184, vida, false));
        Assert.True(Llega(20, 201));
        Assert.True(Llega(24, 260));
        Assert.False(Llega(17, 167));
        Assert.False(Llega(19, 174));
    }
}
