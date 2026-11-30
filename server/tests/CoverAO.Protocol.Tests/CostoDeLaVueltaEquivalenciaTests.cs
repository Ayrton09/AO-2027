using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>Equivalencia de lo que se hizo más barato en la vuelta del loop: cada camino nuevo contra el recorrido completo de
/// siempre, con el mismo resultado (el mismo jugador, el mismo orden, los mismos bytes).</summary>
public class CostoDeLaVueltaEquivalenciaTests
{
    private static Player Nuevo(World w, short ci, WorldPos pos)
    {
        var p = new Player { CharIndex = ci, Name = "J" + ci, Account = "a" };
        p.Pos = pos;
        w.Add(p);
        return p;
    }

    /// <summary>La referencia: lo que hacía PlayerAt antes, el primero del recorrido de World.Players.</summary>
    private static Player? PlayerAtViejo(World w, WorldPos pos)
    {
        foreach (var p in w.Players) if (p.Pos == pos) return p;
        return null;
    }

    [Fact]
    public void PlayerAt_con_varios_en_la_baldosa_elige_el_mismo_que_el_recorrido_completo()
    {
        var w = new World();
        var rng = new Random(11);
        var vivos = new List<Player>();
        short sig = 1;
        int comparadas = 0, apiladas = 0;
        for (int paso = 0; paso < 6000; paso++)
        {
            int op = rng.Next(10);
            if (op < 4 || vivos.Count < 5)
            {
                // Pocas baldosas y varios mapas, para que se apilen.
                var p = Nuevo(w, sig++, new WorldPos((short)rng.Next(1, 4), (byte)rng.Next(10, 16), (byte)rng.Next(10, 16)));
                vivos.Add(p);
            }
            else if (op < 6)
            {
                int i = rng.Next(vivos.Count);
                w.Remove(vivos[i].CharIndex);
                vivos.RemoveAt(i);
            }
            else
            {
                var p = vivos[rng.Next(vivos.Count)];
                p.Pos = new WorldPos((short)rng.Next(1, 4), (byte)rng.Next(10, 16), (byte)rng.Next(10, 16));
            }
            for (int k = 0; k < 6; k++)
            {
                var pos = new WorldPos((short)rng.Next(1, 4), (byte)rng.Next(10, 16), (byte)rng.Next(10, 16));
                var esperado = PlayerAtViejo(w, pos);
                Assert.Same(esperado, w.PlayerAt(pos));
                comparadas++;
                if (vivos.Count(v => v.Pos == pos) > 1) apiladas++;
            }
        }
        Assert.True(apiladas > 200, $"la prueba tiene que apilar jugadores de verdad ({apiladas} de {comparadas})");
    }

    [Fact]
    public void JugadoresEnLaCaja_devuelve_los_de_la_caja_en_el_orden_del_recorrido()
    {
        var w = new World();
        var rng = new Random(23);
        var vivos = new List<Player>();
        short sig = 1;
        for (int paso = 0; paso < 3000; paso++)
        {
            int op = rng.Next(10);
            if (op < 5 || vivos.Count < 5) vivos.Add(Nuevo(w, sig++, new WorldPos((short)rng.Next(1, 3), (byte)rng.Next(5, 40), (byte)rng.Next(5, 40))));
            else if (op < 7) { int i = rng.Next(vivos.Count); w.Remove(vivos[i].CharIndex); vivos.RemoveAt(i); }
            else vivos[rng.Next(vivos.Count)].Pos = new WorldPos((short)rng.Next(1, 3), (byte)rng.Next(5, 40), (byte)rng.Next(5, 40));

            var centro = new WorldPos((short)rng.Next(1, 3), (byte)rng.Next(5, 40), (byte)rng.Next(5, 40));
            bool EnCaja(Player p) => p.Pos.Map == centro.Map && Math.Abs(p.Pos.X - centro.X) <= 8 && Math.Abs(p.Pos.Y - centro.Y) <= 6;
            var esperado = w.Players.Where(EnCaja).ToList();
            var obtenido = w.JugadoresEnLaCaja(centro, 8, 6).Where(EnCaja).ToList();
            Assert.Equal(esperado.Select(p => p.CharIndex), obtenido.Select(p => p.CharIndex));
        }
    }

    [Fact]
    public void Los_que_vencen_la_pertenencia_son_los_mismos_y_en_el_mismo_orden()
    {
        var w = new World();
        var rng = new Random(5);
        var vivos = new List<Player>();
        short sig = 1;
        for (int paso = 0; paso < 2000; paso++)
        {
            int op = rng.Next(10);
            if (op < 4 || vivos.Count < 5)
            {
                var p = new Player { CharIndex = sig++, Name = "P" + sig, Account = "a" };
                p.Pos = new WorldPos(1, 20, 20);
                if (rng.Next(3) == 0) { p.NpcApropiado = (short)rng.Next(1, 50); p.TimerNpcApropiadoMs = rng.Next(0, 100); }   // con la pertenencia ANTES de entrar
                w.Add(p); vivos.Add(p);
            }
            else if (op < 6) { int i = rng.Next(vivos.Count); w.Remove(vivos[i].CharIndex); vivos.RemoveAt(i); }
            else
            {
                var p = vivos[rng.Next(vivos.Count)];
                if (rng.Next(2) == 0) { p.NpcApropiado = (short)rng.Next(1, 50); p.TimerNpcApropiadoMs = rng.Next(0, 100); }
                else p.NpcApropiado = 0;
            }
            long ahora = rng.Next(0, 160);
            var esperado = w.Players.Where(p => p.NpcApropiado != 0 && PertenenciaDeNpc.SeAgoto(p, ahora, 50)).Select(p => p.CharIndex).ToList();
            var obtenido = w.ConPertenenciaVencida(ahora, 50).Select(p => p.CharIndex).ToList();
            Assert.Equal(esperado, obtenido);
        }
    }

    [Fact]
    public void TieneArmaduraPuesta_coincide_con_el_barrido_de_categoria_2()
    {
        var d = GameData.Load();
        if (d.Objects.Count == 0) return;
        var armaduras = d.Objects.Values.Where(o => o.IsArmor).Select(o => (short)o.Index).Take(4).ToArray();
        var otros = d.Objects.Values.Where(o => !o.IsArmor).Select(o => (short)o.Index).Take(6).ToArray();
        Assert.NotEmpty(armaduras);
        var rng = new Random(3);
        var p = new Player { CharIndex = 1, Name = "A", Account = "a" };
        for (int i = 0; i < 20000; i++)
        {
            int s = rng.Next(1, GameLimits.MaxInventorySlots + 1);
            switch (rng.Next(5))
            {
                case 0: p.Inventory[s].ObjIndex = armaduras[rng.Next(armaduras.Length)]; p.Inventory[s].Amount = 1; break;
                case 1: p.Inventory[s].ObjIndex = otros[rng.Next(otros.Length)]; p.Inventory[s].Amount = 1; break;
                case 2: p.Inventory[s].Equipped = !p.Inventory[s].Equipped; break;
                case 3: p.Inventory[s] = default; break;
                default: p.Inventory[s].Equipped = rng.Next(2) == 0; break;
            }
            Assert.Equal(Equipment.EquippedOfCategory(p, d, 2) is not null, Equipment.TieneArmaduraPuesta(p, d));
            Assert.Equal(Equipment.EquippedOfCategory(p, d, 2) is null, Equipment.EstaDesnudo(p, d));
        }
    }

    [Fact]
    public void ExpireEffects_con_el_atajo_hace_lo_mismo_que_recorrer_siempre()
    {
        var rng = new Random(9);
        var a = new Player { CharIndex = 1, Name = "A", Account = "a" };
        // Referencia: la implementación de siempre, sobre un jugador gemelo al que se le aplican las mismas cosas.
        var b = new Player { CharIndex = 2, Name = "B", Account = "a" };
        long tick = 0;
        for (int i = 0; i < 20000; i++)
        {
            tick += rng.Next(0, 4);
            if (rng.Next(6) == 0)
            {
                int attr = rng.Next(0, 7), monto = rng.Next(-5, 6); long dur = rng.Next(0, 30);
                a.ApplyAttrBonus(attr, monto, tick, dur); b.ApplyAttrBonus(attr, monto, tick, dur);
            }
            if (rng.Next(200) == 0) for (int k = 1; k < a.AttrBonus.Length; k++) { a.AttrBonus[k] = 0; a.AttrBonusExpiry[k] = 0; b.AttrBonus[k] = 0; b.AttrBonusExpiry[k] = 0; }
            bool esperado = false;
            for (int k = 1; k < b.AttrBonus.Length; k++)
                if (b.AttrBonus[k] != 0 && b.AttrBonusExpiry[k] != 0 && tick >= b.AttrBonusExpiry[k]) { b.AttrBonus[k] = 0; b.AttrBonusExpiry[k] = 0; esperado = true; }
            Assert.Equal(esperado, a.ExpireEffects(tick));
            Assert.Equal(b.AttrBonus, a.AttrBonus);
            Assert.Equal(b.AttrBonusExpiry, a.AttrBonusExpiry);
        }
    }

    // ── Lo que se le encola a un bot ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Los_ids_que_lee_el_bot_son_los_case_de_Recibir_y_los_de_su_vida()
    {
        // Lee el código fuente: la lista a mano y los `case` tienen que decir lo mismo.
        var raiz = AppContext.BaseDirectory;
        string? net = null;
        for (var dir = new DirectoryInfo(raiz); dir is not null; dir = dir.Parent)
        {
            var c = Path.Combine(dir.FullName, "src", "CoverAO.Server", "Net");
            if (Directory.Exists(c)) { net = c; break; }
        }
        Assert.NotNull(net);
        var fuente = File.ReadAllText(Path.Combine(net!, "SentidosDelBot.cs"));
        int ini = fuente.IndexOf("public void Recibir(byte[] p)", StringComparison.Ordinal);
        Assert.True(ini > 0);
        int fin = fuente.IndexOf("catch (IndexOutOfRangeException)", ini, StringComparison.Ordinal);
        var enElCodigo = System.Text.RegularExpressions.Regex.Matches(fuente[ini..fin], @"case ServerPacketId\.(\w+):")
            .Select(m => Enum.Parse<ServerPacketId>(m.Groups[1].Value)).ToHashSet();
        var enLaLista = TransporteDeBotLista().ToHashSet();
        Assert.Equal(enElCodigo.OrderBy(x => x), enLaLista.OrderBy(x => x));
    }

    private static IEnumerable<ServerPacketId> TransporteDeBotLista()
    {
        for (int i = 0; i < 256; i++)
        {
            var id = (ServerPacketId)i;
            bool dePrueba = id is ServerPacketId.Logged or ServerPacketId.AbrirFormularios or ServerPacketId.ShowMessageBox;
            if (TransporteDeBot.SeLee(new[] { (byte)i }) && !dePrueba) yield return id;
        }
    }

    [Fact]
    public async Task Con_el_flag_prendido_el_bot_no_recibe_lo_que_descarta_y_el_resto_llega_en_orden()
    {
        var t = new TransporteDeBot("Aldo") { SoloLoQueLee = true };
        var llegaron = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        t.Recibido += p => llegaron.Enqueue(p);
        var s = new ClientSession(t, null!);
        var todos = new List<byte[]>
        {
            ServerMessages.PosUpdate(10, 11), ServerMessages.PlayWave(5, 1, 2), ServerMessages.CreateFX(3, 4, 5),
            ServerMessages.CharacterMove(7, 20, 21), ServerMessages.PlayWave(6, 3, 4), ServerMessages.UpdateHP(9),
        };
        foreach (var p in todos) s.Send(p);
        for (int i = 0; i < 100 && llegaron.Count < 3; i++) await Task.Delay(20);
        await Task.Delay(100);
        var esperados = todos.Where(TransporteDeBot.SeLee).ToList();
        Assert.Equal(3, esperados.Count);
        Assert.Equal(esperados, llegaron.ToList());
    }

    [Fact]
    public async Task Por_defecto_el_transporte_de_bot_recibe_todo()
    {
        var t = new TransporteDeBot("Aldo");
        var llegaron = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        t.Recibido += p => llegaron.Enqueue(p);
        var s = new ClientSession(t, null!);
        var todos = new List<byte[]> { ServerMessages.PlayWave(5, 1, 2), ServerMessages.PosUpdate(1, 2), ServerMessages.CreateFX(3, 4, 5) };
        foreach (var p in todos) s.Send(p);
        for (int i = 0; i < 100 && llegaron.Count < 3; i++) await Task.Delay(20);
        Assert.Equal(todos, llegaron.ToList());
    }
}
