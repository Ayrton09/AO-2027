using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;

namespace CoverAO.Protocol.Tests;

public sealed class SalidasPorAguaDelBotTests
{
    private static readonly GameData Datos = GameData.Load();
    private static readonly Navegante Mapas = new(Datos);
    private static readonly (byte X, byte Y) Islote = (53, 10), Meta = (10, 8);

    [Fact]
    public void Desde_el_islote_elige_la_salida_alcanzable_de_menor_costo()
    {
        var puerta = Mapas.PuertaHacia(23, 24, null, Meta)!.Value.Puerta;
        Assert.Equal(((byte)92, (byte)7), puerta);
        var evitar = new HashSet<(byte, byte)>();
        var ocupadas = new HashSet<(byte, byte)>();
        List<(byte X, byte Y)>? Salir(int limite) => Bot.RutaPorAgua(Datos, 23, Islote, puerta, 0,
            evitar, ocupadas, limite, salida: true, mapas: Mapas);

        Assert.Null(Bot.RutaPorAgua(Datos, 23, Islote, puerta, 0, evitar, ocupadas, 200, salida: true));
        Assert.Null(Salir(50)); // 41 pasos y dos cambios de medio de cinco adicionales cada uno.
        var camino = Salir(51);
        Assert.NotNull(camino);
        Assert.Equal(41, camino.Count);
        Assert.Equal(((byte)92, (byte)8), camino[^1]);
        Assert.DoesNotContain(camino.Take(camino.Count - 1), p => Mapas.EsSalida(23, p.X, p.Y));
        Assert.Equal((24, 10, 8), Datos.MapExits[(23, camino[^1].X, camino[^1].Y)]);

        ocupadas.Add((92, 8));
        Assert.Null(Salir(51));
        Assert.Equal(((byte)92, (byte)9), Salir(52)![^1]);
        evitar.Add((92, 9));
        Assert.Null(Salir(52));
        ocupadas.Clear();
        Assert.Equal(((byte)92, (byte)8), Salir(200)![^1]);
    }

    [Fact]
    public void Las_alternativas_respetan_el_mapa_y_la_zona_de_llegada()
    {
        var hermanas = Mapas.HermanasDe(23, (92, 7))!.Value;
        Assert.True(hermanas.EsHermana(92, 8));
        Assert.False(hermanas.EsHermana(91, 7)); // Lleva al 26.
        Assert.False(hermanas.EsHermana(92, 18)); // Lleva al 24, pero la llegada está bloqueada.
        Assert.Null(Bot.PuertaDelViaje(Mapas, Datos, new ServerIni(), 0, 30, 200, 23, null, 24, Meta,
            Navegante.TopeDeMapas, false, true, _ => true, _ => true, mapa => mapa != 24));
    }

    [Fact]
    public async Task El_bot_cruza_y_regresa_por_protocolo_solo_con_barco()
    {
        var mundo = new World();
        var loop = new GameLoop();
        var nivel = new Leveling(Datos.LevelExp);
        var dispatcher = new PacketDispatcher(mundo, loop, new Persistence(AlmacenSqlite.EnMemoria(), nivel), Datos, nivel);
        var p = new Player { Name = "Bruma", Account = "prueba", CharIndex = mundo.AllocateCharIndex(),
            Level = 30, Hp = 200, MaxHp = 200, Privileges = 1, Pos = new WorldPos(23, Islote.X, Islote.Y) };
        p.Skills[GameLimits.SkillNavegacion] = 80;
        var bot = new Bot(p.Name, null, new EntornoDeBots(dispatcher, new ServerIni(), 0, 0, Datos, Mapas, null!), 1);
        var s = new SentidosDelBot { MiNombre = p.Name };
        var t = new TransporteDeBot(p.Name) { SoloLoQueLee = true };
        t.Recibido += s.Recibir;
        int cambios = 0;
        t.Recibido += bytes => { if (bytes[0] == (byte)ServerPacketId.NavigateToggle) Interlocked.Increment(ref cambios); };
        var cliente = new ClientSession(t, dispatcher) { Player = p };
        p.Connection = cliente;
        cliente.MarkAuthed();
        mundo.Add(p);
        t.Send(ServerMessages.UserIndexInServer(p.CharIndex));
        t.Send(ServerMessages.ChangeMap(23));
        t.Send(ServerMessages.PosUpdate(Islote.X, Islote.Y));
        t.Send(ServerMessages.UpdateUserStats(p));
        t.Send(ServerMessages.SendSkills(p.Skills));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var tick = loop.RunAsync(cts.Token);
        var recibir = cliente.ReceiveLoopAsync(cts.Token);
        try
        {
            Task<bool> Cruzar() => bot.IrHastaAsync(t, s, 24, Meta.X, Meta.Y, recibir, cts.Token, tolerancia: 0);
            Assert.False(await Cruzar());
            Assert.Equal(new WorldPos(23, Islote.X, Islote.Y), p.Pos);
            p.Inventory[1] = new InventorySlot { ObjIndex = 474, Amount = 1 };
            t.Send(ServerMessages.ChangeInventorySlot(1, 474, 1, false, 0, 1));
            Assert.True(await Cruzar());
            Assert.Equal(new WorldPos(24, Meta.X, Meta.Y), p.Pos);
            Assert.True(await bot.IrHastaAsync(t, s, 23, Islote.X, Islote.Y, recibir, cts.Token, tolerancia: 0));
            Assert.Equal(new WorldPos(23, Islote.X, Islote.Y), p.Pos);
            Assert.Equal(4, cambios);
            Assert.False(p.Navigating || s.Navegando);
        }
        finally
        {
            t.Terminar();
            cts.Cancel();
            try { await Task.WhenAll(tick, recibir); } catch (OperationCanceledException) { }
        }
    }
}
