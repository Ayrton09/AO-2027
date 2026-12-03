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

    /// <summary>Las ciudades donde se pusieron el 28/11. En Rinkel, Banderbill y Suramei ya estaban, en una sala con puerta. Lindos
    /// (62) los recibió el 03/12 con los mapas del tester, y como no tiene sacerdote se mide aparte.</summary>
    public static TheoryData<int> Nuevas => new() { 1, 34, 63, 112, 151, 180, 194, 218 };

    [Theory]
    [InlineData(20)]
    [InlineData(59)]
    [InlineData(184)]
    [InlineData(62)]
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
            // DESDE EL 03/12 VARIOS ESTÁN EN UNA CASA CON PUERTA (los mapas del tester): se llega como llega el bot, abriendo las
            // puertas sin llave del camino. Null sería que ni abriéndolas todas.
            var alMago = new List<(byte X, byte Y)> { ((byte)mago.X, (byte)mago.Y) };
            Assert.Contains(frente, desde => navegante.PuertasDelCamino(mapa, desde, alMago, AtiendeA) is not null);
        }
    }

    /// <summary>LAS CASAS DE LOS MAGOS (los mapas del tester, 03/12) son interior: sin el trigger de interior el bot les compraba a
    /// través de la pared (<see cref="Bot.DelLadoDelMostrador"/>), que es lo que el tester reportó el 25/11. Así salió la de Illiandor,
    /// con trigger 1, y se le puso el 40 de las otras.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(34)]
    [InlineData(62)]
    [InlineData(112)]
    [InlineData(194)]
    [InlineData(218)]
    public void Los_magos_de_las_casas_nuevas_estan_adentro(int mapa)
    {
        var d = GameData.Load();
        foreach (var ficha in new[] { HechiceroDeAtaque, HechiceroDeCura })
        {
            var mago = Assert.Single(d.MapSpawns[mapa], s => s.NpcIndex == ficha);
            Assert.True(Bot.EsInterior(d, mapa, ((byte)mago.X, (byte)mago.Y)), $"el {ficha} de {mapa} no está en un interior");
        }
    }

    /// <summary>NINGUNA SALIDA NUEVA LLEGA A UNA PARED. El mundo ya trae 2816 llegadas sobre baldosas bloqueadas (el server las corre a la
    /// legal más cercana), pero el muro nuevo de Nueva Esperanza tapaba 41 más y dejaba al que venía del 113 rebotando de vuelta.
    /// Si este número sube, un mapa editado tapó una entrada.</summary>
    [Fact]
    public void Ninguna_salida_nueva_llega_a_una_baldosa_bloqueada()
    {
        var d = GameData.Load();
        int bloqueadas = d.MapExits.Values.Count(v => d.MapExists(v.DestMap) && d.IsBlockedTile(v.DestMap, v.DestX, v.DestY));
        Assert.True(bloqueadas <= 2816, $"{bloqueadas} llegadas sobre baldosas bloqueadas (eran 2816)");
    }

    /// <summary>Y DESDE ESAS LLEGADAS SE ENTRA AL PUEBLO: contar no alcanza, un muro puede encerrar las llegadas sin pararse encima.
    /// Desde cada llegada del 113 a Nueva Esperanza se llega al sacerdote, abriendo las puertas sin llave como el bot.</summary>
    [Fact]
    public void De_las_llegadas_del_113_se_entra_a_Nueva_Esperanza()
    {
        var d = GameData.Load();
        var cura = d.MapSpawns[112].First(s => d.Npc(s.NpcIndex)?.NpcType == 1);
        // Las puertas que se abren cuentan como libres, como para el bot.
        var puertas = d.MapObjects[112].Where(o => Bot.PuertaQueSeAbre(d.Obj(o.ObjIndex))).Select(o => (o.X, o.Y)).ToHashSet();
        bool Libre(int x, int y) => x is >= 1 and <= 100 && y is >= 1 and <= 100
            && (!d.IsBlockedTile(112, x, y) || puertas.Contains((x, y)) || puertas.Contains((x + 1, y)))
            && !d.MapExits.ContainsKey((112, (byte)x, (byte)y));
        // Lo que se alcanza caminando desde la baldosa del sacerdote y sus vecinas (su mostrador puede encerrarlo).
        var alcanzadas = new HashSet<(int X, int Y)>();
        var cola = new Queue<(int X, int Y)>();
        for (int dx = -AtiendeA; dx <= AtiendeA; dx++)
            for (int dy = -AtiendeA; dy <= AtiendeA; dy++)
                if (Math.Abs(dx) + Math.Abs(dy) <= AtiendeA && Libre(cura.X + dx, cura.Y + dy) && alcanzadas.Add((cura.X + dx, cura.Y + dy)))
                    cola.Enqueue((cura.X + dx, cura.Y + dy));
        while (cola.Count > 0)
        {
            var (x, y) = cola.Dequeue();
            foreach (var (a, b) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                if (Libre(a, b) && alcanzadas.Add((a, b))) cola.Enqueue((a, b));
        }
        var llegadas = d.MapExits.Where(e => e.Key.Map == 113 && e.Value.DestMap == 112)
            .Select(e => ((int)e.Value.DestX, (int)e.Value.DestY)).Distinct()
            // La de (9,93) es a la vez la salida al 111, como en el original: el que cae ahí sigue de largo.
            .Where(p => !d.IsBlockedTile(112, p.Item1, p.Item2) && !d.MapExits.ContainsKey((112, (byte)p.Item1, (byte)p.Item2))).ToList();
        Assert.True(llegadas.Count > 40, $"premisa: hay {llegadas.Count} llegadas libres del 113");
        var sinCamino = llegadas.Where(p => !alcanzadas.Contains(p)).ToList();
        Assert.True(sinCamino.Count == 0, "sin camino al sacerdote desde " + string.Join(" ", sinCamino));
    }

    /// <summary>En Lindos no hay sacerdote: a los magos se llega desde donde aparece el que vuelve al pueblo, abriendo las puertas
    /// sin llave del camino, como el bot.</summary>
    [Fact]
    public void En_Lindos_se_llega_a_los_magos_desde_la_entrada_del_pueblo()
    {
        var d = GameData.Load();
        var nacen = d.MapSpawns[62];
        var entrada = Assert.Single(CoverAO.Server.Game.Cities.PuntosDeAparicion, p => p.Map == 62);
        var navegante = new Navegante(d);
        foreach (var ficha in new[] { HechiceroDeAtaque, HechiceroDeCura })
        {
            var mago = Assert.Single(nacen, s => s.NpcIndex == ficha);
            Assert.False(d.IsBlockedTile(62, mago.X, mago.Y));
            Assert.NotNull(navegante.PuertasDelCamino(62, (entrada.X, entrada.Y), new List<(byte X, byte Y)> { ((byte)mago.X, (byte)mago.Y) }, AtiendeA));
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
