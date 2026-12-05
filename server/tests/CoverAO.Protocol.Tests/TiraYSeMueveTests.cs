using CoverAO.Server.Net;
using Xunit;
using Movida = CoverAO.Server.Net.Bot.MovidaEnLaEspera;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// TIRA Y SE MUEVE (el tester, 05/12): "se frenan, tienen que poder tirar los hechizos mientras se mueven". La espera entre un hechizo y
/// el siguiente se camina (<c>EsperarElHechizoCaminandoAsync</c>); esto es lo que decide qué hace en esa espera.
/// </summary>
public sealed class TiraYSeMueveTests
{
    [Fact]
    public void Si_la_presa_se_salio_del_alcance_se_le_arrima()
    {
        Assert.Equal(Movida.SeArrima, Bot.QueHaceEnLaEspera(seAleja: false, seArrimaParaPegar: false, dx: 7, dy: 0));
        Assert.Equal(Movida.SeArrima, Bot.QueHaceEnLaEspera(seAleja: true, seArrimaParaPegar: false, dx: 0, dy: -5));
    }

    [Fact]
    public void El_Mago_se_aleja_de_la_que_tiene_cerca_y_a_distancia_espera()
    {
        Assert.Equal(Movida.SeAleja, Bot.QueHaceEnLaEspera(seAleja: true, seArrimaParaPegar: false, dx: 1, dy: 1));
        Assert.Equal(Movida.Quieto, Bot.QueHaceEnLaEspera(seAleja: true, seArrimaParaPegar: false, dx: Bot.DistanciaDelMago, dy: 0));
        // El que no se aleja, con la presa a tiro, espera quieto.
        Assert.Equal(Movida.Quieto, Bot.QueHaceEnLaEspera(seAleja: false, seArrimaParaPegar: false, dx: 1, dy: 0));
    }

    [Fact]
    public void El_del_combo_se_le_pone_al_lado()
    {
        Assert.Equal(Movida.SeArrima, Bot.QueHaceEnLaEspera(seAleja: false, seArrimaParaPegar: true, dx: 3, dy: 1));
        Assert.Equal(Movida.Quieto, Bot.QueHaceEnLaEspera(seAleja: false, seArrimaParaPegar: true, dx: 0, dy: 1));
    }
}
