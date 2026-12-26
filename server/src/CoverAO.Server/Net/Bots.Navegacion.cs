using CoverAO.Protocol;
using CoverAO.Server.Game;
using CoverAO.Server.Data;

namespace CoverAO.Server.Net;

public sealed partial class Bot
{
    private bool SirveParaNavegar(SentidosDelBot s, short obj) =>
        _entorno.Datos.Obj(obj) is { IsBoat: true } barco && s.Nivel >= barco.MinLevel && s.Skill(GameLimits.SkillNavegacion) >= barco.MinSkill;

    internal byte Barco(SentidosDelBot s) => s.Ranura(i => SirveParaNavegar(s, i));

    private bool EsBarcoPropio(SentidosDelBot s, short obj) =>
        SirveParaNavegar(s, obj) && s.QueHayEn(Barco(s)) == obj;

    // Al reiniciar puede quedar en el banco una compra que el bot ya no recuerda.
    private (byte Ranura, short Obj)? BarcoEnLaBoveda(SentidosDelBot s)
    {
        foreach (var (ranura, obj, cantidad) in s.Boveda())
            if (cantidad > 0 && SirveParaNavegar(s, obj)) return (ranura, obj);
        return null;
    }

    private bool LeFaltaBarco(SentidosDelBot s) =>
        Barco(s) == 0 && !_porRetirar.Any(i => SirveParaNavegar(s, i)) && BarcoEnLaBoveda(s) is null;

    internal bool ConvieneElBarco(SentidosDelBot s, ServerMessages.FilaDeSubasta lote, int disponible) =>
        SirveParaNavegar(s, lote.Objeto) && LeFaltaBarco(s)
        && LeConvieneLaSubasta(lote, ValorDeMercado(_entorno.Datos, lote.Objeto), Nombre, disponible, permiteProductor: true);

    // Sólo para atajos y trayectos sin solución a pie. Cada cambio de medio cuesta
    // varios pasos para preferir un puente cercano. Sin destino busca la primera costa.
    internal static List<(byte X, byte Y)>? RutaPorAgua(GameData datos, int mapa, (byte X, byte Y) desde,
        (byte X, byte Y)? destino, int margen, IReadOnlySet<(byte X, byte Y)> evitar,
        IReadOnlySet<(byte X, byte Y)> ocupadas, int presupuesto, bool salida = false, bool recoger = false,
        Navegante? mapas = null)
    {
        // UNA SALIDA, VARIAS BALDOSAS. Del islote (53,10) del 23 no se puede pisar (92,7) sin cruzar otra
        // salida. La de (92,8) lleva a la misma zona del 24. Con varias metas se busca por costo acumulado:
        // la distancia a la primera puerta puede sobrestimar lo que falta hasta las demás.
        var hermana = salida && destino is { } puerta ? mapas?.HermanasDe(mapa, puerta)?.EsHermana : null;
        int Distancia((byte X, byte Y) p) => destino is { } d
            ? Math.Max(0, Math.Abs(p.X - d.X) + Math.Abs(p.Y - d.Y) - margen) : 0;
        var abiertos = new PriorityQueue<((byte X, byte Y) Punto, int Costo), int>();
        var vistos = new Dictionary<(byte X, byte Y), ((byte X, byte Y) Anterior, int Costo)> { [desde] = (desde, 0) };
        abiertos.Enqueue((desde, 0), 0);
        while (abiertos.TryDequeue(out var actual, out _))
        {
            var p = actual.Punto;
            if (vistos[p].Costo != actual.Costo) continue;
            bool agua = datos.IsWater(mapa, p.X, p.Y);
            if ((!agua || recoger) && (Distancia(p) == 0 || (p != desde && hermana?.Invoke(p.X, p.Y) == true)))
            {
                var camino = new List<(byte X, byte Y)>();
                for (; p != desde; p = vistos[p].Anterior) camino.Add(p);
                camino.Reverse();
                return camino;
            }
            for (byte rumbo = 1; rumbo <= 4; rumbo++)
            {
                var (dx, dy) = SentidosDelBot.Paso(rumbo);
                int x = p.X + dx, y = p.Y + dy;
                if (x < GameLimits.MinXBorder || x > GameLimits.MaxXBorder ||
                    y < GameLimits.MinYBorder || y > GameLimits.MaxYBorder) continue;
                var n = ((byte)x, (byte)y);
                bool mar = datos.IsWater(mapa, x, y);
                int costo = actual.Costo + (agua == mar ? 1 : 6);
                int estimado = costo + (hermana is null ? Distancia(n) : 0);
                if (estimado > presupuesto || (vistos.TryGetValue(n, out var v) && v.Costo <= costo)
                    || evitar.Contains(n) || ocupadas.Contains(n) || datos.IsBlockedTile(mapa, x, y)
                    || (datos.MapExits.ContainsKey((mapa, x, y)) && !(salida && !mar && (n == destino || hermana?.Invoke(x, y) == true)))) continue;
                vistos[n] = (p, costo);
                abiertos.Enqueue((n, costo), estimado);
            }
        }
        return null;
    }

    private async Task<bool> PrepararPasoAsync(TransporteDeBot t, SentidosDelBot s, bool agua, CancellationToken ct)
    {
        if (s.Navegando == agua) return true;
        byte slot = Barco(s);
        if (slot == 0 || !t.Mandar(Paquete(ClientPacketId.UseItem, w => w.WriteByte(slot)))) return false;
        // El servidor puede rechazar el uso. Nunca predecir el cambio de medio.
        for (int i = 0; i < 25 && s.Navegando != agua; i++) await Task.Delay(40, ct);
        return s.Navegando == agua;
    }

    private bool BotinNavegable(SentidosDelBot s, (byte X, byte Y) punto)
    {
        if (!_entorno.Datos.IsWater(s.Mapa, punto.X, punto.Y)) return true;
        var pila = s.MontonEnElPiso(punto);
        return _entorno.Datos.Obj(pila.Obj) is { } o
            && (o.IsGold || o.IsMagicItem || MaterialDeTransformacion(o) || (long)o.Value * pila.Cantidad >= 500)
            && Barco(s) != 0;
    }

    // Viaje corto al botín o rescate tras una interrupción, incluso al reconectar.
    internal async Task<bool> CostaOBotinAsync(TransporteDeBot t, SentidosDelBot s, (byte X, byte Y)? objetivo, CancellationToken ct)
    {
        var mapa = s.Mapa;
        var datos = _entorno.Datos;
        var evitar = new HashSet<(byte X, byte Y)>();
        bool vivo = s.Vivo;
        for (int intento = 0; intento < 3; intento++)
        {
            var pasos = RutaPorAgua(datos, mapa, s.Posicion, objetivo, 0, evitar, s.BaldosasOcupadas(),
                objetivo == null ? 200 : RadioDeBotin * 2 + 5, recoger: objetivo != null);
            if (pasos == null) return false;
            foreach (var punto in pasos)
            {
                var desde = s.Posicion;
                int dx = punto.X - desde.X, dy = punto.Y - desde.Y;
                if (s.Mapa != mapa || s.Vivo != vivo || Math.Abs(dx) + Math.Abs(dy) != 1) return false;
                if (objetivo != null && (s.EnElPiso(objetivo.Value) == 0 ||
                    ArrimaAlPeligroAlBotin(desde, punto, LoQueLoHaceHuirALaVista(s)))) return false;
                if (!await PrepararPasoAsync(t, s, datos.IsWater(mapa, punto.X, punto.Y), ct)) return false;
                var paso = await UnPasoHaciaAsync(t, s, dx, dy, ct, deMuerto: !vivo, puedeSalir: true);
                if (paso == Paso.SinConexion || (objetivo != null && paso == Paso.Urgencia)) return false;
                if (s.Posicion != punto) { evitar.Add(punto); break; }
            }
            if (s.Mapa != mapa) return false;
            if (objetivo is { } meta)
            {
                if (s.Posicion == meta) return true;
            }
            else if (!datos.IsWater(mapa, s.Posicion.X, s.Posicion.Y))
                return await PrepararPasoAsync(t, s, false, ct);
        }
        return false;
    }
}
