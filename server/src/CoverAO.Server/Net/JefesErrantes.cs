using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// LOS JEFES ERRANTES (regla de la casa <see cref="ServerIni.MinutosEntreJefes"/>; no existe en el original, Argentum 20 tiene
/// el Fénix). Cada tanto uno de los jefes del juego —las criaturas que la barra de vida trata como jefes, ver
/// <see cref="VidaDeLosJefes.EsJefe"/>— aparece en un mapa de campo de los más peligrosos y el server avisa a todos dónde. Si
/// nadie lo mata en <see cref="ServerIni.MinutosDelJefe"/> se va. No reaparece: es otro de los del mundo, no reemplaza a
/// ninguno, y suelta su botín de siempre.
///
/// <para>DÓNDE: los mapas de zona CAMPO se ordenan por la experiencia que da su criatura hostil más fuerte (sin contar
/// jefes), y el jefe cae en el cuarto más peligroso, al lado de un punto donde nacen criaturas: así queda en un lugar al que
/// se llega caminando y donde ya cazan los que tienen nivel para pelearlo, no en la puerta de un pueblo de novatos.</para>
/// </summary>
public sealed class JefesErrantes
{
    private readonly World _world;
    private readonly GameData _data;
    private readonly ServerIni _ini;
    private readonly NpcSystem _npcs;
    private readonly Random _rng;

    private List<NpcInfo>? _jefes;
    private List<(short Map, int X, int Y)>? _lugares;
    private long _proximoTick = -1;
    private Npc? _actual;

    /// <summary>A dónde se llega caminando (ver <see cref="Net.AlcanceAPie"/>). Lo pone Program al arrancar; sin él no se filtra.</summary>
    public AlcanceAPie? AlcanceAPie { get; set; }
    private long _venceTick;

    public JefesErrantes(World world, GameData data, ServerIni ini, NpcSystem npcs, Random? rng = null)
    {
        _world = world;
        _data = data;
        _ini = ini;
        _npcs = npcs;
        _rng = rng ?? new Random();
    }

    /// <summary>Las fichas que pueden salir de errantes. Para los tests.</summary>
    internal IReadOnlyList<NpcInfo> Candidatos { get { Aparecer(-1, soloArmar: true); return _jefes!; } }

    /// <summary>Los números de <c>JefesErrantes</c> que se ignoran: no existen, no son hostiles o no se pueden atacar.</summary>
    internal IReadOnlyList<int> Ignorados => _ini.JefesErrantes.Except(Candidatos.Select((c) => (int)c.Index)).ToList();

    /// <summary>Los lugares donde puede caer un jefe. Para los tests.</summary>
    internal IReadOnlyList<(short Map, int X, int Y)> Lugares => _lugares ??= LugaresPeligrosos();

    /// <summary>El jefe errante que anda suelto, o null.</summary>
    public Npc? Actual => _actual;

    private static long VueltasPorMinuto => 60_000 / GameLoop.TickMs;

    /// <summary>Una vuelta del loop, después de las criaturas (que son las que lo matan o lo hacen vencer).</summary>
    public void Tick(long tick)
    {
        if (_actual is { } jefe && (!jefe.IsAlive || _world.NpcByIndex(jefe.CharIndex) != jefe))
        {
            string donde = NombreDelMapa(jefe.Pos.Map);
            _world.Broadcast(ServerMessages.ConsoleMsg(tick >= _venceTick
                ? $"{jefe.Template.Name} se fue de {donde} sin que nadie lo derrotara."
                : $"¡{jefe.Template.Name} fue derrotado en {donde}!", PacketDispatcher.FuenteInfo));
            _actual = null;
        }
        int cada = _ini.MinutosEntreJefes;
        if (cada <= 0 || (_ini.VidaMinimaDeJefe <= 0 && _ini.JefesErrantes.Count == 0)) return;
        if (_proximoTick < 0) _proximoTick = tick + cada * VueltasPorMinuto;
        if (_actual is not null || tick < _proximoTick) return;
        _proximoTick = tick + cada * VueltasPorMinuto;
        if (!_world.Players.Any((p) => p.Connection is ClientSession { EsBot: false })) return;
        Aparecer(tick);
    }

    /// <summary>Hace aparecer un jefe ya, sin esperar el reloj. Lo usan los tests.</summary>
    internal Npc? Aparecer(long tick, bool soloArmar = false)
    {
        if (_actual is not null && !soloArmar) return _actual;
        // Sólo los jefes que el mundo YA tiene en algún mapa: la data trae fichas de evento que no están en ninguno —el Grinch,
        // el "Yeti trucho"— con botín que ningún mapa da, y un errante no tiene que inventar botín nuevo.
        // Con `JefesErrantes` en el Server.ini, esas fichas aunque no estén en ningún mapa: el host lo eligió. Sólo las que existen
        // y se pueden pelear —hostiles y atacables—: un mercader o un guardia "errante" se quedaría parado sin que nadie pueda
        // hacerle nada. Las demás se ignoran y el arranque las nombra (Ignorados).
        if (_jefes is null && _ini.JefesErrantes.Count > 0)
            _jefes = _ini.JefesErrantes.Select((n) => _data.Npc(n)).OfType<NpcInfo>().Where((t) => t.Hostile && t.Attackable).ToList();
        if (_jefes is null)
        {
            var enElMundo = _data.MapSpawns.Values.SelectMany((l) => l).Select((s) => s.NpcIndex).ToHashSet();
            _jefes = _data.Npcs.Values.Where((t) => EsFichaDeJefe(t) && enElMundo.Contains(t.Index)).OrderBy((t) => t.Index).ToList();
        }
        _lugares ??= LugaresPeligrosos();
        if (soloArmar || _jefes.Count == 0 || _lugares.Count == 0) return null;
        var ficha = _jefes[_rng.Next(_jefes.Count)];
        for (int intento = 0; intento < 10; intento++)
        {
            var (map, x, y) = _lugares[_rng.Next(_lugares.Count)];
            long vence = tick + _ini.MinutosDelJefe * VueltasPorMinuto;
            short ci = _npcs.SpawnErrante(ficha, new WorldPos(map, (byte)x, (byte)y), vence);
            if (ci == 0 || _world.NpcByIndex(ci) is not { } npc) continue;
            _actual = npc;
            _venceTick = vence;
            _world.Broadcast(ServerMessages.ConsoleMsg(
                $"¡{ficha.Name} apareció en {NombreDelMapa(map)}! Se va a quedar {_ini.MinutosDelJefe} minutos.", PacketDispatcher.FuenteInfo));
            return npc;
        }
        return null;
    }

    /// <summary>La misma regla que la barra de vida, sobre la ficha: hostil, da experiencia y llega a la vida mínima.</summary>
    private bool EsFichaDeJefe(NpcInfo t) =>
        _ini.VidaMinimaDeJefe > 0 && t.Hostile && t.GiveExp > 0 && t.MaxHp >= _ini.VidaMinimaDeJefe;

    /// <summary>Los puntos de aparición de los mapas de campo del cuarto más peligroso.</summary>
    private List<(short Map, int X, int Y)> LugaresPeligrosos()
    {
        var peligro = new List<(short Map, long Exp, List<(int X, int Y)> Puntos)>();
        bool elegidos = _ini.MapasDeJefes.Count > 0;
        foreach (var (map, spawns) in _data.MapSpawns)
        {
            // Los mapas del Server.ini (MapasDeJefes) si los hay —de la zona que sean—, si no los de campo; nunca los de MapasSinJefes.
            if (elegidos ? !_ini.MapasDeJefes.Contains(map) : !_data.MapZone(map).Equals("CAMPO", StringComparison.OrdinalIgnoreCase)) continue;
            if (_ini.MapasSinJefes.Contains(map)) continue;
            long max = 0;
            var puntos = new List<(int, int)>();
            foreach (var s in spawns)
            {
                if (_data.Npc(s.NpcIndex) is not { Hostile: true, GiveExp: > 0 } t || EsFichaDeJefe(t)) continue;
                if (s.X <= 0 || s.Y <= 0) continue;
                if (AlcanceAPie is { } alcance && !alcance.Llega(map, s.X, s.Y)) continue;   // una isla, un pedazo sin entrada
                max = Math.Max(max, t.GiveExp);
                puntos.Add((s.X, s.Y));
            }
            if (puntos.Count > 0) peligro.Add(((short)map, max, puntos));
        }
        // Con mapas elegidos a mano van todos; si no, el cuarto más peligroso.
        int cuantos = elegidos ? peligro.Count : Math.Max(Math.Min(10, peligro.Count), peligro.Count / 4);
        return peligro.OrderByDescending((m) => m.Exp).ThenBy((m) => m.Map).Take(cuantos)
            .SelectMany((m) => m.Puntos.Select((pt) => (m.Map, pt.X, pt.Y))).ToList();
    }

    private string NombreDelMapa(int map) => _data.MapName(map) is { Length: > 0 } n ? n : $"el mapa {map}";
}
