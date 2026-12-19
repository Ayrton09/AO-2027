using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// Drives NPCs on the game-loop tick (runs on the loop thread, so it shares no state races with the
/// packet handlers). Slice behaviour: spawned NPCs attack an adjacent player, wander/chase/follow con
/// respetando las paredes del .csm (NpcTileWalkable), y los muertos respawnean en su tile
/// tras un delay. El MOVIMIENTO lo decide `Npc.Movement` (VB6 TipoAI): 0 = va hacia el usuario que ve
/// (IrUsuarioCercano), 1 = estatico, 3 = deambula. Las invocaciones expiran por tiempo.
/// </summary>
public sealed class NpcSystem
{
    // El barrido de la fase de ataque. NO es el que decide cada cuánto pega una criatura: eso lo fija el
    // contador POR CRIATURA de `IntervaloAtaqueTicks` (3 s, como el original). Este sólo dice cada cuánto se
    // revisa quién tiene a alguien al lado.
    //
    // LA CADENCIA ES LA DEL ORIGINAL: su `TIMER_AI` corre con <c>Interval = 380</c> (frmMain.frm:171).
    // Con el tick de 40 ms el 380 no cae justo (380/40 = 9,5), así que van 10 ticks = 400 ms: un 5% más
    // lento que el original, en vez de los 360 ms que serían un 5% más rápido.
    //
    // Estaba en 25 (1000 ms), que nunca salió de medir nada. A esa cadencia una criatura se movía UNA
    // baldosa por segundo contra las 2,6 del original —el jugador camina 4,8—, así que no podía perseguir
    // a nadie; tardaba hasta un segundo entero en notar que tenía a alguien al lado; y el golpe, cuyo
    // intervalo POR CRIATURA son 3 s, caía entre los 3 y los 4 porque sólo se revisaba cada 1000 ms.
    //
    // VAN PUBLICAS A PROPOSITO: los tests tenían el número copiado a mano y al cambiarlo se pusieron rojos
    // cinco, ninguno por el producto. Un test que quiere "la vuelta en que la IA actúa" tiene que
    // preguntárselo al sistema, no adivinarlo.
    public const int AttackEveryTicks = 10;   // 400 ms — VB6 TIMER_AI (380 ms)
    public const int MoveEveryTicks = 10;     // 400 ms — la misma vuelta que la fase de ataque
    // CUÁNTO TARDA EN VOLVER: ya no es una constante para las 5.404 criaturas del mundo, sale de lo que
    // vale cada una (ServerIni.SegundosDeRespawn) y el host lo mueve desde el `[TIMERS]` del Server.ini.
    // Sin config —los tests que instancian NpcSystem suelto— vale el escalón común.
    // EL RESPAWN DEL LABORATORIO. Sin config —el modo fixture y los tests que instancian NpcSystem suelto—
    // la criatura vuelve rapido, y NO es un numero de relleno: los flows matan a la criatura de prueba en
    // tres golpes y siguen pegando en la MISMA tanda, asi que si no vuelve se quedan sin blanco y miden otra
    // cosa. Con la espera de produccion se cayeron tres flows juntos (weapon_skill, npc_ai, novato_equipo).
    //
    // PUBLICA, como las dos cadencias y por lo mismo: los tests tenian el retraso copiado a mano (125 ticks)
    // con un comentario que decia `NpcSystem.RespawnTicks`. Un test que quiere "la vuelta en que reaparece"
    // tiene que preguntarla.
    public const int RespawnSegundosSinConfig = 5;
    private const int AutoReviveTicks = 63;   // ~2500ms (VB6 IntervaloRevive) — delay del revive en arena
    // VB6 AI_NPC.bas:50-51: la caja de vision de IrUsuarioCercano es RECTANGULAR, no un radio.
    public const int RangoVisionX = 8;
    public const int RangoVisionY = 6;

    private readonly World _world;
    private readonly GameData _data;
    private readonly Random _rng = new();
    private readonly Dictionary<short, Spawn> _spawnsVivos = new();
    private readonly List<Spawn> _bajas = new();
    private readonly PriorityQueue<Spawn, long> _respawns = new();
    private readonly List<Spawn> _respawnsVencidos = new();
    private long _ordenDeSpawn;
    private readonly ServerIni? _ini;

    private sealed class Spawn
    {
        public required NpcInfo Template;
        public required WorldPos Pos;
        public int Movement;
        public bool Hostile;
        public long Orden;
        public short CharIndex;
        public bool PosOrig;
    }

    /// <summary>El retiro ya trae la decisión de reaparición. El índice sólo contiene criaturas vivas,
    /// así que reciclar un CharIndex deja intactas las reapariciones pendientes.</summary>
    private void AnotarBaja(short charIndex, ReaparicionNpc reaparicion)
    {
        if (!_spawnsVivos.Remove(charIndex, out var spawn)) return;
        spawn.CharIndex = 0;
        if (reaparicion == ReaparicionNpc.Normal) _bajas.Add(spawn);
        else if (reaparicion == ReaparicionNpc.Inmediata) _respawns.Enqueue(spawn, 0);
    }

    public NpcSystem(World world, GameData data, bool gmsPerseguibles = false, ServerIni? ini = null)
    {
        _world = world;
        _data = data;
        _gmsPerseguibles = gmsPerseguibles;
        _ini = ini;
        _world.NpcRetirado += AnotarBaja;
    }

    /// <summary>Los ticks que tarda en volver esta criatura. Queda en el escalón común si no hay config.</summary>
    private long TicksDeRespawn(NpcInfo t) =>
        (_ini?.SegundosDeRespawn(t.GiveExp) ?? RespawnSegundosSinConfig) * 1000L / Game.GameLoop.TickMs;

    /// <summary>Cómo sube una skill por uso. Lo pone el dispatcher, que es quien tiene <c>SubirSkill</c> con su
    /// tirada y su aviso; acá hace falta porque el rechazo con escudo contra una CRIATURA es la vía por la que
    /// Defensa entrena de verdad. Queda opcional para no atar al sistema de NPCs al dispatcher: si nadie lo
    /// cablea (tests que instancian NpcSystem suelto), el rechazo igual avisa y sólo no entrena.</summary>
    public Action<Player, int>? SubirSkillPorUso { get; set; }

    /// <summary>REGLA DE LA CASA <c>FamiliarBusca</c> del Server.ini (reporte del tester, 2026-08-24), apagada
    /// por defecto. El original NO la tiene: la mascota es <c>TipoAI.SigueAmo</c> (AI_NPC.bas:736), te sigue y
    /// se mueve al azar, y sólo pelea contra el objetivo que le ponen —el dueño atacando algo, o el bicho
    /// atacándolo—. Prendida, el familiar ocioso se va contra el hostil más cercano a su dueño y el que recibe
    /// el golpe se queda peleando con él en vez de seguir con lo suyo. Lo pone Program.cs desde el ini.</summary>
    public bool FamiliarBuscaEnemigo { get; set; }

    /// <summary>Corrección de una infidelidad del FIXTURE, no del original (mismo caso que el <c>Movement</c>
    /// que TestFixture le fija a mano a sus NPCs). El VB6 no deja que una criatura persiga ni golpee a un GM
    /// (<see cref="Player.AdminPerseguible"/>), y el protagonista demo del fixture —Rugura— es Dios, así que con
    /// el gate fiel el PvE del laboratorio se apagaba entero: ni los flows de combate contra NPCs ni el cliente
    /// web podían recibir un golpe. En un server de verdad quien juega no es GM, así que esto sólo se prende en
    /// modo <c>--fixture</c>; en producción el gate corre tal cual la fuente.</summary>
    private readonly bool _gmsPerseguibles;

    /// <summary>¿Las criaturas pueden ir por este jugador? (VB6 <c>flags.AdminPerseguible</c>.)</summary>
    private bool Perseguible(Player p) => p.AdminPerseguible || _gmsPerseguibles;

    /// <summary>LA GRACIA CONTRA LAS CRIATURAS al entrar al mundo y en cada teletransporte: mientras dura, la
    /// IA no lo elige de blanco (VB6 <c>UserProtected</c>, armado por <c>IntervaloPermiteSerAtacado</c>,
    /// modNuevoTimer.bas:316). Dura <c>[TIMERS] IntervaloPuedeSerAtacado</c>, 5 s en el install.
    ///
    /// <para>El original la escribe en los seis bucles de la IA (AI_NPC.bas :88 guardias, :160 HostilMalvadoAI,
    /// :229 HostilBuenoAI, :293 y :343 IrUsuarioCercano, :669 objeto), siempre como <c>Not
    /// IntervaloPermiteSerAtacado And flags.NoPuedeSerAtacado</c>: el reloj Y el flag. Los de las criaturas hostiles
    /// son los del GOLPE a la pegada (<see cref="NpcGolpeaAdyacente"/>) y el de ir a buscarlo. Y el flag lo apaga
    /// cualquier paquete del jugador: si le pega primero —o hace cualquier cosa—, la gracia se termina y la
    /// criatura le devuelve el golpe en el acto. (Una versión anterior la ponía en el golpe SIN el flag, y un
    /// recién llegado quedaba invulnerable cinco segundos aunque atacara: lo cazó <c>npc_ai_flow</c>.)</para>
    /// </summary>
    private bool EnGraciaDeEntrada(Player p) => p.NoPuedeSerAtacado && Environment.TickCount64 < p.NoAtacablePorNpcHastaMs;
    /// <summary>Registers a spawn point and spawns its NPC immediately.
    ///
    /// <paramref name="movement"/> es el <c>TipoAI</c> del VB6 (ver <see cref="Npc.Movement"/>): null = el de su
    /// ficha, que es lo correcto para el mundo real. El FIXTURE lo fija a mano porque sus NPCs salen de
    /// plantillas genéricas (Aldeano/Murciélago/Lobo) cuyo Movement es 0 — o sea que, con la IA fiel, un
    /// "banquero" de test se pondría a caminar hacia el jugador. En la data real los servicios SON Movement=1,
    /// así que fijarlo no es hacer trampa: es corregir la infidelidad de reusar una plantilla cualquiera.</summary>
    public short AddSpawn(NpcInfo template, WorldPos pos, bool hostile = false, int? movement = null, bool? posOrig = null)
    {
        var spawn = new Spawn
        {
            Template = template, Pos = pos, Hostile = hostile,
            Movement = movement ?? template.Movement,
            Orden = _ordenDeSpawn++,
            // Y DÓNDE REAPARECE (ver `Reaparecer`): null = lo que diga su ficha. El fixture lo fija por lo mismo que el
            // Movement: sus criaturas salen de plantillas de campo y tienen que volver a su baldosa de prueba.
            PosOrig = posOrig ?? template.PosOrig,
        };
        return SpawnNow(spawn);
    }

    /// <summary>
    /// Spawnea un NPC por comando de GM (VB6 SpawnNpc con FX, MODULO_NPCs.bas:803, disparado por /ACC y /RACC).
    /// Devuelve el charIndex del NPC creado, o 0 si el template no existe (paridad con SpawnNpc, que ante un
    /// npcindex inválido devuelve 0 y no emite nada). Como en el original, el NPC queda registrado para
    /// respawn: /ACC y /RACC son equivalentes en el VB6 —el parámetro `respawn` es código muerto, lo pisa
    /// `.Respawn = 0`, que en esta variante significa "sí respawnea"—, así que no se distinguen.
    ///
    /// Emite, además del CharacterCreate que ya manda AddSpawn, el par de efectos del warp que ve el área:
    /// PlayWave(SND_WARP=3) + CreateFX(FXWARP=1).
    ///
    /// <para>LA POSICIÓN PEDIDA NO ES DONDE CAE: <c>SpawnNpc</c> la corre con <c>ClosestLegalPos</c> a la baldosa
    /// legal más cercana —primero con el terreno de la criatura y, si no hay, admitiendo tierra— y si no
    /// encuentra ninguna no crea nada. Acá se usaba la pedida tal cual con la nota de que "el caller la valida
    /// antes", y ninguno la validaba: el entrenador pedía SU baldosa y la criatura le quedaba encima, el
    /// centinela aparecía parado sobre el jugador que revisa, y un /ACC contra una pared la metía adentro.</para>
    /// </summary>
    public int GmSpawn(NpcInfo template, WorldPos pos)
    {
        if ((ClosestLegalPos(pos, template.AguaValida, !template.TierraInvalida)
             ?? ClosestLegalPos(pos, template.AguaValida)) is not { } donde) return 0;
        // `SpawnNpc` no le guarda `Orig` (eso lo hace sólo la carga del mapa): al morir reaparece al azar aunque su ficha
        // traiga PosOrig.
        short charIndex = AddSpawn(template, donde, posOrig: false);
        _world.BroadcastToObservers(donde, ServerMessages.PlayWave(SndWarp, donde.X, donde.Y));
        _world.BroadcastToObservers(donde, ServerMessages.CreateFX(charIndex, FxWarp, 0));
        return charIndex;
    }

    /// <summary>
    /// Hace nacer una criatura que NO REAPARECE y que se va sola en <paramref name="venceEnTick"/>: el jefe errante (regla
    /// de la casa <c>MinutosEntreJefes</c>). Sale con su ficha completa, como las del mapa —hostil, con su IA y su botín—, por
    /// el mismo camino que un /ACC (la baldosa legal más cercana y el efecto del warp), pero sin quedar anotada para
    /// reaparecer: al morir o al vencer, desaparece del todo. Devuelve el charIndex, o 0 si no hubo lugar.
    /// </summary>
    public short SpawnErrante(NpcInfo template, WorldPos pos, long venceEnTick)
    {
        if ((ClosestLegalPos(pos, template.AguaValida, !template.TierraInvalida)
             ?? ClosestLegalPos(pos, template.AguaValida)) is not { } donde) return 0;
        var spawn = new Spawn
        {
            Template = template, Pos = donde, Hostile = template.Hostile,
            Movement = template.Movement, Orden = _ordenDeSpawn++, PosOrig = false,
        };
        short charIndex = SpawnNow(spawn, venceEnTick: venceEnTick, reaparece: false);
        if (charIndex == 0) return 0;
        _world.BroadcastToObservers(donde, ServerMessages.PlayWave(SndWarp, donde.X, donde.Y));
        _world.BroadcastToObservers(donde, ServerMessages.CreateFX(charIndex, FxWarp, 0));
        return charIndex;
    }

    private const short SndWarp = 3;  // Declares.bas:538
    private const short FxWarp = 1;   // Declares.bas:222
    private const short SndEscudo = 37;  // Declares.bas:548 SND_ESCUDO — el clang del rechazo con escudo
    private const short SndImpacto = 86; // Declares.bas:553 SND_IMPACTO — el golpe que entra
    private const short FxSangre = 14;   // Declares.bas:67 FXSANGRE
    private const short ElementalSinMelee = 92;  // AI_NPC.bas:433 — el elemental no pega cuerpo a cuerpo
    private const short ElementalFuego = 93;     // AI_NPC.bas:45 ELEMENTALFUEGO: contra otra criatura castea, no pega
    private const int TipoDragon = 20;           // eNPCType.Dragon (Declares.bas:398): le contesta al elemental de fuego

    /// <summary>Cada cuánto pega una criatura: <c>IntervaloPermiteAtacarNpc</c> (VB6 modNuevoTimer.bas:52).</summary>
    public const int IntervaloAtaqueMs = 3000;

    /// <summary>
    /// Vueltas del loop entre ataque y ataque de UNA criatura: los 3000 ms de
    /// <c>IntervaloPermiteAtacarNpc</c> (VB6 modNuevoTimer.bas:52) sobre ticks de 40 ms.
    /// </summary>
    private const long IntervaloAtaqueTicks = IntervaloAtaqueMs / Game.GameLoop.TickMs;

    /// <summary>
    /// ¿Puede atacar esta criatura AHORA? Consume el intervalo si puede (VB6
    /// <c>IntervaloPermiteAtacarNpc(npcIndex)</c> con <c>Actualizar=True</c>, modNuevoTimer.bas:38).
    /// Lo comparten el golpe y el hechizo, igual que el <c>Contadores.Ataque</c> del original.
    /// </summary>
    private bool IntervaloPermiteAtacar(Npc npc)
    {
        if (_tick < npc.NextAttackTick) return false;
        npc.NextAttackTick = _tick + IntervaloAtaqueTicks;
        return true;
    }

    /// <summary>
    /// Las CUATRO salidas tempranas con que arranca <c>NpcAtacaUser</c> (VB6 SistemaCombate.bas:700-707),
    /// que valen para los dos caminos por los que una criatura pega: el barrido de adyacentes y el de la
    /// mascota que sigue a su agresor.
    ///
    /// <para>Vivían en UN solo call site (<see cref="NpcGolpeaAdyacente"/>), así que por el otro camino
    /// —<c>NpcSeguirAgresor</c>— una criatura con dueño le pegaba a un GM no perseguible, que en el
    /// original sale por la segunda guarda sin emitir un byte. En el VB6 las cuatro están DENTRO de
    /// <c>NpcAtacaUser</c>: por eso las aplica siempre, la llame quien la llame.</para>
    /// </summary>
    private bool PuedeSerAtacado(Player p) =>
        !p.AdminInvisible && p.IsAlive && !p.Invisible && !p.Oculto && Perseguible(p);   // la primera guarda: :700

    /// <summary>El sonido propio de una criatura, al área donde está (VB6 <c>SendTarget.ToNPCArea</c>).
    ///
    /// <para>Los traen 66 de los 291 NPCs del install: <c>Snd1</c> al atacar, <c>Snd2</c> al recibir el golpe,
    /// <c>Snd3</c> al morir. El gate <c>&gt; 0</c> es del original — la mayoría de las criaturas no trae la
    /// clave y no suena, y emitir un <c>PlayWave(0)</c> sería un paquete de más.</para></summary>
    internal static void SonidoDeCriatura(World world, Npc npc, int snd)
    {
        if (snd > 0) world.BroadcastToObservers(npc.Pos, ServerMessages.PlayWave((short)snd, npc.Pos.X, npc.Pos.Y));
    }

    /// <summary>Vuelta actual del loop. La guarda <see cref="Update"/> para que los efectos con duración —hoy
    /// la parálisis de los hechizos de NPC— puedan fijar su vencimiento sin arrastrar el tick por toda la
    /// cadena de llamadas de la IA.</summary>
    private long _tick;

    /// <summary>Cuánto dura la parálisis que tira una CRIATURA. El original usa <c>IntervaloParalizado</c>
    /// (Server.ini, 500 vueltas ≈ 20 s) en <c>NpcLanzaSpellSobreUser</c> (modHechizos.bas:224) — el mismo que
    /// el PvP, no el reducido que usa el jugador CONTRA una criatura.
    ///
    /// Lo pone el arranque desde el Server.ini, como el original: estaba cableado y quien hostea no lo podía
    /// tocar aunque la clave exista en la fuente.</summary>
    public long ParalisisDeNpcTicks { get; set; } = 500;

    /// <summary>La MISMA parálisis, cuando la víctima es otra CRIATURA. El original escribe el mismo
    /// <c>IntervaloParalizado</c> (modHechizos.bas:179 y :190, <c>NpcLanzaSpellSobreNpc</c>), pero lo escribe en el contador
    /// de la criatura, que corre en el TIMER_AI de 380 ms: son 190 segundos, no 20. Ver
    /// <see cref="GameLimits.TicksDeUnContadorDeCriatura"/>.</summary>
    public long ParalisisDeNpcEnCriaturaTicks => GameLimits.TicksDeUnContadorDeCriatura((int)ParalisisDeNpcTicks);

    /// <summary>Cuánto dura la pertenencia de una criatura, en ms (<c>[TIMERS] IntervaloOwnedNpc</c>). Lo pone
    /// el arranque desde el Server.ini.</summary>
    public int IntervaloNpcApropiado { get; set; } = PertenenciaDeNpc.IntervaloPorDefectoMs;

    /// <summary>La vuelta en que arrancó la pausa del servidor, o null. Mientras dura, el original no cuenta la
    /// parálisis de las criaturas (EfectoParalisisNpc vive en el TIMER_AI, mMainLoop.bas:89); acá la quietud vence
    /// por reloj, así que al reanudar se le corre el vencimiento lo que duró la pausa.</summary>
    private long? _pausadaDesde;

    /// <param name="pausado">La pausa del servidor (VB6 <c>EnPausa</c>): corta la IA de las criaturas.</param>
    public void Update(long tick, bool pausado = false)
    {
        _tick = tick;
        // Una recarga reemplaza los diccionarios. Los guardias vivos pueden seguir con su ficha anterior.
        if (!ReferenceEquals(_fichasVistas, _data.Npcs) || !ReferenceEquals(_hechizosVistos, _data.Spells))
        {
            _fichasVistas = _data.Npcs;
            _hechizosVistos = _data.Spells;
            _fichaPelea.Clear();
            _hechizosQueLastiman.Clear();
        }
        // VENCIMIENTO DE LA PERTENENCIA (VB6 ValidarPermanenciaNpc, MODULO_NPCs.bas:1167, desde el loop
        // principal): al que dejó de golpear su criatura por más del intervalo, se le suelta. Vive adentro del
        // TIMER_AI (mMainLoop.bas:86), así que en pausa no corre.
        if (!pausado) PacketDispatcher.VencerPertenencias(_world, Environment.TickCount64, IntervaloNpcApropiado);
        // Revive en ARENA con delay (VB6 DoResucitar, mMainLoop.bas:235 + Modulo_UsUaRiOs.bas:33): un jugador que
        // murió en zona de pelea queda `Resucitando` (lo marca KillPlayer) y DarVida lo levanta recién a los ~2500ms.
        // Fuera de arena NO hay auto-revive: el muerto queda fantasma hasta que alguien arranque la espera.
        //
        // Vale para TODOS los caminos que arrancan la espera (PacketDispatcher.RevivirUsuario): la arena, el
        // sacerdote, /RESUCITAR y el hechizo. `ReviveAtTick = 0` es "recién armada": el reloj se fija acá, en la
        // primera vuelta que la ve. Y sólo se mira a los MUERTOS, como el GameTimer del original: a un vivo con el
        // flag prendido —el /REVIVIR de un GM en plena espera— no se lo toca, y el flag queda, como allá.
        foreach (var p in _world.Players)
        {
            if (!p.Resucitando || p.IsAlive) continue;
            if (p.ReviveAtTick == 0) p.ReviveAtTick = tick + AutoReviveTicks;
            else if (tick >= p.ReviveAtTick) PacketDispatcher.RevivePlayer(_world, _data, p);
        }

        // Expiración de invocaciones (VB6 Contadores.TiempoExistencia, decrementado hasta 0 → MuereNpc):
        // las criaturas invocadas se despawnean solas al vencer su tiempo de vida. Se recorre la lista de los
        // que TIENEN vencimiento (casi siempre vacía) y no los 5404 del mundo: esto corre en cada vuelta del
        // loop, o sea 25 veces por segundo, y filtrar la población entera para encontrar cero era el precio de
        // no llevar la cuenta. Se itera al revés para poder remover sin romper el índice.
        var conVencimiento = _world.NpcsConVencimiento;
        for (int i = conVencimiento.Count - 1; i >= 0; i--)
        {
            var npc = conVencimiento[i];
            if (tick < npc.ExpireAtTick) continue;
            _world.RemoveNpc(npc.CharIndex);
            _world.BroadcastToObservers(npc.Pos, ServerMessages.CharacterRemove(npc.CharIndex, faded: true));
        }

        // La espera empieza en la vuelta que detecta la baja, como antes. Con espera cero vuelve en la siguiente.
        foreach (var spawn in _bajas)
            _respawns.Enqueue(spawn, tick + Math.Max(1, TicksDeRespawn(spawn.Template)));
        _bajas.Clear();
        while (_respawns.TryPeek(out _, out long vence) && vence <= tick)
            _respawnsVencidos.Add(_respawns.Dequeue());
        if (_respawnsVencidos.Count > 0)
        {
            // Si varias vencen juntas, prueban sus posiciones en el mismo orden de alta que el barrido anterior.
            _respawnsVencidos.Sort(static (a, b) => a.Orden.CompareTo(b.Orden));
            int procesados = 0;
            try
            {
                for (; procesados < _respawnsVencidos.Count; procesados++)
                {
                    var spawn = _respawnsVencidos[procesados];
                    if (spawn.CharIndex == 0) Reaparecer(spawn);
                }
            }
            finally
            {
                // Si el mundo no pudo asignar un índice, sólo se reintentan las reapariciones que faltan.
                _respawnsVencidos.RemoveRange(0, procesados);
            }
        }

        // LA PAUSA DEL SERVIDOR (VB6 EnPausa, mMainLoop.bas:77) corta acá: la IA de las criaturas —la pelea, el
        // movimiento y el contador de su parálisis— es el TIMER_AI, que en pausa no corre. Lo de arriba (el revive,
        // las invocaciones que vencen, los respawns) es de otros timers y sigue.
        if (pausado) { _pausadaDesde ??= tick; return; }
        if (_pausadaDesde is { } desde)
        {
            long duro = tick - desde;
            foreach (var npc in _world.Npcs)
            {
                if (npc.ParalyzedUntilTick > desde) npc.ParalyzedUntilTick += duro;
                if (npc.InmovilizadaHastaTick > desde) npc.InmovilizadaHastaTick += duro;
            }
            _pausadaDesde = null;
        }

        // ORDEN: ataque y DESPUÉS movimiento, como el NPCAI del VB6 (AI_NPC.bas:701 pelea, :718 el
        // `Select Case .Movement`). No es cosmético: la fase de ataque termina en RestoreOldMovement cuando no
        // encontró a quién pegarle, y eso le cambia el Movement al NPC — con los barridos al revés, una criatura
        // en modo /SEGUIR alcanzaba a dar un paso antes de que le revirtieran el estado. Las dos cadencias son
        // iguales, así que las dos fases caen siempre en el mismo tick y el orden entre ellas es lo único que
        // decide.
        // Sólo en las vueltas en que los barridos lo leen (el de ataque y el de movimiento): cuesta 4 tiles por
        // jugador conectado y fuera de esas vueltas nadie mira el conjunto, así que nunca se lee de un tick viejo.
        if (tick % AttackEveryTicks == 0 || tick % MoveEveryTicks == 0) RecalcularTilesJuntoAJugador();

        if (tick % AttackEveryTicks == 0)
        {
            RecalcularTilesJuntoAMascota();
            foreach (var npc in _world.Npcs)
            {
                if (!_mapasConJugador.Contains(npc.Pos.Map)) continue;   // VB6: sin usuarios en el mapa, no hay IA
                // La PARALIZADA no corre IA (mMainLoop.bas:88-91); la INMOVILIZADA sí, y pega según su rutina.
                if (npc.EstaParalizada(tick)) continue;
                NpcTryAttack(npc);
            }
        }

        if (tick % MoveEveryTicks == 0)
            foreach (var npc in _world.Npcs)
            {
                // Las dos ramas de ataque hacen Exit Sub apenas enganchan a alguien, así que un NPC que está
                // pegándole a un usuario no se mueve: el de ataque manda mientras haya alguien adyacente.
                if (!_mapasConJugador.Contains(npc.Pos.Map)) continue;   // VB6: sin usuarios en el mapa, no hay IA
                // Paralizada, nada (VB6 .flags.Paralizado). La inmovilizada entra y cada rutina decide: no camina,
                // pero castea o pega hacia donde mira.
                if (npc.EstaParalizada(tick)) continue;
                // TipoAI.SigueAmo (mascotas). El gate por dueño es un atajo del port —el VB6 distingue por
                // Movement, que a una mascota se lo pone FollowAmo— y hay que dejar pasar el caso en que /SEGUIR
                // se lo cambió a NPCDEFENSA: si no, una mascota puesta a seguir al GM igual iría tras su amo.
                if (npc.OwnerCharIndex != 0)
                {
                    // LA CURA VA ANTES DEL GATE DE MOVEMENT y no adentro de NpcTryFollowOwner, que es donde
                    // estaba: ahí sólo corría con el familiar en modo SEGUIR, o sea que dejaba de curar
                    // justo cuando entraba en combate —que es cuando hace falta—, porque pelear le cambia el
                    // Movement a NPCDEFENSA o NpcAtacaNpc.
                    _world.TryGet(npc.OwnerCharIndex, out var duenio);
                    if (duenio is not null && duenio.Pos.Map == npc.Pos.Map) FamiliarCuraAlAmo(npc, duenio);
                }
                if (npc.OwnerCharIndex != 0 && npc.Movement != GameLimits.TipoAiNpcDefensa
                    && npc.Movement != GameLimits.TipoAiNpcAtacaNpc)
                {
                    // La regla de la casa: el familiar ocioso se busca pelea solo. Si engancha una, este mismo
                    // tick ya no sigue al amo — le quedó puesto el Movement de atacar y entra por el switch de
                    // abajo en la próxima vuelta.
                    if (FamiliarBuscaEnemigo && npc.TargetNpcCharIndex == 0 && FamiliarBuscaPresa(npc)) continue;
                    NpcTryFollowOwner(npc); continue;
                }
                if (EsGuardiaQuePelea(npc)) { GuardiaSeMueve(npc); continue; }
                if (npc.SinIa) continue;   // NPCAI sale de una para GuardiasCity/facciones/Convertidores
                switch (npc.Movement)
                {
                    case 0: NpcIrUsuarioCercano(npc); break;   // TipoAI.NpcMaloAtacaUsersBuenos
                    case 3: NpcTryWander(npc); break;          // TipoAI.MueveAlAzar
                    case GameLimits.TipoAiNpcDefensa: NpcSeguirAgresor(npc); break;
                    case GameLimits.TipoAiNpcAtacaNpc: NpcAtacaANpcObjetivo(npc); break;
                    default: break;                            // ESTATICO(1) y los no modelados: quietos
                }
            }
    }

    private static readonly (int dx, int dy, byte heading)[] Steps =
        { (0, -1, 1), (1, 0, 2), (0, 1, 3), (-1, 0, 4) }; // N, E, S, W

    /// <summary>VB6 <c>Case TipoAI.MueveAlAzar</c> (AI_NPC.bas:719): un paso al azar con probabilidad
    /// <c>RandomNumber(1, 12) = 3</c>, o sea <b>1/12</b>. Y nada más — el VB6 no frena por tener un jugador cerca
    /// ni por ser mercader. Antes acá había un 40% y dos gates inventados: el NPC deambulaba 5 veces más de la
    /// cuenta y se congelaba cuando alguien se le acercaba, cosa que la fuente no hace.</summary>
    private void NpcTryWander(Npc npc)
    {
        if (npc.EstaInmovilizada(_tick)) return;   // `If .flags.Inmovilizado = 1 Then Exit Sub` (AI_NPC.bas:720)
        if (_rng.Next(1, 13) != 3) return;
        StepRandom(npc);
    }

    /// <summary>Un paso al azar (VB6 `MoveNPCChar(npcindex, RandomNumber(NORTH, WEST))`).</summary>
    private void StepRandom(Npc npc)
    {
        var (dx, dy, heading) = Steps[_rng.Next(Steps.Length)];
        MoveNpc(npc, npc.Pos.X + dx, npc.Pos.Y + dy, heading);
    }

    /// <summary>Mueve al NPC un tile si el destino es legal (VB6 <c>MoveNPCChar</c> + <c>LegalPosNPC</c>).
    /// Devuelve si se movió. Un tile con un jugador VIVO o con otro NPC no es legal — pero uno con un jugador
    /// MUERTO sí, y uno con un GM con /INVISIBLE también: el NPC no lo atraviesa, lo <b>intercambia de lugar</b>
    /// (GameLogic.bas:642 `.UserIndex = 0 Or IsDeadChar Or IsAdminInvisible`; el swap en MODULO_NPCs.bas:707). Al
    /// que estaba lo empuja al tile del que venía el NPC con un <c>ForceCharMove</c> de heading invertido, y avisa al
    /// área con un CharacterMove.</summary>
    private bool MoveNpc(Npc npc, int x, int y, byte heading)
    {
        if (!NpcTileWalkable(npc, x, y)) return false;                            // pared/.csm + límites 1..100
        var dest = new WorldPos(npc.Pos.Map, (byte)x, (byte)y);
        if (_world.NpcAt(dest) is not null) return false;
        var enElDestino = _world.PlayerAt(dest);
        if (enElDestino is not null && enElDestino.IsAlive && !enElDestino.AdminInvisible) return false;   // a un vivo no lo mueve nadie
        var from = npc.Pos;
        if (enElDestino is not null)
        {
            // Casper: no se lo traslada de agua a tierra ni al revés (MODULO_NPCs.bas:710-714).
            bool aguaDest = _data.IsWater(from.Map, dest.X, dest.Y), aguaOrig = _data.IsWater(from.Map, from.X, from.Y);
            if (aguaDest != aguaOrig) return false;
            enElDestino.Pos = from;
            _world.BroadcastToObservers(from, ServerMessages.CharacterMove(enElDestino.CharIndex, from.X, from.Y),
                                        enElDestino.CharIndex);
            enElDestino.Connection?.Send(ServerMessages.ForceCharMove(InvertirHeading(heading)));
            // Como CorrerAlCasper entre jugadores: el empujón puede cruzar un área y debe avisar lo que entra o sale
            // de vista. Sin este refresco podía faltar el sacerdote aunque los pasos siguientes ya estuvieran en su área.
            PacketDispatcher.RefreshAreaVisibility(_world, _data, enElDestino, dest, from);
        }
        npc.OldPos = from;      // VB6 oldPos: FindDirection lo usa para no volver por donde vino
        _world.MoveNpc(npc, dest);   // por el World, no `npc.Pos = dest`: mantiene el índice por tile
        npc.Heading = heading;
        BroadcastNpcMove(npc, from, dest);
        return true;
    }

    /// <summary>Los tiles ORTOGONALMENTE PEGADOS a algún jugador conectado. Lo consume
    /// <see cref="NpcGolpeaAdyacente"/> como corte rápido; se recalcula al principio de cada vuelta del loop.
    /// No filtra por estado del jugador a propósito: es un superconjunto, y como tal sólo sirve para negar.</summary>
    private readonly HashSet<WorldPos> _tilesJuntoAJugador = new();
    /// <summary>Los mapas donde hay alguien. El original no le corre la IA a una criatura cuyo mapa está
    /// vacío (<c>mMainLoop.TIMER_AI</c>: <c>If MapInfo(Mapa).NumUsers &gt; 0 Then ... Call NPCAI</c>), y acá
    /// faltaba: se barrían las 5.376 criaturas del mundo estuviera donde estuviera la gente.</summary>
    private readonly HashSet<short> _mapasConJugador = new();

    /// <summary>Los tiles ortogonalmente pegados a alguna criatura CON DUEÑO: el otro blanco de la hostil (ver
    /// <see cref="NpcGolpeaAdyacente"/>). Se arma al principio de cada barrido de ataque, que es el único que lo lee.</summary>
    private readonly HashSet<WorldPos> _tilesJuntoAMascota = new();

    private void RecalcularTilesJuntoAMascota()
    {
        _tilesJuntoAMascota.Clear();
        foreach (var n in _world.Npcs)
        {
            if (n.OwnerCharIndex == 0) continue;
            var pos = n.Pos;
            if (pos.X > 1) _tilesJuntoAMascota.Add(new WorldPos(pos.Map, (byte)(pos.X - 1), pos.Y));
            if (pos.X < 255) _tilesJuntoAMascota.Add(new WorldPos(pos.Map, (byte)(pos.X + 1), pos.Y));
            if (pos.Y > 1) _tilesJuntoAMascota.Add(new WorldPos(pos.Map, pos.X, (byte)(pos.Y - 1)));
            if (pos.Y < 255) _tilesJuntoAMascota.Add(new WorldPos(pos.Map, pos.X, (byte)(pos.Y + 1)));
        }
    }

    private void RecalcularTilesJuntoAJugador()
    {
        _tilesJuntoAJugador.Clear();
        _mapasConJugador.Clear();
        foreach (var p in _world.Players)
        {
            var pos = p.Pos;
            _mapasConJugador.Add(pos.Map);
            if (pos.X > 1) _tilesJuntoAJugador.Add(new WorldPos(pos.Map, (byte)(pos.X - 1), pos.Y));
            if (pos.X < 255) _tilesJuntoAJugador.Add(new WorldPos(pos.Map, (byte)(pos.X + 1), pos.Y));
            if (pos.Y > 1) _tilesJuntoAJugador.Add(new WorldPos(pos.Map, pos.X, (byte)(pos.Y - 1)));
            if (pos.Y < 255) _tilesJuntoAJugador.Add(new WorldPos(pos.Map, pos.X, (byte)(pos.Y + 1)));
        }
    }

    /// <summary>VB6 <c>InvertHeading</c>: N↔S, E↔O.</summary>
    internal static byte InvertirHeading(byte h) => h switch
        { HNorte => HSur, HSur => HNorte, HEste => HOeste, _ => HEste };

    /// <summary>VB6 <c>PuedeNpc</c> (GameLogic.bas:1136): el tile está libre para un NPC — sin NPC, sin bloqueo y
    /// sin usuario. OJO: NO mira agua ni terreno; eso lo filtra aparte <c>MoveNPCChar</c>.</summary>
    private bool PuedeNpc(short map, int x, int y)
    {
        if (x <= 0 || y <= 0 || x > 100 || y > 100) return false;
        var pos = new WorldPos(map, (byte)x, (byte)y);
        return _world.NpcAt(pos) is null && !_data.IsBlockedTile(map, x, y) && _world.PlayerAt(pos) is null;
    }

    /// <summary>VB6 <c>Rodeado</c> (GameLogic.bas:1120): los CUATRO ortogonales del OBJETIVO están ocupados.
    /// <c>FindDirection</c> sale con 0 — no tiene sentido forcejear contra alguien ya encerrado.</summary>
    private bool Rodeado(WorldPos p) =>
        !PuedeNpc(p.Map, p.X + 1, p.Y) && !PuedeNpc(p.Map, p.X - 1, p.Y)
        && !PuedeNpc(p.Map, p.X, p.Y + 1) && !PuedeNpc(p.Map, p.X, p.Y - 1);

    private const byte HNorte = 1, HEste = 2, HSur = 3, HOeste = 4;

    /// <summary>VB6 <c>FindDirection</c> (GameLogic.bas:853): hacia dónde dar UN paso para acercarse al objetivo,
    /// o 0 = no moverse. <b>No es un paso greedy: esquiva.</b> Convención de signos del VB6:
    /// <c>X = NPC.X - Target.X</c>, así que <c>Sgn(X)=1</c> = el NPC está al ESTE y quiere ir al OESTE.
    /// <list type="bullet">
    /// <item>Objetivo en un eje CARDINAL con el tile directo ocupado → <b>sidestep</b>: tira 50/50 un
    /// perpendicular y, si ése no se puede, devuelve el otro (aunque tampoco se pueda: el VB6 no re-chequea y el
    /// movimiento simplemente falla).</item>
    /// <item>Objetivo en DIAGONAL → mira los dos ejes; si los dos sirven descarta el que lo devolvería a
    /// <c>oldPos</c> y, si aun así quedan los dos, tira <c>RandomNumber(1,20) &lt; 10</c>. Si no puede por
    /// ninguno, escapa por el perpendicular.</item>
    /// </list>
    /// Antes acá había un paso greedy cuyo fallback para el caso cardinal era <b>inalcanzable</b> (<c>dx == 0</c>),
    /// así que el NPC quedaba clavado contra la pared en vez de rodearla.</summary>
    private byte FindDirection(Npc npc, WorldPos target)
    {
        var pos = npc.Pos;
        int x = pos.X - target.X, y = pos.Y - target.Y;
        if (x == 0 && y == 0) return 0;
        if (Math.Abs(x) + Math.Abs(y) == 1) return 0;   // Distancia (Manhattan) = 1: ya lo tiene al lado
        if (Rodeado(target)) return 0;

        // --- Cardinales: comparten eje. Si el tile directo no se puede, esquiva por un perpendicular.
        if (x == 0)
        {
            int paso = y < 0 ? 1 : -1;                      // y<0 → el objetivo está al SUR
            if (PuedeNpc(pos.Map, pos.X, pos.Y + paso)) return y < 0 ? HSur : HNorte;
            return _rng.Next(1, 11) > 5
                ? (PuedeNpc(pos.Map, pos.X - 1, pos.Y) ? HOeste : HEste)
                : (PuedeNpc(pos.Map, pos.X + 1, pos.Y) ? HEste : HOeste);
        }
        if (y == 0)
        {
            int paso = x > 0 ? -1 : 1;                      // x>0 → el objetivo está al OESTE
            if (PuedeNpc(pos.Map, pos.X + paso, pos.Y)) return x > 0 ? HOeste : HEste;
            return _rng.Next(1, 11) > 5
                ? (PuedeNpc(pos.Map, pos.X, pos.Y - 1) ? HNorte : HSur)
                : (PuedeNpc(pos.Map, pos.X, pos.Y + 1) ? HSur : HNorte);
        }

        // --- Diagonales. `hx`/`hy` son los headings hacia el objetivo por cada eje.
        int sx = x > 0 ? -1 : 1, sy = y > 0 ? -1 : 1;
        byte hx = x > 0 ? HOeste : HEste, hy = y > 0 ? HNorte : HSur;
        bool puedeX = PuedeNpc(pos.Map, pos.X + sx, pos.Y), puedeY = PuedeNpc(pos.Map, pos.X, pos.Y + sy);
        if (puedeX && puedeY)
        {
            // Los dos sirven: descartar el que lo devolvería al tile del que viene (VB6 oldPos).
            bool okX = npc.OldPos.X != pos.X + sx, okY = npc.OldPos.Y != pos.Y + sy;
            if (okX && okY) return _rng.Next(1, 21) < 10 ? hx : hy;
            if (okX) return hx;
            if (okY) return hy;
        }
        else if (puedeX) return hx;
        else if (puedeY) return hy;

        // "llego aca porque no pudo en nada": escapa por el perpendicular del eje Y.
        if (!PuedeNpc(pos.Map, pos.X, pos.Y - sy) || npc.OldPos.Y == pos.Y - sy) return x > 0 ? HEste : HOeste;
        return y > 0 ? HSur : HNorte;
    }

    /// <summary>VB6 <c>IrUsuarioCercano</c> (AI_NPC.bas:249), el movimiento de los <c>Movement = 0</c>
    /// (<c>NpcMaloAtacaUsersBuenos</c>) — que en esta data son 186 de los 291 NPCs, incluido todo el que no trae
    /// la clave (el VB6 lee <c>val("")</c> = 0). Detalles que sólo se ven leyendo la fuente:
    /// <list type="bullet">
    /// <item><b>No mira <c>Hostile</c></b>: cualquiera con Movement=0 camina hacia el usuario. Un gallo te sigue.
    /// Pegar o no es otra cosa (eso sí lo decide Hostile, en NpcTryAttack).</item>
    /// <item>Visión <b>RECTANGULAR 8×6</b> (<c>RANGO_VISION_X/Y</c>, AI_NPC.bas:50-51), no un radio.</item>
    /// <item>Se queda con el <b>PRIMERO</b> que encuentra recorriendo los usuarios del mapa, no con el más cercano.</item>
    /// <item>Paso <b>greedy</b> de a un tile con <c>FindDirection</c>, sin diagonales y <b>sin pathfinding</b> —
    /// el A* es el modo aparte <c>NpcPathfinding=10</c>, así que estos se traban contra las paredes.</item>
    /// <item><c>FindDirection</c> devuelve 0 si el objetivo está <b>pegado</b> (Distancia=1): no se mueve, ataca.</item>
    /// <item>Si no ve a nadie, <b>baila</b>: un paso al azar 1 de cada 11 ticks (AI_NPC.bas:361, "A bailar").</item>
    /// </list></summary>
    private void NpcIrUsuarioCercano(Npc npc)
    {
        if (npc.EstaInmovilizada(_tick)) { NpcInmovilizadaCastea(npc); return; }
        // EL QUE SE LA APROPIÓ TIENE PRIORIDAD (VB6 AI_NPC.bas:307-327: "Tiene prioridad de seguir al usuario
        // al que le pertenece si esta en el rango de vision"). Es lo que le da sentido a toda la pertenencia:
        // la criatura que estás peleando te sigue a VOS aunque haya alguien más cerca, así que el que llega
        // después no te la puede robar quedándose en el medio.
        //
        // OJO QUE LOS FILTROS NO SON LOS DEL BUCLE DE ABAJO, y acá se copian los de arriba: el bloque del dueño
        // mira Invisible y Oculto y NADA MÁS. No pregunta si está MUERTO —o sea que la criatura te sigue
        // persiguiendo el cadáver hasta que la marca vence— ni si es perseguible, que en este bloque sería
        // código muerto de todos modos porque un GM nunca se apropia de nada (`ApropioNpc` sale con `EsGm`).
        // El tercer filtro del original es `flags.Ignorado`, que este port no modela.
        if (npc.ApropiadoPor != 0 && _world.PlayerByCharIndex(npc.ApropiadoPor) is { } duenio
            && duenio.Pos.Map == npc.Pos.Map
            && Math.Abs(duenio.Pos.X - npc.Pos.X) <= RangoVisionX
            && Math.Abs(duenio.Pos.Y - npc.Pos.Y) <= RangoVisionY
            && !duenio.Invisible && !duenio.Oculto)
        {
            // Y ACÁ TAMBIÉN TIRA MAGIA (`If .flags.LanzaSpells <> 0 Then NpcLanzaUnSpell`, :319). Faltaba: una
            // criatura maga que te hubiera marcado dejaba de castear justo contra vos, que es a quien el
            // original le apunta primero. Lanza Y ADEMÁS se mueve — no sale del bloque como en la fase de
            // ataque, donde castear reemplaza al golpe.
            AvisarPersecucion(npc, duenio);
            if (npc.Template.Spells is { Count: > 0 }) NpcLanzaUnHechizo(npc, duenio);
            byte hd = FindDirection(npc, duenio.Pos);
            if (hd != 0)
            {
                var (dx0, dy0) = hd switch { HNorte => (0, -1), HEste => (1, 0), HSur => (0, 1), _ => (-1, 0) };
                MoveNpc(npc, npc.Pos.X + dx0, npc.Pos.Y + dy0, hd);
            }
            return;
        }
        foreach (var p in _world.JugadoresEnLaCaja(npc.Pos, RangoVisionX, RangoVisionY))
        {
            if (p.Pos.Map != npc.Pos.Map) continue;
            int dx = p.Pos.X - npc.Pos.X, dy = p.Pos.Y - npc.Pos.Y;
            if (Math.Abs(dx) > RangoVisionX || Math.Abs(dy) > RangoVisionY) continue;
            if (!p.IsAlive || p.Invisible || p.Oculto) continue;   // VB6 filtra Muerto/Invisible/Oculto/protegidos
            if (!Perseguible(p)) continue;             // …y AdminPerseguible (AI_NPC.bas:344): a un GM tampoco lo persigue
            if (EnGraciaDeEntrada(p)) continue;        // …y el `UserProtected` de la misma línea (:343)
            // MIENTRAS SE ACERCA, TIRA MAGIA (`If Npclist(npcindex).flags.LanzaSpells <> 0 Then Call NpcLanzaUnSpell`,
            // AI_NPC.bas:346, en esta misma línea del original). Acá el bucle general sólo caminaba, así que una criatura maga
            // que todavía no te había marcado te casteaba recién cuando quedaba pegada: el único casteo que le quedaba era el
            // de la fase de ataque, que barre las cuatro baldosas de al lado. El original te alcanza desde toda su ventana de
            // visión —ocho en X, seis en Y— y encima sigue caminando hacia vos. La rama del usuario apropiado ya lo hacía.
            AvisarPersecucion(npc, p);
            if (npc.Template.Spells is { Count: > 0 }) NpcLanzaUnHechizo(npc, p);
            byte h = FindDirection(npc, p.Pos);        // decide el paso — y esquiva; ver FindDirection
            if (h != 0)
            {
                var (sx, sy) = h switch { HNorte => (0, -1), HEste => (1, 0), HSur => (0, 1), _ => (-1, 0) };
                MoveNpc(npc, npc.Pos.X + sx, npc.Pos.Y + sy, h);
            }
            return;   // el VB6 se queda con el PRIMERO que ve y sale, se haya movido o no
        }
        // "Si llega aca es que no habia ningun usuario cercano vivo. A bailar." (AI_NPC.bas:360-363)
        if (_rng.Next(0, 11) == 0) StepRandom(npc);
    }

    private void AvisarPersecucion(Npc npc, Player persona)
    {
        if (_ini?.Bots is not > 0 || !npc.Hostile || !npc.Template.Attackable || npc.OwnerCharIndex != 0
            || persona.Connection is ClientSession { EsBot: true } || !PuedeSerAtacado(persona)) return;
        var anterior = npc.UltimoAvisoDePersecucion;
        if (anterior.Persona == persona.CharIndex && _tick - anterior.Tick < 1500 / GameLoop.TickMs) return;
        npc.UltimoAvisoDePersecucion = (persona.CharIndex, _tick);
        PacketDispatcher.AvisarCombateConCriatura(_world, persona, npc, persigue: true);
    }

    // ── LOS GUARDIAS QUE ATACAN ──────────────────────────────────────────────────────────────────────────
    // Regla de la casa (ver ServerIni.GuardiasAtacan): en el original ningún guardia pelea ni se mueve.

    /// <summary>¿Es un guardia de ciudad con bando y con qué pelear, y la regla está prendida? Sin config —el
    /// fixture y los tests que arman el sistema suelto— siguen como el original. Los que no tienen golpe ni un
    /// hechizo que lastime (los cuatro de Rinkel, los Cazadores y las Torres, cuyo único hechizo es un buff propio)
    /// quedan quietos como allá.</summary>
    private bool EsGuardiaQuePelea(Npc npc) =>
        npc.OwnerCharIndex == 0 && npc.FactionEnlist == 0 && npc.FactionConvert == 0
        && FichaPelea(npc.Template);

    private IReadOnlyDictionary<int, NpcInfo>? _fichasVistas;
    private IReadOnlyDictionary<int, SpellInfo>? _hechizosVistos;

    /// <summary>La respuesta por ficha hasta la próxima recarga, sin recorrer los hechizos en cada vuelta.</summary>
    private bool FichaPelea(NpcInfo ficha)
    {
        if (_fichaPelea.TryGetValue(ficha, out var ya)) return ya;
        return _fichaPelea[ficha] = FichaDeGuardiaQuePelea(ficha, _data, _ini);
    }
    private readonly Dictionary<NpcInfo, bool> _fichaPelea = new(ReferenceEqualityComparer.Instance);

    /// <summary>La parte de <see cref="EsGuardiaQuePelea"/> que sale de la FICHA sola: guardia de ciudad (tipo 2) de un
    /// bando, con golpe o con un hechizo que lastime, y la regla prendida.</summary>
    public static bool FichaDeGuardiaQuePelea(NpcInfo ficha, GameData data, ServerIni? ini) =>
        ini is { GuardiasAtacan: true } && ficha.NpcType == 2
        && ficha.Status is ServerIni.GuardiaImperial or ServerIni.GuardiaRepublicano or ServerIni.GuardiaDelCaos
        && (ficha.MaxHit > 0 || (ficha.Spells ?? (IReadOnlyList<int>)Array.Empty<int>())
                .Any(id => data.Spell((short)id) is { } s && Lastima(s)));

    /// <summary>¿Un guardia con esta FICHA va por alguien de este bando y este nivel? La regla de
    /// <see cref="EsEnemigoDelGuardia"/> que se decide sin el jugador en juego. La usan los bots para no meterse donde
    /// los matan.</summary>
    public static bool GuardiaVaPor(NpcInfo? ficha, byte faccion, int nivel, GameData data, ServerIni? ini) =>
        ficha is not null && ini is not null && FichaDeGuardiaQuePelea(ficha, data, ini)
        && (ini.GuardiasAtacanNewbies || nivel > GameLimits.NewbieMaxLevel)
        && ini.GuardiaAtacaA(ficha.Status, faccion);

    /// <summary>
    /// ¿Este guardia —la criatura en juego, no sólo su ficha— va por este jugador? Es la otra mitad de la regla: <b>al
    /// guardia le podés pegar si él te puede pegar a vos</b> (decisión del autor, 2026-09-27). Los 38 guardias traen
    /// <c>Attackable=0</c>, como en el original, donde tampoco peleaban; desde que pelean, el que recibía los golpes no
    /// podía devolverlos. Con <c>GuardiasAtacan=0</c> esto es falso siempre y vuelven a ser inmunes.
    /// </summary>
    public static bool GuardiaQueVaPor(Npc npc, Player p, GameData data, ServerIni? ini) =>
        npc.OwnerCharIndex == 0 && npc.FactionEnlist == 0 && npc.FactionConvert == 0
        && GuardiaVaPor(npc.Template, p.FactionStatus, p.Level, data, ini);

    /// <summary>¿Este hechizo le hace algo a un jugador? Daño, parálisis o inmovilización.</summary>
    private static bool Lastima(Data.SpellInfo s) => s.SubeHp == 2 || s.IsParalyze || s.IsImmobilize;

    /// <summary>Los hechizos de la ficha que le hacen algo a un jugador: daño, parálisis o inmovilización.</summary>
    private List<int> HechizosQueLastiman(Npc npc)
    {
        if (_hechizosQueLastiman.TryGetValue(npc.Template, out var ya)) return ya;
        var lista = (npc.Template.Spells ?? (IReadOnlyList<int>)Array.Empty<int>())
            .Where(id => _data.Spell((short)id) is { } s && Lastima(s)).ToList();
        _hechizosQueLastiman[npc.Template] = lista;
        return lista;
    }
    private readonly Dictionary<NpcInfo, List<int>> _hechizosQueLastiman = new(ReferenceEqualityComparer.Instance);

    // Ante una referencia caída, sortear entre los válidos. Si no hay ninguno queda el golpe físico disponible.
    // Se consulta la tabla vigente incluso para criaturas nacidas antes de /RELOADHECHIZOS.
    private SpellInfo? ElegirHechizo(IReadOnlyList<int> lista)
    {
        if (lista.Count == 0) return null;
        if (_data.Spell(lista[_rng.Next(lista.Count)]) is { } elegido) return elegido;
        SpellInfo? alternativo = null;
        int validos = 0;
        foreach (var id in lista)
            if (_data.Spell(id) is { } s && _rng.Next(++validos) == 0) alternativo = s;
        return alternativo;
    }

    /// <summary>¿El guardia va por este jugador? Las guardas de cualquier criatura (vivo, visible, no GM, fuera de
    /// la gracia de entrada, sin una forma que la asuste) y las de la regla: su facción está entre las enemigas del
    /// bando del guardia, y los newbies se respetan salvo que el ini diga lo contrario.</summary>
    private bool EsEnemigoDelGuardia(Npc guardia, Player p) =>
        _ini is { } ini
        && PuedeSerAtacado(p) && !EnGraciaDeEntrada(p)
        && !p.AsustaAUnaCriaturaDeNivel(guardia.Template.Nivel)
        && (ini.GuardiasAtacanNewbies || p.Level > GameLimits.NewbieMaxLevel)
        && ini.GuardiaAtacaA(guardia.Template.Status, p.FactionStatus);

    private static bool LoVe(Npc npc, Player p) =>
        p.Pos.Map == npc.Pos.Map
        && Math.Abs(p.Pos.X - npc.Pos.X) <= RangoVisionX && Math.Abs(p.Pos.Y - npc.Pos.Y) <= RangoVisionY;

    /// <summary>El primer enemigo en la caja de visión del guardia (la 8×6 de <see cref="NpcIrUsuarioCercano"/>, y
    /// como allá el primero de la lista, no el más cercano), o null.</summary>
    private Player? EnemigoALaVista(Npc guardia)
    {
        foreach (var p in _world.JugadoresEnLaCaja(guardia.Pos, RangoVisionX, RangoVisionY))
            if (LoVe(guardia, p) && EsEnemigoDelGuardia(guardia, p)) return p;
        return null;
    }

    /// <summary>Qué le puede tirar el guardia a este jugador, o null si no tiene nada que le haga algo (entonces
    /// pega). Al que ya está paralizado no le gasta el turno en otra parálisis: la criatura común sí, y por eso el
    /// Paladín que sólo sabe paralizar no te pega nunca mientras dure.</summary>
    private List<int>? HechizosParaElGuardia(Npc guardia, Player p)
    {
        bool quieto = p.IsParalyzed(_tick);
        var sirven = HechizosQueLastiman(guardia)
            .Where(id => _data.Spell((short)id) is { } s && (s.SubeHp == 2 || !quieto)).ToList();
        return sirven.Count > 0 ? sirven : null;
    }

    /// <summary>La fase de ataque del guardia: al enemigo que tenga pegado, de frente. Devuelve si enganchó a
    /// alguien. Gira sólo cuando ataca de verdad: el contador de su golpe es de 3 s y la fase corre cada 400 ms.</summary>
    private bool GuardiaGolpeaAdyacente(Npc npc)
    {
        if (!_tilesJuntoAJugador.Contains(npc.Pos)) return false;
        foreach (var (dx, dy, heading) in Steps)
        {
            int x = npc.Pos.X + dx, y = npc.Pos.Y + dy;
            if (x is < 0 or > 255 || y is < 0 or > 255) continue;
            var player = _world.PlayerAt(new WorldPos(npc.Pos.Map, (byte)x, (byte)y));
            if (player is null || !EsEnemigoDelGuardia(npc, player)) continue;
            if (_tick < npc.NextAttackTick) return true;
            GirarHacia(npc, heading);
            if (HechizosParaElGuardia(npc, player) is { } hechizos) NpcLanzaUnHechizo(npc, player, hechizos);
            else if (npc.Template.MaxHit > 0) NpcGolpeaA(npc, player);
            return true;
        }
        return false;
    }

    /// <summary>
    /// La fase de movimiento del guardia. Al primer enemigo que ve lo marca y, si persigue, no lo suelta mientras
    /// siga en su ciudad —su mapa— y siga siendo su enemigo: puede irse lejos de la vista, que el guardia lo sigue
    /// igual. Cuando lo pierde vuelve a su puesto. Al que tiene a la vista le tira sus hechizos mientras se acerca,
    /// como <see cref="NpcIrUsuarioCercano"/>.
    ///
    /// <para>No caminan los que su ficha deja estáticos (<c>Movement=1</c>: la Torre y los cuatro de Rinkel) ni
    /// ninguno con <c>GuardiasPersiguen=0</c>: ésos pegan al que pasa al lado y castean al que ven.</para>
    /// </summary>
    private void GuardiaSeMueve(Npc npc)
    {
        Player? blanco = npc.GuardiaPersigueA != 0 ? _world.PlayerByCharIndex(npc.GuardiaPersigueA) : null;
        if (blanco is null || blanco.Pos.Map != npc.Pos.Map || !EsEnemigoDelGuardia(npc, blanco))
        {
            blanco = EnemigoALaVista(npc);
            npc.GuardiaPersigueA = blanco?.CharIndex ?? 0;
        }
        if (blanco is not null && LoVe(npc, blanco) && HechizosParaElGuardia(npc, blanco) is { } hechizos)
            NpcLanzaUnHechizo(npc, blanco, hechizos);
        bool camina = _ini is { GuardiasPersiguen: true } && npc.Template.Movement != 1;
        if (!camina || npc.EstaInmovilizada(_tick)) return;
        if (blanco is not null) Acercarse(npc, blanco.Pos);
        else if (npc.Pos != npc.StartPos && npc.StartPos.Map == npc.Pos.Map) VolverAlPuesto(npc);
    }

    /// <summary>Un paso hacia el blanco, con el <see cref="FindDirection"/> del original (que esquiva, y que no se
    /// mueve si ya lo tiene pegado).</summary>
    private void Acercarse(Npc npc, WorldPos destino)
    {
        byte h = FindDirection(npc, destino);
        if (h == 0) return;
        var (sx, sy) = h switch { HNorte => (0, -1), HEste => (1, 0), HSur => (0, 1), _ => (-1, 0) };
        MoveNpc(npc, npc.Pos.X + sx, npc.Pos.Y + sy, h);
    }

    /// <summary>De vuelta al puesto. A una baldosa de distancia pisa el puesto directo: <see cref="FindDirection"/>
    /// no se mueve con el destino pegado, porque está hecho para llegar al lado de alguien, no encima.</summary>
    private void VolverAlPuesto(Npc npc)
    {
        int dx = npc.StartPos.X - npc.Pos.X, dy = npc.StartPos.Y - npc.Pos.Y;
        if (Math.Abs(dx) + Math.Abs(dy) != 1) { Acercarse(npc, npc.StartPos); return; }
        byte h = dx == 1 ? HEste : dx == -1 ? HOeste : dy == 1 ? HSur : HNorte;
        MoveNpc(npc, npc.StartPos.X, npc.StartPos.Y, h);
    }

    /// <summary>VB6 <c>SeguirAgresor</c> (AI_NPC.bas:375), la fase de movimiento de un NPC en
    /// <c>TipoAI.NPCDEFENSA</c>: persigue al usuario cuyo nombre tiene anotado en <c>AttackedBy</c> —el agresor,
    /// o el GM que le tiró un /SEGUIR— mientras lo vea en la caja 8×6, y lo pierde si está muerto, invisible u
    /// oculto. Un paso greedy con FindDirection, como todo lo demás.
    ///
    /// Acá también PEGA, y no es redundante: <c>NpcTryAttack</c> sale de una para toda criatura con dueño
    /// (AI_NPC.bas:702 `If .MaestroUser = 0`), y las criaturas con dueño son justamente las únicas que llegan a
    /// esta rama — a las otras el reset les saca el NPCDEFENSA antes de la fase de movimiento. O sea que
    /// SeguirAgresor es el ÚNICO lugar por el que golpea una mascota, igual que en el original. Para las que no
    /// tienen dueño no se repite el golpe (el original ahí sí pega dos veces, una por rama; no se replica).
    ///
    /// Si no encuentra a quién seguir, el original cae en <c>RestoreOldMovement</c>. Acá eso lo hace
    /// NpcTryAttack, que corre en el mismo tick por el mismo motivo — salvo para las criaturas con dueño, a las
    /// que el original tampoco les restaura nada.</summary>
    private void NpcSeguirAgresor(Npc npc)
    {
        if (string.IsNullOrEmpty(npc.AttackedBy)) return;
        if (npc.EstaInmovilizada(_tick)) { NpcSeguirAgresorQuieta(npc); return; }
        foreach (var p in _world.JugadoresEnLaCaja(npc.Pos, RangoVisionX, RangoVisionY))
        {
            if (p.Pos.Map != npc.Pos.Map) continue;
            int dx = p.Pos.X - npc.Pos.X, dy = p.Pos.Y - npc.Pos.Y;
            if (Math.Abs(dx) > RangoVisionX || Math.Abs(dy) > RangoVisionY) continue;
            if (!string.Equals(p.Name, npc.AttackedBy, StringComparison.OrdinalIgnoreCase)) continue;
            // Freno de facción (AI_NPC.bas:455-462): una mascota de la ARMADA no persigue a alguien que no sea
            // renegado. El amo se come un LocaleMsg(8) y la mascota vuelve con él (FollowAmo). Ojo que el gate
            // mira al AMO, no a la criatura, y sólo aplica a la Armada — el Caos no tiene freno equivalente.
            if (npc.OwnerCharIndex != 0)
            {
                // TryGet es O(1): _players está keyeado por CharIndex. El FirstOrDefault pagaba snapshot +
                // closure + barrido lineal para leer una clave que el índice ya tiene.
                _world.TryGet(npc.OwnerCharIndex, out var amo);
                if (amo is not null && !EsRenegado(amo) && !EsRenegado(p) && amo.IsArmada)
                {
                    amo.Connection?.Send(ServerMessages.LocaleMsg(8));
                    npc.AttackedBy = null;
                    npc.Follow = true; npc.Movement = GameLimits.TipoAiSigueAmo; npc.Hostile = false;   // VB6 FollowAmo
                    return;
                }
            }
            if (!p.IsAlive || p.Invisible || p.Oculto) continue;
            // CASTEA O PEGA, NUNCA LAS DOS (VB6 AI_NPC.bas:428-436). Es un If/Else excluyente: la criatura
            // con hechizos SÓLO castea y no llega nunca al melee, y el NPC 92 —el elemental— está excluido
            // del cuerpo a cuerpo con nombre y apellido. El port pegaba en los dos casos: el corte de
            // familiar mago de `NpcGolpeaA` exige `FamiliarDe(npc) is not null`, y eso da null justamente
            // para las domadas y las invocadas, que son las que llegan por acá.
            if (npc.OwnerCharIndex != 0)
            {
                if (npc.Template.Spells is { Count: > 0 }) NpcLanzaUnHechizo(npc, p);
                else if (Math.Abs(dx) + Math.Abs(dy) <= 1 && npc.Template.Index != ElementalSinMelee)
                    NpcGolpeaA(npc, p);
            }
            byte h = FindDirection(npc, p.Pos);
            if (h != 0)
            {
                var (sx, sy) = h switch { HNorte => (0, -1), HEste => (1, 0), HSur => (0, 1), _ => (-1, 0) };
                MoveNpc(npc, npc.Pos.X + sx, npc.Pos.Y + sy, h);
            }
            return;
        }
    }

    /// <summary>¿<paramref name="pos"/> está en la línea recta hacia donde mira la criatura, dentro de su caja de
    /// visión? Es el `Sgn(dx) = SignoEO And Sgn(dy) = SignoNS` con el que el original resuelve lo que ve una
    /// criatura inmovilizada (AI_NPC.bas:268-288, :392-409, :558-575).</summary>
    private static bool EnLaLineaDelFrente(Npc npc, WorldPos pos)
    {
        var (sx, sy) = npc.Heading switch { HNorte => (0, -1), HEste => (1, 0), HOeste => (-1, 0), _ => (0, 1) };
        int dx = pos.X - npc.Pos.X, dy = pos.Y - npc.Pos.Y;
        return Math.Abs(dx) <= RangoVisionX && Math.Sign(dx) == sx
            && Math.Abs(dy) <= RangoVisionY && Math.Sign(dy) == sy;
    }

    /// <summary>VB6 <c>IrUsuarioCercano</c>, la rama <c>If .flags.Inmovilizado = 1</c> (AI_NPC.bas:264-302): quieta, le
    /// tira magia al primer usuario que tenga en la línea del frente. Esa rama mira sólo que esté vivo y la gracia de
    /// entrada —ni si es perseguible, ni la pertenencia—, y el invisible y el oculto los descarta el lanzamiento.</summary>
    private void NpcInmovilizadaCastea(Npc npc)
    {
        foreach (var p in _world.Players)
        {
            if (p.Pos.Map != npc.Pos.Map || !EnLaLineaDelFrente(npc, p.Pos)) continue;
            if (!p.IsAlive || EnGraciaDeEntrada(p)) continue;
            if (npc.Template.Spells is { Count: > 0 }) NpcLanzaUnHechizo(npc, p);
            return;
        }
    }

    /// <summary>VB6 <c>SeguirAgresor</c> con la criatura quieta (AI_NPC.bas:391-444): busca a su agresor sólo en la
    /// línea del frente y, si lo ve, le castea o le pega si lo tiene pegado, sin moverse. El freno de la Armada es el
    /// mismo que caminando, pero acá el original tiene comentado el aviso y no la manda con el amo: sólo le borra el
    /// agresor. Como caminando, el golpe es sólo de la criatura con dueño (ver NpcSeguirAgresor).</summary>
    private void NpcSeguirAgresorQuieta(Npc npc)
    {
        foreach (var p in _world.Players)
        {
            if (p.Pos.Map != npc.Pos.Map || !EnLaLineaDelFrente(npc, p.Pos)) continue;
            if (!string.Equals(p.Name, npc.AttackedBy, StringComparison.OrdinalIgnoreCase)) continue;
            if (npc.OwnerCharIndex != 0)
            {
                _world.TryGet(npc.OwnerCharIndex, out var amo);
                if (amo is not null && !EsRenegado(amo) && !EsRenegado(p) && amo.IsArmada) { npc.AttackedBy = null; return; }
            }
            if (!p.IsAlive || p.Invisible || p.Oculto) continue;
            if (npc.OwnerCharIndex != 0)
            {
                int dx = p.Pos.X - npc.Pos.X, dy = p.Pos.Y - npc.Pos.Y;
                if (npc.Template.Spells is { Count: > 0 }) NpcLanzaUnHechizo(npc, p);
                else if (Math.Abs(dx) + Math.Abs(dy) <= 1 && npc.Template.Index != ElementalSinMelee) NpcGolpeaA(npc, p);
            }
            return;
        }
    }

    /// <summary>VB6 <c>AiNpcAtacaNpc</c> (AI_NPC.bas:538): la criatura va hasta el NPC que tiene marcado y le
    /// pega cuando lo alcanza. Es la mitad PvE de las mascotas y no existía: el golpe de una criatura CON
    /// DUEÑO no sale de la fase de ataque —el original no se la corre (<c>If .MaestroUser = 0</c>)— sino de
    /// acá. Sin esta rama, una mascota domada o una invocación no le pegaba a nadie NUNCA.</summary>
    /// <summary>El familiar ocioso elige presa (regla de la casa <see cref="FamiliarBuscaEnemigo"/>). Busca el
    /// hostil más cercano <b>a su dueño</b> y no a sí mismo: el tester lo pidió con esas palabras —"que vaya a
    /// pelear contra el animal que esté más cerca mío"— y la diferencia es real, porque el familiar se aleja
    /// persiguiendo y desde su posición el "más cercano" iría corriéndose cada vez más lejos del jugador.
    ///
    /// <para>Sólo se mete con lo que el dueño podría atacar: nada de mercaderes, banqueros, sacerdotes ni de
    /// otras mascotas —ni la propia ni la de un tercero, que sería empezar una pelea entre jugadores sin que
    /// nadie la haya pedido—. El alcance es el rectángulo de visión del original (8×6) medido desde el dueño.
    /// Devuelve true si enganchó a alguien.</para></summary>
    private bool FamiliarBuscaPresa(Npc npc)
    {
        _world.TryGet(npc.OwnerCharIndex, out var amo);
        if (amo is null || !amo.IsAlive || amo.Pos.Map != npc.Pos.Map) return false;
        Npc? mejor = null; int mejorDist = int.MaxValue;
        foreach (var otro in _world.NpcsOnMap(npc.Pos.Map))
        {
            if (!otro.IsAlive || otro.CharIndex == npc.CharIndex) continue;
            if (otro.OwnerCharIndex != 0) continue;                 // mascotas ajenas y la propia, afuera
            if (!otro.Hostile || !otro.Attackable) continue;         // sólo lo que de verdad es una amenaza
            if (otro.IsMerchant || otro.IsBanker || otro.IsReviver) continue;
            // Lo que el dueño no puede atacar, el familiar tampoco lo elige: al Armada no lo dejan con la criatura salvaje
            // (el 272 de PuedeAtacarNpc), salvo el guardia que va por él.
            if (!amo.IsRenegado && amo.IsArmada && !GuardiaQueVaPor(otro, amo, _data, _ini)) continue;
            int dx = Math.Abs(otro.Pos.X - amo.Pos.X), dy = Math.Abs(otro.Pos.Y - amo.Pos.Y);
            if (dx > RangoVisionX || dy > RangoVisionY) continue;
            // Y QUE EL FAMILIAR LO VEA PARA PELEAR: la pelea entre criaturas suelta al blanco que está fuera de su caja
            // de 6 por 6 (NpcAtacaANpcObjetivo). Sin esto elegía una presa a 7 u 8 baldosas, la soltaba en la vuelta
            // siguiente y la volvía a elegir, sin acercarse nunca.
            if (Math.Abs(otro.Pos.X - npc.Pos.X) > RangoVisionY || Math.Abs(otro.Pos.Y - npc.Pos.Y) > RangoVisionY) continue;
            int dist = dx + dy;
            if (dist >= mejorDist) continue;
            mejor = otro; mejorDist = dist;
        }
        if (mejor is null) return false;
        npc.TargetNpcCharIndex = mejor.CharIndex;
        npc.Movement = GameLimits.TipoAiNpcAtacaNpc;
        return true;
    }

    private void NpcAtacaANpcObjetivo(Npc npc)
    {
        var blanco = npc.TargetNpcCharIndex != 0 ? _world.NpcByIndex(npc.TargetNpcCharIndex) : null;
        bool inmovilizada = npc.EstaInmovilizada(_tick);
        // EL BLANCO SE BUSCA EN LO QUE VE (AI_NPC.bas:557-605): la caja de visión, o la línea del frente si está
        // inmovilizada. Si no está ahí —se fue, murió o se alejó—, `If Not bNoEsta` (:625): la mascota vuelve con su
        // amo, y una criatura sin dueño recupera el movimiento y la hostilidad que traía. OJO LA CAJA: el original la
        // recorre con RANGO_VISION_Y en los DOS ejes (:593-594), así que es de 6 por 6, no la de 8 por 6 del resto.
        if (blanco is null || !blanco.IsAlive || blanco.Pos.Map != npc.Pos.Map || blanco.CharIndex == npc.CharIndex
            || !(inmovilizada ? EnLaLineaDelFrente(npc, blanco.Pos)
                              : Math.Abs(blanco.Pos.X - npc.Pos.X) <= RangoVisionY && Math.Abs(blanco.Pos.Y - npc.Pos.Y) <= RangoVisionY))
        {
            npc.TargetNpcCharIndex = 0;
            if (npc.OwnerCharIndex != 0) npc.Movement = GameLimits.TipoAiSigueAmo;
            else { npc.Movement = npc.OriginalMovement; npc.Hostile = npc.OriginallyHostile; }
            return;
        }
        int dx = blanco.Pos.X - npc.Pos.X, dy = blanco.Pos.Y - npc.Pos.Y;
        // EL ELEMENTAL DE FUEGO NO PEGA: le tira su hechizo desde donde lo vea, y si el blanco es un DRAGÓN, el dragón
        // le contesta con uno suyo (:577-583 y :598-604). Las demás pegan si lo tienen pegado (`If Distancia <= 1`).
        if (npc.Template.Index == ElementalFuego)
        {
            NpcLanzaHechizoSobreNpc(npc, blanco);
            if (blanco.IsAlive && npc.IsAlive && blanco.Template.NpcType == TipoDragon) NpcLanzaHechizoSobreNpc(blanco, npc);
        }
        else if (Math.Abs(dx) + Math.Abs(dy) <= 1) NpcGolpeaA(npc, blanco);
        // Quieta no camina (:586), y con el blanco muerto tampoco (`If .TargetNPC = 0 Then Exit Sub`).
        if (inmovilizada || !blanco.IsAlive || !npc.IsAlive) return;
        byte h = FindDirection(npc, blanco.Pos);
        if (h != 0)
        {
            var (sx, sy) = h switch { HNorte => (0, -1), HEste => (1, 0), HSur => (0, 1), _ => (-1, 0) };
            MoveNpc(npc, npc.Pos.X + sx, npc.Pos.Y + sy, h);
        }
    }

    /// <summary>
    /// UNA CRIATURA LE TIRA UN HECHIZO A OTRA (VB6 NpcLanzaUnSpellSobreNpc, AI_NPC.bas:893, y NpcLanzaSpellSobreNpc,
    /// modHechizos.bas:134-192): uno de los suyos al azar, con el MISMO intervalo que el golpe. El daño va crudo —no hay
    /// equipo que lo frene—, con el sonido, el efecto y la partícula al área de la víctima y sin palabras mágicas; si la
    /// mata, la cobra el amo de la que tiró. Inmovilizar y paralizar usan el contador largo (IntervaloParalizado contado
    /// en vueltas de la IA) y cada uno le saca el otro a la víctima, como en el original.
    /// </summary>
    private void NpcLanzaHechizoSobreNpc(Npc npc, Npc victima)
    {
        if (npc.Template.Spells is not { Count: > 0 } lista || _tick < npc.NextAttackTick) return;
        var spell = ElegirHechizo(lista);
        if (spell is null || !IntervaloPermiteAtacar(npc)) return;
        if (spell.SubeHp == 2)
        {
            int dano = spell.MaxHp >= spell.MinHp ? _rng.Next(spell.MinHp, spell.MaxHp + 1) : spell.MinHp;
            EfectoDeHechizoSobreCriatura(victima, spell);
            victima.Hp = Math.Max(0, victima.Hp - dano);
            if (victima.Hp == 0) { MuereACriatura(npc, victima); return; }
        }
        bool inmune = victima.Template.Inmunidad != 0;   // `AfectaParalisis`
        if (spell.IsImmobilize && !inmune && _tick >= victima.InmovilizadaHastaTick)
        {
            EfectoDeHechizoSobreCriatura(victima, spell);
            victima.InmovilizadaHastaTick = _tick + ParalisisDeNpcEnCriaturaTicks;
            victima.ParalyzedUntilTick = 0;
        }
        if (spell.IsParalyze && !inmune && !victima.EstaParalizada(_tick))
        {
            EfectoDeHechizoSobreCriatura(victima, spell);
            victima.ParalyzedUntilTick = _tick + ParalisisDeNpcEnCriaturaTicks;
            victima.InmovilizadaHastaTick = 0;
        }
    }

    /// <summary>El sonido, el efecto y la partícula de un hechizo sobre una criatura, a su área (modHechizos.bas:154-156).</summary>
    private void EfectoDeHechizoSobreCriatura(Npc victima, SpellInfo spell)
    {
        _world.BroadcastToObservers(victima.Pos, ServerMessages.PlayWave((short)spell.Wav, victima.Pos.X, victima.Pos.Y));
        if (spell.FxGrh > 0)
            _world.BroadcastToObservers(victima.Pos, ServerMessages.CreateFX(victima.CharIndex, (short)spell.FxGrh, (short)spell.FxLoops));
        if (spell.Particle > 0)
            _world.BroadcastToObservers(victima.Pos,
                ServerMessages.EfectoCharParticula(victima.CharIndex, (short)spell.Particle, spell.TimeParticula, false));
    }

    /// <summary>VB6 <c>CheckPets</c> (SistemaCombate.bas:630), llamado desde <c>NpcAtacaUser</c>: cuando una
    /// criatura le pega a alguien, TODAS las mascotas de ese alguien salen a pelear con ella. Ojo el orden
    /// del original —el blanco se pisa sólo si la mascota no tenía uno (<c>If TargetNPC = 0 Then</c>)— y que
    /// una mascota no se ataca a sí misma ni a otra del mismo dueño.</summary>
    private void MascotasDefiendenAlAmo(Player amo, Npc agresor)
    {
        if (!agresor.Attackable && !GuardiaQueVaPor(agresor, amo, _data, _ini)) return;   // VB6 PuedeAtacarNPC; el guardia, regla de la casa
        if (agresor.IsMerchant || agresor.IsBanker || agresor.IsReviver) return;
        foreach (var mascota in _world.Npcs)
        {
            if (mascota.OwnerCharIndex != amo.CharIndex || !mascota.IsAlive) continue;
            if (mascota.CharIndex == agresor.CharIndex || agresor.OwnerCharIndex == amo.CharIndex) continue;
            if (mascota.TargetNpcCharIndex == 0) mascota.TargetNpcCharIndex = agresor.CharIndex;
            mascota.Movement = GameLimits.TipoAiNpcAtacaNpc;
        }
    }

    /// <summary>VB6 <c>esRene</c>: el renegado, que en el port es el status criminal (ver Player.FactionStatus).</summary>
    private static bool EsRenegado(Player p) => p.FactionStatus == Player.StatusCriminal;

    /// <summary>Area-scoped NPC movement: players who still see it get a CharacterMove; players it just
    /// walked into view of get a CharacterCreate; players it left get a CharacterRemove.</summary>
    private void BroadcastNpcMove(Npc npc, WorldPos from, WorldPos dest)
    {
        byte[]? movimiento = null, aparece = null, sale = null;
        foreach (var pl in _world.QuienesVenUnoDeDos(from, dest))
        {
            if (pl.Connection is not { } conexion) continue;
            var pos = pl.Pos;
            bool was = World.InView(pos, from), now = World.InView(pos, dest);
            if (was && now) conexion.Send(movimiento ??= ServerMessages.CharacterMove(npc.CharIndex, dest.X, dest.Y));
            else if (now) conexion.Send(aparece ??= ServerMessages.CharacterCreate(npc));
            else if (was) conexion.Send(sale ??= ServerMessages.CharacterRemove(npc.CharIndex, faded: true));
        }
    }

    /// <summary>VB6 <c>Case TipoAI.SigueAmo</c> (AI_NPC.bas:736): <c>SeguirAmo</c> y DESPUÉS un paso al azar 1/12
    /// — el `Exit Sub` de SeguirAmo sale de SeguirAmo, no del NPCAI, así que el paso al azar corre igual, haya
    /// seguido al amo o no (una mascota puede moverse dos tiles en el mismo tick; es lo que hace la fuente).
    ///
    /// <c>SeguirAmo</c> (AI_NPC.bas:505) no es "caminar hasta ponerse al lado con A*": tiene **correa de 3**
    /// (`Distancia > 3`, MANHATTAN — o sea que se queda quieta mientras el amo esté cerca), exige verlo dentro
    /// de la caja **8×6**, lo filtra por muerto/invisible/oculto, y da UN paso greedy con
    /// <c>FindDirection</c>, sin pathfinding.</summary>
    /// <summary>
    /// EL FAMILIAR QUE SABE CURAR le tira una curación a su dueño cuando lo ve herido.
    ///
    /// <para>Es la habilidad que el Ely aprende al nivel 10 y la única de las trece que hoy tiene efecto — las
    /// otras se aprenden, se guardan y se muestran en el panel, y están anotadas como pendientes en
    /// <c>fase5/familiares-plan.md</c>. Se prefirió dejarlas visibles y sin efecto antes que esconder que el
    /// familiar sube de nivel.</para>
    ///
    /// <para>La habilidad número 5 ES el hechizo 5, "Curar heridas graves" (15 a 25 puntos): el enum de
    /// habilidades del módulo de referencia usa índices de hechizo. Así que se cura con el mismo camino que
    /// usa un sacerdote para curar a otro NPC, y sale con su sonido y su efecto.</para>
    ///
    /// <para>Va acá, en el barrido de las criaturas que siguen a su dueño, porque a una criatura CON DUEÑO el
    /// original no le corre la fase de ataque — que es donde vive <c>NpcLanzaUnHechizo</c>. Sin esto la
    /// habilidad no tendría ningún tick donde ocurrir.</para>
    /// </summary>
    private void FamiliarCuraAlAmo(Npc npc, Player amo)
    {
        var fam = amo.Familiar;
        if (fam.CharIndexEnElMundo != npc.CharIndex || !fam.Sabe(Familiar.HabCurar)) return;
        if (!amo.IsAlive || amo.Hp >= amo.MaxHp) return;
        if (_data.MapNoMagic(amo.Pos.Map)) return;
        // TIENE QUE VERLO. Sin esto el único límite era "el mismo mapa", y eso convertía la habilidad en lo
        // contrario de lo que quiere ser: al familiar te convenía ESCONDERLO en un rincón —donde nadie puede
        // matarlo— y seguía curándote gratis desde el otro extremo del mapa. Es la misma caja 8×6 con la que
        // el original decide si una criatura ve a alguien.
        if (Math.Abs(amo.Pos.X - npc.Pos.X) > RangoVisionX
            || Math.Abs(amo.Pos.Y - npc.Pos.Y) > RangoVisionY) return;
        // Una de cada cuatro vueltas, y la vuelta de las mascotas es una por segundo: cura de a ratos, no
        // todo el tiempo. La proporción sale de medir y no de copiar — el módulo de referencia tira 30 de 100
        // POR GOLPE, que acá no significa nada porque este barrido no es el de los golpes. Con una de veinte
        // salía una cura cada veinte segundos y no se notaba que el familiar estuviera haciendo algo.
        if (_rng.Next(4) != 0) return;
        var spell = _data.Spell(Familiar.HabCurar);
        if (spell is null) return;

        int cura = spell.MaxHp >= spell.MinHp ? _rng.Next(spell.MinHp, spell.MaxHp + 1) : spell.MinHp;
        amo.Hp = Math.Min(amo.MaxHp, amo.Hp + cura);
        EmitirFxDeHechizo(npc, amo, spell);
        var conn = amo.Connection;
        conn?.Send(ServerMessages.ConsoleMsg($"{fam.Nombre} te cura {cura} puntos de vida.", 0));
        conn?.Send(ServerMessages.UpdateHP((short)amo.Hp));
        DecirElHechizo(npc, amo, spell);
    }

    private void NpcTryFollowOwner(Npc npc)
    {
        if (npc.EstaInmovilizada(_tick)) return;   // `Case TipoAI.SigueAmo: If .flags.Inmovilizado = 1 Then Exit Sub` (:737)
        // El dueño se desconectó: OnDisconnect ya despawnea sus invocaciones/mascotas. NO la revertimos a NPC
        // salvaje (OwnerCharIndex=0): matar una invocación huérfana no debe dar recompensa — el gate en
        // AttackNpc es OwnerCharIndex==0, así que mantenerlo distinto de 0 evita la canilla de exp/oro via relog.
        _world.TryGet(npc.OwnerCharIndex, out var owner);   // O(1) por índice, no barrido lineal
        if (owner is not null && owner.Pos.Map == npc.Pos.Map)
        {
            int dx = owner.Pos.X - npc.Pos.X, dy = owner.Pos.Y - npc.Pos.Y;
            if (Math.Abs(dx) <= RangoVisionX && Math.Abs(dy) <= RangoVisionY
                && owner.IsAlive && !owner.Invisible && !owner.Oculto
                && Math.Abs(dx) + Math.Abs(dy) > 3)          // la correa: Distancia (Manhattan) > 3
            {
                byte h = FindDirection(npc, owner.Pos);
                if (h != 0)
                {
                    var (sx, sy) = h switch { HNorte => (0, -1), HEste => (1, 0), HSur => (0, 1), _ => (-1, 0) };
                    MoveNpc(npc, npc.Pos.X + sx, npc.Pos.Y + sy, h);
                }
            }
        }
        if (_rng.Next(1, 13) == 3) StepRandom(npc);   // el paso al azar del Case SigueAmo, corra o no SeguirAmo
    }

    /// <summary>
    /// REAPARECER (VB6 ReSpawnNpc → CrearNPC, MODULO_NPCs.bas:886 y :436). La que trae `PosOrig=1` en su ficha vuelve a su
    /// baldosa; el resto busca una posición legal al azar del mapa (<see cref="PosicionDeReaparicion"/>). Si no encuentra
    /// ninguna no reaparece más: el original la quita y lo anota en el log.
    ///
    /// <para>Acá reaparecían TODAS en su baldosa, hubiera alguien parado ahí o no. Medido en `verdad1`: el servidor tenía a un
    /// Escorpión y a un jugador en la misma baldosa de la cuna, y a una criatura parada en tu baldosa no se le puede pegar,
    /// porque el golpe va a la baldosa de enfrente.</para>
    /// </summary>
    private void Reaparecer(Spawn s)
    {
        if (s.PosOrig) { SpawnNow(s); return; }
        if (PosicionDeReaparicion(s) is { } donde) { SpawnNow(s, donde); return; }
        Console.WriteLine($"[npc] {MaxSpawnAttemps} iteraciones en CrearNpc Mapa:{s.Pos.Map} NroNpc:{s.Template.Index}");
    }

    /// <summary>
    /// El sorteo de <c>CrearNPC</c> para la que no tiene posición fija: hasta <see cref="MaxSpawnAttemps"/> baldosas al azar dentro
    /// de los bordes, cada una llevada a la legal más cercana (primero con el terreno de la criatura y, si no hay, pudiendo pisar
    /// tierra), y se acepta la que la criatura puede pisar, sin nadie en el área y con un trigger que lo permite. Agotados los
    /// sorteos vale la última legal que se encontró, sin mirar el área; si no hubo ninguna, la legal más cercana al centro.
    /// </summary>
    private WorldPos? PosicionDeReaparicion(Spawn s)
    {
        short mapa = s.Pos.Map;
        bool puedeAgua = s.Template.AguaValida, puedeTierra = !s.Template.TierraInvalida;
        WorldPos? alternativa = null;
        for (int iteraciones = 1; ; iteraciones++)
        {
            var sorteo = new WorldPos(mapa, (byte)_rng.Next(GameLimits.MinXBorder, GameLimits.MaxXBorder + 1),
                                            (byte)_rng.Next(GameLimits.MinYBorder, GameLimits.MaxYBorder + 1));
            var nueva = ClosestLegalPos(sorteo, puedeAgua, puedeTierra) ?? ClosestLegalPos(sorteo, puedeAgua);
            if (nueva is { } candidata)
            {
                alternativa = candidata;
                if (LegalPosNpc(candidata, puedeAgua) && !HayPCarea(candidata) && TestSpawnTrigger(candidata, puedeAgua))
                    return candidata;
            }
            if (iteraciones > MaxSpawnAttemps)
                return alternativa ?? ClosestLegalPos(new WorldPos(mapa, 50, 50));
        }
    }

    /// <summary>VB6 ClosestLegalPos (GameLogic.bas:243): la baldosa legal más cercana, en cuadrados de radio 0 a 12 recorridos
    /// fila por fila; null si no hay ninguna.</summary>
    private WorldPos? ClosestLegalPos(WorldPos pos, bool puedeAgua = false, bool puedeTierra = true)
    {
        for (int anillo = 0; anillo <= 12; anillo++)
            for (int y = pos.Y - anillo; y <= pos.Y + anillo; y++)
                for (int x = pos.X - anillo; x <= pos.X + anillo; x++)
                    if (LegalPos(pos.Map, x, y, puedeAgua, puedeTierra)) return new WorldPos(pos.Map, (byte)x, (byte)y);
        return null;
    }

    /// <summary>VB6 LegalPos (GameLogic.bas:458): dentro de los bordes, sin bloqueo, con el agua según pueda la criatura y sin
    /// nadie parado (criatura, o usuario vivo o muerto). El jugador se mira último porque es el único recorrido.</summary>
    private bool LegalPos(short mapa, int x, int y, bool puedeAgua = false, bool puedeTierra = true)
    {
        if (x < GameLimits.MinXBorder || x > GameLimits.MaxXBorder || y < GameLimits.MinYBorder || y > GameLimits.MaxYBorder) return false;
        if (_data.IsBlockedTile(mapa, x, y)) return false;
        bool agua = _data.IsWater(mapa, x, y);
        if (!(puedeAgua && puedeTierra) && !(puedeTierra && !agua) && !(puedeAgua && agua)) return false;
        var pos = new WorldPos(mapa, (byte)x, (byte)y);
        return _world.NpcAt(pos) is null && _world.PlayerAt(pos) is null;
    }

    /// <summary>VB6 LegalPosNPC (GameLogic.bas:608): como <see cref="LegalPos"/>, pero no la tapan un usuario muerto ni un GM
    /// invisible, no pisa una posición inválida para criaturas y, sin <c>AguaValida</c>, no entra al agua.</summary>
    private bool LegalPosNpc(WorldPos pos, bool aguaValida)
    {
        if (pos.X < GameLimits.MinXBorder || pos.X > GameLimits.MaxXBorder || pos.Y < GameLimits.MinYBorder || pos.Y > GameLimits.MaxYBorder) return false;
        if (_data.IsBlockedTile(pos.Map, pos.X, pos.Y)) return false;
        if (_data.IsNpcInvalidTile(pos.Map, pos.X, pos.Y)) return false;
        if (!aguaValida && _data.IsWater(pos.Map, pos.X, pos.Y)) return false;
        return _world.NpcAt(pos) is null && _world.PlayerAt(pos) is not { IsAlive: true, Invisible: false };
    }

    /// <summary>VB6 HayPCarea (TCP.bas:737): algún usuario, vivo o muerto, a <c>MinXBorder - 1</c> baldosas o menos en X y a
    /// <c>MinYBorder - 1</c> o menos en Y.</summary>
    private bool HayPCarea(WorldPos pos)
    {
        foreach (var p in _world.JugadoresEnLaCaja(pos, GameLimits.MinXBorder - 1, GameLimits.MinYBorder - 1))
            if (p.Pos.Map == pos.Map && Math.Abs(p.Pos.X - pos.X) <= GameLimits.MinXBorder - 1
                && Math.Abs(p.Pos.Y - pos.Y) <= GameLimits.MinYBorder - 1) return true;
        return false;
    }

    /// <summary>VB6 TestSpawnTrigger (MODULO_NPCs.bas:420): legal, y sin los triggers 1, 2 ni 3.</summary>
    private bool TestSpawnTrigger(WorldPos pos, bool puedeAgua) =>
        LegalPos(pos.Map, pos.X, pos.Y, puedeAgua) && _data.TileTrigger(pos.Map, pos.X, pos.Y) is not (1 or 2 or 3);

    private const int MaxSpawnAttemps = 60;   // Declares.bas:65 MAXSPAWNATTEMPS

    /// <summary>¿Este NPC puede pisar este tile? VB6 MoveNPCChar/LegalPosNPC: dentro del mapa, sin bloqueo del .csm
    /// (no se atraviesan paredes), y respetando el terreno de la criatura — un NPC terrestre (AguaValida=0) no entra
    /// al agua, y uno acuático puro (TierraInvalida=1) no pisa tierra.</summary>
    private bool NpcTileWalkable(Npc npc, int x, int y)
    {
        var map = npc.Pos.Map;
        if (x < 1 || x > 100 || y < 1 || y > 100 || _data.IsBlockedTile(map, x, y)) return false;
        // VB6 LegalPosNPC (GameLogic.bas:642): `(.Trigger <> eTrigger.POSINVALIDA Or IsPet)` — los NPCs no pisan
        // un POSINVALIDA, PERO las mascotas SÍ (si no, se le quedarían atrás al amo al cruzar uno).
        if (npc.OwnerCharIndex == 0 && _data.IsNpcInvalidTile(map, x, y)) return false;
        bool water = _data.IsWater(map, x, y);
        if (water && !npc.Template.AguaValida) return false;   // terrestre no entra al agua
        if (!water && npc.Template.TierraInvalida) return false; // acuático puro no pisa tierra
        return true;
    }

    /// <summary>El ejército en el que enlista un NPC de facciones (VB6 <c>eNPCType.facciones</c> = 5, por su <c>Status</c>), o 0 si no
    /// es un enlistador. Lo usan el servidor al poblar y los bots para buscar al suyo.</summary>
    public static byte EjercitoDelEnlistador(int npcType, int status) => npcType != 5 ? (byte)0 : status switch
    { 1 => Player.StatusArmada, 2 => Player.StatusMilicia, 4 => Player.StatusCaos, _ => (byte)0 };

    private short SpawnNow(Spawn s, WorldPos? donde = null, long venceEnTick = 0, bool reaparece = true)
    {
        var npc = new Npc
        {
            CharIndex = _world.AllocateCharIndex(),
            Template = s.Template,
            Hp = s.Template.MaxHp,
            Pos = donde ?? s.Pos,
            ExpireAtTick = venceEnTick,     // 0 = no vence (las del mapa); el jefe errante sí
            StartPos = s.Pos,                // VB6 StartPos: de acá sale si el click le muestra su diálogo. La
                                             // guarda sólo la carga del mapa (FileIO.bas:1362): CrearNPC no la mueve
            Hostile = s.Hostile,
            OriginallyHostile = s.Hostile,   // VB6 MODULO_NPCs.bas:994: `.flags.OldHostil = .Hostile` al cargarlo
            Movement = s.Movement,           // VB6 TipoAI: 0 = va al usuario cercano, 1 = estatico, 3 = deambula
            OriginalMovement = s.Movement,   // VB6 flags.OldMovement: a esto vuelve RestoreOldMovement
        };
        // ROL desde la data (VB6 eNPCType / Comercia): los NPCs poblados desde MapSpawns eran inertes — el
        // Sacerdote no revivía, el Banquero no atendía y los mercaderes no vendían. Ahora cada uno cumple su
        // función según su ficha del NPCs.dat. (Los NPCs de test de Program.cs siguen fijando sus flags a mano.)
        if (s.Template.NpcType == 1) npc.IsReviver = true;                       // eNPCType.Revividor
        if (s.Template.NpcType == 11) npc.IsVeterinaria = true;                  // eNPCType.Veterinarias
        if (s.Template.NpcType == 4) npc.IsBanker = true;                        // eNPCType.Banquero
        if (s.Template.NpcType == 16) npc.IsSubastador = true;                   // eNPCType.Subastadores (ver PacketDispatcher.Subastas)
        if (s.Template.NpcType == 7) npc.IsTransportador = true;                 // eNPCType.transportadores (el pirata del pasaje)
        // LOS ENLISTADORES Y LOS CONVERTIDORES, de su ficha: el original los rutea por NPCtype y `flags.Status`
        // (Acciones.bas:214-268). Sólo los ponía el fixture, así que en el mundo nadie podía enlistarse ni convertirse.
        if (s.Template.NpcType == 5) npc.FactionEnlist = EjercitoDelEnlistador(s.Template.NpcType, s.Template.Status);
        if (s.Template.NpcType == 18)                                             // eNPCType.Convertidores
            npc.FactionConvert = s.Template.Status switch
            { 1 => Player.StatusCiudadano, 2 => Player.StatusRepublicano, _ => (byte)0 };
        // eNPCType.Entrenador: sus criaturas salen de la ficha (NroCriaturas + CN1..CNn). `IsTrainer` se
        // deriva de que la lista NO sea nula, asi que con esto el entrenador del mundo por fin lista algo.
        if (s.Template.TrainerCreatures is { Count: > 0 } criaturas)
            npc.TrainerCreatures = criaturas.ToList();
        // Los NPCs de servicio/guardias (Attackable=0 en el NPCs.dat) no se pueden atacar (VB6 NpcAtacable).
        // Los NPCs de test de Program.cs quieren ser atacables → sólo los poblados por data respetan el flag.
        npc.Attackable = s.Template.Attackable;
        if (s.Template.LineasDelDat is not null)                                  // Comercia=1 → mercader con su stock
        {
            npc.InvReSpawn = s.Template.InvReSpawn;
            InventarioDelMercader.Cargar(npc,
                InventarioDelMercader.LineasDe(s.Template, _world.LlavesVendidas.GetValueOrDefault(s.Template.Index)),
                s.Template.NroItems);
        }
        _world.AddNpc(npc);
        if (reaparece) _spawnsVivos.Add(npc.CharIndex, s);
        s.CharIndex = npc.CharIndex;
        _world.BroadcastToObservers(npc.Pos, ServerMessages.CharacterCreate(npc)); // only players who can see the tile
        return npc.CharIndex;
    }

    private void NpcTryAttack(Npc npc)
    {
        // Salvo que la regla de la casa los haga pelear (ver GuardiaSeMueve).
        if (EsGuardiaQuePelea(npc)) { GuardiaGolpeaAdyacente(npc); return; }
        // VB6 NPCAI (AI_NPC.bas:700) sale ANTES de pelear para GuardiasCity/facciones/Convertidores: no corren
        // IA, así que ni siquiera devuelven el golpe — ni se les restaura nada.
        if (npc.SinIa) return;
        // `If .MaestroUser = 0` (AI_NPC.bas:702): a una criatura CON DUEÑO el original no le corre la fase de
        // ataque, y por lo tanto tampoco el RestoreOldMovement del final. Su golpe sale de SeguirAgresor.
        if (npc.OwnerCharIndex != 0) return;
        // Mercaderes y banqueros no pelean (atajo del port). PERO tienen que llegar igual al reset de abajo: el
        // original no los excluye de NPCAI, así que un /SEGUIR sobre el herrero se le revierte en el tick
        // siguiente como a cualquier otro. Con el `return` acá arriba se quedaba en NPCDEFENSA para siempre y se
        // iba caminando de la ciudad detrás del GM, sin volver nunca a su puesto.
        if (!npc.IsMerchant && !npc.IsBanker && NpcGolpeaAdyacente(npc)) return;
        RestoreOldMovement(npc);
    }

    /// <summary>Busca un jugador adyacente al que pegarle y le pega. Devuelve si enganchó a alguien — el
    /// <c>Exit Sub</c> de las dos ramas de ataque del original, que es lo que evita que además se le corra el
    /// RestoreOldMovement.</summary>
    private bool NpcGolpeaAdyacente(Npc npc)
    {
        // Corte barato antes de los cuatro PlayerAt: si este tile no está pegado a NINGÚN jugador, no hay a
        // quién pegarle y el método iba a devolver false igual. El conjunto se arma una vez por barrido
        // (4 tiles por jugador) y ahorra 4 barridos de la lista de jugadores por cada uno de los 5404 NPCs.
        // Es un SUPERCONJUNTO a propósito —se arma sin mirar vivo/invisible/oculto/perseguible— así que sólo
        // puede decir "seguro que no": los filtros de verdad siguen abajo, intactos.
        //
        // LA MASCOTA DE AL LADO TAMBIÉN CUENTA para la hostil (la rama `ElseIf NPCI > 0` de abajo). Con el corte
        // armado sólo con jugadores, esa rama corría únicamente si además había un jugador pegado a la criatura: la
        // hostil pasaba al lado de una mascota sola sin tocarla.
        if (!_tilesJuntoAJugador.Contains(npc.Pos) && !(npc.Hostile && _tilesJuntoAMascota.Contains(npc.Pos))) return false;
        // Look at the four adjacent tiles for a player to hit.
        Span<(int dx, int dy, byte heading)> dirs = stackalloc (int, int, byte)[]
            { (0, -1, HNorte), (1, 0, HEste), (0, 1, HSur), (-1, 0, HOeste) };
        // INMOVILIZADA, LA PACÍFICA SÓLO PEGA AL FRENTE (HostilBuenoAI, AI_NPC.bas:219: `If .flags.Inmovilizado = 0 Or
        // .Char.heading = headingloop`). La hostil pega a los cuatro lados igual: en HostilMalvadoAI ese mismo chequeo
        // está COMENTADO (:151 y el `'End If 'inmo`), y así corre.
        bool soloAlFrente = !npc.Hostile && npc.EstaInmovilizada(_tick);
        foreach (var (dx, dy, heading) in dirs)
        {
            if (soloAlFrente && heading != npc.Heading) continue;
            int x = npc.Pos.X + dx, y = npc.Pos.Y + dy;
            if (x is < 0 or > 255 || y is < 0 or > 255) continue;
            var player = _world.PlayerAt(new WorldPos(npc.Pos.Map, (byte)x, (byte)y));
            if (player is null)
            {
                // `ElseIf NPCI > 0` (AI_NPC.bas:189): sin jugador en el tile, la criatura le pega a la MASCOTA
                // que tenga al lado. Sólo a las que tienen dueño y no estén paralizadas —la inmovilizada sí se
                // come el golpe— y las salvajes no se pelean entre sí. Sin esto una invocación era invulnerable al
                // mundo entero. Y es sólo de la HOSTIL: HostilBuenoAI no tiene esta rama, así que una pacífica
                // no se le tira encima a la mascota que tenga al lado.
                var otro = _world.NpcAt(new WorldPos(npc.Pos.Map, (byte)x, (byte)y));
                if (npc.Hostile && otro is not null && otro.IsAlive && otro.OwnerCharIndex != 0
                    && otro.CharIndex != npc.CharIndex && !otro.EstaParalizada(_tick))
                {
                    GirarHacia(npc, heading);   // gira ANTES de ir contra la mascota (AI_NPC.bas:191)
                    NpcGolpeaA(npc, otro);
                    return true;
                }
                continue;
            }
            if (!player.IsAlive || player.Invisible || player.Oculto) continue;   // VB6 NpcAtacaUser: no pega al oculto/invisible
            if (player.AsustaAUnaCriaturaDeNivel(npc.Template.Nivel)) continue;   // se transformó en algo que le da miedo a ESTA criatura
            if (player.CharIndex == npc.OwnerCharIndex) continue; // summons never attack their summoner
            // Las TRES ramas de la IA exigen `flags.AdminPerseguible` (AI_NPC.bas:88/160/229), que el original
            // sólo prende para el usuario común: a un GM ninguna criatura le pega ni lo persigue. Y en esa misma
            // línea, `Not UserProtected`: la gracia de entrada (ver EnGraciaDeEntrada).
            if (!Perseguible(player)) continue;
            if (EnGraciaDeEntrada(player)) continue;
            // VB6 NPCAI (AI_NPC.bas:705) se bifurca por Hostile: Hostile<>0 -> HostilMalvadoAI, que pega a
            // CUALQUIER usuario adyacente; Hostile=0 -> HostilBuenoAI (AI_NPC.bas:451), que sólo pega si el
            // usuario adyacente es `flags.AttackedBy`, o sea su agresor. Sin este gate todo NPC que no fuera
            // mercader/banquero (aldeanos, sacerdotes, entrenadores) le pegaba sin provocación al que se le
            // parara al lado.
            if (!npc.Hostile && !string.Equals(player.Name, npc.AttackedBy, StringComparison.OrdinalIgnoreCase))
                continue;

            // Los NPCs que saben MAGIA la tiran en vez de pegar (VB6 AI_NPC.bas:169/295 → NpcLanzaUnSpell,
            // que elige uno al azar de su lista). Son 70 de los 291 del install: sin esto, los Magos, los
            // Nigromantes y las Banshees peleaban sólo a melee.
            //
            // Y GIRA HACIA EL BLANCO (ChangeNPCChar). La hostil que sabe magia gira ANTES de castear, pueda o no (:179);
            // la pacífica castea sin girar (:229). Después, las dos giran si el golpe se llegó a intentar (`If
            // NpcAtacaUser(...) Then ChangeNPCChar`, :184 y :235).
            if (npc.Template.Spells is { Count: > 0 })
            {
                if (npc.Hostile) GirarHacia(npc, heading);
                if (NpcLanzaUnHechizo(npc, player)) return true;
            }
            if (NpcGolpeaA(npc, player)) GirarHacia(npc, heading);
            return true; // one attack per tick
        }
        return false;
    }


    /// <summary>
    /// El NPC tira uno de sus hechizos, elegido al azar (VB6 <c>NpcLanzaUnSpell</c>, AI_NPC.bas:878:
    /// <c>RandomNumber(1, LanzaSpells)</c>) y aplicado por <c>NpcLanzaSpellSobreUser</c> (modHechizos.bas:7).
    ///
    /// Gates del original, en orden: no le tira a un invisible ni a un oculto, y no tira nada en un mapa con
    /// magia deshabilitada. Devuelve true si lanzó — el caller no pega ese tick.
    /// </summary>
    /// <param name="entre">De qué hechizos elegir. Sin esto, los de su ficha; el guardia pasa sólo los que le
    /// hacen algo al blanco (ver <see cref="HechizosParaElGuardia"/>).</param>
    private bool NpcLanzaUnHechizo(Npc npc, Player player, IReadOnlyList<int>? entre = null)
    {
        if (player.Invisible || player.Oculto) return false;
        // A UN MUERTO NO SE LE TIRA NADA: la criatura que te tenía marcado te sigue el cadáver (el bloque del dueño no mira si
        // está vivo) y le tiraba hechizos; uno de daño lo volvía a matar, y con el Pendiente del Sacrificio puesto la segunda
        // muerte le tiraba el inventario (auditoría del 12/10). Las demás ramas que le tiran a un jugador ya lo miraban.
        if (!player.IsAlive) return false;
        // EL MISMO CONTADOR QUE EL GOLPE (VB6 modHechizos.bas:100: `If Not IntervaloPermiteAtacarNpc(...)
        // Then Exit Sub`). Se consume acá y no en el caller, igual que en el original, así que una criatura
        // maga castea O pega en una vuelta, nunca las dos cosas.
        if (_tick < npc.NextAttackTick) return false;
        var spell = ElegirHechizo(entre ?? npc.Template.Spells!);
        if (spell is null || !IntervaloPermiteAtacar(npc)) return false;
        // EL MAPA SIN MAGIA VA DESPUÉS DEL CONTADOR (:106): el hechizo no sale pero el turno se gastó, así que la
        // criatura maga tampoco pega. Donde un GM apagó la magia, la que castea queda inofensiva.
        if (_data.MapNoMagic(player.Pos.Map)) return true;

        var conn = player.Connection;
        if (spell.SubeHp == 1)          // hechizo que CURA (los sacerdotes se curan entre ellos)
        {
            int cura = spell.MaxHp >= spell.MinHp ? _rng.Next(spell.MinHp, spell.MaxHp + 1) : spell.MinHp;
            player.Hp = Math.Min(player.MaxHp, player.Hp + cura);
            EmitirFxDeHechizo(npc, player, spell);
            conn?.Send(ServerMessages.LocaleMsg(34, $"${npc.Template.Index}%{cura}"));
            conn?.Send(ServerMessages.UpdateHP((short)player.Hp));
            DecirElHechizo(npc, player, spell);   // el nombre, al final (:130)
            return true;
        }
        // HECHIZOS DE ESTADO (VB6 :208, `ElseIf Paraliza = 1 Or Inmoviliza = 1`). Acá había un
        // `if (spell.SubeHp != 2) return false` con el comentario "los de estado los cubre la rama de abajo del
        // original" — pero esa rama no estaba portada, así que el NPC devolvía false y el caller le pegaba a
        // melee. Quedaban SIN su mecánica: el Dark Ruthnar (602), el Chamán Ártico (603), el Elemental de
        // tierra (94/129), el Paladín (75/85/114) y el Asesino (78/87/136) —cuyo ÚNICO hechizo es paralizar—,
        // más la Medusa, el Gran Dragón Verde, el Rey Dragón y el Clérigo, que lo tiran la mitad de las veces.
        if (spell.IsParalyze || spell.IsImmobilize)
        {
            // El original sólo actúa si NO estaba ya paralizado (`If .flags.Paralizado = 0`): no refresca el
            // contador, así que la parálisis no se puede encadenar indefinidamente. Al que sólo está inmovilizado
            // sí lo paraliza, y le deja la inmovilización puesta.
            if (player.IsParalyzed(_tick) && !player.EstaSoloInmovilizado(_tick)) return false;
            player.MarcaInmovilizado = spell.IsImmobilize || player.EstaSoloInmovilizado(_tick);
            player.MarcaParalizado = true;                          // la de una criatura paraliza siempre (:220)
            player.ParalyzedUntilTick = _tick + ParalisisDeNpcTicks;
            player.ParalyzedByCharIndex = 0;                       // lo paralizó una criatura, no un jugador
            EmitirFxDeHechizo(npc, player, spell);                 // sin el nombre: esta rama no lo dice (:212-226)
            if (!player.ClientParalyzed) { player.ClientParalyzed = true; conn?.Send(ServerMessages.ParalizeOK()); }
            return true;
        }
        // `Estupidez` (:232, WriteDumb) no se porta: el port no modela ese estado, igual que en la magia del
        // jugador. Ningún NPC del install trae un hechizo con esa bandera.
        if (spell.SubeHp != 2) return false;

        // Daño: el modelo de aoweb (`applyNpcSpellDamageToUser`), que es una cuenta MÁS CORTA que la del PvP — una
        // criatura no tiene nivel ni equipo con que perforar, así que sólo frena lo que el blanco lleva puesto y lo
        // que le da su clase. El piso en 0 lo pone acá el que llama, que es lo que hace aoweb.
        int dano = spell.MaxHp >= spell.MinHp ? _rng.Next(spell.MinHp, spell.MaxHp + 1) : spell.MinHp;
        dano = Math.Max(0, MagiaWeb.DanoDeNpcAJugador(dano, Equipment.MagicResistance(player, _data),
                                                      MagiaWeb.ModResistenciaDeLaClase(player.Class), 0));
        EmitirFxDeHechizo(npc, player, spell);
        player.Hp = Math.Max(0, player.Hp - dano);
        conn?.Send(ServerMessages.LocaleMsg(34, $"${npc.Template.Index}%{dano}"));
        conn?.Send(ServerMessages.UpdateHP((short)player.Hp));
        // AGUANTAR EL HECHIZO ENTRENA LA RESISTENCIA MÁGICA (VB6 modHechizos.bas:186, entre el UpdateHP y el
        // cartel del hechizo). El camino de jugador contra jugador ya lo tenía (:366) y éste no, así que la
        // skill sólo subía en PvP: contra las 70 criaturas que tiran magia quedaba clavada. Lo reportó el
        // tester. Va antes de la muerte, como allá; y el tope por nivel lo pone SubirSkill.
        SubirSkillPorUso?.Invoke(player, GameLimits.SkillResistencia);
        DecirElHechizo(npc, player, spell);   // el nombre, después de la skill y antes de la muerte (:188)
        if (player.Hp < 1) PacketDispatcher.KillPlayer(_world, _data, player, $"lo mato con un hechizo {npc.Name} (npc {npc.Template.Index})");
        return true;
    }

    /// <summary>El nombre del hechizo sobre la cabeza de la criatura (ChatOverHeadLocale, modo 1), al área del que lo
    /// recibe (`SendData(ToPCArea, UserIndex, ...)`). Va DESPUÉS del UpdateHP en la cura y el daño, y la parálisis no lo
    /// manda (modHechizos.bas:130, :188).</summary>
    private void DecirElHechizo(Npc npc, Player player, SpellInfo spell) =>
        _world.BroadcastToObservers(player.Pos, ServerMessages.ChatOverHeadLocale(npc.CharIndex, spell.Index, 1));

    /// <summary>Sonido + FX + partícula del hechizo de un NPC, al área (modHechizos.bas:116-120).</summary>
    private void EmitirFxDeHechizo(Npc npc, Player player, SpellInfo spell)
    {
        if (spell.Wav > 0)
            _world.BroadcastToObservers(player.Pos, ServerMessages.PlayWave((short)spell.Wav, player.Pos.X, player.Pos.Y));
        if (spell.FxGrh > 0)
            _world.BroadcastToObservers(player.Pos, ServerMessages.CreateFX(player.CharIndex, (short)spell.FxGrh, (short)spell.FxLoops));
        // LA PARTÍCULA (`If Hechizos(Spell).Particle <> 0`, modHechizos.bas:120/178/216 — está en las TRES
        // ramas). Faltaba, y no es un detalle cosmético menor: 32 NPCs tiran hechizos que son SÓLO partícula,
        // sin FXgrh — Apocalipsis (25, 7 NPCs), Descarga Flamígera (69), Semillas de fuego (76), Lamento de
        // las almas (84), Descarga eléctrica (93), Ráfaga ígnea (94) y los trece elementales/fantasmas. Un
        // Nigromante te bajaba 75 de vida y en pantalla no pasaba absolutamente nada.
        if (spell.Particle > 0)
            _world.BroadcastToObservers(player.Pos,
                ServerMessages.EfectoCharParticula(player.CharIndex, (short)spell.Particle, spell.TimeParticula, false));
    }

    /// <summary>El golpe en sí (VB6 <c>NpcAtacaUser</c>): tirada de impacto contra el poder de evasión del
    /// jugador, daño absorbido por el equipo, y la muerte si le llega a 0. Separado del barrido porque hay DOS
    /// caminos que pegan — la fase de ataque y <c>SeguirAgresor</c> (el único por el que golpea una mascota).</summary>
    /// <summary>
    /// UNA CRIATURA LE PEGA A OTRA (VB6 <c>NpcAtacaNpc</c>, llamado desde <c>AI_NPC.bas:192</c>). Es la rama
    /// <c>ElseIf NPCI &gt; 0</c> del barrido de adyacentes: sólo entra cuando en ese tile NO hay un jugador.
    ///
    /// <para>Dos condiciones del original, y las dos importan: la víctima tiene que tener <b>dueño</b>
    /// (<c>MaestroUser &gt; 0</c>, o sea una mascota o invocación — las criaturas salvajes no se pelean entre
    /// sí) y <b>no estar paralizada</b>. Sin esta rama una invocación era invulnerable a todo el mundo: un
    /// blanco perfecto para tanquear gratis.</para>
    ///
    /// <para>La víctima no lleva equipo, así que no hay absorción por armadura: el daño es el crudo del
    /// atacante contra la defensa de la plantilla de la víctima, con piso 1 como en el camino del jugador.</para>
    /// </summary>
    /// <summary>Le saca el arma a la víctima. Lo resuelve el DESPACHADOR y no acá: desequipar toca el
    /// inventario, las animaciones y tres paquetes, y todo eso ya está escrito allá para el desarme del
    /// jugador. Se cablea igual que <see cref="SubirSkillPorUso"/>.</summary>
    public System.Action<Player>? DesarmarPorFamiliar;

    /// <summary>El familiar de alguien, si esta criatura lo es. Devuelve null para cualquier otra — incluidas
    /// las mascotas domadas y las invocaciones, que tienen dueño pero no habilidades.</summary>
    private Familiar? FamiliarDe(Npc npc)
    {
        if (npc.OwnerCharIndex == 0) return null;
        _world.TryGet(npc.OwnerCharIndex, out var amo);
        var fam = amo?.Familiar;
        return fam is not null && fam.CharIndexEnElMundo == npc.CharIndex ? fam : null;
    }

    /// <summary>Cada cuánto sale una habilidad de golpe. El módulo de referencia no da un número para éstas;
    /// se usa el que el original usa para el veneno de una criatura (<c>RandomNumber(1,100) &lt; 30</c>,
    /// MODULO_NPCs.bas:793), que es la mecánica más parecida que hay en la fuente.</summary>
    private const int ProbHabilidadDeGolpe = 30;

    /// <summary>
    /// LAS HABILIDADES DE GOLPE del familiar, sobre un JUGADOR. Son las cinco que aprenden el Ent, el Oso, el
    /// Tigre y el Lobo, y se aplican después de que el golpe entró.
    ///
    /// <para>OJO con los números: en el enum de referencia las habilidades MÁGICAS son índices de hechizo
    /// —la 5 es "Curar heridas graves"— pero las de golpe NO lo son. La 11 sería "Resucitar" y la 10
    /// "Remover parálisis": tratarlas como hechizos haría que el Ent reviviera a su víctima. Son banderas.</para>
    /// </summary>
    private void FamiliarGolpeoA(Npc npc, Player victima)
    {
        var fam = FamiliarDe(npc);
        if (fam is null || !victima.IsAlive) return;

        if (fam.Sabe(Familiar.HabGolpeEnvenena) && !victima.IsPoisoned(_tick) && _rng.Next(1, 101) < ProbHabilidadDeGolpe)
        {
            victima.Envenenar();   // el veneno del original no caduca solo: se cura
            victima.Connection?.Send(ServerMessages.LocaleMsg(182));
        }
        if (fam.Sabe(Familiar.HabGolpeParaliza) && !victima.IsParalyzed(_tick) && _rng.Next(1, 101) < ProbHabilidadDeGolpe)
        {
            victima.ParalyzedUntilTick = _tick + ParalisisDeNpcTicks;
            victima.ParalyzedByCharIndex = 0;
            if (!victima.ClientParalyzed) { victima.ClientParalyzed = true; victima.Connection?.Send(ServerMessages.ParalizeOK()); }
        }
        if (fam.Sabe(Familiar.HabGolpeCiega) && !victima.IsBlinded(_tick) && _rng.Next(1, 101) < ProbHabilidadDeGolpe)
        {
            victima.BlindedUntilTick = _tick + CegueraDeFamiliarTicks;
            victima.Connection?.Send(ServerMessages.Blind());
        }
        if (fam.Sabe(Familiar.HabGolpeDesarma) && _rng.Next(1, 101) < ProbHabilidadDeGolpe)
            DesarmarPorFamiliar?.Invoke(victima);
        // El `AttrBonus[Agilidad] >= 0` es la guarda de "todavía no está entorpecido", igual que las tres
        // hermanas de arriba miran su propio estado. Sin ella cada mordisco apilaba otro -6 y la agilidad se
        // hundía sin piso — un familiar de nivel 30 dejaba a su víctima en cero.
        if (fam.Sabe(Familiar.HabGolpeEntorpece) && victima.AttrBonus[GameLimits.AttrAgilidad] >= 0
            && _rng.Next(1, 101) < ProbHabilidadDeGolpe)
        {
            // "Entorpecer" en el original es bajarle la AGILIDAD, que es lo que hace el hechizo Torpeza. Se
            // reusa el mismo mecanismo de bonos temporales que usan los hechizos de atributo, en vez de
            // inventar un estado nuevo: así caduca solo por el mismo camino que todo lo demás.
            victima.ApplyAttrBonus(GameLimits.AttrAgilidad, -EntorpecerPuntos, _tick, EntorpecerTicks);
            victima.Connection?.Send(ServerMessages.UpdateDexterity(victima.Agility));
        }
    }

    /// <summary>Las mismas habilidades, sobre otra CRIATURA. De las cinco, la única que una criatura puede
    /// sufrir en este motor es la parálisis: no tiene inventario que desarmar, ni agilidad, ni ceguera, ni
    /// veneno. Las otras cuatro no se fingen.</summary>
    private void FamiliarGolpeoA(Npc npc, Npc victima)
    {
        var fam = FamiliarDe(npc);
        if (fam is null || !victima.IsAlive) return;
        if (fam.Sabe(Familiar.HabGolpeParaliza) && _tick >= victima.ParalyzedUntilTick
            && _rng.Next(1, 101) < ProbHabilidadDeGolpe)
            victima.ParalyzedUntilTick = _tick + ParalisisDeNpcEnCriaturaTicks;
    }

    /// <summary>Cuánto dura la ceguera que tira un familiar: lo mismo que la del hechizo de ceguera del
    /// jugador (<c>IntervaloParalizado / 3</c>, modHechizos.bas:1309).</summary>
    private const long CegueraDeFamiliarTicks = 166;
    /// <summary>Y el entorpecimiento: seis puntos de agilidad por unos veinte segundos.</summary>
    private const int EntorpecerPuntos = 6;
    private const long EntorpecerTicks = 500;

    private void NpcGolpeaA(Npc npc, Npc victima)
    {
        if (npc.Template.Spells is { Count: > 0 } && FamiliarDe(npc) is not null
            && _rng.Next(1, 101) < ProbHabilidadDeGolpe && FamiliarLanzaSobreCriatura(npc, victima)) return;
        // El intervalo de 3 s también entre criaturas (VB6 `NpcAtacaNpc`, SistemaCombate.bas:831): es el
        // MISMO `Contadores.Ataque`, así que pegarle a otra criatura le consume el turno igual.
        if (!IntervaloPermiteAtacar(npc)) return;
        // Criatura contra criatura: el rugido del atacante ANTES de la tirada (VB6 SistemaCombate.bas:843) y el
        // quejido de la víctima sólo si el golpe entra (:849).
        SonidoDeCriatura(_world, npc, npc.Template.Snd1);
        if (_rng.Next(1, 101) > Combat.HitChance(npc.Template.PoderAtaque, victima.Template.PoderEvasion))
            return;   // falló
        SonidoDeCriatura(_world, victima, victima.Template.Snd2);
        int rawDmg = npc.Template.MaxHit >= npc.Template.MinHit
            ? _rng.Next(npc.Template.MinHit, npc.Template.MaxHit + 1)
            : npc.Template.MinHit;
        int dmg = Math.Max(1, rawDmg - victima.Template.Def);
        victima.Hp = Math.Max(0, victima.Hp - dmg);
        _world.BroadcastToObservers(victima.Pos, ServerMessages.DamageOverHead(victima.CharIndex, dmg));
        FamiliarGolpeoA(npc, victima);
        // Y el que recibe el golpe se queda peleando con el familiar (regla de la casa FamiliarBusca). Sin
        // esto la presa cobraba sin enterarse y seguía con su IA de siempre — normalmente yendo hacia el
        // DUEÑO, que es justo lo que el familiar tenía que evitarle. Sólo se le pone objetivo al que no tiene
        // (`If TargetNPC = 0`, el mismo orden que usa CheckPets para no pisarle la pelea a nadie).
        if (FamiliarBuscaEnemigo && npc.OwnerCharIndex != 0 && victima.OwnerCharIndex == 0
            && victima.Hp > 0 && victima.TargetNpcCharIndex == 0)
        {
            victima.TargetNpcCharIndex = npc.CharIndex;
            victima.Movement = GameLimits.TipoAiNpcAtacaNpc;
        }
        if (victima.Hp == 0) MuereACriatura(npc, victima);
    }

    /// <summary>El familiar le tira uno de sus hechizos a otra CRIATURA. Es la versión corta de
    /// <see cref="NpcLanzaUnHechizo"/>: una criatura no tiene equipo que le absorba magia ni cliente al que
    /// avisarle, así que queda el daño y la parálisis. Devuelve false —y entonces pega a mano— si el hechizo
    /// que salió no tiene efecto modelable sobre una criatura.</summary>
    private bool FamiliarLanzaSobreCriatura(Npc npc, Npc victima)
    {
        var spell = ElegirHechizo(npc.Template.Spells!);
        if (spell is null) return false;

        if (spell.IsParalyze || spell.IsImmobilize)
        {
            if (victima.EstaQuieta(_tick)) return false;   // no se encadena, como en el original
            // Cada hechizo prende SU marca, igual que el del jugador (CastStateOnNpc): Inmovilizar la deja sin caminar
            // pero pegando, y Paralizar sin IA. Acá las dos paralizaban; decisión del autor (22/09): que inmovilice.
            victima.Aquietar(_tick + ParalisisDeNpcEnCriaturaTicks, spell.IsParalyze, spell.IsImmobilize, _tick);
            _world.BroadcastToObservers(victima.Pos, ServerMessages.ChatOverHeadLocale(npc.CharIndex, spell.Index, 1));
            if (spell.Wav > 0)
                _world.BroadcastToObservers(victima.Pos, ServerMessages.PlayWave((short)spell.Wav, victima.Pos.X, victima.Pos.Y));
            return true;
        }
        if (spell.SubeHp != 2) return false;

        int dano = spell.MaxHp >= spell.MinHp ? _rng.Next(spell.MinHp, spell.MaxHp + 1) : spell.MinHp;
        victima.Hp = Math.Max(0, victima.Hp - dano);
        _world.BroadcastToObservers(victima.Pos, ServerMessages.ChatOverHeadLocale(npc.CharIndex, spell.Index, 1));
        if (spell.FxGrh > 0)
            _world.BroadcastToObservers(victima.Pos, ServerMessages.CreateFX(victima.CharIndex, (short)spell.FxGrh, (short)spell.FxLoops));
        if (spell.Wav > 0)
            _world.BroadcastToObservers(victima.Pos, ServerMessages.PlayWave((short)spell.Wav, victima.Pos.X, victima.Pos.Y));
        _world.BroadcastToObservers(victima.Pos, ServerMessages.DamageOverHead(victima.CharIndex, dano));
        if (victima.Hp == 0) MuereACriatura(npc, victima);
        return true;
    }

    /// <summary>
    /// LO QUE MATA UNA MASCOTA LO COBRA SU AMO (VB6 <c>MuereNpc(Victima, MaestroUser)</c>, tanto en el golpe
    /// —SistemaCombate.bas:812— como en el hechizo —modHechizos.bas:164—): la experiencia que le quedaba a la
    /// criatura, el "Has matado a", el conteo, el oro y el botín van al dueño, igual que si la hubiera matado él.
    /// Lo resuelve el DESPACHADOR, que es quien reparte la recompensa de una muerte; se cablea igual que
    /// <see cref="SubirSkillPorUso"/>. Devuelve false si no pudo cobrarla, y entonces la criatura sólo sale del
    /// mundo.
    ///
    /// <para>Acá toda muerte entre criaturas iba a <see cref="MatarNpcSinDueno"/>: la mascota mataba y el amo no
    /// se llevaba nada. Y el familiar que sube con la experiencia de su dueño se quedaba clavado justo cuando
    /// aprendía a matar a distancia.</para>
    /// </summary>
    public Func<Player, Npc, bool>? CobrarLaMuerteParaElAmo { get; set; }

    /// <summary>Muerte de una criatura a manos de OTRA. Si la que mató tiene dueño, la cobra el dueño (ver
    /// <see cref="CobrarLaMuerteParaElAmo"/>); si no, sólo sale del mundo.</summary>
    private void MuereACriatura(Npc atacante, Npc victima)
    {
        if (atacante.OwnerCharIndex != 0 && CobrarLaMuerteParaElAmo is { } cobrar
            && _world.TryGet(atacante.OwnerCharIndex, out var amo) && amo is not null && cobrar(amo, victima))
            return;
        MatarNpcSinDueno(victima);
    }

    /// <summary>Muerte de una criatura a manos de otra SIN dueño: no hay jugador al que darle exp, oro ni loot,
    /// así que sólo se la saca del mundo.</summary>
    private void MatarNpcSinDueno(Npc victima)
    {
        _world.BroadcastToObservers(victima.Pos, ServerMessages.CharacterRemove(victima.CharIndex, faded: true));
        _world.RemoveNpc(victima.CharIndex);
    }

    /// <summary>Devuelve lo que devuelve <c>NpcAtacaUser</c>: si el intervalo dejó intentar el golpe, entre o no. Es
    /// lo que decide si la criatura gira hacia el blanco (ver <see cref="GirarHacia"/>).</summary>
    private bool NpcGolpeaA(Npc npc, Player player)
    {
        {
            // LAS CUATRO GUARDAS DEL ORIGINAL, adentro y no en el caller (VB6 SistemaCombate.bas:700-707).
            if (!PuedeSerAtacado(player)) return false;
            // EL FAMILIAR QUE SABE MAGIA la tira en vez de pegar, como cualquier criatura con hechizos: sus
            // habilidades viajan en la ficha (`Template.Spells`), asi que el camino es el MISMO que ya usan
            // los NPCs magos -- con su dano, la resistencia del equipo y el efecto de estado. Va acá y no en
            // la fase de ataque porque a una criatura CON DUEÑO el original no le corre esa fase.
            //
            // Va ANTES del intervalo porque `NpcLanzaUnHechizo` lo consume él mismo, igual que en el VB6
            // (modHechizos.bas:100): el contador es UNO SOLO para golpe y hechizo, así que la criatura que
            // castea no pega también en la misma vuelta.
            if (npc.Template.Spells is { Count: > 0 } && FamiliarDe(npc) is not null
                && _rng.Next(1, 101) < ProbHabilidadDeGolpe && NpcLanzaUnHechizo(npc, player)) return true;
            // EL INTERVALO DE 3 SEGUNDOS (VB6 SistemaCombate.bas:713: `If IntervaloPermiteAtacarNpc(...)
            // ... Else NpcAtacaUser = False : Exit Function`). Sale MUDA: ni rugido, ni tirada, ni skill.
            if (!IntervaloPermiteAtacar(npc)) return false;
            // QUIÉN LO PERSIGUE (VB6 SistemaCombate.bas:719-721): la primera criatura que lo ataca queda anotada en el
            // jugador hasta que sale del mapa, muere o se desconecta.
            if (player.AtacadoPorNpc == 0) player.AtacadoPorNpc = npc.CharIndex;
            AvisarPersecucion(npc, player);
            // EL RUGIDO AL ATACAR (VB6 SistemaCombate.bas:730). Suena ANTES de la tirada de acierto, así que
            // la criatura ruge igual cuando erra — que es lo que hace el original y lo que se escucha en el
            // juego.
            SonidoDeCriatura(_world, npc, npc.Template.Snd1);
            double evMod = _data.EvasionMod.TryGetValue(player.Class, out var ev) ? ev : 1.0;
            long pe = Combat.PoderEvasion(player.Skills[GameLimits.SkillTacticas], player.Agility, player.Level, evMod);
            // NpcImpacto (SistemaCombate.bas:222) adds the shield's block/evasion when one is equipped.
            if (Equipment.EquippedOfCategory(player, _data, 4) is not null)
            {
                double shMod = _data.ShieldMod.TryGetValue(player.Class, out var sm) ? sm : 1.0;
                pe += Combat.PoderEvasionEscudo(player.Skills[GameLimits.SkillDefensa], shMod);
            }
            // The NPC's own attack power (PoderAtaque from NPCs.dat), NOT its evasion, drives its hit chance.
            if (_rng.Next(1, 101) > Combat.HitChance(npc.Template.PoderAtaque, pe))
            {
                // RECHAZO CON ESCUDO contra una CRIATURA (VB6 NpcImpacto, SistemaCombate.bas:254-270). Existía
                // sólo en el camino PvP; contra NPCs el golpe fallado terminaba en silencio. Son dos cosas que
                // faltaban: el aviso —y acá el original manda el LocaleMsg 73, no el ConsoleMsg que usa en PvP,
                // que es la misma asimetría del combate por parte del cuerpo— y el ENTRENAMIENTO de Defensa,
                // que contra criaturas es donde de verdad sube: nadie entrena la skill dejándose pegar por otro
                // jugador.
                if (Equipment.EquippedOfCategory(player, _data, 4) is not null)
                {
                    int probRechazo = Combat.ProbabilidadRechazoEscudo(
                        player.Skills[GameLimits.SkillDefensa], player.Skills[GameLimits.SkillTacticas]);
                    if (probRechazo > 0 && _rng.Next(1, 101) <= probRechazo)
                    {
                        _world.BroadcastToObservers(player.Pos,
                            ServerMessages.PlayWave(SndEscudo, (byte)player.Pos.X, (byte)player.Pos.Y));
                        player.Connection?.Send(ServerMessages.LocaleMsg(73));
                        SubirSkillPorUso?.Invoke(player, GameLimits.SkillDefensa);
                    }
                }
                // EL "FALLAS" (VB6 SistemaCombate.bas:756: `WriteChatOverHeadLocale(UserIndex,
                // Npclist(npcIndex).Char.CharIndex, 0, 2)`) — el cuerpo del `Else` del impacto, que no
                // estaba portado: la criatura que erra le pone un 0 flotante sobre la cabeza al jugador.
                player.Connection?.Send(ServerMessages.DamageOverHead(npc.CharIndex, 0));
                // SER ATACADO ENTRENA TÁCTICAS (VB6 NpcAtacaUser, SistemaCombate.bas:759): el SubirSkill va
                // DESPUÉS del If/Else de impacto, o sea que el defensor entrena tanto si el golpe entra como
                // si lo esquiva. Es LA manera de subir la evasión — el atacante nunca la sube (:218 entrena
                // la skill del arma, y sólo al acertar). Faltaba en las dos salidas de esta rutina.
                SubirSkillPorUso?.Invoke(player, GameLimits.SkillTacticas);
                return true; // missed
            }

            // EL GOLPE QUE ENTRA SUENA Y SANGRA (VB6 SistemaCombate.bas:740-747): `PlayWave(SND_IMPACTO)` al
            // área y, si el jugador no está meditando ni navegando ni montado, `CreateFX(FXSANGRE)`. Los dos
            // faltaban: el PvE era mudo en el impacto y no salpicaba.
            _world.BroadcastToObservers(player.Pos,
                ServerMessages.PlayWave(SndImpacto, (byte)player.Pos.X, (byte)player.Pos.Y));
            if (!player.Meditating && !player.Navigating && !player.Mounted)
                _world.BroadcastToObservers(player.Pos, ServerMessages.CreateFX(player.CharIndex, FxSangre, 0));

            int rawDmg = npc.Template.MaxHit >= npc.Template.MinHit
                ? _rng.Next(npc.Template.MinHit, npc.Template.MaxHit + 1)
                : npc.Template.MinHit;
            // The player's equipment absorbs the blow (NpcDaño, SistemaCombate.bas:548-586): head→helmet,
            // body→armour(+shield). NpcDaño clamps damage below 1 up to 1 (even an exactly-absorbed hit).
            int Tirada(int lo, int hi) => hi > lo ? _rng.Next(lo, hi + 1) : lo;
            // EL BARCO Y LA MONTURA DEFIENDEN SIEMPRE, caiga donde caiga (NpcDaño :537-545 y :580: `absorbido + defbarco +
            // defmontura` FUERA del Select de la zona, a diferencia del PvP). Acá no se sumaban: navegando o montado, la
            // criatura pegaba como a uno de a pie (auditoría del 22/10).
            int defBarco = player.Navigating && player.BoatSlot > 0 && _data.Obj(player.Inventory[player.BoatSlot].ObjIndex) is { } barco
                ? Tirada(barco.MinDef, barco.MaxDef) : 0;
            int defMontura = player.Mounted && Equipment.MonturaEquipada(player, _data) is { } montura
                ? Tirada(montura.MinDef, montura.MaxDef) : 0;
            int zona = _rng.Next(1, 7); // RandomNumber(bCabeza=1, bTorso=6)
            long afterDef = Combat.AplicarDefensa(rawDmg, zona,
                Equipment.DefRange(Equipment.EquippedOfCategory(player, _data, 3)),
                Equipment.DefRange(Equipment.EquippedOfCategory(player, _data, 2)),
                Equipment.DefRange(Equipment.EquippedOfCategory(player, _data, 4)),
                Tirada,
                player.MetamorfosisExtraDef + defBarco + defMontura);   // ExtraDEF de la forma: regla de la casa, 0 sin transformar
            int dmg = (int)Math.Max(1, afterDef);
            player.Hp = Math.Max(0, player.Hp - dmg);
            // CON LA PARTE DEL CUERPO, como el original: la `zona` que acaba de decidir qué armadura absorbe
            // el golpe viaja al cliente y él arma "La criatura te ha pegado en la cabeza por N". Antes se
            // mandaba un texto nuestro sin la zona, así que la mecánica corría pero el jugador no la veía.
            player.Connection?.Send(ServerMessages.GolpeDeCriatura(zona, dmg));
            // El "-N" flotante sobre la cabeza (VB6 SistemaCombate.bas:590: WriteChatOverHeadLocale con el
            // charIndex del ATACANTE y modo 2). Va JUNTO al mensaje de texto, no en su lugar.
            player.Connection?.Send(ServerMessages.DamageOverHead(npc.CharIndex, dmg));
            // UN GOLPE FUERTE TE SACA DE LA MEDITACIÓN (VB6 NpcDaño, SistemaCombate.bas:593-601). Acá el
            // original SÍ pone un umbral —a diferencia del PvP, que la corta siempre—: aguanta mientras el daño
            // no pase de lo que dan la Inteligencia, la skill Meditar y el HP que te QUEDA. Va después de
            // descontar el golpe y antes de mirar si moriste, que es su lugar en el original.
            if (player.Meditating
                && dmg > Combat.UmbralRompeMeditacion(player.Hp, player.Inteligencia,
                                                      player.Skills[GameLimits.SkillMeditar], _rng.Next(0, 6)))
            {
                player.Meditating = false;
                player.Connection?.Send(ServerMessages.MeditateToggle());
                player.Connection?.Send(ServerMessages.LocaleMsg(123));   // "Dejas de meditar."
                _world.BroadcastToObservers(player.Pos, ServerMessages.EfectoCharParticula(
                    player.CharIndex, (short)PacketDispatcher.ParticleToLevel(player), 0f, true));
            }
            // VB6 SistemaCombate.bas:749 (NpcAtacaUser): `Call NpcDaño(...)` y acto seguido `WriteUpdateHP`.
            // Éste era el ÚLTIMO call site del UpdateUserStats gordo en un camino caliente — y el más caliente
            // de todos, porque es el PvE: cada golpe que te pega una criatura mandaba 26 bytes en vez de 3.
            player.Connection?.Send(ServerMessages.UpdateHP((short)player.Hp));
            // VB6 SistemaCombate.bas:752: `If Npclist(npcIndex).Veneno > 0 Then Call NpcEnvenenarUser(...)`,
            // que envenena con un 30% (`RandomNumber(1,100) < 30`, MODULO_NPCs.bas:793) y avisa con el 182.
            // Son 7 criaturas del install; el port nunca leyó el campo, así que su veneno no existía.
            // El dado se tira y el 182 sale AUNQUE YA ESTÉ ENVENENADO: NpcEnvenenarUser no mira el flag, sólo lo vuelve
            // a prender.
            if (npc.Template.Veneno > 0 && _rng.Next(1, 101) < 30)
            {
                player.Envenenar();
                player.Connection?.Send(ServerMessages.LocaleMsg(182));
            }
            FamiliarGolpeoA(npc, player);
            // Y acá —no cuando el amo ataca— es donde el original manda a las mascotas a pelear.
            MascotasDefiendenAlAmo(player, npc);
            if (player.Hp == 0)
            {
                // VB6 SistemaCombate.bas:606: "te mató la criatura X" (LocaleMsg 72) + UserDie -> cadáver donde cayó.
                player.Connection?.Send(ServerMessages.LocaleMsg(72, npc.Name));
                PacketDispatcher.KillPlayer(_world, _data, player, $"lo mato {npc.Name} (npc {npc.Template.Index})");
            }
            // El cierre de NpcAtacaUser (:759): el golpe recibido entrena Tácticas — incluso el que mata,
            // que en el original también pasa por acá. La otra salida (el fallo) tiene su gemelo arriba.
            SubirSkillPorUso?.Invoke(player, GameLimits.SkillTacticas);
            return true;
        }
    }

    /// <summary>VB6 <c>ChangeNPCChar</c> con su mismo cuerpo y cabeza (MODULO_NPCs.bas:624): la criatura mira hacia
    /// <paramref name="heading"/> y el área recibe el CharacterChange, cambie o no la dirección. Es como gira hacia lo
    /// que ataca; caminando gira sola (<see cref="MoveNpc"/>).</summary>
    private void GirarHacia(Npc npc, byte heading)
    {
        npc.Heading = heading;
        _world.BroadcastToObservers(npc.Pos, ServerMessages.CharacterChange(npc));
    }

    /// <summary>VB6 <c>RestoreOldMovement</c> (AI_NPC.bas:494), al que caen las dos ramas de la IA cuando no
    /// encontraron a nadie a quien pegarle: el NPC se olvida de su agresor, y su hostilidad y su modo de
    /// movimiento vuelven a los de su ficha. Por eso el estado "provocado" dura poco — se apaga apenas no le
    /// queda nadie al lado. Y por eso mismo un /SEGUIR sobre una criatura sin dueño no se llega a notar: esto
    /// corre antes que la fase de movimiento y le saca el NPCDEFENSA en el mismo tick (ver GmNpcFollow).</summary>
    private static void RestoreOldMovement(Npc npc)
    {
        npc.AttackedBy = null;
        npc.Hostile = npc.OriginallyHostile;
        // El Movement se restaura SÓLO si está en el modo que /SEGUIR le puso. Es el único escritor de Movement
        // en runtime que tiene el port, así que restaurar es exactamente deshacerlo — y así no se le pisa el
        // modo a ningún NPC armado a mano que no haya declarado su OriginalMovement.
        if (npc.Movement == GameLimits.TipoAiNpcDefensa) npc.Movement = npc.OriginalMovement;
    }

}
