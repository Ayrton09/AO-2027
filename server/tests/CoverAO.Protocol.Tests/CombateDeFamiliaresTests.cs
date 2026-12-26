using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;

namespace CoverAO.Protocol.Tests;

public class CombateDeFamiliaresTests
{
    private static readonly GameData Datos = GameData.Load();
    private const short Lobo = 2, ReyDragon = 590;
    private const int Inicio = NpcSystem.MoveEveryTicks;
    private const int Intervalo = 3000 / GameLoop.TickMs;

    // Elegir la primera habilidad, acertar siempre y hacer el daño mínimo. Una tirada de 100
    // permite forzar la decisión de pegar a mano aunque el familiar sepa magia.
    private sealed class Azar : Random
    {
        public bool ProximoAtaqueFisico { get; set; }
        public int Tiradas { get; private set; }
        public override int Next(int maxValue) => 0;
        public override int Next(int minValue, int maxValue)
        {
            Tiradas++;
            if (!ProximoAtaqueFisico || minValue != 1 || maxValue != 101) return minValue;
            ProximoAtaqueFisico = false;
            return 100;
        }
    }

    private sealed class Conexion : IConnection
    {
        public string RemoteEndpoint => "prueba";
        public long UltimaActividadMs => 0;
        public readonly List<ServerPacketId> Paquetes = new();
        public void Send(byte[] packet) => Paquetes.Add((ServerPacketId)packet[0]);
        public void Close(string reason) { }
        public IEnumerable<ServerPacketId> Vision => Paquetes.Where(id => id is ServerPacketId.Blind or ServerPacketId.BlindNoMore);
    }

    private readonly World _mundo = new();
    private readonly Azar _azar = new();
    private readonly NpcSystem _sistema;
    private readonly Conexion _conexion = new();
    private static readonly WorldPos Blanco = new(15, 51, 50);

    public CombateDeFamiliaresTests() => _sistema = new NpcSystem(_mundo, Datos, rng: _azar);

    private Npc Invocar(byte tipo, int habilidad)
    {
        var amo = new Player { CharIndex = _mundo.AllocateCharIndex(), Name = "Aldo", Account = "aldo",
            Hp = 100, MaxHp = 100, Pos = new WorldPos(15, 49, 50) };
        _mundo.Add(amo);
        var f = amo.Familiar;
        f.Tipo = tipo;
        f.Nivel = 30;
        f.Habilidades[0] = habilidad;
        var npc = new Npc
        {
            CharIndex = _mundo.AllocateCharIndex(), OwnerCharIndex = amo.CharIndex, Hp = 100,
            Template = Datos.Npc(Familiar.FichaDe(tipo))! with { Spells = f.HechizosQueTira(), MinHit = 1, MaxHit = 1 },
            // Quieto mirando al blanco para que siga combatiendo en la misma baldosa.
            Pos = new WorldPos(15, 50, 50), Heading = 2, InmovilizadaHastaTick = long.MaxValue,
        };
        f.PonerEnElMundo(npc);
        _mundo.AddNpc(npc);
        return npc;
    }

    private Npc ContraCriatura(Npc atacante, short ficha)
    {
        var npc = new Npc { CharIndex = _mundo.AllocateCharIndex(), Template = Datos.Npc(ficha)!,
            Hp = 1000, Pos = Blanco, Movement = 1, OriginalMovement = 1 };
        _mundo.AddNpc(npc);
        atacante.Movement = GameLimits.TipoAiNpcAtacaNpc;
        atacante.TargetNpcCharIndex = npc.CharIndex;
        return npc;
    }

    private Player ContraJugador(Npc atacante)
    {
        var jugador = new Player { CharIndex = _mundo.AllocateCharIndex(), Name = "Bruno", Account = "bruno",
            Hp = 100, MaxHp = 100, Pos = Blanco, Connection = _conexion };
        _mundo.Add(jugador);
        atacante.Movement = GameLimits.TipoAiNpcDefensa;
        atacante.AttackedBy = jugador.Name;
        return jugador;
    }

    private void Vuelta(Player jugador, long tick) =>
        EfectosDeLaVuelta.Aplicar(jugador, tick, _mundo, Datos, new ServerIni(), null, _azar);

    [Theory]
    [InlineData(Familiar.Tigre)]
    [InlineData(Familiar.Lobo)]
    public void Dos_golpes_durante_la_ceguera_mandan_un_solo_inicio_y_un_solo_fin(byte tipo)
    {
        var p = ContraJugador(Invocar(tipo, Familiar.HabGolpeCiega));
        _sistema.Update(Inicio);
        long fin = Inicio + 166;
        Assert.True(p.ClientBlind);
        Assert.Equal(fin, p.BlindedUntilTick);
        _sistema.Update(Inicio + 80);
        Assert.Equal(98, p.Hp);   // entraron los dos golpes
        Assert.Equal(fin, p.BlindedUntilTick);
        Vuelta(p, fin - 1);
        Assert.True(p.ClientBlind);
        Assert.Equal(new[] { ServerPacketId.Blind }, _conexion.Vision);
        Vuelta(p, fin);
        Vuelta(p, fin + 1);
        Assert.False(p.ClientBlind);
        Assert.Equal(0, p.BlindedUntilTick);
        Assert.Equal(new[] { ServerPacketId.Blind, ServerPacketId.BlindNoMore }, _conexion.Vision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Morir_o_quitar_la_ceguera_antes_de_tiempo_devuelve_la_vision_una_vez(bool muere)
    {
        var p = ContraJugador(Invocar(Familiar.Tigre, Familiar.HabGolpeCiega));
        _sistema.Update(Inicio);
        long fin = p.BlindedUntilTick;
        Assert.True(p.ClientBlind);
        if (muere) PacketDispatcher.KillPlayer(_mundo, Datos, p);
        else EfectosDeLaVuelta.QuitarCeguera(p);
        Assert.False(p.ClientBlind);
        Assert.Equal(0, p.BlindedUntilTick);
        Assert.Equal(new[] { ServerPacketId.Blind, ServerPacketId.BlindNoMore }, _conexion.Vision);
        if (muere) PacketDispatcher.RevivePlayer(_mundo, Datos, p);
        Vuelta(p, fin);
        Assert.Equal(new[] { ServerPacketId.Blind, ServerPacketId.BlindNoMore }, _conexion.Vision);
    }

    [Theory]
    [InlineData(Familiar.Agua, Familiar.HabParaliza)]
    [InlineData(Familiar.Tierra, Familiar.HabInmoviliza)]
    [InlineData(Familiar.Ent, Familiar.HabGolpeParaliza)]
    public void La_inmunidad_frena_el_estado_del_hechizo_y_del_golpe(byte tipo, int habilidad)
    {
        var atacante = Invocar(tipo, habilidad);
        var jefe = ContraCriatura(atacante, ReyDragon);
        Assert.Equal(1, jefe.Template.Inmunidad);
        _sistema.Update(Inicio);
        Assert.False(jefe.EstaQuieta(Inicio));
        Assert.Equal(999, jefe.Hp);   // si el hechizo no aplica, queda el golpe

        _mundo.RemoveNpc(jefe.CharIndex);
        var lobo = ContraCriatura(atacante, Lobo);
        _sistema.Update(Inicio + 80);
        bool inmoviliza = habilidad == Familiar.HabInmoviliza;
        Assert.Equal(inmoviliza, lobo.EstaInmovilizada(Inicio + 80));
        Assert.Equal(!inmoviliza, lobo.EstaParalizada(Inicio + 80));
        Assert.Equal(habilidad == Familiar.HabGolpeParaliza ? 999 : 1000, lobo.Hp);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Un_misil_consume_los_tres_segundos_tanto_para_otro_misil_como_para_el_golpe(bool sigueGolpe)
    {
        var fatuo = Invocar(Familiar.FuegoFatuo, Familiar.HabMisil);
        var blanco = ContraCriatura(fatuo, ReyDragon);
        fatuo.NextAttackTick = Inicio;
        _sistema.Update(0);
        Assert.Equal(1000, blanco.Hp);
        Assert.Equal(0, _azar.Tiradas);
        _sistema.Update(Inicio);
        int misil = Datos.Spell(Familiar.HabMisil)!.MinHp;
        Assert.Equal(1000 - misil, blanco.Hp);
        Assert.Equal(Inicio + Intervalo, fatuo.NextAttackTick);
        _azar.ProximoAtaqueFisico = sigueGolpe;
        int tiradas = _azar.Tiradas;
        _sistema.Update(Inicio + 70);
        Assert.Equal(tiradas, _azar.Tiradas);
        Assert.Equal(1000 - misil, blanco.Hp);
        _sistema.Update(Inicio + 80);   // primer barrido de IA tras los 75 ticks
        Assert.Equal(1000 - misil - (sigueGolpe ? 1 : misil), blanco.Hp);
        Assert.Equal(Inicio + 80 + Intervalo, fatuo.NextAttackTick);
    }

    [Fact]
    public void Sin_hechizo_valido_pega_en_el_mismo_turno_y_consume_un_solo_intervalo()
    {
        var fatuo = Invocar(Familiar.FuegoFatuo, Familiar.HabMisil);
        var blanco = ContraCriatura(fatuo, Lobo);
        fatuo.Template = fatuo.Template with { Spells = new[] { int.MaxValue } };
        _sistema.Update(Inicio);
        Assert.Equal(999, blanco.Hp);
        Assert.Equal(Inicio + Intervalo, fatuo.NextAttackTick);
        _sistema.Update(Inicio + 70);
        Assert.Equal(999, blanco.Hp);
    }

    private sealed class Respuesta : ITransport
    {
        public string RemoteEndpoint => "prueba";
        public readonly TaskCompletionSource<byte[]> Paquete = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<int> ReceiveAsync(byte[] buffer, CancellationToken ct) => new(0);
        public void Send(byte[] data) => Paquete.TrySetResult(data);
        public void Close(string reason) { }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task El_Ent_paraliza_y_bloquea_salir_aunque_la_inmovilizacion_acabe_de_vencer(bool yaSeLimpio)
    {
        var p = ContraJugador(Invocar(Familiar.Ent, Familiar.HabGolpeParaliza));
        p.ParalyzedUntilTick = Inicio;
        p.ClientParalyzed = true;
        p.MarcaParalizado = false;
        p.MarcaInmovilizado = true;
        Assert.True(p.EstaSoloInmovilizado(Inicio - 1));
        if (yaSeLimpio)
        {
            Vuelta(p, Inicio);
            Assert.False(p.MarcaInmovilizado);
            Assert.False(p.ClientParalyzed);
        }
        _sistema.Update(Inicio);
        Assert.True(p.MarcaParalizado && p.ClientParalyzed && p.IsParalyzed(Inicio));
        Assert.False(p.MarcaInmovilizado || p.EstaSoloInmovilizado(Inicio));
        Assert.Equal(yaSeLimpio ? 2 : 0, _conexion.Paquetes.Count(id => id == ServerPacketId.ParalizeOK));

        var loop = new GameLoop();
        var nivel = new Leveling(Datos.LevelExp);
        using var almacen = AlmacenSqlite.EnMemoria();
        using var db = new Persistence(almacen, nivel);
        var dispatcher = new PacketDispatcher(_mundo, loop, db, Datos, nivel);
        var respuesta = new Respuesta();
        var sesion = new ClientSession(respuesta, dispatcher) { Player = p };
        p.Connection = sesion;
        dispatcher.HandleOne(sesion, new ByteQueueReader(new[] { (byte)ClientPacketId.Quit }));
        var corriendo = loop.RunAsync(CancellationToken.None);
        try
        {
            Assert.Equal(ServerMessages.LocaleMsg(119), await respuesta.Paquete.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(p.Saliendo);
        }
        finally
        {
            loop.Stop();
            await corriendo;
            sesion.Close("fin de prueba");
        }
    }
}
