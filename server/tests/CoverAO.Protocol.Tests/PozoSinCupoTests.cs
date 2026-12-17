using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// EL QUE NO TIENE PARA COMER CAZA AUNQUE EL COTO TENGA SU CUPO DE BOTS (base del tester de la 1.1.21, 07/12): con 184 bots, los mapas con
/// presas para los que no tenían plata ni préstamo ya estaban llenos, y se quedaban parados en el pueblo. Y no vuelve al mostrador de comidas
/// con la misma plata con la que no le alcanzó.
/// </summary>
public sealed class PozoSinCupoTests
{
    [Fact]
    public void Sin_plata_y_sin_comida_o_bebida_caza_sin_mirar_el_cupo()
    {
        Assert.True(Bot.CazaSinMirarElCupo(5, faltaComida: true, faltaBebida: false));
        Assert.True(Bot.CazaSinMirarElCupo(0, faltaComida: false, faltaBebida: true));
        // Con plata, o con qué comer y tomar, el cupo vale como siempre.
        Assert.False(Bot.CazaSinMirarElCupo(Bot.PlataDelPozo, faltaComida: true, faltaBebida: true));
        Assert.False(Bot.CazaSinMirarElCupo(5, faltaComida: false, faltaBebida: false));
    }

    [Fact]
    public void No_vuelve_al_mostrador_con_la_misma_plata_con_la_que_no_le_alcanzo()
    {
        Assert.False(Bot.VuelveAlMostrador(5, 5));
        Assert.False(Bot.VuelveAlMostrador(3, 5));
        Assert.True(Bot.VuelveAlMostrador(6, 5));
        Assert.True(Bot.VuelveAlMostrador(5, -1));
    }

    [Fact]
    public void Para_el_pase_tira_lo_que_menos_vale_en_total_y_nunca_lo_puesto_ni_lo_que_le_sirve()
    {
        var datos = GameData.Load();
        var mochila = new (byte, short, short, bool)[]
        {
            (1, 1144, 1, true),     // Martillo de Guerra, puesto
            (2, 38, 9000, false),   // Poción Roja
            (3, 26, 6000, false),   // Pollo
            (4, 1600, 1, false),    // Runa
            (5, 1343, 1, false),    // Montura
            (6, 414, 5632, false),  // Piel de Lobo
            (7, 2, 5, false),       // Espada Larga
            (8, 887, 8, false),     // Olla
            (9, 58, 9000, false),   // Leña
        };
        long Total(byte r) { var m = mochila.First(x => x.Item1 == r); return (long)datos.Obj(m.Item2)!.Value * m.Item3; }
        var tira = Bot.LoQueTiraParaElPase(datos, mochila, _ => false);
        Assert.NotNull(tira);
        Assert.Contains(tira.Value, new byte[] { 6, 7, 8, 9 });
        Assert.True(new byte[] { 6, 7, 8, 9 }.All(r => Total(tira.Value) <= Total(r)));
        // Lo de su oficio no se tira.
        Assert.NotEqual((byte?)tira, Bot.LoQueTiraParaElPase(datos, mochila, o => o == mochila.First(x => x.Item1 == tira.Value).Item2));
        // Con sólo lo puesto y lo que le sirve, nada.
        Assert.Null(Bot.LoQueTiraParaElPase(datos, mochila.Take(5), _ => false));
    }

    [Fact]
    public void Al_bot_sin_nada_y_sin_comer_el_banquero_le_presta_otra_vez_cada_media_hora()
    {
        const long media = CoverAO.Server.Game.PrestamoDelBanco.EntrePrestamosDeBotMs;
        Assert.True(CoverAO.Server.Game.PrestamoDelBanco.LePrestaAlBot(300, 20, 5, 0, sinComerOTomar: true, long.MaxValue));
        Assert.True(CoverAO.Server.Game.PrestamoDelBanco.LePrestaAlBot(300, 20, 5, 0, sinComerOTomar: true, media));
        // Antes de la media hora, con plata, comiendo, novato o con el préstamo apagado, no.
        Assert.False(CoverAO.Server.Game.PrestamoDelBanco.LePrestaAlBot(300, 20, 5, 0, sinComerOTomar: true, media - 1));
        Assert.False(CoverAO.Server.Game.PrestamoDelBanco.LePrestaAlBot(300, 20, 60, 40, sinComerOTomar: true, long.MaxValue));
        Assert.False(CoverAO.Server.Game.PrestamoDelBanco.LePrestaAlBot(300, 20, 5, 0, sinComerOTomar: false, long.MaxValue));
        Assert.False(CoverAO.Server.Game.PrestamoDelBanco.LePrestaAlBot(300, 14, 5, 0, sinComerOTomar: true, long.MaxValue));   // desde el 15 sí: ver `PasoElNovato`
        Assert.False(CoverAO.Server.Game.PrestamoDelBanco.LePrestaAlBot(0, 20, 5, 0, sinComerOTomar: true, long.MaxValue));
    }

    [Fact]
    public void El_que_ya_debe_vuelve_a_pedir_prestado_solo_con_hambre_o_sed()
    {
        Assert.True(Bot.VuelveAPedirPrestado(debe: false, conHambre: false, conSed: false));
        Assert.False(Bot.VuelveAPedirPrestado(debe: true, conHambre: false, conSed: false));
        Assert.True(Bot.VuelveAPedirPrestado(debe: true, conHambre: true, conSed: false));
        Assert.True(Bot.VuelveAPedirPrestado(debe: true, conHambre: false, conSed: true));
    }
}
