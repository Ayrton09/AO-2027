using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// LOS HECHIZOS QUE NO SON DE UNA CLASE SE VENDEN EN TODAS LAS CIUDADES (pedido del tester, 28/11, decidido por el autor). Los dos
/// Hechiceros de Rinkel, Banderbill y Suramei (fichas 51, los de ataque, parálisis y maldiciones, y 63, los de cura, invisibilidad y
/// llamados) están también en cada ciudad que puede ser hogar, cerca del sacerdote, salvo Ullathorpe: el mapa 1 es el que carga el
/// oráculo contra el VB6, y su población queda como la del original. Los de clase (Druida, Clérigo, Paladín, Bardo,
/// Guerrero y el Hechicero 47 de Magos y Nigromantes) quedan sólo en las tres capitales: por eso Nueva Esperanza y Tiama ya no tienen al
/// Druida y al Clérigo que se les había puesto en la 1.1.4.
/// </summary>
public sealed class MagosDeHechizosTests
{
    private const short HechiceroDeAtaque = 51, HechiceroDeCura = 63;

    /// <summary>El mostrador atiende a tres baldosas (VB6 <c>Distancia</c>): los de Rinkel, Banderbill y Suramei están detrás del suyo.</summary>
    private const int AtiendeA = 3;

    /// <summary>Las ciudades donde se pusieron el 28/11. En Rinkel, Banderbill y Suramei ya estaban, en una sala con puerta.</summary>
    public static TheoryData<int> Nuevas => new() { 1, 34, 63, 112, 151, 180, 194, 218 };

    [Theory]
    [InlineData(20)]
    [InlineData(59)]
    [InlineData(184)]
    [MemberData(nameof(Nuevas))]
    public void Cada_ciudad_que_puede_ser_hogar_tiene_los_dos_hechiceros(int mapa)
    {
        var nacen = GameData.Load().MapSpawns[mapa];
        Assert.Single(nacen, s => s.NpcIndex == HechiceroDeAtaque);
        Assert.Single(nacen, s => s.NpcIndex == HechiceroDeCura);
    }

    [Theory]
    [MemberData(nameof(Nuevas))]
    public void Estan_en_una_baldosa_libre_a_la_que_se_llega_desde_el_sacerdote(int mapa)
    {
        var d = GameData.Load();
        var nacen = d.MapSpawns[mapa];
        var cura = nacen.First(s => d.Npc(s.NpcIndex)?.NpcType == 1);
        foreach (var ficha in new[] { HechiceroDeAtaque, HechiceroDeCura })
        {
            var mago = Assert.Single(nacen, s => s.NpcIndex == ficha);
            Assert.Single(nacen, s => s.X == mago.X && s.Y == mago.Y);
            Assert.False(d.IsBlockedTile(mapa, mago.X, mago.Y));
            Assert.False(d.IsWater(mapa, mago.X, mago.Y));
            Assert.True(d.Npc(ficha) is { StockItems.Count: > 0 });
            // EL SACERDOTE TAMBIÉN ATIENDE DESDE DEL OTRO LADO DE SU MOSTRADOR: en Rinkel o en Illiandor su baldosa está encerrada.
            var navegante = new Navegante(d);
            var frente = from dx in Enumerable.Range(-AtiendeA, 2 * AtiendeA + 1)
                         from dy in Enumerable.Range(-AtiendeA, 2 * AtiendeA + 1)
                         where Math.Abs(dx) + Math.Abs(dy) <= AtiendeA && !d.IsBlockedTile(mapa, cura.X + dx, cura.Y + dy)
                         select ((byte)(cura.X + dx), (byte)(cura.Y + dy));
            Assert.Contains(frente, desde => navegante.HayComoLlegar(mapa, desde, ((byte)mago.X, (byte)mago.Y), AtiendeA) is not null);
        }
    }

    [Theory]
    [InlineData(112)]
    [InlineData(218)]
    public void Nueva_Esperanza_y_Tiama_no_venden_los_de_clase(int mapa)
    {
        var d = GameData.Load();
        Assert.DoesNotContain(d.MapSpawns[mapa], s => s.NpcIndex is 47 or 61 or 104 or 154 or 156 or 157);
    }
}
