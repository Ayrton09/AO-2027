using System.Reflection;
using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// EL ARMA ES ESENCIAL PARA EL QUE PELEA A MANO LIMPIA (base del tester de la 1.1.18, 06/12): Tadeo, Ladrón de nivel 20 con Armas 50 y
/// Wrestling 3, sin arma, 0 monedas encima y 65 en la bóveda, en Tiama. Las 65 eran la reserva para volver a vestirse y lo del arma
/// salía de lo que sobraba después de las pociones: contaba 0 y la Daga del Herrero de Tiama cuesta 20.
/// </summary>
public sealed class ArmaEsencialTests
{
    [Fact]
    public void Sin_arma_ni_nudillos_y_sin_hechizos_el_arma_es_esencial()
    {
        Assert.True(Bot.ElArmaEsEsencial(tiraConArco: false, peleaConHechizos: false, tieneConQuePegar: false, nivel: 20, armaMasBarata: 20));
        Assert.True(Bot.ElArmaEsEsencial(false, false, false, GameLimits.NewbieMaxLevel + 1, 20));
        // El que tira con arco, el que pelea con hechizos, el que ya tiene con qué pegar, el novato y el que no tiene ninguna a la venta, no.
        Assert.False(Bot.ElArmaEsEsencial(true, false, false, 20, 20));
        Assert.False(Bot.ElArmaEsEsencial(false, true, false, 20, 20));
        Assert.False(Bot.ElArmaEsEsencial(false, false, true, 20, 20));
        Assert.False(Bot.ElArmaEsEsencial(false, false, false, GameLimits.NewbieMaxLevel, 20));
        Assert.False(Bot.ElArmaEsEsencial(false, false, false, 20, int.MaxValue));
    }

    [Fact]
    public void Los_hibridos_con_mana_pelean_con_el_arma_y_los_magos_con_hechizos()
    {
        foreach (byte clase in new[] { GameLimits.ClaseClerigo, GameLimits.ClaseBardo, GameLimits.ClasePaladin, GameLimits.ClaseAsesino,
                                       GameLimits.ClaseLadron, GameLimits.ClaseGuerrero })
            Assert.False(Bot.PeleaConHechizos(clase));
        foreach (byte clase in new[] { GameLimits.ClaseMago, GameLimits.ClaseDruida, GameLimits.ClaseNigromante })
            Assert.True(Bot.PeleaConHechizos(clase));
    }

    [Fact]
    public void La_comida_y_las_pociones_le_dejan_el_precio_del_arma_y_el_colchon_si_alcanza_para_comer()
    {
        Assert.Equal(24, Bot.LoQueSeGuardaParaElArma(esencial: true, armaMasBarata: 20, plata: 65, reservaDeLaPanza: 30, colchon: 4));
        // Si no alcanza para las dos cosas, primero come.
        Assert.Equal(0, Bot.LoQueSeGuardaParaElArma(true, 20, 50, 30, 4));
        Assert.Equal(0, Bot.LoQueSeGuardaParaElArma(false, 20, 65, 30, 4));
        Assert.Equal(0, Bot.LoQueSeGuardaParaElArma(true, int.MaxValue, 65, 30, 4));
    }

    [Fact]
    public void Despues_de_comprar_hasta_lo_guardado_le_queda_justo_para_la_Daga()
    {
        // Lo que le deja cualquier compra con la comida y la bebida ya cubiertas es lo guardado, y con eso paga la Daga apartando el colchón.
        int guardado = Bot.LoQueSeGuardaParaElArma(true, 20, 65, 0, 4);
        Assert.True(Bot.PlataQueSobra(guardado, reservaDeLaPanza: 0, cuestaLaHerramienta: 0, colchon: 4) >= 20);
    }

    [Fact]
    public void Con_el_arma_esencial_el_banco_no_guarda_las_65_para_vestirse()
    {
        // Lo que pasaba: con una reserva para vestirse de más de 65, no retiraba nada.
        Assert.Equal(0, Bot.LoQueRetira(65, desnudo: false, reserva: 70));
        // Con la ropa o el arma esenciales, como el desnudo: si lo que queda no alcanza para la reserva, retira todo.
        Assert.Equal(65, Bot.LoQueRetira(65, desnudo: true, reserva: 70));
    }

    private static readonly GameData Datos = GameData.Load();
    private const BindingFlags Privado = BindingFlags.Instance | BindingFlags.NonPublic;
    private const short Vestimentas = 35, Daga = 15;

    /// <summary>Tadeo: Ladrón de nivel 20 en Tiama, con las Vestimentas puestas, 0 encima y 65 en la bóveda.</summary>
    private static (Bot Bot, SentidosDelBot Sentidos) Tadeo(bool conDaga, int oro = 0, int banco = 65, byte clase = GameLimits.ClaseLadron,
                                                             int mana = 0)
    {
        var s = new SentidosDelBot { MiNombre = "Lira" };
        var yo = new Player
        {
            CharIndex = 500, Name = "Lira", Account = "lira_test", Pos = new WorldPos(218, 46, 40), Level = 20,
            FactionStatus = Player.StatusCriminal, MaxHp = 225, Hp = 225, MaxStamina = 300, Stamina = 300, Class = clase,
            MaxMana = mana, Mana = mana,
        };
        s.Recibir(ServerMessages.UserIndexInServer(500));
        s.Recibir(ServerMessages.ChangeMap(218));
        s.Recibir(ServerMessages.CharacterCreate(yo));
        s.Recibir(ServerMessages.UpdateUserStats(yo));
        s.Recibir(ServerMessages.UpdateGold(oro));
        s.Recibir(ServerMessages.BankInit(true, banco));
        s.Recibir(ServerMessages.ChangeInventorySlot(1, Vestimentas, 1, true, 0, 1));
        if (conDaga) s.Recibir(ServerMessages.ChangeInventorySlot(2, Daga, 1, false, 0, 1));
        var bot = new Bot("Lira", null, new EntornoDeBots(null!, new ServerIni(), 0, 0, Datos, new Navegante(Datos), null!), 1);
        typeof(Bot).GetField("_clase", Privado)!.SetValue(bot, clase);
        typeof(Bot).GetField("_raza", Privado)!.SetValue(bot, (byte)6);
        typeof(Bot).GetField("_genero", Privado)!.SetValue(bot, (byte)1);
        return (bot, s);
    }

    private static int Llamar(Bot bot, string metodo, SentidosDelBot s) =>
        (int)typeof(Bot).GetMethod(metodo, Privado, [typeof(SentidosDelBot)])!.Invoke(bot, [s])!;

    [Fact]
    public void Tadeo_sin_arma_cuenta_las_65_de_la_boveda_y_le_alcanza_para_la_Daga()
    {
        var (bot, s) = Tadeo(conDaga: false);
        Assert.Equal(20, Llamar(bot, "ElArmaMasBarata", s));
        // Premisa: la reserva para vestirse se come las 65 (con la ropa más barata de su raza, 41, más comer y tomar desde cero).
        Assert.True(Llamar(bot, "ReservaParaVestirse", s) >= 65);
        Assert.Equal(65, Llamar(bot, "LoQueSePuedeRetirar", s));
        Assert.True(Llamar(bot, "PlataParaElArma", s) >= 20);
        Assert.True(Llamar(bot, "PlataParaElEquipo", s) < 20);
    }

    [Fact]
    public void Con_la_Daga_en_la_mochila_la_boveda_vuelve_a_guardar_lo_de_vestirse()
    {
        var (bot, s) = Tadeo(conDaga: true);
        Assert.Equal(0, Llamar(bot, "LoQueSePuedeRetirar", s));
        Assert.Equal(Llamar(bot, "PlataParaElEquipo", s), Llamar(bot, "PlataParaElArma", s));
    }

    [Fact]
    public async Task Con_la_plata_de_las_pociones_compra_la_mas_barata_y_no_la_que_mas_pega()
    {
        // Con 1000 encima y sin pociones, lo que sobra para el equipo no alcanza ni para la Daga: la plata de las pociones paga la más
        // barata, no la Daga +2 de 800, que también podría pagar.
        var (bot, s) = Tadeo(conDaga: false, oro: 1000, banco: 0);
        Assert.True(Llamar(bot, "PlataParaElEquipo", s) < 20);
        Assert.True(Llamar(bot, "PlataParaLaRopa", s) >= 800);
        const byte RanuraDeLaDaga = 1, RanuraDeLaDagaMas2 = 2;
        s.Recibir(ServerMessages.ChangeNpcInventorySlot(RanuraDeLaDaga, 100, 20, Daga));
        s.Recibir(ServerMessages.ChangeNpcInventorySlot(RanuraDeLaDagaMas2, 100, 800, 365));
        s.Recibir(ServerMessages.CommerceInit());
        var transporte = new TransporteDeBot("Lira");
        var compra = (Task<bool>)typeof(Bot).GetMethod("ComprarElArmaDelCaminoAsync", Privado)!
            .Invoke(bot, [transporte, s, CancellationToken.None])!;
        using var corte = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var b = new byte[64];
        int n = await transporte.ReceiveAsync(b, corte.Token);
        Assert.True(n >= 2);
        Assert.Equal((byte)ClientPacketId.CommerceBuy, (byte)(b[0] ^ transporte.Clave));
        Assert.Equal(RanuraDeLaDaga, (byte)(b[1] ^ transporte.Clave));
        await compra.WaitAsync(TimeSpan.FromSeconds(4));
    }

    [Theory]
    [InlineData(GameLimits.ClasePaladin, true)]
    [InlineData(GameLimits.ClaseClerigo, true)]
    [InlineData(GameLimits.ClaseMago, false)]
    public void Con_mana_el_hibrido_sin_arma_la_necesita_y_el_mago_no(byte clase, bool esencial)
    {
        var (bot, s) = Tadeo(conDaga: false, clase: clase, mana: 500);
        Assert.True(s.UsaMana);
        Assert.Equal(esencial, (bool)typeof(Bot).GetMethod("ArmaEsEsencial", Privado, [typeof(SentidosDelBot)])!.Invoke(bot, [s])!);
    }
}
