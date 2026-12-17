using CoverAO.Server.Game;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>Base del tester de la 1.1.25 (16/12 a la noche): Cora, maga de nivel 15 sin plata, sin préstamo ni mandado.</summary>
public class LosBotsDel1612NocheTests
{
    [Fact]
    public void El_bot_de_nivel_15_ya_paso_el_novato_y_el_jugador_no()
    {
        Assert.True(PrestamoDelBanco.PasoElNovato(GameLimits.NewbieMaxLevel, esBot: true));
        Assert.False(PrestamoDelBanco.PasoElNovato(GameLimits.NewbieMaxLevel, esBot: false));
        Assert.False(PrestamoDelBanco.PasoElNovato(GameLimits.NewbieMaxLevel - 1, esBot: true));
        Assert.True(PrestamoDelBanco.PasoElNovato(GameLimits.NewbieMaxLevel + 1, esBot: false));
    }

    [Fact]
    public void Al_bot_de_nivel_15_sin_nada_le_presta_y_al_jugador_no()
    {
        Assert.True(PrestamoDelBanco.LePresta(300, 15, 4, 0, 0, esBot: true));
        Assert.False(PrestamoDelBanco.LePresta(300, 15, 4, 0, 0));
        Assert.True(PrestamoDelBanco.LePrestaAlBot(300, 15, 4, 0, sinComerOTomar: true, long.MaxValue));
    }

    [Fact]
    public void El_bot_de_nivel_15_sin_plata_necesita_el_mandado_y_el_jugador_no()
    {
        Assert.True(MandadoParaVestirse.Necesita(15, 0, 4, 0, esBot: true));
        Assert.False(MandadoParaVestirse.Necesita(15, 0, 4, 0, esBot: false));
    }
}
