using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;

namespace CoverAO.Protocol.Tests;

public sealed class BarcoEnLaBovedaTests
{
    private static readonly GameData Datos = GameData.Load();
    private static readonly Navegante Mapas = new(Datos);
    private const short Barca = 474, Galera = 475;
    private const int Precio = 97_500;
    private const long Ahora = 1_800_000_000;

    private static Player Comprador(World mundo)
    {
        var p = new Player { Name = "Bruma", Account = "bruma", CharIndex = mundo.AllocateCharIndex(),
            Class = 3, Gender = 1, Race = 1, Privileges = 1, Level = 30, Hp = 200, MaxHp = 200,
            Gold = 300_000, Pos = new WorldPos(1, 47, 76) };
        p.Skills[GameLimits.SkillNavegacion] = 80;
        return p;
    }

    [Theory]
    [InlineData(40, true)]
    [InlineData(55, false)]
    public void Solo_una_embarcacion_que_puede_usar_reemplaza_la_compra(byte habilidad, bool compra)
    {
        var p = Comprador(new World());
        p.Skills[GameLimits.SkillNavegacion] = habilidad;
        var bot = new Bot(p.Name, null, new EntornoDeBots(null!, new ServerIni(), 0, 0, Datos, Mapas, null!), 1);
        var s = new SentidosDelBot();
        s.Recibir(ServerMessages.UpdateUserStats(p));
        s.Recibir(ServerMessages.SendSkills(p.Skills));
        s.Recibir(ServerMessages.ChangeBankSlot(2, Galera, 1, 0));
        s.Recibir(ServerMessages.BankInit(goliath: false));
        var oferta = new ServerMessages.FilaDeSubasta(1, Barca, 1, 75_000, Precio, "Osmar", 60, "");
        Assert.Equal(compra, bot.ConvieneElBarco(s, oferta, p.Gold));
    }

    private static Npc Subastador(World mundo)
    {
        var npc = new Npc { CharIndex = mundo.AllocateCharIndex(), Template = Datos.Npc(164)!,
            Pos = new WorldPos(1, 45, 76), IsSubastador = true };
        mundo.AddNpc(npc);
        return npc;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Tras_reiniciar_no_recompra_y_retira_si_el_banco_atiende(bool atiende)
    {
        var nivel = new Leveling(Datos.LevelExp);
        using var db = new Persistence(AlmacenSqlite.EnMemoria(), nivel);
        var primero = new World();
        var p = Comprador(primero);
        var cuenta = db.CreateAccount(p.Account, "clave_larga_de_prueba", esBot: true)!;
        db.CreateCharacter(cuenta, p.Name, p.CharIndex, p.Race, p.Gender, p.Class, 1, 1);
        primero.Add(p);
        p.TargetNpc = Subastador(primero).CharIndex;
        var primera = primero.Subastas.Publicar("Osmar", Barca, 1, 75_000, Precio, 12, Ahora);
        var otra = primero.Subastas.Publicar("Aldo", Barca, 1, 75_000, Precio, 12, Ahora);
        var loop = new GameLoop();
        var dispatcher = new PacketDispatcher(primero, loop, db, Datos, nivel) { RelojDeSubastas = () => Ahora };
        var sesion = new ClientSession(new TransporteDeBot(p.Name), dispatcher) { Player = p };
        p.Connection = sesion;
        var tick = loop.RunAsync(CancellationToken.None);
        try
        {
            var compra = new ByteQueueWriter().WriteByte((byte)ClientPacketId.SubastaComprar).WriteLong(primera.Id);
            dispatcher.HandleOne(sesion, new ByteQueueReader(compra.ToArray()));
            await loop.SincronizarContinuacionesAsync().WaitAsync(TimeSpan.FromSeconds(5));
            db.EsperarEscriturasPendientes();
        }
        finally
        {
            loop.Stop();
            await tick;
            sesion.Close("fin");
        }

        // Reabrir con la ficha y el Centro persistidos. El bot nuevo no vio el aviso de entrega.
        var mundo = new World();
        var centro = db.LoadSubastas();
        mundo.Subastas.Cargar(centro.Abiertas, centro.Pendientes);
        var nuevo = db.LoadCharacter(p.Name, mundo.AllocateCharIndex(), p.Account)!;
        Assert.Equal(300_000 - Precio, nuevo.Gold);
        Assert.Equal(1, Assert.Single(nuevo.BankInventory, i => i.ObjIndex == Barca).Amount);
        Assert.DoesNotContain(nuevo.Inventory, i => i.ObjIndex == Barca);
        var subastador = Subastador(mundo);
        // Para aislar la recuperación, ambos mostradores quedan a distancia de interacción.
        // El cliente reconoce la ficha 24 en ambos casos. Sin el rol, el servidor no abre el banco.
        var banco = new Npc { CharIndex = mundo.AllocateCharIndex(), Template = Datos.Npc(24)!,
            Pos = new WorldPos(1, 46, 75), IsBanker = atiende };
        mundo.AddNpc(banco);
        mundo.Add(nuevo);
        var segundo = new GameLoop();
        var servidor = new PacketDispatcher(mundo, segundo, db, Datos, nivel) { RelojDeSubastas = () => Ahora };
        var bot = new Bot(nuevo.Name, null, new EntornoDeBots(servidor, new ServerIni(), 0, 0, Datos, Mapas, null!), 1);
        var s = new SentidosDelBot { MiNombre = nuevo.Name };
        var t = new TransporteDeBot(nuevo.Name) { SoloLoQueLee = true };
        t.Recibido += s.Recibir;
        var cliente = new ClientSession(t, servidor) { Player = nuevo };
        nuevo.Connection = cliente;
        cliente.MarkAuthed();
        t.Send(ServerMessages.UserIndexInServer(nuevo.CharIndex));
        t.Send(ServerMessages.ChangeMap(1));
        t.Send(ServerMessages.CharacterCreate(nuevo));
        t.Send(ServerMessages.CharacterCreate(subastador));
        t.Send(ServerMessages.CharacterCreate(banco));
        t.Send(ServerMessages.SendSkills(nuevo.Skills));
        t.Send(ServerMessages.UpdateUserStats(nuevo));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var corriendo = segundo.RunAsync(cts.Token);
        var recibir = cliente.ReceiveLoopAsync(cts.Token);
        try
        {
            Assert.Equal(0, s.VecesQueVioLaBoveda);
            Assert.False(await bot.PasarPorLaSubastaAsync(t, s, recibir, cts.Token));
            Assert.Equal(atiende, s.VecesQueVioLaBoveda > 0);
            Assert.True(s.VecesQueVioLasSubastas >= 2);
            Assert.Equal(otra.Id, Assert.Single(s.Subastas).Id);
            Assert.Equal(otra.Id, Assert.Single(mundo.Subastas.Abiertas).Id);
            Assert.Equal(300_000 - Precio, nuevo.Gold);
            Assert.Equal(atiende ? 0 : 1, nuevo.BankInventory.Where(i => i.ObjIndex == Barca).Sum(i => i.Amount));
            Assert.Equal(atiende ? 1 : 0, nuevo.Inventory.Where(i => i.ObjIndex == Barca).Sum(i => i.Amount));
            Assert.Equal(atiende, bot.Barco(s) != 0);
        }
        finally
        {
            t.Terminar();
            cts.Cancel();
            try { await Task.WhenAll(corriendo, recibir); } catch (OperationCanceledException) { }
        }
    }
}
