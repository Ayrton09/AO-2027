using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// EL HOGAR ENTRE GUARDIAS (base del tester del 05/12, 1.1.18): el que puso el hogar en Ullathorpe o en Illiandor y después se hizo
/// renegado volvía con la runa, o de muerto, a una ciudad cuyos guardias lo matan. Nora tenía 823 muertes, Fiona 291 y Raisa 195. Regla
/// de la casa decidida por el autor (05/12), para todos: la vuelta va a la neutral (<c>VolverALaNeutral</c>, <c>CiudadDeLaVuelta</c>).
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

    private static byte Vuelta(byte hogar, byte bando, ServerIni? ini = null) =>
        PacketDispatcher.CiudadDeLaVuelta(hogar, bando, 20, Mundo.Value.Datos, ini ?? Mundo.Value.Ini);

    [Fact]
    public void El_renegado_con_el_hogar_en_Ullathorpe_o_en_Illiandor_lo_tiene_entre_guardias()
    {
        Assert.True(EntreGuardias(Cities.Ullathorpe, Player.StatusCriminal));
        Assert.True(EntreGuardias(Cities.Illiandor, Player.StatusCriminal));
        // En las neutrales, no.
        Assert.False(EntreGuardias(Cities.Rinkel, Player.StatusCriminal));
        Assert.False(EntreGuardias(9, Player.StatusCriminal));   // Tiama
        // Cada uno en la ciudad de su bando, tampoco; el ciudadano en la capital republicana, sí.
        Assert.False(EntreGuardias(Cities.Ullathorpe, Player.StatusCiudadano));
        Assert.False(EntreGuardias(Cities.Illiandor, Player.StatusRepublicano));
        Assert.True(EntreGuardias(Cities.Illiandor, Player.StatusCiudadano));
        Assert.False(EntreGuardias(null, Player.StatusCriminal));
    }

    [Fact]
    public void La_vuelta_del_renegado_con_el_hogar_entre_guardias_va_a_Rinkel()
    {
        Assert.Equal(Cities.Rinkel, Vuelta(Cities.Ullathorpe, Player.StatusCriminal));
        Assert.Equal(Cities.Rinkel, Vuelta(Cities.Illiandor, Player.StatusCriminal));
        // El que no tiene guardias en contra vuelve a su hogar.
        Assert.Equal(Cities.Ullathorpe, Vuelta(Cities.Ullathorpe, Player.StatusCiudadano));
        Assert.Equal((byte)9, Vuelta(9, Player.StatusCriminal));
    }

    [Fact]
    public void Con_la_regla_apagada_vuelve_a_su_hogar_como_el_original()
    {
        var apagada = ServerIni.Desde(IniFile.Parse("[INIT]\nVolverALaNeutral=0\n"), "C:\\server\\Server.ini");
        Assert.False(apagada.VolverALaNeutral);
        Assert.Equal(Cities.Ullathorpe, Vuelta(Cities.Ullathorpe, Player.StatusCriminal, apagada));
    }

    [Fact]
    public void El_muerto_que_pide_volver_revive_en_la_neutral()
    {
        var fiona = new Player
        {
            CharIndex = 1, Account = "fantasma", Name = "Fantasma", Level = 20, Hp = 0, MaxHp = 100,
            HomeCity = Cities.Ullathorpe, FactionStatus = Player.StatusCriminal,
        };
        Assert.Equal(Cities.DeadTile(Cities.Rinkel), PacketDispatcher.DondeVuelveElMuerto(fiona, Mundo.Value.Datos, Mundo.Value.Ini));
    }
}
