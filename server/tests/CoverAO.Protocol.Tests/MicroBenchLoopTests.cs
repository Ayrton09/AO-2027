using System.Diagnostics;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>Micro-benchmark del costo de <see cref="NpcSystem.Update"/> con el mundo real y muchos jugadores. Sólo corre
/// con AO_BENCH=1: es una medición, no una guardia.</summary>
public class MicroBenchLoopTests
{

    [Fact]
    public void Costo_de_Update_con_1000_jugadores()
    {
        if (Environment.GetEnvironmentVariable("AO_BENCH") != "1") return;
        var d = GameData.Load();
        if (d.MapSpawns.Count == 0) return;
        var ruta = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo");
        var ini = ServerIni.Cargar(ruta);
        var world = new World();
        var sys = new NpcSystem(world, d, ini: ini);
        WorldPopulator.SpawnNpcs(sys, d, null);
        var rng = new Random(7);
        var mapas = d.MapSpawns.Keys.ToList();
        for (int i = 0; i < 1000; i++)
        {
            var m = mapas[rng.Next(mapas.Count)];
            var p = new Player { CharIndex = world.AllocateCharIndex(), Name = "B" + i, Account = "a", Level = 30 };
            p.Pos = new WorldPos((short)m, (byte)rng.Next(10, 90), (byte)rng.Next(10, 90));
            p.MaxHp = p.Hp = 100;
            world.Add(p);
        }
        long t = 0;
        for (int i = 0; i < 50; i++) sys.Update(t += 1);
        GC.Collect(); var g0 = GC.CollectionCount(0);
        var sw = Stopwatch.StartNew();
        const int N = 500;
        long peor = 0, barr = 0, sin = 0; int nb = 0, ns = 0;
        for (int i = 0; i < N; i++)
        {
            var s = Stopwatch.GetTimestamp();
            sys.Update(t += 1);
            long dt = Stopwatch.GetTimestamp() - s; if (dt > peor) peor = dt; if (t % 10 == 0) { barr += dt; nb++; } else { sin += dt; ns++; }
        }
        System.IO.File.AppendAllText(Path.Combine(Path.GetTempPath(), "aobench.txt"), $"npcs={world.Npcs.Count()} {N} vueltas: {sw.Elapsed.TotalMilliseconds / N:F3} ms/vuelta, peor {peor * 1000.0 / Stopwatch.Frequency:F2} ms, barrido(x10) {barr * 1000.0 / Stopwatch.Frequency / nb:F2} ms, resto {sin * 1000.0 / Stopwatch.Frequency / ns:F3} ms, gen0={GC.CollectionCount(0) - g0}\n");
    }

    /// <summary>1000 jugadores amontonados en unas pocas ciudades: el costo de PlayerAt (nuevo contra el recorrido completo de
    /// antes), del vencimiento de pertenencias y del chequeo de armadura. Sólo con AO_BENCH=1.</summary>
    [Fact]
    public void Costo_de_PlayerAt_pertenencias_y_armadura_con_1000_jugadores_juntos()
    {
        if (Environment.GetEnvironmentVariable("AO_BENCH") != "1") return;
        var d = GameData.Load();
        if (d.Objects.Count == 0) return;
        var armadura = d.Objects.Values.First(o => o.IsArmor).Index;
        var world = new World();
        var rng = new Random(7);
        var todos = new List<Player>();
        for (int i = 0; i < 1000; i++)
        {
            var p = new Player { CharIndex = (short)(i + 1), Name = "B" + i, Account = "a", Level = 30 };
            p.Pos = new WorldPos((short)rng.Next(1, 4), (byte)rng.Next(40, 52), (byte)rng.Next(40, 52));
            p.Inventory[3].ObjIndex = (short)armadura; p.Inventory[3].Amount = 1; p.Inventory[3].Equipped = true;
            if (i % 50 == 0) { p.NpcApropiado = 5; p.TimerNpcApropiadoMs = long.MaxValue / 2; }
            world.Add(p); todos.Add(p);
        }
        const int N = 200_000;
        var pos = new WorldPos[N];
        for (int i = 0; i < N; i++) pos[i] = new WorldPos((short)rng.Next(1, 4), (byte)rng.Next(40, 52), (byte)rng.Next(40, 52));
        int h = 0;
        for (int i = 0; i < 1000; i++) { h += world.PlayerAt(pos[i])?.CharIndex ?? 0; }
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < N; i++) h += world.PlayerAt(pos[i])?.CharIndex ?? 0;
        double nuevo = sw.Elapsed.TotalMilliseconds * 1000 / N;
        sw.Restart();
        for (int i = 0; i < 20_000; i++)
            foreach (var p in world.Players) if (p.Pos == pos[i]) { h += p.CharIndex; break; }
        double viejo = sw.Elapsed.TotalMilliseconds * 1000 / 20_000;
        sw.Restart();
        for (int i = 0; i < 2000; i++)
            foreach (var p in world.Players) if (p.NpcApropiado != 0 && PertenenciaDeNpc.SeAgoto(p, 1, 18000)) h++;
        double pertViejo = sw.Elapsed.TotalMilliseconds * 1000 / 2000;
        sw.Restart();
        for (int i = 0; i < 2000; i++) PacketDispatcher.VencerPertenencias(world, 1, 18000);
        double pertNuevo = sw.Elapsed.TotalMilliseconds * 1000 / 2000;
        sw.Restart();
        for (int i = 0; i < 2000; i++) foreach (var p in todos) if (Equipment.EquippedOfCategory(p, d, 2) is null) h++;
        double armViejo = sw.Elapsed.TotalMilliseconds * 1000 / 2000;
        sw.Restart();
        for (int i = 0; i < 2000; i++) foreach (var p in todos) if (!Equipment.TieneArmaduraPuesta(p, d)) h++;
        double armNuevo = sw.Elapsed.TotalMilliseconds * 1000 / 2000;
        System.IO.File.AppendAllText(Path.Combine(Path.GetTempPath(), "aobench.txt"),
            $"PlayerAt us/llamada: nuevo {nuevo:F3} viejo {viejo:F3} | pertenencias us/vuelta: nuevo {pertNuevo:F2} viejo {pertViejo:F2} | armadura us/vuelta(1000 jug): nuevo {armNuevo:F2} viejo {armViejo:F2} ({h})\n");
    }
}
