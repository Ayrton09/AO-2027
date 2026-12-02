using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// A DÓNDE SE LLEGA CAMINANDO desde alguna ciudad: las baldosas pisables (sin bloqueo ni agua) conectadas con el punto de
/// aparición de una ciudad, cruzando de mapa por las salidas. Lo usan el tesoro escondido y el jefe errante para no caer
/// donde no llega nadie: la data tiene criaturas en islas que sólo se alcanzan en barco y en pedazos de mapa sin entrada.
///
/// <para>Se calcula UNA vez, al arrancar, con el terreno como lo trae la data (las puertas cerradas cuentan como pared: el
/// tesoro y el jefe van a mapas de campo, no adentro de una casa). No cuenta barcos, pasajes ni runas: "a pie" es a pie. Un
/// byte por baldosa, sólo de los mapas a los que se llega: con la data de hoy, 363 mapas y unos 3,6 MB.</para>
/// </summary>
public sealed class AlcanceAPie
{
    private const int Lado = 100;
    private readonly Dictionary<int, bool[]> _porMapa = new();

    /// <summary>¿Se llega caminando a esta baldosa desde alguna ciudad?</summary>
    public bool Llega(int map, int x, int y) =>
        x >= 1 && y >= 1 && x <= Lado && y <= Lado && _porMapa.TryGetValue(map, out var b) && b[(y - 1) * Lado + (x - 1)];

    /// <summary>Cuántas baldosas alcanzables hay en total (para el log y los tests).</summary>
    public int Baldosas { get; private set; }

    public static AlcanceAPie Calcular(GameData data, IEnumerable<WorldPos> desde)
    {
        var r = new AlcanceAPie();
        var cola = new Queue<(int Map, int X, int Y)>();
        bool Pisable(int m, int x, int y) =>
            x >= 1 && y >= 1 && x <= Lado && y <= Lado && data.MapExists(m) && !data.IsBlockedTile(m, x, y) && !data.IsWater(m, x, y);
        bool Marcar(int m, int x, int y)
        {
            if (!r._porMapa.TryGetValue(m, out var b)) r._porMapa[m] = b = new bool[Lado * Lado];
            int i = (y - 1) * Lado + (x - 1);
            if (b[i]) return false;
            b[i] = true;
            r.Baldosas++;
            cola.Enqueue((m, x, y));
            return true;
        }
        // Un destino de salida o un punto de ciudad que cae en una baldosa no pisable (pasa: el original corre al que llega a la
        // legal más cercana) arranca desde lo pisable de alrededor.
        void Sembrar(int m, int x, int y)
        {
            if (Pisable(m, x, y)) { Marcar(m, x, y); return; }
            for (int radio = 1; radio <= 2; radio++)
                for (int dy = -radio; dy <= radio; dy++)
                    for (int dx = -radio; dx <= radio; dx++)
                        if (Pisable(m, x + dx, y + dy)) Marcar(m, x + dx, y + dy);
        }
        foreach (var p in desde) Sembrar(p.Map, p.X, p.Y);
        Span<(int, int)> vecinos = stackalloc (int, int)[4];
        while (cola.Count > 0)
        {
            var (m, x, y) = cola.Dequeue();
            if (data.MapExits.TryGetValue((m, x, y), out var salida)) { Sembrar(salida.DestMap, salida.DestX, salida.DestY); continue; }
            vecinos[0] = (x + 1, y); vecinos[1] = (x - 1, y); vecinos[2] = (x, y + 1); vecinos[3] = (x, y - 1);
            foreach (var (nx, ny) in vecinos)
            {
                if (nx < 1 || ny < 1 || nx > Lado || ny > Lado) continue;
                // Una baldosa de salida se pisa aunque el terreno la marque: es la puerta del mapa. Agua, no.
                bool esSalida = data.MapExits.ContainsKey((m, nx, ny)) && !data.IsWater(m, nx, ny);
                if (esSalida || Pisable(m, nx, ny)) Marcar(m, nx, ny);
            }
        }
        return r;
    }
}
