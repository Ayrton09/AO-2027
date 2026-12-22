using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;

namespace CoverAO.Protocol.Tests;

public sealed class BarcosDelBotTests
{
    private static readonly GameData Datos = GameData.Load();
    private static readonly Navegante Mapas = new(Datos);
    private static Bot Crear() => new("Bruma", null, new EntornoDeBots(null!, new ServerIni(), 0, 0, Datos, Mapas, null!), 1);

    [Theory]
    [InlineData(474, 40)]
    [InlineData(475, 55)]
    [InlineData(476, 75)]
    public void Comprueba_nivel_y_skill_del_barco(short id, byte minimo)
    {
        var bot = Crear();
        var s = new SentidosDelBot();
        var p = new Player { Name = "Bruma", Account = "test", CharIndex = 1, Level = 50 };
        var barco = Datos.Obj(id)!;
        Assert.Equal((int)minimo, (int)barco.MinSkill);
        s.Recibir(ServerMessages.UpdateUserStats(p));
        var precio = Bot.PrecioDeSubasta(Bot.ValorDeMercado(Datos, id)).Final;
        var lote = new ServerMessages.FilaDeSubasta(1, id, 1, 1, precio, "Aldo", 60, "");
        Assert.False(bot.ConvieneElBarco(s, lote, precio));
        p.Skills[GameLimits.SkillNavegacion] = minimo;
        s.Recibir(ServerMessages.SendSkills(p.Skills));
        Assert.False(bot.ConvieneElBarco(s, lote, precio - 1));
        Assert.True(bot.ConvieneElBarco(s, lote, precio));
        s.Recibir(ServerMessages.ChangeInventorySlot(2, id, 1, false, 0, 1));
        Assert.False(bot.ConvieneElBarco(s, lote, precio));
        p.Skills[GameLimits.SkillNavegacion] = (byte)(minimo - 1);
        s.Recibir(ServerMessages.SendSkills(p.Skills));
        Assert.Equal(0, bot.Barco(s));
        p.Skills[GameLimits.SkillNavegacion] = minimo;
        s.Recibir(ServerMessages.SendSkills(p.Skills));
        Assert.Equal(2, bot.Barco(s));
        if (barco.MinLevel > 0)
        {
            p.Level = (byte)(barco.MinLevel - 1);
            s.Recibir(ServerMessages.UpdateUserStats(p));
            Assert.Equal(0, bot.Barco(s));
        }
    }

    [Fact]
    public void La_ruta_respeta_presupuesto_ocupantes_y_salidas()
    {
        var evitar = new HashSet<(byte, byte)>();
        var ocupadas = new HashSet<(byte, byte)>();
        List<(byte, byte)>? Hasta(int max) => Bot.RutaPorAgua(Datos, 20, (16,38), (19,38), 0, evitar, ocupadas, max);
        Assert.Null(Hasta(12));
        Assert.Equal(3, Hasta(13)!.Count);
        ocupadas.Add((17,38));
        Assert.Null(Hasta(13));
        var rodeo = Hasta(50);
        Assert.NotNull(rodeo);
        Assert.DoesNotContain(((byte)17,(byte)38), rodeo);
        Assert.DoesNotContain(rodeo, p => Datos.MapExits.ContainsKey((20,p.Item1,p.Item2)));
        evitar.Add((19,38));
        Assert.Null(Hasta(50));
    }

    [Theory]
    [InlineData(20, 44, 19, 55, 21, false)]
    [InlineData(20, 14, 33, 19, 16, false)]
    [InlineData(20, 16, 38, 19, 24, false)]
    [InlineData(20, 16, 38, 19, 25, true)]
    [InlineData(20, 24, 64, 31, 16, false)]
    [InlineData(179, 18, 15, 26, 27, true)]
    [InlineData(179, 20, 20, 28, 27, true)]
    [InlineData(179, 71, 40, 77, 22, false)]
    public async Task Cruza_o_rodea_y_recupera_oro_por_protocolo(short mapa, byte x, byte y, byte meta, byte nivelBot, bool navega)
    {
        var world = new World();
        var loop = new GameLoop();
        var nivel = new Leveling(Datos.LevelExp);
        var dispatcher = new PacketDispatcher(world, loop, new Persistence(AlmacenSqlite.EnMemoria(), nivel), Datos, nivel);
        var p = new Player { Name = "Bruma", Account = "test", CharIndex = world.AllocateCharIndex(),
            Level = nivelBot, Hp = 100, MaxHp = 100, Privileges = 1, Pos = new WorldPos(mapa,x,y) };
        p.Skills[GameLimits.SkillNavegacion] = 80;
        p.Inventory[1] = new InventorySlot { ObjIndex = 474, Amount = 1 };
        var s = new SentidosDelBot { MiNombre = p.Name };
        var t = new TransporteDeBot(p.Name) { SoloLoQueLee = true };
        t.Recibido += s.Recibir;
        int cambios = 0;
        t.Recibido += bytes => { if (bytes[0] == (byte)ServerPacketId.NavigateToggle) Interlocked.Increment(ref cambios); };
        var session = new ClientSession(t, dispatcher) { Player = p };
        p.Connection = session;
        session.MarkAuthed();
        world.Add(p);
        t.Send(ServerMessages.ChangeMap(mapa));
        t.Send(ServerMessages.PosUpdate(x,y));
        t.Send(ServerMessages.UpdateUserStats(p));
        t.Send(ServerMessages.SendSkills(p.Skills));
        t.Send(ServerMessages.ChangeInventorySlot(1, 474, 1, false, 0, 1));
        bool conOro = mapa == 20 && x == 16 && y == 38;
        if (conOro)
        {
            world.SetGround(new WorldPos(20,17,38), GameLimits.ObjOro, 100);
            t.Send(ServerMessages.ObjectCreate(17,38,GameLimits.ObjOro,100));
        }
        var bot = Crear();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var tick = loop.RunAsync(cts.Token);
        var recibir = session.ReceiveLoopAsync(cts.Token);
        try
        {
            if (conOro && !navega)
            {
                Assert.False(await bot.LevantarBotinAsync(t, s, recibir, cts.Token));
                Assert.Equal(0, p.Gold);
            }
            Assert.True(await bot.IrHastaAsync(t, s, mapa, meta, y, recibir, cts.Token, tolerancia: 0));
            Assert.Equal(new WorldPos(mapa,meta,y), p.Pos);
            Assert.False(p.Navigating || s.Navegando);
            Assert.Equal(navega ? 2 : 0, cambios);
            if (!conOro || !navega) return;
            Assert.True(await bot.LevantarBotinAsync(t, s, recibir, cts.Token));
            Assert.Equal(100, p.Gold);
            Assert.False(world.TryGetGround(new WorldPos(20,17,38), out _));
            Assert.True(p.Navigating && s.Navegando);
            Assert.Equal(new WorldPos(20,17,38), p.Pos);
            // Otro jugador ocupa la costa más cercana justo antes de volver.
            var ocupado = new Player { Name = "Otro", Account = "otro", CharIndex = world.AllocateCharIndex(),
                Hp = 100, MaxHp = 100, Pos = new WorldPos(20,16,38) };
            world.Add(ocupado);
            t.Send(ServerMessages.CharacterCreate(ocupado));
            Assert.True(await bot.CostaOBotinAsync(t, s, null, cts.Token));
            Assert.NotEqual(ocupado.Pos, p.Pos);
            Assert.False(p.Navigating || s.Navegando);
            Assert.False(Datos.IsWater(20,p.Pos.X,p.Pos.Y));
            Assert.Equal((p.Pos.X,p.Pos.Y), s.Posicion);
        }
        finally
        {
            t.Terminar();
            cts.Cancel();
            try { await Task.WhenAll(tick, recibir); } catch (OperationCanceledException) { }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Muerte_en_la_orilla_reparte_equipo_y_oro_en_tierra(bool saturada)
    {
        var lugar = (from m in Enumerable.Range(1, 200) where Datos.MapExists(m) && Datos.IsPkMap(m)
            from x in Enumerable.Range(12,75) from y in Enumerable.Range(12,75)
            where !Datos.IsWater(m,x,y) && Datos.IsWater(m,x-1,y-1) && !Datos.IsBlockedTile(m,x-1,y-1)
                && !Datos.IsBlockedTile(m,x,y) && !Datos.IsSafeZone(m,x,y)
                && !Datos.MapExits.ContainsKey((m,x,y)) && !Datos.MapExits.ContainsKey((m,x-1,y-1))
            select new WorldPos((short)m,(byte)x,(byte)y)).First();
        var world = new World { OroQueSeCaeAlMorir = 10000, OroPorMonton = 100 };
        var p = new Player { Name = "Bruma", Account = "test", CharIndex = 1, Gold = 950, Pos = lugar };
        for (int i = 1; i <= 5; i++) p.Inventory[i] = new InventorySlot { ObjIndex = 1, Amount = 1 };
        world.Add(p);
        if (saturada)
            for (int x = Math.Max(1, lugar.X - 15); x <= Math.Min(100, lugar.X + 15); x++)
                for (int y = Math.Max(1, lugar.Y - 15); y <= Math.Min(100, lugar.Y + 15); y++)
                    if (!Datos.IsWater(lugar.Map,x,y))
                        world.SetGround(new WorldPos(lugar.Map,(byte)x,(byte)y), 2, 1);
        PacketDispatcher.KillPlayer(world, Datos, p, "test");
        var piso = world.GroundOnMap(lugar.Map).ToList();
        if (saturada)
        {
            Assert.Equal(950, p.Gold);
            Assert.Equal(5, p.Inventory.Count(i => i.ObjIndex == 1 && i.Amount == 1));
            Assert.All(piso, g => Assert.Equal(2, g.ObjIndex));
            return;
        }
        Assert.Equal(5, piso.Count(g => g.ObjIndex == 1));
        Assert.Equal(950, piso.Where(g => g.ObjIndex == GameLimits.ObjOro).Sum(g => (int)g.Amount));
        Assert.All(piso, g => Assert.False(Datos.IsWater(lugar.Map,g.Pos.X,g.Pos.Y)));
    }
}
