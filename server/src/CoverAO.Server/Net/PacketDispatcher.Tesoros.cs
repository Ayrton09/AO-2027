using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// LOS TESOROS ESCONDIDOS (regla de la casa <see cref="ServerIni.MinutosEntreTesoros"/>; no existe en el original, Argentum 20
/// lo tiene). Cada tanto aparece un Cofre Cerrado al lado de un punto donde nacen criaturas de un mapa de campo, el server
/// avisa a todos en qué mapa está y el primero que le hace doble clic se lleva oro al azar y, con poca probabilidad, un
/// objeto de la tabla del drop global. Si nadie lo abre a tiempo se pierde.
///
/// <para>El cofre va al suelo COMÚN, no al decorado fijo: el fijo no se le manda al cliente (lo dibuja de su mapN.json), así que
/// el que llegaba después del aviso no lo veía. Para que un reinicio no deje cofres huérfanos que nadie sabe abrir, el guardado
/// del suelo los saltea (ver <see cref="EsCofreDelTesoro"/>). Al reiniciar, el tesoro que estaba se pierde y el reloj arranca de
/// nuevo. No se puede levantar: los dos cofres son <c>Agarrable=1</c>.</para>
///
/// <para>El lugar sale de los puntos de aparición de criaturas hostiles que dan experiencia de los mapas de zona CAMPO, y
/// sólo de los que se alcanzan CAMINANDO desde una ciudad (<see cref="Net.AlcanceAPie"/>): la data tiene criaturas en islas a
/// las que se llega sólo en barco y en pedazos de mapa sin entrada, y un tesoro ahí no lo encuentra nadie.</para>
/// </summary>
public sealed partial class PacketDispatcher
{
    /// <summary>Los dos estados del cofre del <c>obj.dat</c> (<c>ObjType</c> 7, contenedor, que el original no usa).</summary>
    internal const short CofreCerrado = 11, CofreAbierto = 10;


    private WorldPos? _tesoro;
    private long _tesoroVenceTick;
    private long _proximoTesoroTick = -1;
    private WorldPos? _cofreAbierto;
    private long _cofreAbiertoSeVaTick;
    private List<(short Map, int X, int Y)>? _lugaresDeTesoro;

    /// <summary>A dónde se llega caminando (ver <see cref="Net.AlcanceAPie"/>). Lo pone Program al arrancar; sin él no se filtra.</summary>
    internal AlcanceAPie? AlcanceAPie { get; set; }

    /// <summary>Para los tests: soltar el tesoro actual sin abrirlo, para esconder otro.</summary>
    internal void OlvidarTesoro() => _tesoro = null;

    /// <summary>Dónde está el tesoro ahora, o null. Para los tests y el panel.</summary>
    internal WorldPos? TesoroActual => _tesoro;

    private static long VueltasPorMinuto => 60_000 / GameLoop.TickMs;

    /// <summary>Una vuelta del loop: hace aparecer, vencer y retirar el cofre. Corre en el hilo del juego.</summary>
    public void TickDeTesoros(long tick)
    {
        if (_cofreAbierto is { } abierto && tick >= _cofreAbiertoSeVaTick)
        {
            QuitarCofre(abierto);
            _cofreAbierto = null;
        }
        int cada = _ini.MinutosEntreTesoros;
        if (cada <= 0) return;
        if (_tesoro is { } t && tick >= _tesoroVenceTick)
        {
            QuitarCofre(t);
            _tesoro = null;
            _world.Broadcast(ServerMessages.ConsoleMsg($"Nadie encontró el tesoro de {NombreDelMapa(t.Map)} y se perdió.", FuenteServidor));
        }
        if (_proximoTesoroTick < 0) _proximoTesoroTick = tick + cada * VueltasPorMinuto;
        if (_tesoro is not null || tick < _proximoTesoroTick) return;
        _proximoTesoroTick = tick + cada * VueltasPorMinuto;
        // Sin nadie de carne y hueso conectado no tiene sentido esconderlo: se perdería sin que nadie lo vea.
        if (!_world.Players.Any((p) => p.Connection is ClientSession { EsBot: false })) return;
        EsconderTesoro(tick);
    }

    /// <summary>Esconde un tesoro ya, sin esperar el reloj. Lo usan los tests (y podría usarlo un comando de GM).</summary>
    internal WorldPos? EsconderTesoro(long tick)
    {
        if (_tesoro is not null) return _tesoro;
        _lugaresDeTesoro ??= LugaresDeTesoro();
        if (_lugaresDeTesoro.Count == 0) return null;
        for (int intento = 0; intento < 20; intento++)
        {
            var (map, x, y) = _lugaresDeTesoro[_rng.Next(_lugaresDeTesoro.Count)];
            if (BaldosaParaElCofre(new WorldPos(map, (byte)x, (byte)y)) is not { } pos) continue;
            _world.SetGround(pos, CofreCerrado, 1);
            _world.BroadcastToObservers(pos, ServerMessages.ObjectCreate(pos.X, pos.Y, CofreCerrado, 1));
            _tesoro = pos;
            _tesoroVenceTick = tick + _ini.MinutosDelTesoro * VueltasPorMinuto;
            _world.Broadcast(ServerMessages.ConsoleMsg(
                $"¡Apareció un tesoro escondido en {NombreDelMapa(map)}! El primero que lo encuentre se lo lleva.", FuenteServidor));
            return pos;
        }
        return null;
    }

    /// <summary>Los puntos de aparición de criaturas hostiles que dan experiencia, en mapas de campo.</summary>
    private List<(short Map, int X, int Y)> LugaresDeTesoro()
    {
        var lugares = new List<(short, int, int)>();
        foreach (var (map, spawns) in _data.MapSpawns)
        {
            // Los mapas: los del Server.ini (MapasDeTesoros) si los hay, si no los de campo; y nunca los de MapasSinTesoros.
            bool elegible = _ini.MapasDeTesoros.Count > 0
                ? _ini.MapasDeTesoros.Contains(map)
                : _data.MapZone(map).Equals("CAMPO", StringComparison.OrdinalIgnoreCase);
            if (!elegible || _ini.MapasSinTesoros.Contains(map)) continue;
            foreach (var s in spawns)
                if (_data.Npc(s.NpcIndex) is { Hostile: true, GiveExp: > 0 } && s.X > 0 && s.Y > 0 && (AlcanceAPie?.Llega(map, s.X, s.Y) ?? true))
                    lugares.Add(((short)map, s.X, s.Y));
        }
        return lugares;
    }

    /// <summary>Una baldosa libre cerca del punto: pisable, sin agua, sin nada encima y fuera de zona segura.</summary>
    private WorldPos? BaldosaParaElCofre(WorldPos cerca)
    {
        for (int radio = 1; radio <= 4; radio++)
            for (int intento = 0; intento < 6; intento++)
            {
                int x = cerca.X + _rng.Next(-radio, radio + 1), y = cerca.Y + _rng.Next(-radio, radio + 1);
                if (x < GameLimits.MinXBorder || x > GameLimits.MaxXBorder || y < GameLimits.MinYBorder || y > GameLimits.MaxYBorder) continue;
                var pos = new WorldPos(cerca.Map, (byte)x, (byte)y);
                if (_data.IsBlockedTile(pos.Map, x, y) || _data.IsWater(pos.Map, x, y) || _data.IsSafeZone(pos.Map, x, y)) continue;
                if (_world.HayAlgoEnElSuelo(pos) || _world.PlayerAt(pos) is not null || _world.NpcAt(pos) is not null) continue;
                if (_data.MapExits.ContainsKey((pos.Map, x, y))) continue;   // pisarla te sacaría del mapa antes de abrirlo
                if (AlcanceAPie is { } alcance && !alcance.Llega(pos.Map, x, y)) continue;
                return pos;
            }
        return null;
    }

    /// <summary>¿Este cofre cerrado es el tesoro? Los Cofres Cerrados que trae algún mapa no son tesoros y no se abren.</summary>
    private bool EsElTesoro(WorldPos pos) => _tesoro is { } t && t == pos;

    /// <summary>Doble clic sobre el tesoro: el que llega primero se lleva el oro y, si toca, el objeto.</summary>
    private void AbrirTesoro(ClientSession session, Player p, WorldPos pos)
    {
        int dx = p.Pos.X - pos.X, dy = p.Pos.Y - pos.Y;
        if (dx * dx + dy * dy > 4) { session.Send(ServerMessages.LocaleMsg(8)); return; }   // "Estás muy lejos."
        if (!p.IsAlive) { session.Send(ServerMessages.LocaleMsg(77)); return; }
        _tesoro = null;

        // El oro entra como todo el que entra: hasta el tope de MaxOro (el resto se pierde, como en el original).
        long oro = (long)_rng.Next(_ini.OroDelTesoroMinimo, _ini.OroDelTesoroMaximo + 1) * Math.Max(1, _ini.Oro);
        if (oro > 0)
        {
            long entra = Math.Min(oro, Math.Max(0, MaxOro - p.Gold));
            p.Gold = (int)Math.Min((long)p.Gold + oro, MaxOro);
            session.Send(ServerMessages.UpdateGold(p.Gold));
            session.Send(ServerMessages.ConsoleMsg(entra == oro
                ? $"Abriste el tesoro: tenía {oro} monedas de oro."
                : $"Abriste el tesoro: tenía {oro} monedas de oro, pero sólo te entraron {entra} (no podés llevar más).", FuenteInfo));
        }
        string premio = "";
        if (_ini.ProbabilidadObjetoDelTesoro > 0 && _rng.Next(100) < _ini.ProbabilidadObjetoDelTesoro
            && ObjetoDelTesoro() is int objeto && objeto > 0
            && FindFreeGround(pos, (short)objeto, 1) is { } donde)
        {
            DejarEnElPiso(donde, (short)objeto, 1);
            premio = _data.Obj(objeto)?.Name ?? "";
            session.Send(ServerMessages.ConsoleMsg($"¡Y adentro había {premio}! Quedó en el piso, al lado del cofre.", FuenteInfo));
        }

        if (_cofreAbierto is { } otro && otro != pos) QuitarCofre(otro);   // con tesoros muy seguidos, el abierto de antes se va ya
        _world.SetGround(pos, CofreAbierto, 1);
        _world.BroadcastToObservers(pos, ServerMessages.ObjectCreate(pos.X, pos.Y, CofreAbierto, 1));
        _cofreAbierto = pos;
        _cofreAbiertoSeVaTick = _loop.Tick + _ini.SegundosDelCofreAbierto * 1000L / GameLoop.TickMs;
        _world.Broadcast(ServerMessages.ConsoleMsg(premio.Length > 0
            ? $"¡{p.Name} encontró el tesoro de {NombreDelMapa(pos.Map)}, y tenía {premio}!"
            : $"¡{p.Name} encontró el tesoro de {NombreDelMapa(pos.Map)}!", FuenteServidor));
    }

    private void QuitarCofre(WorldPos pos)
    {
        if (!_world.TryGetGround(pos, out var hay) || (hay.ObjIndex != CofreCerrado && hay.ObjIndex != CofreAbierto)) return;
        _world.RemoveGround(pos);
        _world.BroadcastToObservers(pos, ServerMessages.ObjectDelete(pos.X, pos.Y));
    }

    /// <summary>Qué objeto trae el tesoro: uno de los del Server.ini (<c>ObjetosDelTesoro</c>, por peso) si los hay —sólo los que
    /// existen en la data—, si no uno de la tabla del drop global. 0 = ninguno.</summary>
    private int ObjetoDelTesoro()
    {
        var propios = ObjetosPropiosValidos();
        if (propios.Count > 0)
        {
            long tirada = _rng.NextInt64(propios.Sum((o) => (long)o.Peso));
            foreach (var (obj, peso) in propios) { if (tirada < peso) return obj; tirada -= peso; }
            return propios[^1].Objeto;
        }
        if (_data.PesoTotalDropGlobal <= 0) return 0;
        return _data.DropGlobalPara(_rng.Next(_data.PesoTotalDropGlobal))?.ObjIndex ?? 0;
    }

    /// <summary>Los objetos de <c>ObjetosDelTesoro</c> que sirven de premio: existen en la data, se pueden levantar y no son oro
    /// suelto (el oro ya lo da el tesoro). Los demás se ignoran y el arranque los nombra.</summary>
    internal IReadOnlyList<(int Objeto, int Peso)> ObjetosPropiosValidos() =>
        _ini.ObjetosDelTesoro.Where((o) => _data.Obj(o.Objeto) is { IsPickable: true, IsGold: false }).ToList();

    /// <summary>Los de <c>ObjetosDelTesoro</c> que se ignoran (para el aviso del arranque).</summary>
    internal IReadOnlyList<int> ObjetosDelTesoroIgnorados =>
        _ini.ObjetosDelTesoro.Select((o) => o.Objeto).Except(ObjetosPropiosValidos().Select((o) => o.Objeto)).ToList();

    /// <summary>Cuántos lugares tiene hoy el tesoro (para el log del arranque).</summary>
    internal int LugaresDeTesoroDisponibles => (_lugaresDeTesoro ??= LugaresDeTesoro()).Count;

    /// <summary>¿Es el cofre del tesoro (cerrado o recién abierto)? El guardado del suelo lo saltea.</summary>
    internal bool EsCofreDelTesoro(WorldPos pos) => (_tesoro is { } t && t == pos) || (_cofreAbierto is { } a && a == pos);

    private string NombreDelMapa(int map) => _data.MapName(map) is { Length: > 0 } n ? n : $"el mapa {map}";
}
