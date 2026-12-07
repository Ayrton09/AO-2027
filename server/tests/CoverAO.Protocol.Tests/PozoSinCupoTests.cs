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
}
