using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>Día del tester con la 1.2.0 (18/12): los 3 niveles más contra un oficio, sólo contra un jugador.</summary>
public class LosBotsDel1812Tests
{
    [Fact]
    public void Contra_un_bot_de_oficio_no_se_anima_de_mas_y_contra_un_jugador_si()
    {
        // Un Ladrón de nivel 20 que se anima hasta 4 niveles por encima, contra un Leñador de nivel 26: sólo con los 3 de más.
        const byte lenador = 13;
        Assert.True(Bot.SeAnimaContra(GameLimits.ClaseLadron, 20, 26, (lenador, 300), 4));
        Assert.False(Bot.SeAnimaContra(GameLimits.ClaseLadron, 20, 26, (lenador, 300), 4, rivalEsBot: true));
        // Hasta su tope de siempre, también contra el bot.
        Assert.True(Bot.SeAnimaContra(GameLimits.ClaseLadron, 20, 24, (lenador, 300), 4, rivalEsBot: true));
    }
}
