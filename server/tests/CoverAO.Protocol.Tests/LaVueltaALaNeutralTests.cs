using System.Text;
using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// LA VUELTA A LA NEUTRAL, de punta a punta por el servidor (regla de la casa <c>VolverALaNeutral</c>, decidida por el autor el 05/12):
/// la runa y el /HOGAR del renegado con el hogar en Ullathorpe lo llevan a Rinkel, con un aviso; con la regla apagada, a Ullathorpe.
/// </summary>
public sealed class LaVueltaALaNeutralTests : IDisposable
{
    private readonly GameData _datos = GameData.Load();
    private readonly World _world = new();
    private readonly GameLoop _loop = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _corriendo;
    private PacketDispatcher _dispatcher;

    private const short Runa = 1600;
    private const string Aviso = "Los guardias de tu hogar te atacan";

    private sealed class Transporte : ITransport
    {
        public readonly List<byte[]> Enviado = new();
        public string RemoteEndpoint => "test";
        public ValueTask<int> ReceiveAsync(byte[] buffer, CancellationToken ct) => new(0);
        public void Send(byte[] data) { lock (Enviado) Enviado.Add(data); }
        public void Close(string reason) { }

        public bool Dijo(string texto)
        {
            lock (Enviado)
                return Enviado.Any(d => Encoding.Latin1.GetString(d).Contains(texto) || Encoding.UTF8.GetString(d).Contains(texto));
        }
    }

    public LaVueltaALaNeutralTests()
    {
        _dispatcher = Armar(null);
        _corriendo = _loop.RunAsync(_cts.Token);
    }

    private PacketDispatcher Armar(ServerIni? ini)
    {
        var leveling = new Leveling(_datos.LevelExp);
        return new PacketDispatcher(_world, _loop, new Persistence(AlmacenSqlite.EnMemoria(), leveling), _datos, leveling, serverIni: ini);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _corriendo.Wait(TimeSpan.FromSeconds(5)); } catch { /* cancelado */ }
    }

    private (Player Jugador, ClientSession Sesion, Transporte Red) Renegado(bool vivo, WorldPos donde)
    {
        var p = new Player
        {
            CharIndex = _world.AllocateCharIndex(), Name = "Fiona", Account = "fiona", Pos = donde, Heading = 2,
            Hp = vivo ? 100 : 0, MaxHp = 100, Level = 20, HomeCity = Cities.Ullathorpe, FactionStatus = Player.StatusCriminal,
        };
        p.Inventory[1] = new InventorySlot { ObjIndex = Runa, Amount = 1 };
        var red = new Transporte();
        var sesion = new ClientSession(red, _dispatcher) { Player = p };
        p.Connection = sesion;
        _world.Add(p);
        return (p, sesion, red);
    }

    private async Task Mandar(ClientSession sesion, params byte[] paquete)
    {
        _dispatcher.HandleOne(sesion, new ByteQueueReader(paquete));
        var listo = new TaskCompletionSource();
        _loop.Enqueue(() => listo.SetResult());
        await listo.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Muerto_la_runa_lo_lleva_a_revivir_a_Rinkel_con_el_aviso()
    {
        var (p, sesion, red) = Renegado(vivo: false, new WorldPos(15, 50, 50));
        await Mandar(sesion, (byte)ClientPacketId.UseItem, 1);
        Assert.Equal(Cities.DeadTile(Cities.Rinkel), p.Pos);
        Assert.Equal(Cities.Ullathorpe, p.HomeCity);   // el hogar no se le toca: lo cambia él con el sacerdote
        EsperaDelEscritor.Hasta(() => red.Dijo(Aviso));
        Assert.True(red.Dijo(Aviso));
    }

    [Fact]
    public async Task Vivo_en_un_mapa_seguro_la_runa_lo_lleva_a_Rinkel()
    {
        Assert.False(_datos.IsPkMap(218), "premisa: Tiama no es pk");
        var (p, sesion, red) = Renegado(vivo: true, new WorldPos(218, 46, 40));
        await Mandar(sesion, (byte)ClientPacketId.UseItem, 1);
        Assert.Equal(Cities.SpawnTile(Cities.Rinkel), p.Pos);
        EsperaDelEscritor.Hasta(() => red.Dijo(Aviso));
        Assert.True(red.Dijo(Aviso));
    }

    [Fact]
    public async Task Vivo_en_un_mapa_pk_la_runa_no_lo_mueve_ni_avisa_la_vuelta()
    {
        Assert.True(_datos.IsPkMap(15), "premisa: el 15 es pk");
        var (p, sesion, red) = Renegado(vivo: true, new WorldPos(15, 50, 50));
        var antes = p.Pos;
        await Mandar(sesion, (byte)ClientPacketId.UseItem, 1);
        Assert.Equal(antes, p.Pos);
        Assert.False(red.Dijo(Aviso));
    }

    [Fact]
    public async Task Muerto_el_regreso_al_hogar_lo_lleva_a_Rinkel()
    {
        var (p, sesion, red) = Renegado(vivo: false, new WorldPos(15, 50, 50));
        await Mandar(sesion, (byte)ClientPacketId.RegresarHogar);
        Assert.Equal(Cities.DeadTile(Cities.Rinkel), p.Pos);
        EsperaDelEscritor.Hasta(() => red.Dijo(Aviso));
        Assert.True(red.Dijo(Aviso));
    }

    [Fact]
    public async Task Con_la_regla_apagada_vuelve_a_Ullathorpe_sin_aviso()
    {
        _dispatcher = Armar(ServerIni.Desde(IniFile.Parse("[INIT]\nVolverALaNeutral=0\n"), "C:\\server\\Server.ini"));
        var (p, sesion, red) = Renegado(vivo: false, new WorldPos(15, 50, 50));
        await Mandar(sesion, (byte)ClientPacketId.UseItem, 1);
        Assert.Equal(Cities.DeadTile(Cities.Ullathorpe), p.Pos);
        Assert.False(red.Dijo(Aviso));
    }
}
