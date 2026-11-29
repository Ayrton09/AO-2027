using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>El bot junta la fruta del bosque (Bots.Fruta.cs y Bots.Botella.cs).</summary>
public sealed class BotsJuntanFrutaTests
{
    [Theory]
    [InlineData(true, 3, 50, true)]                                  // sin plata, aunque esté lejos
    [InlineData(true, 5_000, Bot.RadioDeFrutaDePaso, true)]          // con plata, si la tiene a mano
    [InlineData(true, 5_000, Bot.RadioDeFrutaDePaso + 1, false)]
    [InlineData(false, 3, 0, false)]                                 // con comida, no
    public void Va_por_la_fruta_si_le_falta_comida_y_no_tiene_plata_o_la_tiene_a_mano(bool faltaComida, int plata, int pasos, bool va) =>
        Assert.Equal(va, Bot.VaPorLaFruta(faltaComida, plata, pasos));

    [Fact]
    public void La_mayoria_de_la_fruta_del_mapa_se_pisa()
    {
        var d = GameData.Load();
        var fruta = d.MapObjects.SelectMany(m => m.Value.Where(o => d.Obj(o.ObjIndex) is { IsFood: true, IsPickable: true })
                                                         .Select(o => (Mapa: m.Key, o.X, o.Y))).ToList();
        Assert.True(fruta.Count > 100);
        Assert.True(fruta.Count(f => !d.IsBlockedTile(f.Mapa, f.X, f.Y) && !d.IsWater(f.Mapa, f.X, f.Y)) * 10 >= fruta.Count * 9);
    }
}

/// <summary>La botella para el agua del río (Bots.Botella.cs).</summary>
public sealed class BotsTomanDelRioTests
{
    [Theory]
    [InlineData(false, Bot.PlataParaLaBotella, true)]
    [InlineData(false, Bot.PlataParaLaBotella - 1, false)]
    [InlineData(true, 1_000_000, false)]
    public void Compra_la_botella_si_no_tiene_y_le_sobra_la_plata(bool tiene, int plata, bool compra) =>
        Assert.Equal(compra, Bot.ComprarLaBotella(tiene, plata));
}
