using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// EL ARRUINADO SIN NADA FLOJO CAZA IGUAL (decisión del autor, 05/12): los Ladrones de Tiama de la base del tester, sin plata ni pociones,
/// no tenían presa en la isla. Con la regla, en 15 minutos a x50 la copia de Tania pasó de 5 a 121 mil monedas (corrida `isla2`).
/// </summary>
public sealed class ArruinadoSinNadaFlojoTests
{
    private static readonly Lazy<(GameData Datos, Navegante Mapas, ServerIni Ini)> Mundo = new(() =>
    {
        var datos = GameData.Load();
        var ruta = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo");
        return (datos, new Navegante(datos), ServerIni.Cargar(ruta));
    });

    private const short LoboInvernal = 580;

    /// <summary>Tadeo: Ladrón de nivel 20 con 225 de vida, sin pociones.</summary>
    private static bool HayPresaFlojaDesde(WorldPos donde)
    {
        var (datos, mapas, ini) = Mundo.Value;
        return Bot.HayPresaFloja(mapas, donde.Map, ((byte)donde.X, (byte)donde.Y),
            f => Bot.EsPresaPara(datos.Npc((short)f), 225, 20, conPociones: false, curaVeneno: false),
            m => Bot.PuedeEntrar(20, m, datos, ini));
    }

    [Fact]
    public void En_la_isla_de_Tiama_el_Lobo_Invernal_es_presa_con_pociones_y_peligroso_sin()
    {
        var lobo = Mundo.Value.Datos.Npc(LoboInvernal);
        Assert.Equal("Lobo Invernal", lobo?.Name?.Trim());
        Assert.True(Bot.EsPeligrosoPara(lobo, 225, 20, conPociones: false, curaVeneno: false));
        Assert.True(Bot.EsPresaPara(lobo, 225, 20, conPociones: true, curaVeneno: false));
    }

    [Fact]
    public void Desde_Tiama_no_hay_presa_floja_y_desde_Rinkel_si()
    {
        Assert.False(HayPresaFlojaDesde(Cities.SpawnTile(9)));             // Tiama
        Assert.True(HayPresaFlojaDesde(Cities.SpawnTile(Cities.Rinkel)));
    }

    [Fact]
    public void Solo_cuenta_el_que_no_tiene_plata_ni_pociones()
    {
        Assert.True(Bot.SinPlataNiPociones(pociones: 0, plata: 5));
        Assert.False(Bot.SinPlataNiPociones(pociones: Bot.PocionesParaPelear, plata: 5));
        Assert.False(Bot.SinPlataNiPociones(pociones: 0, plata: Bot.PlataDelPozo));
    }
}
