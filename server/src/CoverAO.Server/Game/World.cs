using System.Collections.Concurrent;
using CoverAO.Server.Net;

namespace CoverAO.Server.Game;

internal enum ReaparicionNpc { Normal, Ninguna, Inmediata }

/// <summary>
/// The authoritative registry of connected players. Replaces the VB6 <c>UserList()</c> global
/// (which Protocol.bas referenced 1,040 times). Access is through methods, not a shared array,
/// and CharIndex allocation is centralized.
/// </summary>
public sealed class World
{
    private readonly ConcurrentDictionary<short, Player> _players = new();
    private int _nextCharIndex = 0;

    public EventBus Events { get; } = new();

    // Ground items keyed by tile. Only touched on the game-loop thread, so a plain dict is safe.
    private readonly Dictionary<WorldPos, (short ObjIndex, short Amount)> _ground = new();
    private readonly Dictionary<short, Npc> _npcs = new();

    public int OnlineCount => _players.Count;

    /// <summary>Tiles cuyo objeto es DECORADO FIJO del mapa (VB6 <c>MapData().ObjEsFijo</c>, que FileIO.bas:1329
    /// marca al cargar el .csm para todo <b>menos las puertas</b>). No se le mandan al cliente cuando entra al
    /// área: los dibuja de su propia copia del mapa. Las puertas SÍ, porque su estado cambia en runtime.</summary>
    private readonly HashSet<WorldPos> _groundFijo = new();

    /// <summary>El complemento de <see cref="_groundFijo"/>: los tiles con objeto que NO son decorado del .csm
    /// —lo que dejaron los jugadores, más las puertas—. Se mantiene al día en los dos mutadores en vez de
    /// derivarse recorriendo <c>_ground</c>, y no es microoptimización: son ~540 tiles contra 30.694, el
    /// volcado corre en el HILO DEL GAME LOOP y puede dispararse dos veces por segundo mientras haya gente
    /// tirando y levantando cosas. Medido en esta máquina con el mundo real: derivarlo costaba <b>2,535 ms</b>
    /// por volcado —el 58 % del total, más que serializar y escribir juntos— contra <b>0,097 ms</b> leyendo
    /// este índice. El presupuesto del tick es 40 ms y el peor tick medido en la sesión larga fue 4,1.</summary>
    private readonly HashSet<WorldPos> _groundNoFijo = new();

    /// <summary>Tiles con objeto, agrupados por mapa. El mundo entero tiene ~30 mil objetos y las dos consultas
    /// de abajo son SIEMPRE por mapa, así que sin este índice cada login y cada teleport recorría los treinta mil
    /// para quedarse con los del pueblo donde caés. Un jugador cruzando fronteras lo paga en cada salida.</summary>
    private readonly Dictionary<short, HashSet<WorldPos>> _groundPorMapa = new();

    /// <summary>Cuántas veces cambió el suelo desde que arrancó el proceso. Lo usa la regla de la casa
    /// <c>PersistirSuelo</c> para saber si hay algo nuevo que volcar sin comparar el mapa entero.
    ///
    /// Va acá y no en un `_sueloSucio` del despachador A PROPÓSITO: <see cref="SetGround"/> y
    /// <see cref="RemoveGround"/> son los DOS únicos mutadores del suelo, y tienen entre los dos una decena de
    /// call sites (tirar, levantar, el drop de una criatura, las puertas, los teleports, /MASSDEST). Marcar el
    /// sucio en cada uno es la forma segura de que el próximo call site que se agregue no lo marque.</summary>
    public long SueloCambios { get; private set; }

    /// <summary>Lo que se le cayó a cada muerto en esta vuelta, baldosa por baldosa: el despachador lo guarda junto con su ficha
    /// (<c>PacketDispatcher.GuardarLoQueCayoAlMorir</c>) al terminar PlayerDied y lo vacía antes de otra acción.
    /// La muerte corre por caminos estáticos que no tienen la base.</summary>
    public List<(Player Muerto, WorldPos Baldosa)> CaidoAlMorir { get; } = new();

    public bool TryGetGround(WorldPos pos, out (short ObjIndex, short Amount) item) => _ground.TryGetValue(pos, out item);
    /// <summary>¿Lo de esa baldosa es decorado fijo del .csm? Ése no se guarda con el suelo de los jugadores.</summary>
    public bool EsSueloFijo(WorldPos pos) => _groundFijo.Contains(pos);
    /// <summary>Pone un objeto en el suelo. <paramref name="esFijo"/> = decorado del .csm (VB6 ObjEsFijo).</summary>
    // Sólo montones íntegramente de criaturas. Cualquier sustitución pierde la fecha,
    // incluso si se deposita un objeto idéntico en la misma baldosa.
    private readonly Dictionary<WorldPos, long> _botinNpc = new();
    public long BotinNpcDesde(WorldPos pos) => _botinNpc.GetValueOrDefault(pos);

    public void DejarBotinNpc(WorldPos pos, short objIndex, short total, long ahora)
    {
        bool protegido = HayAlgoEnElSuelo(pos) && BotinNpcDesde(pos) == 0;
        SetGround(pos, objIndex, total, botinNpcDesde: protegido ? 0 : ahora);
    }

    private const long HoraMs = 3_600_000;
    private long _horaProcesada = -1;
    private long _ultimoAviso = -1;
    private bool _quedanLotes;

    // Una sola pasada por hora UTC. Todas sus tandas comparten el mismo corte,
    // aunque tarden varios segundos en vaciar un mapa muy cargado.
    internal void RevisarBotinNpc(long ahora, int minutos, Action<string> avisar)
    {
        if (minutos <= 0) return;
        long hora = ahora - ahora % HoraMs;
        if (hora > _horaProcesada)
        {
            _quedanLotes = _horaProcesada >= 0 || ahora - hora < 1000;
            _horaProcesada = hora;
        }
        if (_quedanLotes)
            _quedanLotes = LimpiarBotinNpc(_horaProcesada, minutos) == LoteBotin;

        long proxima = hora + HoraMs;
        long falta = proxima - ahora;
        int aviso = falta <= 60_000 ? 1 : falta <= 300_000 ? 5 : 0;
        if (aviso == 0 || hora < _horaProcesada) return;
        long instante = proxima - aviso * 60_000L;
        if (instante <= _ultimoAviso) return;
        _ultimoAviso = instante;
        if (!_botinNpc.Values.Any(fecha => fecha <= proxima - minutos * 60_000L)) return;
        string espera = aviso == 1 ? "1 minuto" : "5 minutos";
        string plazo = minutos == 1 ? "1 minuto" : $"{minutos} minutos";
        avisar($"En {espera} se retirará el botín de criaturas que lleve al menos {plazo} en el suelo. Los objetos de jugadores están protegidos.");
    }

    public const int LoteBotin = 256;
    public int LimpiarBotinNpc(long ahora, int minutos)
    {
        if (minutos <= 0 || _botinNpc.Count == 0) return 0;
        long corte = ahora - minutos * 60_000L;
        var vencidos = _botinNpc.Where(b => b.Value <= corte).Select(b => b.Key).Take(LoteBotin).ToArray();
        foreach (var pos in vencidos)
        {
            RemoveGround(pos);
            BroadcastToObservers(pos, ServerMessages.ObjectDelete(pos.X, pos.Y));
        }
        return vencidos.Length;
    }

    public void SetGround(WorldPos pos, short objIndex, short amount, bool esFijo = false, long botinNpcDesde = 0)
    {
        if (!esFijo && botinNpcDesde > 0) _botinNpc[pos] = botinNpcDesde;
        else _botinNpc.Remove(pos);
        _ground[pos] = (objIndex, amount);
        if (!_groundPorMapa.TryGetValue(pos.Map, out var delMapa)) _groundPorMapa[pos.Map] = delMapa = new HashSet<WorldPos>();
        delMapa.Add(pos);
        // Los dos conjuntos se tocan SIEMPRE, en las dos ramas: `SetGround` es el mismo camino para el drop de
        // un jugador y para el decorado del .csm, y la bandera se pisa en cada llamada. Actualizar sólo el que
        // corresponde dejaría el tile en los dos a la vez la próxima vez que cambie de bando.
        if (esFijo) { _groundFijo.Add(pos); _groundNoFijo.Remove(pos); }
        else { _groundFijo.Remove(pos); _groundNoFijo.Add(pos); }
        SueloCambios++;
    }
    public void RemoveGround(WorldPos pos)
    {
        _botinNpc.Remove(pos);
        _ground.Remove(pos);
        _groundFijo.Remove(pos);
        _groundNoFijo.Remove(pos);
        if (_groundPorMapa.TryGetValue(pos.Map, out var delMapa) && delMapa.Remove(pos) && delMapa.Count == 0)
            _groundPorMapa.Remove(pos.Map);
        SueloCambios++;
    }

    /// <summary>El suelo que NO es decorado fijo del .csm: lo que tiraron los jugadores, lo que se le cayó a un
    /// muerto, el drop de una criatura — y las puertas, que el .csm también deja no-fijas porque su estado
    /// cambia en runtime. Filtrar las puertas es del que llama, que es el único que tiene el <c>obj.dat</c>.</summary>
    public IEnumerable<(WorldPos Pos, short ObjIndex, short Amount)> SueloNoFijo()
    {
        foreach (var pos in _groundNoFijo)
            if (_ground.TryGetValue(pos, out var item)) yield return (pos, item.ObjIndex, item.Amount);
    }

    /// <summary>¿Este tile tiene algo? Para restaurar el suelo persistido sin pisar el decorado que
    /// <c>WorldPopulator</c> ya colocó — el .csm manda, porque puede haber cambiado entre dos arranques.</summary>
    public bool HayAlgoEnElSuelo(WorldPos pos) => _ground.ContainsKey(pos);

    /// <summary>Los objetos del suelo que este jugador debería ver desde donde está: los de su área que NO son
    /// decorado fijo del mapa (VB6 ModAreas.bas:274).</summary>
    /// <summary>Todos los ítems del suelo de un mapa, INCLUIDO el decorado colocado por el .csm. A diferencia de
    /// <see cref="GroundInView"/> no filtra <c>_groundFijo</c>: /MASSDEST necesita verlos porque el VB6 no
    /// distingue fijo de no-fijo (su único filtro es ItemNoEsDeMapa, por tipo de objeto).</summary>
    public IEnumerable<(WorldPos Pos, short ObjIndex, short Amount)> GroundOnMap(short map)
    {
        if (!_groundPorMapa.TryGetValue(map, out var delMapa)) yield break;
        foreach (var pos in delMapa)
            if (_ground.TryGetValue(pos, out var item)) yield return (pos, item.ObjIndex, item.Amount);
    }

    public IEnumerable<(WorldPos Pos, short ObjIndex, short Amount)> GroundInView(WorldPos from)
    {
        if (!_groundPorMapa.TryGetValue(from.Map, out var delMapa)) yield break;
        foreach (var pos in delMapa)
            if (!_groundFijo.Contains(pos) && InView(from, pos) && _ground.TryGetValue(pos, out var item))
                yield return (pos, item.ObjIndex, item.Amount);
    }

    private readonly object _charIndexGate = new();

    /// <summary>Un CharIndex LIBRE, en 1..32767. Nunca devuelve uno que ya esté en uso.
    ///
    /// <para>Antes era <c>(short)Interlocked.Increment(ref _nextCharIndex)</c>: un contador que no reusaba
    /// nada y se casteaba a <c>short</c>. Cada respawn de NPC consume uno (5404 NPCs, respawn a los ~5 s), así
    /// que con unas horas de uptime el cast SE VA A NEGATIVO y después DA LA VUELTA. Al repetirse un índice,
    /// <c>Add</c> hacía <c>_players[p.CharIndex] = p</c> y PISABA EN SILENCIO a un jugador conectado: ese
    /// jugador desaparecía de <c>_players</c>, así que no lo alcanzaba el autosave ni el guardado del apagado,
    /// y perdía todo lo hecho desde el último guardado sin que nadie se enterara.</para>
    ///
    /// <para>El espacio de índices es COMPARTIDO entre jugadores y NPCs (los dos salen de acá), por eso se
    /// consultan los dos mapas. En la práctica devuelve al primer intento: con 5404 NPCs la ocupación es del
    /// 16% del rango.</para></summary>
    public short AllocateCharIndex()
    {
        lock (_charIndexGate)
        {
            for (int intentos = 0; intentos < short.MaxValue; intentos++)
            {
                if (++_nextCharIndex > short.MaxValue) _nextCharIndex = 1;   // 1..32767: nunca 0 ni negativo
                short ci = (short)_nextCharIndex;
                if (!_players.ContainsKey(ci) && !_npcs.ContainsKey(ci)) return ci;
            }
        }
        throw new InvalidOperationException("No quedan CharIndex libres (32767 en uso entre jugadores y NPCs).");
    }

    /// <summary>El PICO histórico de jugadores conectados a la vez (VB6 <c>recordusuarios</c>, que TCP.bas:947
    /// actualiza con `If NumUsers > recordusuarios`). Se lo muestra el <c>/ONLINE</c> a cualquiera, así que no
    /// es una métrica interna: es parte de lo que el jugador ve. Persiste en <c>Misc/RECORD.json</c>.</summary>
    public int RecordUsuarios { get; set; }

    /// <summary>LAS LLAVES YA VENDIDAS, por ficha de mercader y ranura. El original reescribe la línea del NPCs.dat
    /// con la cantidad en cero al vender una llave, "para que no se vuelvan a vender las llaves si se recargan los
    /// .dat" (Comercio.bas:106-109): acá esa línea reescrita vive en este mapa, que persiste en
    /// <c>Misc/PROPIEDADES.json</c>, y <see cref="InventarioDelMercader.LineasDe"/> la aplica sobre la ficha.</summary>
    public Dictionary<int, Dictionary<int, short>> LlavesVendidas { get; } = new();
    /// <summary>Con cuánto oro encima o menos se pierde todo al morir; 0 = no se cae (regla de la casa
    /// <c>OroQueSeCaeAlMorir</c> del Server.ini). Vive acá porque la muerte (<c>PacketDispatcher.KillPlayer</c>) no ve el ini.</summary>
    public int OroQueSeCaeAlMorir { get; set; }
    /// <summary>Cuánto oro entra en cada montón del piso (<c>OroPorMonton</c> del Server.ini).</summary>
    public int OroPorMonton { get; set; } = 10_000;
    /// <summary>El Centro de Subastas, uno solo para todo el mundo (ver <see cref="CentroDeSubastas"/>).</summary>
    public CentroDeSubastas Subastas { get; } = new();
    /// <summary>El motivo del rechazo de un aspirante que estaba desconectado (VB6 <c>[GUILD] MotivoRechazo</c> del .chr,
    /// modGuilds.bas:1906): se le muestra en un cartel la próxima vez que entra, y se borra.</summary>
    public Dictionary<string, string> MotivosDeRechazo { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Add(Player p)
    {
        if (_players.TryGetValue(p.CharIndex, out var pisado) && !ReferenceEquals(pisado, p)) SacarDelIndice(pisado);
        _players[p.CharIndex] = p;
        Interlocked.Increment(ref _versionDelOrden);
        if (!ReferenceEquals(p.Mundo, this))
        {
            p.Mundo?.SacarDelIndice(p);
            p.Mundo = this; PonerEnElIndice(p, p.Pos);
        }
        if (p.NpcApropiado != 0) lock (_indice) _conPertenencia.Add(p);
        if (_players.Count > RecordUsuarios) RecordUsuarios = _players.Count;
    }

    public bool TryGet(short charIndex, out Player? player)
    {
        var ok = _players.TryGetValue(charIndex, out var p);
        player = p;
        return ok;
    }

    public Player? Remove(short charIndex)
    {
        _players.TryRemove(charIndex, out var p);
        Interlocked.Increment(ref _versionDelOrden);
        if (p is not null) SacarDelIndice(p);
        return p;
    }

    // --- ÍNDICE ESPACIAL DE JUGADORES -------------------------------------------------------------------------------
    // Los jugadores agrupados por (mapa, bloque de 9x9 baldosas), el mismo bloque del área de visión (AreaBlock). Con eso
    // lo que se pregunta "cerca de acá" cuesta lo que hay cerca y no el total conectado. Lo mantiene el setter de
    // Player.Pos (único punto de escritura de la posición), Add y Remove. Las lecturas que dependen del ORDEN en que
    // recorría _players (el primero que cumple, la baldosa con dos jugadores) usan el índice sólo cuando el resultado es
    // único y vuelven al recorrido completo cuando hay más de uno, así que devuelven lo mismo que antes.
    private readonly Dictionary<int, List<Player>> _bloques = new();
    private readonly object _indice = new();

    private static int ClaveDeBloque(short map, int bx, int by) => (map << 16) | (bx << 8) | by;
    private static int ClaveDe(WorldPos p) => ClaveDeBloque(p.Map, p.X / AreaBlock, p.Y / AreaBlock);

    private void PonerEnElIndice(Player p, WorldPos pos)
    {
        lock (_indice)
        {
            var k = ClaveDe(pos);
            if (!_bloques.TryGetValue(k, out var lista)) _bloques[k] = lista = new List<Player>(4);
            lista.Add(p);
        }
    }

    private void SacarDelIndice(Player p)
    {
        lock (_indice)
        {
            if (ReferenceEquals(p.Mundo, this)) p.Mundo = null;
            var k = ClaveDe(p.Pos);
            if (_bloques.TryGetValue(k, out var lista) && lista.Remove(p) && lista.Count == 0) _bloques.Remove(k);
            _conPertenencia.Remove(p);
        }
    }

    // --- ORDEN DE ENUMERACIÓN DE _players ---------------------------------------------------------------------------
    // El orden en que recorre un ConcurrentDictionary sólo cambia cuando se agrega o se saca una entrada (cambiar el valor
    // de una clave existente no la mueve). Mientras no pase, cada jugador tiene un rango fijo: su posición en ese recorrido.
    // Con el rango, "el primero del recorrido entre unos pocos candidatos" es el de menor rango, sin recorrer a todos. El
    // rango se calcula enumerando el diccionario de verdad (nada de reproducir su estructura interna), una vez por cambio
    // de la colección y sólo cuando alguien lo pide.
    private long _versionDelOrden;
    private long _versionDeLosRangos = -1;
    private int _generacionDeRangos;
    private readonly object _rangos = new();

    /// <summary>Ordena <paramref name="cand"/> como lo haría el recorrido de <see cref="Players"/>. false = no se pudo
    /// garantizar (alguno no figura en el último recorrido, p. ej. entró durante él): el que llama recorre todo.</summary>
    private bool OrdenarComoElRecorrido(List<Player> cand)
    {
        lock (_rangos)
        {
            long ver = Interlocked.Read(ref _versionDelOrden);
            if (_versionDeLosRangos != ver)
            {
                int gen = ++_generacionDeRangos, i = 0;
                foreach (var kv in _players) { kv.Value.RangoEnum = i++; kv.Value.GeneracionDeRango = gen; }
                _versionDeLosRangos = ver;
            }
            foreach (var c in cand) if (c.GeneracionDeRango != _generacionDeRangos) return false;
            cand.Sort(static (a, b) => a.RangoEnum.CompareTo(b.RangoEnum));
            return Interlocked.Read(ref _versionDelOrden) == ver;
        }
    }

    // Los jugadores con una criatura apropiada (NpcApropiado != 0), para que el vencimiento por tiempo no recorra a todos.
    private readonly HashSet<Player> _conPertenencia = new();

    /// <summary>Lo llama el setter de <c>Player.NpcApropiado</c>.</summary>
    internal void AvisarPertenencia(Player p, bool tiene)
    {
        lock (_indice) { if (tiene) _conPertenencia.Add(p); else _conPertenencia.Remove(p); }
    }

    /// <summary>Los jugadores con una criatura apropiada a los que se les venció el reloj (<c>TimerNpcApropiadoMs</c> más
    /// <paramref name="intervaloMs"/> pasado <paramref name="ahoraMs"/>), en el orden de <see cref="Players"/>. Casi siempre vacío
    /// (devuelve el mismo arreglo sin asignar).</summary>
    internal IReadOnlyList<Player> ConPertenenciaVencida(long ahoraMs, int intervaloMs)
    {
        List<Player>? lista = null;
        lock (_indice)
            foreach (var p in _conPertenencia)
                if (p.NpcApropiado != 0 && PertenenciaDeNpc.SeAgoto(p, ahoraMs, intervaloMs)) (lista ??= new List<Player>()).Add(p);
        if (lista is null) return Array.Empty<Player>();
        if (lista.Count > 1 && !OrdenarComoElRecorrido(lista))
        {
            var orden = new List<Player>(lista.Count);
            foreach (var kv in _players) if (lista.Contains(kv.Value)) orden.Add(kv.Value);
            return orden;
        }
        return lista;
    }

    /// <summary>Lo llama el setter de <c>Player.Pos</c>: pasa al jugador de un bloque al otro si cambió de bloque.</summary>
    internal void Reubicar(Player p, WorldPos antes, WorldPos despues)
    {
        var ka = ClaveDe(antes); var kd = ClaveDe(despues);
        if (ka == kd) return;
        lock (_indice)
        {
            if (_bloques.TryGetValue(ka, out var lista) && lista.Remove(p) && lista.Count == 0) _bloques.Remove(ka);
            if (!_bloques.TryGetValue(kd, out var nueva)) _bloques[kd] = nueva = new List<Player>(4);
            nueva.Add(p);
        }
    }

    /// <summary>Copia a <paramref name="dest"/> los jugadores de los bloques que cubren la caja de
    /// ±<paramref name="rx"/> por ±<paramref name="ry"/> baldosas alrededor de <paramref name="pos"/> (un superconjunto de lo
    /// que cae adentro: el que llama filtra la baldosa exacta).</summary>
    private void JuntarBloques(WorldPos pos, int rx, int ry, List<Player> dest)
    {
        int bx0 = Math.Max(0, pos.X - rx) / AreaBlock, bx1 = Math.Min(255, pos.X + rx) / AreaBlock;
        int by0 = Math.Max(0, pos.Y - ry) / AreaBlock, by1 = Math.Min(255, pos.Y + ry) / AreaBlock;
        lock (_indice)
            for (int bx = bx0; bx <= bx1; bx++)
                for (int by = by0; by <= by1; by++)
                    if (_bloques.TryGetValue(ClaveDeBloque(pos.Map, bx, by), out var lista)) dest.AddRange(lista);
    }

    /// <summary>Los jugadores que ven <paramref name="a"/> o ven <paramref name="b"/> (cada uno una sola vez). Para los avisos
    /// de un paso, donde a cada destinatario le toca un único paquete y el orden entre destinatarios no cuenta.</summary>
    public Player[] QuienesVenUnoDeDos(WorldPos a, WorldPos b)
    {
        var aux = Auxiliar();
        JuntarBloques(a, AreaBlock, AreaBlock, aux);   // exactamente los que ven `a`
        if (b != a)
        {
            int n = aux.Count;
            JuntarBloques(b, AreaBlock, AreaBlock, aux);
            for (int i = aux.Count - 1; i >= n; i--)
                if (InView(aux[i].Pos, a)) aux.RemoveAt(i);   // ya estaban entre los de `a`
        }
        return aux.ToArray();
    }

    [ThreadStatic] private static List<Player>? _auxiliar;
    private static List<Player> Auxiliar() { var l = _auxiliar ??= new List<Player>(64); l.Clear(); return l; }

    /// <summary>Los jugadores que pueden estar en la caja de ±rx, ±ry alrededor de <paramref name="pos"/>, EN EL ORDEN DE
    /// <see cref="Players"/>: vacío o uno solo cuando el índice alcanza para saberlo, y el recorrido completo de
    /// siempre cuando hay dos o más (el primero que cumple lo decide el orden de ese recorrido). El que llama sigue
    /// aplicando sus filtros, también el de la caja.</summary>
    public IEnumerable<Player> JugadoresEnLaCaja(WorldPos pos, int rx, int ry)
    {
        var aux = Auxiliar();
        JuntarBloques(pos, rx, ry, aux);
        int n = 0;
        for (int i = 0; i < aux.Count; i++)
        {
            var q = aux[i].Pos;
            if (Math.Abs(q.X - pos.X) > rx || Math.Abs(q.Y - pos.Y) > ry) continue;
            aux[n++] = aux[i];
        }
        if (n == 0) return Array.Empty<Player>();
        if (n == 1) return new[] { aux[0] };
        // Dos o más: los de la caja en el orden del recorrido de siempre (el que llama filtra la caja igual).
        aux.RemoveRange(n, aux.Count - n);
        if (!OrdenarComoElRecorrido(aux)) return Players;
        return aux.ToArray();
    }

    /// <summary>Los jugadores conectados, SIN copiar la colección.
    ///
    /// <para>Era <c>_players.Values</c>, y en un <see cref="System.Collections.Concurrent.ConcurrentDictionary{TKey,TValue}"/>
    /// esa propiedad NO devuelve un enumerador: toma los 4×NumProc locks internos, copia todos los valores a
    /// una <c>List</c> nueva y la envuelve en un <c>ReadOnlyCollection</c>. Dos asignaciones y una copia O(n)
    /// POR ACCESO. Y se accede ~10.000 veces por segundo: la IA lo consulta por cada NPC que persigue
    /// (<c>NpcIrUsuarioCercano</c> corre sobre 5043 de los 5404) más los broadcasts de cada paso y cada golpe.
    /// El costo de tomar los locks se paga aunque no haya NADIE conectado — de ahí el pico de 1,5 ms medido
    /// con cero jugadores.</para>
    ///
    /// <para>Iterar el diccionario directo usa el enumerador lock-free y no asigna nada. Es válido con
    /// escrituras concurrentes: puede ver o no una entrada agregada durante el recorrido, que es exactamente
    /// la garantía que el código ya asumía con la copia.</para></summary>
    public IEnumerable<Player> Players
    {
        get { foreach (var kv in _players) yield return kv.Value; }
    }

    /// <summary>El jugador conectado con ese charIndex, o null.</summary>
    public Player? PlayerByCharIndex(short charIndex) =>
        charIndex != 0 && _players.TryGetValue(charIndex, out var jugador) ? jugador : null;

    /// <summary>Busca un jugador ONLINE por nombre, sin distinguir mayúsculas (VB6 <c>NameIndex</c>,
    /// GameLogic.bas:340).
    ///
    /// <para><b>EL <c>+</c> VALE POR UN ESPACIO</b>, y se resuelve acá adentro porque es donde lo resuelve el
    /// original: <c>If InStrB(Name, "+") &lt;&gt; 0 Then Name = UCase$(Replace(Name, "+", " "))</c>
    /// (GameLogic.bas:361). Un comando de GM llega partido por espacios —el cliente arma los campos así, en
    /// las dos puntas—, de modo que un nombre de dos palabras sólo puede viajar con el <c>+</c> en el medio.
    /// Este port lo tenía escrito a mano en los call sites, y los que no lo tenían —<c>/TELEP</c> entre
    /// ellos— no encontraban nunca a un jugador con espacio en el nombre. Poniéndolo donde el original lo
    /// pone, lo heredan los cuarenta.</para></summary>
    public Player? PlayerByName(string name)
    {
        if (name.Contains('+')) name = name.Replace('+', ' ');
        foreach (var kv in _players)
            if (string.Equals(kv.Value.Name, name, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return null;
    }

    /// <summary>
    /// LOS QUE ESTÁN ENTRANDO: personajes cuyo ingreso ya pasó los chequeos y se los está leyendo de la base. La lectura
    /// sale del loop (Data.ColaDeLaBase), y mientras tanto el personaje no está en el mundo ni afuera del todo: la reserva
    /// frena un segundo ingreso del mismo personaje y le avisa a un cambio de GM que espere a que termine de entrar.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _entrando = new(StringComparer.OrdinalIgnoreCase);

    public void ReservarEntrada(string name) => _entrando[name] = 0;
    public void SoltarEntrada(string name) => _entrando.TryRemove(name, out _);
    public bool EstaEntrando(string name) => _entrando.ContainsKey(name.Contains('+') ? name.Replace('+', ' ') : name);

    /// <summary>The player standing on a tile, if any (linear scan — fine at slice scale).</summary>
    public Player? PlayerAt(WorldPos pos)
    {
        var aux = Auxiliar();
        lock (_indice)
            if (_bloques.TryGetValue(ClaveDe(pos), out var lista)) aux.AddRange(lista);
        Player? uno = null; int n = 0;
        foreach (var p in aux) if (p.Pos == pos) { uno = p; n++; }
        if (n == 0) return null;
        if (n == 1) return uno;
        // Dos o más en la misma baldosa: gana el primero del recorrido de siempre, o sea el de menor rango.
        int k = 0;
        for (int i = 0; i < aux.Count; i++) if (aux[i].Pos == pos) aux[k++] = aux[i];
        aux.RemoveRange(k, aux.Count - k);
        if (OrdenarComoElRecorrido(aux)) return aux[0];
        foreach (var (_, p) in _players)
            if (p.Pos == pos) return p;
        return null;
    }

    // --- Cola de consultas a los GMs (VB6 `Ayuda`, una instancia de ModCola.cls) ---
    // Cada elemento es el string que arma ModCola.Push: "[NOMBRE]-HH:MM:SS-Tipo=". Lo llena /GM
    // (HandleGMRequest), lo lista /SHOW SOS, saca uno SOSDONE y la vacía /BORRAR SOS. Se guarda el nombre
    // aparte porque los dos comparadores del original (Existe y Quitar) buscan el nombre DENTRO del string
    // formateado y lo hacen mal: `mid$(elemento, 10, ...)` cae en la hora, no en el nombre, así que en el VB6
    // vivo `Existe` siempre da False y `Quitar` nunca quita nada. Acá los dos funcionan: es el criterio ya
    // usado en el resto del port (el algoritmo está escrito y un bug de indexado lo desactiva), y está anotado
    // en fase5/GAPS-CODIGO-MUERTO.md §4k.
    private readonly List<(string Name, string Entry)> _help = new();

    /// <summary>¿Ya hay una consulta pendiente de este personaje? (VB6 Ayuda.Existe).</summary>
    public bool HelpExists(string name) =>
        _help.Any(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Encola una consulta con el formato exacto del original: <c>[NOMBRE]-HH:MM:SS-Tipo=</c>.</summary>
    public void HelpPush(string name, byte tipo) =>
        _help.Add((name, $"[{name.ToUpperInvariant()}]-{DateTime.Now:HH:mm:ss}-{tipo}="));

    /// <summary>Saca la consulta de ese personaje, si la hay (VB6 Ayuda.Quitar).</summary>
    public bool HelpRemove(string name)
    {
        int i = _help.FindIndex(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        _help.RemoveAt(i);
        return true;
    }

    /// <summary>Las consultas encoladas, en orden de llegada (VB6 Ayuda.VerElemento 1..Longitud).</summary>
    public IReadOnlyList<string> HelpEntries => _help.Select(h => h.Entry).ToArray();

    /// <summary>Vacía la cola (VB6 Ayuda.Reset). Devuelve cuántas había.</summary>
    public int HelpClear() { int n = _help.Count; _help.Clear(); return n; }

    // --- Cuenta regresiva (VB6 CuentaRegresivaTimer / mapasegundos, Declares.bas:54 + General.bas:36) ---
    // Las setea el comando CuentaRegresiva y las consume el reloj del server, que cada segundo manda
    // LocaleMsg(434, N-1) —al mapa si CountdownMap > 0, a todos si es 0— y al terminar LocaleMsg(435).
    /// <summary>Segundos que faltan del conteo; 0 = sin conteo en curso.</summary>
    public byte CountdownRemaining { get; set; }
    /// <summary>Mapa al que va el conteo, o 0 para todo el servidor.</summary>
    public byte CountdownMap { get; set; }

    // --- Guilds (modGuilds) ---
    private readonly Dictionary<string, Guild> _guilds = new(StringComparer.OrdinalIgnoreCase);

    public Guild? GuildByName(string name) => _guilds.GetValueOrDefault(name);
    /// <summary>
    /// Saca un clan del registro Y DE LAS RELACIONES DE LOS DEMÁS: las guerras, las alianzas y las propuestas se guardan por
    /// nombre, y un clan nuevo con el nombre de uno cerrado heredaba la guerra que le habían declarado al viejo (auditoría del
    /// 13/10). En el original van por índice y el clan nuevo toma uno nuevo (modGuilds.bas:496), así que arranca en paz.
    /// </summary>
    public void RemoveGuild(string name)
    {
        if (!_guilds.Remove(name)) return;
        foreach (var g in _guilds.Values) OlvidarClan(g, name);
    }

    private static void OlvidarClan(Guild g, string nombre)
    {
        g.Enemies.Remove(nombre);
        g.Allies.Remove(nombre);
        g.AllianceOffers.Remove(nombre);
        g.PeaceOffers.Remove(nombre);
    }

    /// <summary>Cuántos clanes hay fundados.</summary>
    public int GuildCount => _guilds.Count;
    /// <summary>¿El registro de clanes está lleno? (VB6 <c>MAX_GUILDS = 1000</c>, modGuilds.bas:12, con su
    /// compuerta viva en <c>CrearNuevoClan</c> :495). La decisión vive acá, y no en el handler, para que se
    /// pueda medir sin fundar mil clanes por el cable.</summary>
    public bool RegistroDeClanesLleno => _guilds.Count >= GameLimits.MaxClanes;
    /// <summary>All guilds (for persistence).</summary>
    public IEnumerable<Guild> AllGuilds => _guilds.Values;
    /// <summary>Repopulates the guild registry (e.g. from persistence at startup).</summary>
    public void LoadGuilds(IEnumerable<Guild> guilds)
    {
        _guilds.Clear();
        foreach (var g in guilds) _guilds[g.Name] = g;
        // Las relaciones con clanes que ya no existen, que quedaron guardadas antes de que cerrar un clan las limpiara.
        foreach (var g in _guilds.Values)
            foreach (var nombre in g.Enemies.Concat(g.Allies).Concat(g.AllianceOffers.Keys).Concat(g.PeaceOffers.Keys)
                                    .Where(n => !_guilds.ContainsKey(n)).ToList())
                OlvidarClan(g, nombre);
    }

    /// <summary>Creates a guild led by the founder if the name is free; returns null if it exists.</summary>
    public Guild? CreateGuild(string name, string leaderName, string description)
    {
        if (string.IsNullOrWhiteSpace(name) || _guilds.ContainsKey(name)) return null;
        var g = new Guild { Name = name, LeaderName = leaderName, Description = description };
        g.Members.Add(leaderName);
        _guilds[name] = g;
        return g;
    }

    /// <summary>Online players belonging to the named guild.</summary>
    public IEnumerable<Player> GuildMembersOnline(string guildName)
    {
        foreach (var (_, p) in _players)
            if (!string.IsNullOrEmpty(p.GuildName) && string.Equals(p.GuildName, guildName, StringComparison.OrdinalIgnoreCase))
                yield return p;
    }

    // --- Mail (correo) — per-recipient mailboxes, delivered at login (session-scoped registry) ---
    private readonly Dictionary<string, List<MailEntry>> _mailboxes = new(StringComparer.OrdinalIgnoreCase);

    public void DeliverMail(string recipient, MailEntry entry)
    {
        if (!_mailboxes.TryGetValue(recipient, out var box)) _mailboxes[recipient] = box = new();
        box.Add(entry);
    }


    /// <summary>El buzón SIN vaciarlo, que es como lo trata el original: las cartas se quedan hasta que el
    /// jugador borra cada una (<c>ResetCorreos</c>). Devuelve la lista viva — mutarla muta el buzón.</summary>
    public List<MailEntry> PeekMail(string recipient) =>
        _mailboxes.TryGetValue(recipient, out var box) ? box : new List<MailEntry>();

    /// <summary>Deja el buzón sin cartas (y sin entrada en el diccionario, para que no se persista vacío).</summary>
    public void DropMailboxIfEmpty(string recipient)
    {
        if (_mailboxes.TryGetValue(recipient, out var box) && box.Count == 0) _mailboxes.Remove(recipient);
    }

    /// <summary>All non-empty mailboxes (for persistence).</summary>
    public IReadOnlyDictionary<string, List<MailEntry>> AllMailboxes => _mailboxes;

    /// <summary>Repopulates the mailboxes (e.g. from persistence at startup).</summary>
    public void LoadMailboxes(Dictionary<string, List<MailEntry>> boxes)
    {
        _mailboxes.Clear();
        foreach (var kv in boxes)
            if (kv.Value.Count > 0) _mailboxes[kv.Key] = kv.Value;
    }

    // --- NPCs ---
    //
    // ÍNDICE POR TILE. `NpcAt` era un barrido lineal de todos los NPCs, y con el mundo real poblado (5404
    // criaturas) eso costaba caro por un camino que no se ve venir: la IA de persecución (`NpcIrUsuarioCercano`,
    // el Movement de 4704 de esas criaturas) termina en "no hay ningún usuario cerca, a bailar" y tira un paso
    // al azar con probabilidad 1/11. O sea ~430 pasos por segundo, y CADA paso llamaba a `NpcAt` para ver si el
    // destino estaba libre: 2,3 millones de comparaciones por segundo con el servidor VACÍO, y creciendo con el
    // CUADRADO de la población. El índice lo baja a un lookup.
    //
    // Es una LISTA por tile y no un solo NPC porque dos criaturas SÍ pueden terminar en el mismo tile: el
    // respawn (`SpawnNow`) devuelve al NPC a su punto de origen sin mirar si mientras tanto se le paró otro
    // encima. Con un `Dictionary<WorldPos, Npc>` uno de los dos desaparecería del índice y el tile quedaría
    // "libre" para siempre. Con la lista, `NpcAt` devuelve uno de los dos — lo mismo que devolvía el barrido.
    private readonly Dictionary<WorldPos, List<Npc>> _npcsByPos = new();
    /// <summary>Los NPCs de cada mapa. El mundo tiene 5404 criaturas repartidas en 322 mapas —17 de promedio,
    /// 60 en el peor— y todas las consultas de visibilidad son por mapa. Sin esto,
    /// <c>RefreshAreaVisibility</c> recorría las 5404 en CADA PASO de CADA jugador.</summary>
    private readonly Dictionary<short, List<Npc>> _npcsPorMapa = new();
    // NPCs con vencimiento (invocaciones). Se mantiene aparte para que el reloj no tenga que filtrar los 5404
    // en cada vuelta buscando los dos o tres que expiran.
    private readonly List<Npc> _npcsConVencimiento = new();

    public IEnumerable<Npc> Npcs => _npcs.Values;
    public int NpcCount => _npcs.Count;
    /// <summary>Los NPCs que se despawnean solos (invocaciones). Es la lista VIVA: el reloj remueve mientras la
    /// recorre, y por eso la recorre al revés por índice.</summary>
    public IReadOnlyList<Npc> NpcsConVencimiento => _npcsConVencimiento;

    public void AddNpc(Npc npc)
    {
        // Si ese CharIndex ya estaba ocupado hay que SACAR al anterior de los índices antes de pisarlo. Sin
        // esto quedaría indexado para siempre sin estar en `_npcs`: un fantasma que bloquea un tile donde no
        // hay nada y al que nadie puede matar. `AllocateCharIndex` es un contador que se castea a `short`, así
        // que con suficiente uptime (respawns) da la vuelta y los índices se repiten — sin índice el choque
        // pasaba desapercibido, con índice deja basura permanente.
        if (_npcs.TryGetValue(npc.CharIndex, out var anterior) && !ReferenceEquals(anterior, npc))
        {
            DesindexarNpc(anterior);
            if (anterior.ExpireAtTick > 0) _npcsConVencimiento.Remove(anterior);
        }
        _npcs[npc.CharIndex] = npc;
        IndexarNpc(npc);
        if (npc.ExpireAtTick > 0) _npcsConVencimiento.Add(npc);
    }

    /// <summary>Se dispara cuando el estado del familiar de alguien cambia por lo que pasó en el mundo.
    /// Lo engancha el despachador para mandarle la ficha al dueño.</summary>
    public System.Action<Player>? CambioElFamiliar;
    internal event Action<short, ReaparicionNpc>? NpcRetirado;

    /// <summary>Saca una criatura del mundo con la reaparición habitual de su ficha.
    ///
    /// <para>Si tenía dueño le libera el lugar de mascota, y va acá a propósito y no en cada uno de los siete
    /// lugares que sacan criaturas: el original hace lo mismo —<c>ResetNpcMainInfo</c> (MODULO_NPCs.bas:289)
    /// llama a <c>QuitarMascota</c>, y por ahí pasan tanto <c>QuitarNPC</c> como <c>MuereNpc</c>—, así que la
    /// muerte, el vencimiento de una invocación y el despawn liberan el cupo por la MISMA línea. Repartir la
    /// limpieza entre los call sites es la forma segura de olvidarse de uno.</para></summary>
    public void RemoveNpc(short charIndex) => RemoveNpc(charIndex, ReaparicionNpc.Normal);

    internal void RemoveNpc(short charIndex, ReaparicionNpc reaparicion)
    {
        if (!_npcs.Remove(charIndex, out var npc)) return;
        DesindexarNpc(npc);
        if (npc.ExpireAtTick > 0) _npcsConVencimiento.Remove(npc);
        NpcRetirado?.Invoke(charIndex, reaparicion);
        // Si alguien la tenía APROPIADA, se le suelta (VB6 MODULO_NPCs.bas:340, `Owner = 0` al morir). Acá se
        // limpia además el lado del jugador, que allá queda con el índice viejo: nuestro charIndex se reutiliza
        // y una marca colgada podría terminar apuntando a otra criatura.
        if (npc.ApropiadoPor != 0 && TryGet(npc.ApropiadoPor, out var duenio) && duenio!.NpcApropiado == charIndex)
            duenio.NpcApropiado = 0;
        if (npc.OwnerCharIndex != 0 && TryGet(npc.OwnerCharIndex, out var amo))
        {
            amo!.QuitarMascota(charIndex);
            // Y si lo que salió del mundo era el FAMILIAR se le anota acá, por el mismo motivo: es el único
            // paso por el que una criatura deja el mundo, muera, la retiren o venza. Lo que distingue morir de
            // que te guarden es la vida con la que se fue — un familiar retirado sale entero.
            var fam = amo.Familiar;
            if (fam.CharIndexEnElMundo == charIndex)
            {
                fam.CharIndexEnElMundo = 0;
                if (npc.Hp <= 0) { fam.Muerto = true; fam.Vida = 0; }
                else fam.Vida = npc.Hp;
                // Y SE LE AVISA. Sin esto el dueño se enteraba de que su familiar habia muerto recien la
                // proxima vez que intentara llamarlo: el panel seguia mostrandolo vivo y en el mundo. El
                // aviso sale por un enganche y no llamando al emisor de paquetes desde aca, para que `World`
                // siga sin saber nada del protocolo.
                CambioElFamiliar?.Invoke(amo);
            }
        }
    }

    /// <summary>Mueve un NPC a otro tile manteniendo el índice. <b>Es el único camino legítimo</b>: asignarle
    /// <c>Pos</c> a mano deja el índice apuntando al tile viejo y el NPC se vuelve invisible para
    /// <see cref="NpcAt"/> (los demás le caminan por encima) mientras bloquea un tile donde ya no está.</summary>
    public void MoveNpc(Npc npc, WorldPos dest)
    {
        // El índice POR MAPA sólo se toca si el mapa cambió: hoy un NPC nunca cruza de mapa (MoveNpc siempre
        // arma el destino con `npc.Pos.Map`), así que en la práctica esto es un Remove+Add en el índice por tile
        // y nada más. La rama de cambio de mapa está igual porque el método no puede depender de eso.
        if (npc.Pos.Map != dest.Map) { DesindexarNpc(npc); npc.Pos = dest; IndexarNpc(npc); return; }
        if (_npcsByPos.TryGetValue(npc.Pos, out var enElTileViejo))
        {
            enElTileViejo.Remove(npc);
            if (enElTileViejo.Count == 0) _npcsByPos.Remove(npc.Pos);
        }
        npc.Pos = dest;
        if (!_npcsByPos.TryGetValue(dest, out var enElTile)) _npcsByPos[dest] = enElTile = new List<Npc>(1);
        enElTile.Add(npc);
    }

    /// <summary>Los NPCs parados en un mapa. Vacío si no hay ninguno. <b>Es la lista viva del índice</b>: quien
    /// vaya a remover NPCs mientras recorre tiene que materializarla antes.</summary>
    public IReadOnlyList<Npc> NpcsOnMap(short map) =>
        _npcsPorMapa.TryGetValue(map, out var delMapa) ? delMapa : Array.Empty<Npc>();

    private void IndexarNpc(Npc npc)
    {
        if (!_npcsByPos.TryGetValue(npc.Pos, out var enElTile)) _npcsByPos[npc.Pos] = enElTile = new List<Npc>(1);
        enElTile.Add(npc);
        if (!_npcsPorMapa.TryGetValue(npc.Pos.Map, out var delMapa)) _npcsPorMapa[npc.Pos.Map] = delMapa = new List<Npc>();
        delMapa.Add(npc);
    }

    private void DesindexarNpc(Npc npc)
    {
        if (_npcsByPos.TryGetValue(npc.Pos, out var enElTile))
        {
            enElTile.Remove(npc);
            if (enElTile.Count == 0) _npcsByPos.Remove(npc.Pos);
        }
        if (_npcsPorMapa.TryGetValue(npc.Pos.Map, out var delMapa))
        {
            delMapa.Remove(npc);
            if (delMapa.Count == 0) _npcsPorMapa.Remove(npc.Pos.Map);
        }
    }

    public bool HasNpc(short charIndex) => _npcs.ContainsKey(charIndex);
    /// <summary>El NPC de ese CharIndex, o null. Es el diccionario que ya existe: buscarlo con un
    /// <c>FirstOrDefault</c> sobre los 5404 era recorrer el mundo para leer una clave.</summary>
    public Npc? NpcByIndex(short charIndex) => _npcs.GetValueOrDefault(charIndex);

    public Npc? NpcAt(WorldPos pos, short ignorarMascotasDe = 0)
    {
        if (!_npcsByPos.TryGetValue(pos, out var enElTile) || enElTile.Count == 0) return null;
        if (ignorarMascotasDe == 0) return enElTile[0];
        // Un hechizo ofensivo puede ver a la criatura que reapareció en la baldosa de la mascota.
        foreach (var npc in enElTile)
            if (npc.IsAlive && npc.OwnerCharIndex != ignorarMascotasDe) return npc;
        return null;
    }

    /// <summary>Send a prebuilt packet to every connected player (naive broadcast for the slice).</summary>
    public void Broadcast(byte[] packet)
    {
        foreach (var (_, p) in _players)
            p.Connection?.Send(packet);
        AlMapa?.Invoke(null, packet);
    }

    // --- Area-scoped visibility (ModAreas.bas). The world is tiled into 9×9 "areas"; a character sees
    // the 3×3 block of areas around its own (a 27×27 tile window). Two entities are mutually visible iff
    // their area-block coords differ by ≤1 on each axis — symmetric, and it only flips at block crossings.
    public const int AreaBlock = 9;

    public static bool InView(WorldPos a, WorldPos b) =>
        a.Map == b.Map
        && Math.Abs(a.X / AreaBlock - b.X / AreaBlock) <= 1
        && Math.Abs(a.Y / AreaBlock - b.Y / AreaBlock) <= 1;

    /// <summary>Connected players who can currently see <paramref name="pos"/>.</summary>
    public IEnumerable<Player> Observers(WorldPos pos)
    {
        foreach (var (_, p) in _players)
            if (InView(p.Pos, pos)) yield return p;
    }

    /// <summary>Send a packet only to players who can see <paramref name="pos"/> (optionally excluding one).</summary>
    public void BroadcastToObservers(WorldPos pos, byte[] packet, short exceptCharIndex = 0)
    {
        var aux = Auxiliar();
        JuntarBloques(pos, AreaBlock, AreaBlock, aux);
        foreach (var p in aux.ToArray())
            if (p.CharIndex != exceptCharIndex && InView(p.Pos, pos))
                p.Connection?.Send(packet);
        AlArea?.Invoke(pos, packet);
    }

    /// <summary>Lo que se manda a los que ven una baldosa, para el que lo mira de afuera: el espectador (ver
    /// <c>PacketDispatcher.ReenviarAlEspectador</c>).</summary>
    public Action<WorldPos, byte[]>? AlArea { get; set; }

    /// <summary>Avisos públicos de un mapa completo o, con null, de todo el mundo.</summary>
    public Action<short?, byte[]>? AlMapa { get; set; }

    /// <summary>Manda un paquete a TODOS los usuarios de un mapa, vean o no el tile (VB6
    /// <c>SendData(SendTarget.toMap, ...)</c> → <c>SendToMap</c>, modSendData.bas:515, que itera
    /// <c>ConnGroups(Map)</c> SIN filtro de área). Lo necesita <c>BlockPosition</c>: el cliente mantiene su
    /// propio mapa de bloqueos, así que una puerta que se abre le importa aunque esté del otro lado del pueblo.</summary>
    public void BroadcastToMap(short map, byte[] packet)
    {
        foreach (var (_, p) in _players)
            if (p.Pos.Map == map) p.Connection?.Send(packet);
        AlMapa?.Invoke(map, packet);
    }
}
