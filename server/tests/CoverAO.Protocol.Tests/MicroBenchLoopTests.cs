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
}
