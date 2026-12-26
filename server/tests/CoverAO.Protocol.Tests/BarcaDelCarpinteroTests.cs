using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;

namespace CoverAO.Protocol.Tests;

public sealed class BarcaDelCarpinteroTests
{
    private static readonly GameData Datos = GameData.Load();
    private static readonly Navegante Mapas = new(Datos);
    private const short Barca = 474;

    private static (Bot, SentidosDelBot) Carpintero(bool tocaBarco)
    {
        // La primera tirada del lote es la del barco. Elegir el turno sin depender de una semilla del runtime.
        int semilla = Enumerable.Range(0, 256).First(i => (new Random(i).Next(Bot.BarcoCadaTantosLotes) == 0) == tocaBarco);
        var p = new Player { Name = "Osmar", Account = "prueba", CharIndex = 1, Level = 30 };
        p.Skills[GameLimits.SkillCarpinteria] = 63;
        p.Skills[GameLimits.SkillNavegacion] = 40;
        var s = new SentidosDelBot { MiNombre = p.Name };
        s.Recibir(ServerMessages.UpdateUserStats(p));
        s.Recibir(ServerMessages.SendSkills(p.Skills));
        s.Recibir(ServerMessages.ChangeInventorySlot(1, GameLimits.WoodObj, 10_000, false, 0, 1));
        return (new Bot(p.Name, null, new EntornoDeBots(null!, new ServerIni(), 0, 0, Datos, Mapas, null!), semilla), s);
    }

    [Fact]
    public void La_barca_personal_no_completa_el_lote_de_venta()
    {
        var (bot, s) = Carpintero(tocaBarco: true);
        s.Recibir(ServerMessages.ChangeInventorySlot(2, Barca, 1, false, 0, 1));
        Assert.Equal(2, bot.Barco(s));
        Assert.Equal(0, bot.CantidadParaSubastar(s, Barca, 1));
        Assert.Equal(Barca, bot.LoteDeCarpinteria(s));
        Assert.Equal(10_000, bot.LenaDelLote(s));
        Assert.Equal(Barca, bot.LoteDeCarpinteria(s));

        s.Recibir(ServerMessages.ChangeInventorySlot(2, Barca, 2, false, 0, 1));
        Assert.Equal(1, bot.CantidadParaSubastar(s, Barca, 2));
        Assert.True(Datos.Obj(bot.LoteDeCarpinteria(s)!.Value)!.IsAmmo);
    }

    [Fact]
    public void La_barca_publicada_cuenta_y_la_del_otro_vendedor_no()
    {
        var (bot, s) = Carpintero(tocaBarco: true);
        s.Recibir(ServerMessages.ChangeInventorySlot(2, Barca, 1, false, 0, 1));
        s.Recibir(ServerMessages.SubastasLista(true, [new(1, Barca, 1, 75_000, 97_500, "Aldo", 60, "")]));
        Assert.Equal(Barca, bot.LoteDeCarpinteria(s));
        s.Recibir(ServerMessages.SubastasLista(true, [new(2, Barca, 1, 75_000, 97_500, "Osmar", 60, "")]));
        Assert.True(Datos.Obj(bot.LoteDeCarpinteria(s)!.Value)!.IsAmmo);
    }

    [Fact]
    public void Fabricar_la_propia_no_obliga_a_fabricar_otra_para_vender()
    {
        var (bot, s) = Carpintero(tocaBarco: false);
        Assert.Equal(Barca, bot.LoteDeCarpinteria(s));
        s.Recibir(ServerMessages.ChangeInventorySlot(2, Barca, 1, false, 0, 1));
        Assert.True(Datos.Obj(bot.LoteDeCarpinteria(s)!.Value)!.IsAmmo);
    }
}
