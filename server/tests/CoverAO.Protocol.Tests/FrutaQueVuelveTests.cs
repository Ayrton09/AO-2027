using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>La fruta del bosque se junta, queda en el piso y vuelve a dar en unos minutos: ver <see cref="FrutaQueVuelve"/>.</summary>
public sealed class FrutaQueVuelveTests
{
    private const short Banana = 158;
    private static readonly WorldPos Bananero = new(67, 19, 9);   // 40 bananas del mapa, en el 67

    private sealed class Transporte : ITransport
    {
        public string RemoteEndpoint => "tcp:10.0.0.7:1111";
        public ValueTask<int> ReceiveAsync(byte[] buffer, CancellationToken ct) => new(0);
        public void Send(byte[] data) { }
        public void Close(string reason) { }
    }

    [Fact]
    public void Cuenta_la_comida_que_puso_el_mapa_y_vuelve_a_los_diez_minutos()
    {
        var fruta = new FrutaQueVuelve(GameData.Load());
        Assert.True(fruta.Baldosas > 100);
        Assert.True(fruta.EsDelMapa(Bananero, Banana));
        Assert.False(fruta.EsDelMapa(Bananero, 1));
        Assert.False(fruta.EsDelMapa(Bananero with { X = 20 }, Banana));
        Assert.True(fruta.HayParaJuntar(Bananero, 1_000));
        fruta.Juntada(Bananero, 1_000);
        Assert.False(fruta.HayParaJuntar(Bananero, 1_000 + FrutaQueVuelve.MinutosParaVolver * 60_000L - 1));
        Assert.True(fruta.HayParaJuntar(Bananero, 1_000 + FrutaQueVuelve.MinutosParaVolver * 60_000L));
        Assert.True(fruta.HayParaJuntar(Bananero with { X = 50, Y = 13 }, 1_000));
    }

    [Fact]
    public async Task Se_junta_queda_en_el_piso_y_no_vuelve_a_dar_enseguida()
    {
        var datos = GameData.Load();
        var niveles = new Leveling(datos.LevelExp);
        using var almacen = AlmacenSqlite.EnMemoria();
        using var db = new Persistence(almacen, niveles);
        var mundo = new World();
        WorldPopulator.PlaceObjects(mundo, datos);
        var loop = new GameLoop();
        var dispatcher = new PacketDispatcher(mundo, loop, db, datos, niveles);
        var cuenta = db.CreateAccount("frutero", "clave_larga_de_prueba");
        var p = db.CreateCharacter(cuenta, "Frutero", 1, race: 1, gender: 1, @class: 1, homeland: 1, head: 1);
        for (int i = 1; i <= GameLimits.MaxInventorySlots; i++) p.Inventory[i] = default;
        p.Pos = Bananero;
        p.Hp = p.MaxHp = 100;
        mundo.Add(p);
        var sesion = new ClientSession(new Transporte(), dispatcher) { Player = p };
        p.Connection = sesion;

        dispatcher.HandleOne(sesion, new ByteQueueReader(new[] { (byte)ClientPacketId.PickUp }));
        dispatcher.HandleOne(sesion, new ByteQueueReader(new[] { (byte)ClientPacketId.PickUp }));
        var procesado = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        loop.Enqueue(() => procesado.SetResult());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var corriendo = loop.RunAsync(cts.Token);
        try
        {
            await procesado.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(40, p.Inventory.Where(s => s.ObjIndex == Banana).Sum(s => s.Amount));
            Assert.True(mundo.TryGetGround(Bananero, out var sigue));
            Assert.Equal(Banana, sigue.ObjIndex);
        }
        finally
        {
            cts.Cancel();
            await corriendo;
            sesion.Close("fin de prueba");
        }
    }
}
