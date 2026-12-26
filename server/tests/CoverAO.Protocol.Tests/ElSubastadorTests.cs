using System.Collections.Concurrent;
using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// EL SUBASTADOR, de punta a punta contra el dispatcher (regla de la casa, 06/10; ver <c>PacketDispatcher.Subastas</c>):
/// publicar cobra el depósito y saca de la mochila, ofertar retiene el oro, la compra directa reparte a las bóvedas, lo
/// vencido vuelve, y lo del desconectado le llega al entrar.
/// </summary>
public class ElSubastadorTests : IDisposable
{
    private readonly GameData _datos = GameData.Load();
    private readonly World _world = new();
    private readonly GameLoop _loop = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _corriendo;
    private readonly PacketDispatcher _dispatcher;
    private readonly Persistence _db;
    private readonly Npc _subastador;
    private long _ahora = 1_800_000_000;

    private const short Pocion = 38;
    private const short Mapa = 1;

    private sealed class Transporte : ITransport
    {
        public readonly ConcurrentQueue<byte[]> Recibidos = new();
        public string RemoteEndpoint => "test";
        public ValueTask<int> ReceiveAsync(byte[] buffer, CancellationToken ct) => new(0);
        public void Send(byte[] data) => Recibidos.Enqueue(data);
        public void Close(string reason) { }
        public List<byte[]> De(ServerPacketId id) => Recibidos.Where(x => x.Length > 0 && x[0] == (byte)id).ToList();
    }

    public ElSubastadorTests()
    {
        var leveling = new Leveling(_datos.LevelExp);
        _db = new Persistence(AlmacenSqlite.EnMemoria(), leveling);
        _dispatcher = new PacketDispatcher(_world, _loop, _db, _datos, leveling) { RelojDeSubastas = () => _ahora };
        _subastador = new Npc
        {
            CharIndex = _world.AllocateCharIndex(), Template = _datos.Npc(164)!, Pos = new WorldPos(Mapa, 45, 76), IsSubastador = true,
        };
        _world.AddNpc(_subastador);
        _corriendo = _loop.RunAsync(_cts.Token);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _corriendo.Wait(TimeSpan.FromSeconds(5)); } catch { /* cancelado */ }
    }

    private (Player, ClientSession, Transporte) Conectado(string nombre, byte x = 45, byte y = 77)
    {
        var p = new Player
        {
            CharIndex = _world.AllocateCharIndex(), Name = nombre, Account = nombre.ToLowerInvariant(), Pos = new WorldPos(Mapa, x, y),
            Heading = 3, Hp = 100, MaxHp = 100, Level = 30, Privileges = 1, Gold = 10_000, TargetNpc = _subastador.CharIndex,
        };
        var t = new Transporte();
        var sesion = new ClientSession(t, _dispatcher) { Player = p };
        p.Connection = sesion;
        _world.Add(p);
        return (p, sesion, t);
    }

    private async Task Mandar(ClientSession s, ByteQueueWriter w)
    {
        _dispatcher.HandleOne(s, new ByteQueueReader(w.ToArray()));
        await Task.Delay(250);
    }

    [Theory]
    [InlineData(45, 73)]
    [InlineData(47, 76)]
    public async Task Un_bot_sin_barco_compra_la_barca_fabricada_y_la_retira_del_banco(byte x, byte y)
    {
        // El vendedor sólo tiene madera. El comprador elige por su cuenta en el Centro.
        var (vendedor, sesion, _) = Conectado("Aldo", 44, 76);
        vendedor.Stamina = vendedor.MaxStamina = 300;
        vendedor.Skills[GameLimits.SkillCarpinteria] = 80;
        vendedor.Inventory[1] = new InventorySlot { ObjIndex = GameLimits.WoodObj, Amount = 10_000 };
        await Mandar(sesion, new ByteQueueWriter().WriteByte((byte)ClientPacketId.CraftCarpenter).WriteInteger(474).WriteInteger(1));
        int ranura = Array.FindIndex(vendedor.Inventory, i => i.ObjIndex == 474);
        Assert.True(ranura > 0);
        var precio = Bot.PrecioDeSubasta(Bot.ValorDeMercado(_datos, 474));
        await Publicar(sesion, (byte)ranura, 1, precio.Inicial, precio.Final, 12);
        Assert.Equal(474, Assert.Single(_world.Subastas.Abiertas).Objeto);

        var p = new Player { CharIndex = _world.AllocateCharIndex(), Name = "Bruma", Account = "bruma",
            Level = 30, Hp = 200, MaxHp = 200, Gold = 250_000, Privileges = 1, Class = 3, Race = 1,
            Gender = 1, Stamina = 300, MaxStamina = 300, Pos = new WorldPos(Mapa, x, y) };
        p.Skills[GameLimits.SkillNavegacion] = 80;
        var cuenta = _db.CreateAccount(p.Account, "clave_larga_de_prueba", esBot: true);
        _db.CreateCharacter(cuenta, p.Name, p.CharIndex, p.Race, p.Gender, p.Class, 1, 1);
        _db.SaveCharacter(p);
        var s = new SentidosDelBot { MiNombre = p.Name };
        var t = new TransporteDeBot(p.Name);
        t.Recibido += s.Recibir;
        var cliente = new ClientSession(t, _dispatcher) { Player = p };
        p.Connection = cliente;
        _world.Add(p);
        t.Send(ServerMessages.UserIndexInServer(p.CharIndex));
        t.Send(ServerMessages.ChangeMap(Mapa));
        t.Send(ServerMessages.CharacterCreate(p));
        t.Send(ServerMessages.CharacterCreate(_subastador));
        t.Send(ServerMessages.SendSkills(p.Skills));
        t.Send(ServerMessages.UpdateUserStats(p));
        foreach (var sp in _datos.MapSpawns[Mapa].Where(n => _datos.Npc(n.NpcIndex)?.NpcType == 4))
        {
            var banco = new Npc { CharIndex = _world.AllocateCharIndex(), Template = _datos.Npc(sp.NpcIndex)!,
                Pos = new WorldPos(Mapa, (byte)sp.X, (byte)sp.Y), IsBanker = true };
            _world.AddNpc(banco);
        }
        WorldPopulator.PlaceObjects(_world, _datos);
        var bot = new Bot(p.Name, null, new EntornoDeBots(_dispatcher, new ServerIni(), 0, 0, _datos, new Navegante(_datos), null!), 1);
        Assert.Equal(0, bot.Barco(s));
        var recibir = cliente.ReceiveLoopAsync(_cts.Token);
        try
        {
            // Del Subastador al banco para revisar la bóveda, de vuelta a comprar y al banco a retirar.
            Assert.True(await bot.PasarPorLaSubastaAsync(t, s, recibir, _cts.Token).WaitAsync(TimeSpan.FromSeconds(120)));
            Assert.True(s.VecesQueVioLaBoveda >= 2);
            Assert.True(s.VecesQueVioLasSubastas >= 2);
            Assert.Empty(_world.Subastas.Abiertas);
            Assert.Equal(250_000 - precio.Final, p.Gold);
            Assert.True(!p.BankInventory.Any(i => i.ObjIndex == 474), $"Barca en la bóveda. Posición {p.Pos}, banco visto {s.VecesQueVioElBanco}, bóveda {s.VecesQueVioLaBoveda}");
            Assert.Equal(474, p.Inventory[bot.Barco(s)].ObjIndex);
        }
        finally
        {
            t.Terminar();
            await recibir;
        }
    }

    private Task Publicar(ClientSession s, byte ranura, short cantidad, int inicial, int final, byte horas) =>
        Mandar(s, new ByteQueueWriter().WriteByte((byte)ClientPacketId.SubastaPublicar).WriteByte(ranura).WriteInteger(cantidad)
            .WriteLong(inicial).WriteLong(final).WriteByte(horas));

    private Task Ofertar(ClientSession s, int id, int monto) =>
        Mandar(s, new ByteQueueWriter().WriteByte((byte)ClientPacketId.SubastaOfertar).WriteLong(id).WriteLong(monto));

    private Task Comprar(ClientSession s, int id) =>
        Mandar(s, new ByteQueueWriter().WriteByte((byte)ClientPacketId.SubastaComprar).WriteLong(id));

    private async Task EnElLoop(Action a)
    {
        var listo = new TaskCompletionSource();
        _loop.Enqueue(() => { a(); listo.SetResult(); });
        await listo.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static short EnLaBoveda(Player p, short objeto) =>
        (short)p.BankInventory.Where(b => !b.IsEmpty && b.ObjIndex == objeto).Sum(b => b.Amount);

    /// <summary>
    /// LA LISTA SE REFRESCA SOLA para el que tiene la ventana abierta (`PacketDispatcher.AvisarALosQueMiranLasSubastas`): Elmo abre la
    /// ventana, Aldo publica, y en la ronda siguiente a Elmo le llega la lista sin apretar Actualizar. Al que se fue del Subastador,
    /// no. Pendiente del 06/10 ("la lista no se refresca sola para los demás que la tienen abierta").
    /// </summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task La_lista_se_refresca_sola_para_el_que_la_mira(bool seFue, int listas)
    {
        var (aldo, s, _) = Conectado("Aldo");
        var (elmo, sElmo, tElmo) = Conectado("Elmo", 46, 77);
        aldo.Inventory[1] = new InventorySlot { ObjIndex = Pocion, Amount = 8 };
        await Mandar(sElmo, new ByteQueueWriter().WriteByte((byte)ClientPacketId.DoubleClick).WriteByte(45).WriteByte(76));
        Assert.Single(tElmo.De(ServerPacketId.SubastasLista));
        await EnElLoop(_dispatcher.SubastasAlDia);   // la ronda que ya estaba: nada nuevo que avisar
        if (seFue) elmo.Pos = new WorldPos(Mapa, 60, 77);
        await Task.Delay(300);   // lo que la sesión todavía estaba mandando
        tElmo.Recibidos.Clear();

        await Publicar(s, 1, 5, 100, 1000, 3);
        Assert.Empty(tElmo.De(ServerPacketId.SubastasLista));
        await Task.Delay(5_100);   // una ronda de `SubastasAlDia` cada cinco segundos
        await EnElLoop(_dispatcher.SubastasAlDia);
        await Task.Delay(300);

        Assert.Equal(listas, tElmo.De(ServerPacketId.SubastasLista).Count);
    }

    [Fact]
    public async Task Publicar_cobra_el_deposito_saca_de_la_mochila_y_manda_la_lista()
    {
        var (aldo, s, t) = Conectado("Aldo");
        aldo.Inventory[1] = new InventorySlot { ObjIndex = Pocion, Amount = 8 };

        await Publicar(s, 1, 5, 100, 1000, 3);

        var sub = Assert.Single(_world.Subastas.Abiertas);
        Assert.Equal(("Aldo", Pocion, (short)5, 100L, 1000L), (sub.Vendedor, sub.Objeto, sub.Cantidad, sub.PrecioInicial, sub.PrecioFinal));
        Assert.Equal(_ahora + 3 * 3600, sub.Termina);
        Assert.Equal(10_000 - 40, aldo.Gold);                     // 10 x 3 hs + el 1 % de 1000
        Assert.Equal(3, aldo.Inventory[1].Amount);
        Assert.NotEmpty(t.De(ServerPacketId.SubastasLista));
    }

    [Fact]
    public async Task Lejos_del_subastador_no_se_publica()
    {
        var (aldo, s, _) = Conectado("Aldo", 60, 60);
        aldo.Inventory[1] = new InventorySlot { ObjIndex = Pocion, Amount = 8 };

        await Publicar(s, 1, 5, 100, 0, 3);

        Assert.Empty(_world.Subastas.Abiertas);
        Assert.Equal(8, aldo.Inventory[1].Amount);
    }

    [Fact]
    public async Task Lo_de_novato_no_se_subasta()
    {
        var (aldo, s, _) = Conectado("Aldo");
        short novato = Enumerable.Range(1, 3000).Select(i => _datos.Obj((short)i)).First(o => o is { IsNewbie: true })!.Index;
        aldo.Inventory[1] = new InventorySlot { ObjIndex = novato, Amount = 1 };

        await Publicar(s, 1, 1, 100, 0, 3);

        Assert.Empty(_world.Subastas.Abiertas);
        Assert.Equal(1, aldo.Inventory[1].Amount);
    }

    [Fact]
    public async Task La_compra_directa_reparte_a_las_bovedas_y_le_devuelve_al_superado()
    {
        var (aldo, sa, _) = Conectado("Aldo");
        var (bruma, sb, _) = Conectado("Bruma", 46, 77);
        var (ciro, sc, _) = Conectado("Ciro", 44, 77);
        aldo.Inventory[1] = new InventorySlot { ObjIndex = Pocion, Amount = 5 };
        await Publicar(sa, 1, 5, 100, 1000, 3);
        int id = _world.Subastas.Abiertas[0].Id;

        await Ofertar(sb, id, 200);
        Assert.Equal(10_000 - 200, bruma.Gold);

        await Comprar(sc, id);

        Assert.Empty(_world.Subastas.Abiertas);
        Assert.Empty(_world.Subastas.Pendientes);
        Assert.Equal(10_000 - 1000, ciro.Gold);
        Assert.Equal(5, EnLaBoveda(ciro, Pocion));
        Assert.Equal(1000, aldo.Bank);
        Assert.Equal(200, bruma.Bank);
    }

    /// <summary>
    /// OFERTAR Y COMPRAR GUARDAN YA al que paga y a los que reciben (auditoría del 22/10): el Centro se volcaba a los 500 ms y el
    /// personaje recién en el autoguardado, y una caída en el medio le devolvía el oro al que ya había pagado.
    /// </summary>
    [Fact]
    public async Task Ofertar_y_comprar_guardan_ya_a_los_personajes()
    {
        foreach (string n in new[] { "Aldo", "Bruma", "Ciro" })
            _db.CreateCharacter(_db.CreateAccount(n.ToLowerInvariant(), "clave_test")!, n, 1, race: 1, gender: 1, @class: 1, homeland: 1, head: 1);
        var (aldo, sa, _) = Conectado("Aldo");
        var (bruma, sb, _) = Conectado("Bruma", 46, 77);
        var (ciro, sc, _) = Conectado("Ciro", 44, 77);
        aldo.Inventory[1] = new InventorySlot { ObjIndex = Pocion, Amount = 5 };
        await Publicar(sa, 1, 5, 100, 1000, 3);
        int id = _world.Subastas.Abiertas[0].Id;

        await Ofertar(sb, id, 200);
        Assert.Equal(10_000 - 200, _db.LoadCharacter("Bruma", 0, "bruma")!.Gold);

        await Comprar(sc, id);
        var ciroGuardado = _db.LoadCharacter("Ciro", 0, "ciro")!;
        Assert.Equal(10_000 - 1000, ciroGuardado.Gold);
        Assert.Equal(5, EnLaBoveda(ciroGuardado, Pocion));
        Assert.Equal(200, _db.LoadCharacter("Bruma", 0, "bruma")!.Bank);   // al superado, lo devuelto también
        Assert.Equal(1000, _db.LoadCharacter("Aldo", 0, "aldo")!.Bank);
    }

    [Fact]
    public async Task No_se_oferta_en_la_propia()
    {
        var (aldo, s, t) = Conectado("Aldo");
        aldo.Inventory[1] = new InventorySlot { ObjIndex = Pocion, Amount = 5 };
        await Publicar(s, 1, 5, 100, 0, 3);

        await Ofertar(s, _world.Subastas.Abiertas[0].Id, 500);

        Assert.Null(_world.Subastas.Abiertas[0].Comprador);
        Assert.Equal(10_000 - 31, aldo.Gold);                     // sólo el depósito: 30 + el 1 % de 100
    }

    [Fact]
    public async Task Vencida_sin_ofertas_vuelve_a_la_boveda_y_al_desconectado_le_llega_al_entrar()
    {
        var (aldo, s, _) = Conectado("Aldo");
        aldo.Inventory[1] = new InventorySlot { ObjIndex = Pocion, Amount = 5 };
        await Publicar(s, 1, 5, 100, 0, 3);
        _world.Remove(aldo.CharIndex);   // se desconecta

        _ahora += 3 * 3600;
        await EnElLoop(_dispatcher.SubastasAlDia);

        Assert.Empty(_world.Subastas.Abiertas);
        Assert.Equal(new[] { new EntregaDeSubasta("Aldo", Pocion, 5, 0) }, _world.Subastas.Pendientes);

        await EnElLoop(() => _dispatcher.EntregarLoDeLasSubastas(aldo));   // lo que hace el ingreso
        Assert.Empty(_world.Subastas.Pendientes);
        Assert.Equal(5, EnLaBoveda(aldo, Pocion));
    }

    [Fact]
    public async Task Con_la_boveda_llena_el_objeto_espera()
    {
        _db.CreateCharacter(_db.CreateAccount("aldo", "clave_test")!, "Aldo", 1, 1, 1, 1, 1, 1);
        var (aldo, s, _) = Conectado("Aldo");
        aldo.Inventory[1] = new InventorySlot { ObjIndex = Pocion, Amount = 5 };
        await Publicar(s, 1, 5, 100, 0, 3);
        for (int i = 1; i <= GameLimits.MaxBankSlots; i++) aldo.BankInventory[i] = new InventorySlot { ObjIndex = 1, Amount = 1 };
        int oroGuardado = _db.LoadCharacter("Aldo", 0, "aldo")!.Gold;
        aldo.Gold += 17;

        _ahora += 3 * 3600;
        await EnElLoop(_dispatcher.SubastasAlDia);

        Assert.Single(_world.Subastas.Pendientes);
        Assert.Equal(0, EnLaBoveda(aldo, Pocion));
        Assert.Equal(oroGuardado, _db.LoadCharacter("Aldo", 0, "aldo")!.Gold);

        aldo.BankInventory[1] = default;
        await EnElLoop(() => _dispatcher.EntregarLoDeLasSubastas(aldo));
        Assert.Empty(_world.Subastas.Pendientes);
        var ficha = _db.LoadCharacter("Aldo", 0, "aldo")!;
        Assert.Equal(aldo.Gold, ficha.Gold);
        Assert.Equal(5, EnLaBoveda(ficha, Pocion));
    }
}
