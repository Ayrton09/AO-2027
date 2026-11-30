using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// EL ÍNDICE ESPACIAL DE JUGADORES da lo mismo que el recorrido completo. Se mueven jugadores al azar (caminar, saltar de
/// mapa, apilarse en una baldosa, salir y volver a entrar) y después de cada tanda se compara contra la definición vieja:
/// recorrer todos los jugadores y filtrar.
/// </summary>
public class ElIndiceDeJugadoresTests
{
    private sealed class Conexion : IConnection
    {
        public readonly List<byte[]> Recibidos = new();
        public string RemoteEndpoint => "test";
        public long UltimaActividadMs => Environment.TickCount64;
        public void Send(byte[] packet) => Recibidos.Add(packet);
        public void Close(string reason) { }
    }

    private static Player Nuevo(World w, int i, Random rng)
    {
        var p = new Player { CharIndex = w.AllocateCharIndex(), Name = "J" + i, Account = "a" };
        p.Connection = new Conexion();
        p.Pos = new WorldPos((short)rng.Next(1, 4), (byte)rng.Next(1, 40), (byte)rng.Next(1, 40));
        w.Add(p);
        return p;
    }

    private static WorldPos Azar(Random rng, bool apretado) => apretado
        ? new WorldPos((short)rng.Next(1, 3), (byte)rng.Next(5, 15), (byte)rng.Next(5, 15))
        : new WorldPos((short)rng.Next(1, 4), (byte)rng.Next(1, 100), (byte)rng.Next(1, 100));

    [Fact]
    public void PlayerAt_y_los_observadores_coinciden_con_el_recorrido_completo()
    {
        var rng = new Random(11);
        var w = new World();
        var vivos = new List<Player>();
        for (int i = 0; i < 120; i++) vivos.Add(Nuevo(w, i, rng));

        for (int ronda = 0; ronda < 60; ronda++)
        {
            for (int k = 0; k < 80; k++)
            {
                var p = vivos[rng.Next(vivos.Count)];
                switch (rng.Next(6))
                {
                    case 0: p.Pos = new WorldPos(p.Pos.Map, (byte)Math.Clamp(p.Pos.X + rng.Next(-1, 2), 1, 100), p.Pos.Y); break;      // camina
                    case 1: p.Pos = Azar(rng, apretado: true); break;                                                                    // se apila
                    case 2: p.Pos = Azar(rng, apretado: false); break;                                                                   // teletransporte
                    case 3: w.Remove(p.CharIndex); vivos.Remove(p); break;                                                               // se desconecta
                    case 4: if (vivos.Count < 150) vivos.Add(Nuevo(w, 1000 + ronda * 100 + k, rng)); break;                              // entra
                    default: p.Pos = new WorldPos(p.Pos.Map, p.Pos.X, (byte)Math.Clamp(p.Pos.Y + rng.Next(-9, 10), 1, 100)); break;
                }
            }

            var todos = w.Players.ToList();
            Assert.Equal(vivos.Count, todos.Count);

            // PlayerAt contra el recorrido, incluida la baldosa con varios: el mismo jugador que devolvía el recorrido.
            for (int q = 0; q < 200; q++)
            {
                var pos = q % 2 == 0 ? Azar(rng, true) : todos[rng.Next(todos.Count)].Pos;
                var viejo = w.Players.FirstOrDefault(p => p.Pos == pos);
                Assert.Same(viejo, w.PlayerAt(pos));
            }

            // La caja: el que llama filtra, así que se compara el primero que cumple, como lo hacían los bucles.
            for (int q = 0; q < 100; q++)
            {
                var pos = q % 2 == 0 ? Azar(rng, true) : todos[rng.Next(todos.Count)].Pos;
                bool EnCaja(Player p) => p.Pos.Map == pos.Map && Math.Abs(p.Pos.X - pos.X) <= 8 && Math.Abs(p.Pos.Y - pos.Y) <= 6;
                var viejo = w.Players.FirstOrDefault(EnCaja);
                var nuevo = w.JugadoresEnLaCaja(pos, 8, 6).FirstOrDefault(EnCaja);
                Assert.Same(viejo, nuevo);
            }

            // Quién recibe un aviso de área, y el paso de un lado a otro.
            for (int q = 0; q < 40; q++)
            {
                var pos = Azar(rng, q % 2 == 0);
                var dest = new WorldPos(pos.Map, (byte)Math.Clamp(pos.X + rng.Next(-1, 2), 1, 100), (byte)Math.Clamp(pos.Y + rng.Next(-1, 2), 1, 100));
                var esperados = todos.Where(p => World.InView(p.Pos, pos)).Select(p => p.CharIndex).OrderBy(c => c).ToList();
                var pedidos = w.Observers(pos).Select(p => p.CharIndex).OrderBy(c => c).ToList();
                Assert.Equal(esperados, pedidos);

                foreach (var p in todos) ((Conexion)p.Connection!).Recibidos.Clear();
                w.BroadcastToObservers(pos, new byte[] { 7 });
                var recibieron = todos.Where(p => ((Conexion)p.Connection!).Recibidos.Count == 1).Select(p => p.CharIndex).OrderBy(c => c).ToList();
                Assert.Equal(esperados, recibieron);
                Assert.All(todos, p => Assert.True(((Conexion)p.Connection!).Recibidos.Count <= 1));

                var uno = todos.Where(p => World.InView(p.Pos, pos) || World.InView(p.Pos, dest)).Select(p => p.CharIndex).OrderBy(c => c).ToList();
                var dos = w.QuienesVenUnoDeDos(pos, dest).Select(p => p.CharIndex).ToList();
                Assert.Equal(dos.Count, dos.Distinct().Count());
                Assert.Equal(uno, dos.OrderBy(c => c).ToList());
            }
        }
    }

    [Fact]
    public void Un_jugador_que_sale_y_vuelve_a_entrar_queda_una_sola_vez()
    {
        var w = new World();
        var p = new Player { CharIndex = w.AllocateCharIndex(), Name = "A", Account = "a" };
        p.Pos = new WorldPos(1, 10, 10);
        w.Add(p);
        w.Add(p);
        Assert.Same(p, w.PlayerAt(new WorldPos(1, 10, 10)));
        w.Remove(p.CharIndex);
        Assert.Null(w.PlayerAt(new WorldPos(1, 10, 10)));
        p.Pos = new WorldPos(1, 50, 50);   // ya sin mundo: no toca el índice
        w.Add(p);
        Assert.Null(w.PlayerAt(new WorldPos(1, 10, 10)));
        Assert.Same(p, w.PlayerAt(new WorldPos(1, 50, 50)));
        Assert.Single(w.JugadoresEnLaCaja(new WorldPos(1, 50, 50), 8, 6));
    }

    /// <summary>RefreshAreaVisibility manda a cada conexión EXACTAMENTE los mismos bytes y en el mismo orden que la
    /// definición vieja (recorrer a todos los jugadores en el orden de <c>Players</c>).</summary>
    [Fact]
    public void RefreshAreaVisibility_manda_los_mismos_bytes_en_el_mismo_orden()
    {
        var rng = new Random(5);
        var w = new World();
        var datos = new GameData();
        var todos = new List<Player>();
        for (int i = 0; i < 60; i++)
        {
            var p = Nuevo(w, i, rng);
            p.Pos = Azar(rng, apretado: true);
            if (i % 7 == 0) p.Invisible = true;
            if (i % 11 == 0) p.AdminInvisible = true;
            todos.Add(p);
        }
        for (int q = 0; q < 400; q++)
        {
            var p = todos[rng.Next(todos.Count)];
            var from = p.Pos;
            var to = q % 3 == 0 ? Azar(rng, true)
                : new WorldPos(from.Map, (byte)Math.Clamp(from.X + rng.Next(-9, 10), 1, 100), (byte)Math.Clamp(from.Y + rng.Next(-9, 10), 1, 100));
            p.Pos = to;

            var esperado = todos.ToDictionary(t => t.CharIndex, _ => new List<byte[]>());
            foreach (var other in w.Players)
            {
                if (other.CharIndex == p.CharIndex) continue;
                bool was = World.InView(from, other.Pos), now = World.InView(to, other.Pos);
                if (now && !was)
                {
                    if (!other.AdminInvisible)
                    {
                        esperado[p.CharIndex].Add(ServerMessages.CharacterCreate(other));
                        if (other.Invisible || other.Oculto) esperado[p.CharIndex].Add(ServerMessages.SetInvisible(other.CharIndex, true));
                    }
                    if (!p.AdminInvisible)
                    {
                        esperado[other.CharIndex].Add(ServerMessages.CharacterCreate(p));
                        if (p.Invisible || p.Oculto) esperado[other.CharIndex].Add(ServerMessages.SetInvisible(p.CharIndex, true));
                    }
                }
                else if (was && !now)
                {
                    esperado[p.CharIndex].Add(ServerMessages.CharacterRemove(other.CharIndex, faded: true));
                    esperado[other.CharIndex].Add(ServerMessages.CharacterRemove(p.CharIndex, faded: true));
                }
            }
            foreach (var t in todos) ((Conexion)t.Connection!).Recibidos.Clear();
            PacketDispatcher.RefreshAreaVisibility(w, datos, p, from, to);
            foreach (var t in todos)
            {
                var real = ((Conexion)t.Connection!).Recibidos;
                Assert.Equal(esperado[t.CharIndex].Count, real.Count);
                for (int i = 0; i < real.Count; i++) Assert.Equal(esperado[t.CharIndex][i], real[i]);
            }
        }
    }
}
