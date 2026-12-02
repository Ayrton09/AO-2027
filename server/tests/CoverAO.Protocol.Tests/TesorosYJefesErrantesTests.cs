using System.Collections.Concurrent;
using System.Text;
using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// LOS TESOROS ESCONDIDOS Y LOS JEFES ERRANTES (reglas de la casa <c>MinutosEntreTesoros</c> y <c>MinutosEntreJefes</c>, pedidas
/// por el autor el 2026-12-02; no existen en el original). Se miden sobre la data real: dónde cae el cofre, quién lo puede
/// abrir y qué trae; y que el jefe sea un jefe de verdad, que caiga en campo y que al irse no vuelva.
/// </summary>
public class TesorosYJefesErrantesTests : IDisposable
{
    /// <summary>El alcance a pie, calculado UNA vez para toda la clase: es un recorrido de todo el mundo y repetirlo en cada test
    /// cargaba la máquina en medio de la suite (otros tests dependen de tiempos).</summary>
    private static readonly Lazy<AlcanceAPie> Alcance = new(() => AlcanceAPie.Calcular(GameData.Load(), Cities.PuntosDeAparicion));

    private readonly string _ruta = Path.Combine(Path.GetTempPath(), "coverao_tesoro_" + Guid.NewGuid().ToString("N") + ".ini");
    private readonly GameData _datos = GameData.Load();
    private readonly World _world = new();
    private readonly GameLoop _loop = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _corriendo;

    private sealed class Transporte : ITransport
    {
        public readonly ConcurrentQueue<byte[]> Recibidos = new();
        public string RemoteEndpoint => "test";
        public ValueTask<int> ReceiveAsync(byte[] buffer, CancellationToken ct) => new(0);
        public void Send(byte[] data) => Recibidos.Enqueue(data);
        public void Close(string reason) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _corriendo?.Wait(TimeSpan.FromSeconds(5)); } catch { /* cancelado */ }
        try { File.Delete(_ruta); } catch { }
    }

    private ServerIni Ini(string cuerpo = "")
    {
        File.WriteAllText(_ruta, "[INIT]\r\nStartPort=7666\r\n" + cuerpo);
        return ServerIni.Cargar(_ruta);
    }

    private (PacketDispatcher, NpcSystem) Armar(ServerIni ini)
    {
        var leveling = new Leveling(_datos.LevelExp);
        var npcs = new NpcSystem(_world, _datos, ini: ini);
        var d = new PacketDispatcher(_world, _loop, new Persistence(AlmacenSqlite.EnMemoria(), leveling), _datos, leveling,
            npcs: npcs, serverIni: ini);
        _corriendo = _loop.RunAsync(_cts.Token);
        return (d, npcs);
    }

    private (Player, ClientSession, Transporte) Jugador(PacketDispatcher d, WorldPos pos)
    {
        var p = new Player
        {
            CharIndex = _world.AllocateCharIndex(), Name = "Rugura", Account = "rugura", Pos = pos,
            Heading = 2, Hp = 100, MaxHp = 100, Gold = 0,
        };
        var t = new Transporte();
        var s = new ClientSession(t, d) { Player = p };
        p.Connection = s;
        _world.Add(p);
        return (p, s, t);
    }

    private static string TodoElTexto(Transporte t) => string.Join("\n", t.Recibidos.Select((b) => Encoding.Latin1.GetString(b)));

    /// <summary>Los avisos salen por la cola de envío de la sesión, no en el momento: se espera a que llegue el texto (con tope)
    /// en vez de leer lo que haya.</summary>
    private static async Task<string> EsperarTexto(Transporte t, string buscado)
    {
        for (int i = 0; i < 150 && !TodoElTexto(t).Contains(buscado); i++) await Task.Delay(20);
        return TodoElTexto(t);
    }

    private async Task DobleClic(PacketDispatcher d, ClientSession s, WorldPos pos)
    {
        d.HandleOne(s, new ByteQueueReader(new ByteQueueWriter().WriteByte((byte)ClientPacketId.DoubleClick)
            .WriteByte(pos.X).WriteByte(pos.Y).ToArray()));
        await Task.Delay(300);
    }

    [Fact]
    public void Los_numeros_por_defecto_y_los_topes()
    {
        var def = Ini();
        Assert.Equal(120, def.MinutosEntreTesoros);
        Assert.Equal(60, def.MinutosDelTesoro);
        Assert.Equal(500, def.OroDelTesoroMinimo);
        Assert.Equal(3000, def.OroDelTesoroMaximo);
        Assert.Equal(5, def.ProbabilidadObjetoDelTesoro);
        Assert.Equal(180, def.MinutosEntreJefes);
        Assert.Equal(30, def.MinutosDelJefe);
        var raro = Ini("MinutosEntreTesoros=0\r\nOroDelTesoroMinimo=4000\r\nOroDelTesoroMaximo=100\r\nProbabilidadObjetoDelTesoro=900\r\nMinutosEntreJefes=0\r\n");
        Assert.Equal(0, raro.MinutosEntreTesoros);
        Assert.Equal(0, raro.MinutosEntreJefes);
        Assert.Equal(4000, raro.OroDelTesoroMaximo);   // el máximo nunca queda debajo del mínimo
        Assert.Equal(100, raro.ProbabilidadObjetoDelTesoro);
    }

    [Fact]
    public async Task El_tesoro_cae_en_campo_avisa_y_lo_abre_el_que_llega()
    {
        var (d, _) = Armar(Ini("ProbabilidadObjetoDelTesoro=100\r\n"));
        var (p, s, t) = Jugador(d, new WorldPos(1, 50, 50));

        var cofre = d.EsconderTesoro(_loop.Tick);
        Assert.NotNull(cofre);
        var pos = cofre!.Value;
        Assert.Equal("CAMPO", _datos.MapZone(pos.Map), ignoreCase: true);
        Assert.False(_datos.IsBlockedTile(pos.Map, pos.X, pos.Y));
        Assert.False(_datos.IsWater(pos.Map, pos.X, pos.Y));
        Assert.True(_world.TryGetGround(pos, out var hay) && hay.ObjIndex == PacketDispatcher.CofreCerrado);
        // Lo ve el que llega DESPUÉS del aviso: el suelo que se le manda al entrar al área (login, cambio de área o de mapa) es
        // GroundInView, que no incluye el decorado fijo. Y no se guarda con el suelo de los jugadores.
        Assert.False(_world.EsSueloFijo(pos));
        Assert.Contains(_world.GroundInView(new WorldPos(pos.Map, pos.X, (byte)(pos.Y + 2))), (o) => o.Pos == pos && o.ObjIndex == PacketDispatcher.CofreCerrado);
        Assert.True(d.EsCofreDelTesoro(pos));
        Assert.Contains(_datos.MapName(pos.Map), await EsperarTexto(t, _datos.MapName(pos.Map)));

        // De lejos no se abre.
        p.Pos = new WorldPos(pos.Map, (byte)(pos.X > 20 ? pos.X - 5 : pos.X + 5), pos.Y);
        await DobleClic(d, s, pos);
        Assert.Equal(pos, d.TesoroActual);
        Assert.Equal(0, p.Gold);

        // Al lado sí: oro en el rango y, con la probabilidad en 100, un objeto de la tabla del drop global al lado.
        p.Pos = new WorldPos(pos.Map, pos.X, (byte)(pos.Y + 1));
        await DobleClic(d, s, pos);
        Assert.Null(d.TesoroActual);
        Assert.InRange(p.Gold, 500, 3000);
        Assert.True(d.EsCofreDelTesoro(pos));   // el abierto tampoco se guarda
        Assert.True(_world.TryGetGround(pos, out hay) && hay.ObjIndex == PacketDispatcher.CofreAbierto);
        var raros = _datos.DropsGlobales.Select((g) => (short)g.ObjIndex).ToHashSet();
        Assert.Contains(_world.GroundOnMap(pos.Map), (o) => raros.Contains(o.ObjIndex));
        Assert.Contains("encontró el tesoro", await EsperarTexto(t, "encontró el tesoro"));

        // El segundo doble clic ya no da nada.
        int oro = p.Gold;
        await DobleClic(d, s, pos);
        Assert.Equal(oro, p.Gold);
    }

    [Fact]
    public async Task El_oro_del_tesoro_respeta_el_tope_de_oro()
    {
        var (d, _) = Armar(Ini("OroDelTesoroMinimo=3000" + Environment.NewLine + "OroDelTesoroMaximo=3000" + Environment.NewLine));
        var (p, s, _) = Jugador(d, new WorldPos(1, 50, 50));
        var pos = d.EsconderTesoro(_loop.Tick)!.Value;
        p.Gold = 89_999_000;
        p.Pos = new WorldPos(pos.Map, pos.X, (byte)(pos.Y + 1));
        await DobleClic(d, s, pos);
        Assert.Null(d.TesoroActual);
        Assert.Equal(90_000_000, p.Gold);
    }

    [Fact]
    public void Los_jefes_errantes_son_solo_los_que_el_mundo_tiene_en_algun_mapa()
    {
        var ini = Ini();
        var (_, npcs) = Armar(ini);
        var candidatos = new JefesErrantes(_world, _datos, ini, npcs).Candidatos;
        var enElMundo = _datos.MapSpawns.Values.SelectMany((l) => l).Select((s) => s.NpcIndex).ToHashSet();
        Assert.NotEmpty(candidatos);
        Assert.All(candidatos, (c) => Assert.Contains(c.Index, enElMundo));
        Assert.DoesNotContain(candidatos, (c) => c.Name.Contains("Grinch") || c.Name.Contains("trucho"));
    }

    [Fact]
    public void El_alcance_a_pie_llega_a_las_ciudades_y_no_a_las_islas()
    {
        var alcance = Alcance.Value;
        Assert.True(alcance.Llega(1, 47, 44));       // Ullathorpe, su punto de aparición
        Assert.Contains(Enumerable.Range(1, 100), (y) => Enumerable.Range(1, 100).Any((x) => alcance.Llega(2, x, y)));   // el Sendero del Sur
        // Las Islas Perdidas (126) sólo se alcanzan en barco: ni una baldosa a pie.
        for (int y = 1; y <= 100; y++) for (int x = 1; x <= 100; x++) Assert.False(alcance.Llega(126, x, y));
    }

    [Fact]
    public void Los_lugares_del_tesoro_y_del_jefe_se_alcanzan_caminando()
    {
        var ini = Ini();
        var (d, npcs) = Armar(ini);
        var alcance = Alcance.Value;
        d.AlcanceAPie = alcance;
        for (int i = 0; i < 40; i++)
        {
            var pos = d.EsconderTesoro(_loop.Tick)!.Value;
            Assert.True(alcance.Llega(pos.Map, pos.X, pos.Y), $"el cofre cayó en {pos.Map}:{pos.X},{pos.Y}, adonde no se llega a pie");
            Assert.False(_datos.MapExits.ContainsKey((pos.Map, pos.X, pos.Y)));
            _world.RemoveGround(pos);
            d.OlvidarTesoro();
        }
        var errantes = new JefesErrantes(_world, _datos, ini, npcs, new Random(3)) { AlcanceAPie = alcance };
        foreach (var (map, x, y) in errantes.Lugares) Assert.True(alcance.Llega(map, x, y));
    }

    [Fact]
    public async Task Con_dos_tesoros_seguidos_el_primer_cofre_abierto_se_va()
    {
        var (d, _) = Armar(Ini());
        var (p, s, _) = Jugador(d, new WorldPos(1, 50, 50));
        var primero = d.EsconderTesoro(_loop.Tick)!.Value;
        p.Pos = new WorldPos(primero.Map, primero.X, (byte)(primero.Y + 1));
        await DobleClic(d, s, primero);
        Assert.True(_world.TryGetGround(primero, out var hay) && hay.ObjIndex == PacketDispatcher.CofreAbierto);
        var segundo = d.EsconderTesoro(_loop.Tick)!.Value;
        p.Pos = new WorldPos(segundo.Map, segundo.X, (byte)(segundo.Y + 1));
        await DobleClic(d, s, segundo);
        Assert.False(_world.TryGetGround(primero, out _));
        Assert.True(_world.TryGetGround(segundo, out hay) && hay.ObjIndex == PacketDispatcher.CofreAbierto);
    }

    [Fact]
    public void Las_listas_del_ini_se_leen_bien()
    {
        var def = Ini();
        Assert.Empty(def.JefesErrantes); Assert.Empty(def.MapasDeJefes); Assert.Empty(def.MapasSinJefes);
        Assert.Empty(def.MapasDeTesoros); Assert.Empty(def.MapasSinTesoros); Assert.Empty(def.ObjetosDelTesoro);
        Assert.Equal(60, def.SegundosDelCofreAbierto);
        var ini = Ini("JefesErrantes=590, 607,x,607" + Environment.NewLine + "MapasDeTesoros=2,3" + Environment.NewLine + "ObjetosDelTesoro=38:5, 1081 ,99:0,abc,12:x" + Environment.NewLine + "SegundosDelCofreAbierto=1" + Environment.NewLine);
        Assert.Equal(new[] { 590, 607 }, ini.JefesErrantes);
        Assert.Equal(new HashSet<int> { 2, 3 }, ini.MapasDeTesoros);
        Assert.Equal(new[] { (38, 5), (1081, 1), (12, 1) }, ini.ObjetosDelTesoro);   // el peso 0 saca al 99; uno inválido vale 1
        Assert.Equal(5, ini.SegundosDelCofreAbierto);                              // tope de abajo
    }

    [Fact]
    public void Los_mapas_de_los_tesoros_se_eligen_en_el_ini()
    {
        var (d, _) = Armar(Ini("MapasDeTesoros=2,3" + Environment.NewLine + "MapasSinTesoros=3" + Environment.NewLine));
        for (int i = 0; i < 15; i++)
        {
            var pos = d.EsconderTesoro(_loop.Tick)!.Value;
            Assert.Equal(2, pos.Map);
            _world.RemoveGround(pos); d.OlvidarTesoro();
        }
        var (d2, _) = Armar(Ini("MapasDeTesoros=3" + Environment.NewLine + "MapasSinTesoros=3" + Environment.NewLine));
        Assert.Null(d2.EsconderTesoro(_loop.Tick));   // sin ningún mapa posible, no hay tesoro
    }

    [Fact]
    public async Task Los_objetos_y_el_tiempo_del_cofre_se_eligen_en_el_ini()
    {
        var (d, _) = Armar(Ini("ProbabilidadObjetoDelTesoro=100" + Environment.NewLine + "ObjetosDelTesoro=38" + Environment.NewLine + "SegundosDelCofreAbierto=5" + Environment.NewLine));
        var (p, s, _) = Jugador(d, new WorldPos(1, 50, 50));
        var pos = d.EsconderTesoro(_loop.Tick)!.Value;
        p.Pos = new WorldPos(pos.Map, pos.X, (byte)(pos.Y + 1));
        long antes = _loop.Tick;
        await DobleClic(d, s, pos);
        Assert.Contains(_world.GroundOnMap(pos.Map), (o) => o.ObjIndex == 38 && o.Pos != pos);
        d.TickDeTesoros(antes + 5 * 1000 / GameLoop.TickMs + 50);
        Assert.False(_world.TryGetGround(pos, out _));   // a los 5 s el cofre abierto ya no está
    }

    [Fact]
    public void Los_jefes_y_sus_mapas_se_eligen_en_el_ini()
    {
        var ini = Ini("JefesErrantes=607" + Environment.NewLine + "MapasDeJefes=2,3" + Environment.NewLine + "MapasSinJefes=3" + Environment.NewLine);
        var (_, npcs) = Armar(ini);
        var errantes = new JefesErrantes(_world, _datos, ini, npcs) { AlcanceAPie = Alcance.Value };
        Assert.Equal(new[] { 607 }, errantes.Candidatos.Select((c) => (int)c.Index).ToArray());   // el Grinch, porque el host lo eligió
        Assert.NotEmpty(errantes.Lugares);
        Assert.All(errantes.Lugares, (l) => Assert.Equal(2, l.Map));
        var jefe = errantes.Aparecer(_loop.Tick);
        Assert.NotNull(jefe);
        Assert.Equal(607, jefe!.Template.Index);
        Assert.Equal(2, jefe.Pos.Map);
    }

    [Fact]
    public void El_ini_no_deja_poner_un_jefe_que_no_se_pelea_ni_un_premio_que_no_se_levanta()
    {
        var ini = Ini("JefesErrantes=1,607,99999" + Environment.NewLine + "ObjetosDelTesoro=12,4,38" + Environment.NewLine);
        var (d, npcs) = Armar(ini);
        var errantes = new JefesErrantes(_world, _datos, ini, npcs);
        Assert.Equal(new[] { 607 }, errantes.Candidatos.Select((c) => (int)c.Index).ToArray());   // el Aldeano no es hostil
        Assert.Equal(new[] { 1, 99999 }, errantes.Ignorados);
        Assert.Equal(new[] { 38 }, d.ObjetosPropiosValidos().Select((o) => o.Objeto).ToArray());  // ni el oro ni un árbol
        Assert.Equal(new[] { 12, 4 }, d.ObjetosDelTesoroIgnorados);
    }

    [Fact]
    public async Task Un_cofre_cerrado_que_no_es_el_tesoro_no_se_abre()
    {
        var (d, _) = Armar(Ini());
        var (p, s, _) = Jugador(d, new WorldPos(1, 50, 50));
        var pos = new WorldPos(1, 50, 49);
        _world.SetGround(pos, PacketDispatcher.CofreCerrado, 1, esFijo: true);
        await DobleClic(d, s, pos);
        Assert.Equal(0, p.Gold);
        Assert.True(_world.TryGetGround(pos, out var hay) && hay.ObjIndex == PacketDispatcher.CofreCerrado);
    }

    [Fact]
    public async Task El_jefe_errante_es_un_jefe_cae_en_campo_y_al_irse_no_vuelve()
    {
        var ini = Ini();
        var (d, npcs) = Armar(ini);
        var (_, _, t) = Jugador(d, new WorldPos(1, 50, 50));
        var errantes = new JefesErrantes(_world, _datos, ini, npcs, new Random(7));

        var jefe = errantes.Aparecer(_loop.Tick);
        Assert.NotNull(jefe);
        Assert.True(VidaDeLosJefes.EsJefe(jefe!, ini.VidaMinimaDeJefe));
        Assert.Equal("CAMPO", _datos.MapZone(jefe.Pos.Map), ignoreCase: true);
        Assert.True(jefe.ExpireAtTick > _loop.Tick);
        Assert.Contains(jefe.Template.Name, await EsperarTexto(t, jefe.Template.Name));

        // Pasa su tiempo: se va, se avisa, y ni la vuelta siguiente ni muchas más lo traen de nuevo.
        long vence = jefe.ExpireAtTick;
        npcs.Update(vence);
        errantes.Tick(vence);
        Assert.NotSame(jefe, _world.NpcByIndex(jefe.CharIndex));
        Assert.Null(errantes.Actual);
        Assert.Contains("se fue", await EsperarTexto(t, "se fue"));
        for (long tick = vence + 1; tick < vence + 2000; tick += 50) npcs.Update(tick);
        Assert.DoesNotContain(_world.NpcsOnMap(jefe.Pos.Map), (x) => x.Template.Index == jefe.Template.Index && x.ExpireAtTick > 0);
    }
}
