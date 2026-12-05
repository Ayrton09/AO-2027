using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// EL HOGAR ENTRE GUARDIAS (base del tester del 05/12, 1.1.18): el renegado que puso el hogar en Ullathorpe o en Illiandor antes de serlo
/// volvía con la runa, o de muerto, a una ciudad cuyos guardias lo matan. Nora tenía 823 muertes, Fiona 291 y Raisa 195.
/// </summary>
public sealed class HogarEntreGuardiasTests
{
    private static readonly Lazy<(GameData Datos, ServerIni Ini)> Mundo = new(() =>
    {
        var datos = GameData.Load();
        var ruta = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo");
        return (datos, ServerIni.Cargar(ruta));
    });

    private static bool EntreGuardias(byte? ciudad, byte bando) =>
        Bot.HogarEntreGuardias(ciudad, m => Bot.HayGuardiaQueVaPor(m, bando, 20, Mundo.Value.Datos, Mundo.Value.Ini));

    [Fact]
    public void El_renegado_con_el_hogar_en_Ullathorpe_o_en_Illiandor_lo_tiene_entre_guardias()
    {
        Assert.True(EntreGuardias(Cities.Ullathorpe, Player.StatusCriminal));
        Assert.True(EntreGuardias(Cities.Illiandor, Player.StatusCriminal));
        // En las neutrales, no.
        Assert.False(EntreGuardias(Cities.Rinkel, Player.StatusCriminal));
        Assert.False(EntreGuardias(9, Player.StatusCriminal));   // Tiama
    }

    [Fact]
    public void Cada_uno_en_la_ciudad_de_su_bando_no()
    {
        Assert.False(EntreGuardias(Cities.Ullathorpe, Player.StatusCiudadano));
        Assert.False(EntreGuardias(Cities.Illiandor, Player.StatusRepublicano));
        // El ciudadano en la capital republicana, sí.
        Assert.True(EntreGuardias(Cities.Illiandor, Player.StatusCiudadano));
        // Sin hogar conocido, nada.
        Assert.False(EntreGuardias(null, Player.StatusCriminal));
    }

    [Fact]
    public void Para_el_renegado_las_ciudades_de_hogar_son_las_neutrales()
    {
        // Lo que busca de muerto para revivir y cambiar el hogar: ver `BuscarSacerdoteAsync`.
        Assert.False(PacketDispatcher.PuedeSerHogarDe(Cities.SpawnTile(Cities.Ullathorpe).Map, Player.StatusCriminal));
        Assert.True(PacketDispatcher.PuedeSerHogarDe(Cities.SpawnTile(Cities.Rinkel).Map, Player.StatusCriminal));
    }
}
