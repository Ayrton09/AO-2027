using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>El bot sin plata para comer vende lo de la bóveda (Bots.Pozo.cs): ver <see cref="Bot.PlataDelPozo"/>.</summary>
public sealed class SalirDelPozoTests
{
    private const short EscudoDePlataMas2 = 999, EscudoDeHierroMas2 = 1000, Cimitarra = 399, PocionRoja = 38;

    [Theory]
    [InlineData(1, true, false, true)]
    [InlineData(1, false, true, true)]
    [InlineData(99, true, true, true)]
    [InlineData(100, true, true, false)]   // con 100 se compra la comida y la bebida
    [InlineData(1, false, false, false)]   // con qué comer y tomar, sale a cazar
    public void Esta_en_el_pozo_con_poca_plata_y_sin_comida_o_bebida(int plata, bool faltaComida, bool faltaBebida, bool enElPozo) =>
        Assert.Equal(enElPozo, Bot.SinPlataParaComer(plata, faltaComida, faltaBebida));

    [Fact]
    public void Saca_lo_que_mas_vale_sin_lo_que_lleva_encima_ni_lo_que_no_se_vende()
    {
        var d = GameData.Load();
        // La bóveda de Flora en la base del tester (28/11), en pocas ranuras: lleva puesto el Escudo de Plata +2.
        var boveda = new (byte, short, short)[]
        {
            (1, EscudoDePlataMas2, 74), (2, EscudoDeHierroMas2, 11), (3, Cimitarra, 11), (4, PocionRoja, 9_000), (5, Cimitarra, 2),
        };
        var saca = Bot.LoQueSacaParaVender(d, boveda, obj => obj != PocionRoja, obj => obj == EscudoDePlataMas2, libres: 10);
        Assert.Equal(new short[] { EscudoDeHierroMas2, Cimitarra }.OrderBy(o => o), saca.Select(s => s.Obj).OrderBy(o => o));
        Assert.Equal((short)11, saca.Single(s => s.Obj == Cimitarra).Cantidad);   // la ranura que más vale, una por objeto
        Assert.Single(Bot.LoQueSacaParaVender(d, boveda, obj => obj != PocionRoja, obj => obj == EscudoDePlataMas2, libres: 1));
        Assert.Empty(Bot.LoQueSacaParaVender(d, boveda, obj => obj != PocionRoja, obj => obj == EscudoDePlataMas2, libres: 0));
    }
}
