using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>El bot junta la fruta del bosque (Bots.Fruta.cs).</summary>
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
