using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// Decisiones del autor del 16/12 sobre la base del tester (reglas de la casa sólo para los bots): el desnudo sin arma no sale a cazar
/// y el mandado se le da aunque tenga energía, y el bot vivo sin salida ni pirata (Pampa en las Ruinas del Destino, 839) le pide al
/// sacerdote y vuelve a su hogar.
/// </summary>
public sealed class LosBotsDel1612Tests : IAsyncDisposable
{
    private const short Ruinas = 839;
    private static readonly Lazy<GameData> Datos = new(GameData.Load);
    private static readonly Lazy<ServerIni> Ini = new(() => ServerIni.Cargar(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "hosting", "Server.ini.ejemplo")));
    private readonly World _mundo = new();
    private readonly GameLoop _loop = new();
    private readonly CancellationTokenSource _fin = new();
    private readonly Task _corriendo;
    private readonly Persistence _db;
    private readonly PacketDispatcher _dispatcher;

    private sealed class Transporte : ITransport
    {
        public string RemoteEndpoint => "test";
        public ValueTask<int> ReceiveAsync(byte[] buffer, CancellationToken ct) => new(0);
        public void Send(byte[] data) { }
        public void Close(string reason) { }
    }

    public LosBotsDel1612Tests()
    {
        var datos = Datos.Value;
        var niveles = new Leveling(datos.LevelExp);
        _db = new Persistence(AlmacenSqlite.EnMemoria(), niveles);
        _dispatcher = new PacketDispatcher(_mundo, _loop, _db, datos, niveles, serverIni: Ini.Value);
        _corriendo = _loop.RunAsync(_fin.Token);
        // El sacerdote de las Ruinas del Destino, donde nace (map839.json).
        _mundo.AddNpc(new Npc
        {
            CharIndex = _mundo.AllocateCharIndex(), Pos = new WorldPos(Ruinas, 13, 78),
            Template = datos.Npc(5)!, IsReviver = true, Hp = 100,
        });
    }

    public async ValueTask DisposeAsync()
    {
        _fin.Cancel();
        // El bucle termina por la cancelación: eso es lo esperado al cerrar, no un error del caso.
        try { await _corriendo.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (OperationCanceledException) { }
        _db.Dispose();
        _fin.Dispose();
    }

    [Theory]
    [InlineData(15, false, false, false)]   // el novato caza igual
    [InlineData(20, false, false, true)]    // desnudo y sin con qué pegar: no
    [InlineData(20, true, false, false)]    // vestido
    [InlineData(20, false, true, false)]    // con arma, nudillos o hechizos
    public void El_desnudo_sin_arma_no_sale_a_cazar(int nivel, bool vestido, bool conQuePegar, bool noCaza)
    {
        Assert.Equal(noCaza, Bot.NoCazaDesnudo(nivel, vestido, conQuePegar));
    }

    [Fact]
    public void Al_bot_el_mandado_se_le_da_aunque_tenga_energia_y_al_jugador_no()
    {
        Assert.True(MandadoParaVestirse.Necesita(20, 250, 0, 0, esBot: true));
        Assert.False(MandadoParaVestirse.Necesita(20, 250, 0, 0));
        Assert.True(MandadoParaVestirse.Necesita(20, 0, 0, 0));
        Assert.False(MandadoParaVestirse.Necesita(20, 250, 60, 0, esBot: true));   // ya tiene para vestirse
    }

    [Fact]
    public void En_las_Ruinas_el_renegado_con_hambre_y_sin_runa_no_tiene_salida_ni_pirata()
    {
        var datos = Datos.Value;
        var ini = Ini.Value;
        Assert.True(Bot.SinSalidaNiPirata(datos, ini, Ruinas, Player.StatusCriminal, conHambreOSed: true, tieneRuna: false));
        Assert.False(Bot.SinSalidaNiPirata(datos, ini, Ruinas, Player.StatusCriminal, conHambreOSed: false, tieneRuna: false));
        Assert.False(Bot.SinSalidaNiPirata(datos, ini, Ruinas, Player.StatusCriminal, conHambreOSed: true, tieneRuna: true));
        // En Orac tampoco le venden al ciudadano, pero hay pirata: ése lo cruza (07/12).
        Assert.False(Bot.SinSalidaNiPirata(datos, ini, 180, Player.StatusCiudadano, conHambreOSed: true, tieneRuna: false));
        // En Rinkel lo atienden.
        Assert.False(Bot.SinSalidaNiPirata(datos, ini, 20, Player.StatusCriminal, conHambreOSed: true, tieneRuna: false));
    }

    private Player Pampa(bool hambre) => new()
    {
        CharIndex = _mundo.AllocateCharIndex(), Name = "Pampa", Account = "pampa", Pos = new WorldPos(Ruinas, 14, 78),
        Level = 17, Race = 2, Class = GameLimits.ClaseMago, Gender = 1, Hp = 111, MaxHp = 111, Stamina = 264,
        Hunger = (byte)(hambre ? 0 : 50), Thirst = (byte)(hambre ? 0 : 50), Bank = 28_400, HomeCity = Cities.Rinkel,
        FactionStatus = Player.StatusCriminal,
    };

    private async Task<Player> DobleClicAlSacerdote(bool esBot, bool hambre)
    {
        var p = Pampa(hambre);
        _mundo.Add(p);
        ITransport t = esBot ? new TransporteDeBot("Pampa") : new Transporte();
        var sesion = new ClientSession(t, _dispatcher) { Player = p };
        p.Connection = sesion;
        _dispatcher.HandleOne(sesion, new ByteQueueReader(new byte[] { (byte)ClientPacketId.DoubleClick, 13, 78 }));
        var procesado = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _loop.Enqueue(() => procesado.SetResult());
        await procesado.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return p;
    }

    [Fact]
    public async Task El_sacerdote_manda_a_su_hogar_al_bot_sin_salida()
    {
        var p = await DobleClicAlSacerdote(esBot: true, hambre: true);
        var casa = Cities.SpawnTile(PacketDispatcher.CiudadDeLaVuelta(Cities.Rinkel, Player.StatusCriminal, 17, Datos.Value, Ini.Value));
        Assert.Equal(casa.Map, p.Pos.Map);
        Assert.True(p.IsAlive);
    }

    [Theory]
    [InlineData(false, true)]    // al jugador, no
    [InlineData(true, false)]    // al bot que todavía tiene qué comer, no
    public async Task Al_jugador_y_al_bot_con_comida_el_sacerdote_no_los_mueve(bool esBot, bool hambre)
    {
        var p = await DobleClicAlSacerdote(esBot, hambre);
        Assert.Equal(Ruinas, p.Pos.Map);
    }
}
