using CoverAO.Protocol;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// LA FRUTA DEL BOSQUE (pedido del tester, 28/11: "lo que tienen que entender los bots es que comida pueden encontrar en el bosque").
/// Las manzanas, las sandías y las bananas que puso el mapa se juntan y vuelven a los diez minutos (<see cref="FrutaQueVuelve"/>). Son
/// objetos fijos: el cliente las dibuja de su copia del mapa y el servidor no las manda, así que el bot no las ve en el piso
/// (<see cref="LevantarBotinAsync"/>) y las saca de la data, como el pescador saca el agua. Va a buscarlas cuando le falta comida y, o
/// está sin plata para comprarla (<see cref="PlataDelPozo"/>), o tiene una a <see cref="RadioDeFrutaDePaso"/> pasos en el mapa donde está.
/// Sin plata, la busca hasta <see cref="SaltosHastaLaFruta"/> mapas, por donde no hay peligro.
/// </summary>
public sealed partial class Bot
{
    /// <summary>A cuántos pasos se desvía por una fruta teniendo plata, y a cuántos la busca en el mapa sin plata.</summary>
    public const int RadioDeFrutaDePaso = 12, RadioDeFrutaSinPlata = 60;

    /// <summary>Hasta cuántos mapas va a buscarla sin plata, y cada cuánto lo vuelve a intentar. Desde Rinkel la más cercana a la que se
    /// llega está a 7 (el Arroyo de Nix, que además tiene agua para la botella), y desde el Puerto a 4: con 3, en la ronda 223 (29/11)
    /// nueve bots dijeron 174 veces que no había. Con el hambre en cero no se muere, así que el viaje largo no le cuesta.</summary>
    private const int SaltosHastaLaFruta = 8, EsperaDeLaFrutaMs = 60_000;

    private long _proximaFruta;
    private readonly HashSet<int> _sinFrutaAvisado = new();

    /// <summary>Las baldosas que ya juntó (o encontró vacías), hasta cuándo no vuelve a mirarlas.</summary>
    private readonly Dictionary<(int Mapa, byte X, byte Y), long> _frutaJuntada = new();

    /// <summary>¿Va a buscar fruta? Le falta comida y, o no tiene plata para comprarla, o la tiene a mano.</summary>
    public static bool VaPorLaFruta(bool faltaComida, int plata, int pasosHastaLaFruta) =>
        faltaComida && (plata < PlataDelPozo || pasosHastaLaFruta <= RadioDeFrutaDePaso);

    /// <summary>
    /// ¿NO LE ALCANZA PARA LA COMIDA QUE LE FALTA? Con menos de <see cref="PlataDelPozo"/>, y menos de lo que cuesta llegar a la comida
    /// mínima (<paramref name="loQueCuesta"/>, ver <see cref="ReservaPara"/>) o con la misma plata con la que ya no le alcanzó en un
    /// mostrador (<paramref name="laQueNoAlcanzo"/>, ver <see cref="VuelveAlMostrador"/>), que no lo deja volver a comprar. La compra de
    /// pociones aparta lo de la comida mínima, y con lo que quedaba el bot se iba a juntar fruta lejos: Tulio (clérigo de 92 de vida, 302
    /// monedas del préstamo) en `suramei0912d` compró pociones en el Alquimista de Rinkel y dijo seis veces "sin plata para comer: va a
    /// buscar fruta a m27", a cuatro mapas; en `tulio0912e`, ninguna.
    /// </summary>
    public static bool NoLeAlcanzaParaLaComida(int plata, int loQueCuesta, int laQueNoAlcanzo) =>
        plata < PlataDelPozo && (plata < loQueCuesta || !VuelveAlMostrador(plata, laQueNoAlcanzo));

    private bool EsFrutaDelMapa(int obj) => _entorno.Datos.Obj(obj) is { IsFood: true, IsPickable: true };

    /// <summary>La fruta del mapa más cercana a la que se llega, que no juntó en los últimos diez minutos, a <paramref name="radio"/> pasos.</summary>
    private ((byte X, byte Y) Donde, int Pasos)? FrutaMasCercana(SentidosDelBot s, int radio)
    {
        if (!_entorno.Datos.MapObjects.TryGetValue(s.Mapa, out var objetos)) return null;
        long ahora = Environment.TickCount64;
        var yo = s.Posicion;
        foreach (var o in objetos.Where(o => EsFrutaDelMapa(o.ObjIndex))
                     .Select(o => (Donde: ((byte X, byte Y))((byte)o.X, (byte)o.Y), Pasos: Math.Abs(o.X - yo.X) + Math.Abs(o.Y - yo.Y)))
                     .Where(o => o.Pasos <= radio && !(_frutaJuntada.TryGetValue((s.Mapa, o.Donde.X, o.Donde.Y), out var hasta) && ahora < hasta))
                     .OrderBy(o => o.Pasos))
            if (o.Pasos == 0 || _entorno.Mapas.HayComoLlegar(s.Mapa, yo, o.Donde, 0) is not null) return o;
        return null;
    }

    /// <summary>Va a juntar fruta (ver la clase). Devuelve si se ocupó de esto.</summary>
    private async Task<bool> JuntarFrutaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        long ahora = Environment.TickCount64;
        if (!sentidos.Vivo || _acompana is not null || sentidos.Comerciando || ahora < _proximaFruta || !FaltaComida(sentidos)
            || cerrada.IsCompleted || ct.IsCancellationRequested
            || sentidos.RanurasOcupadas().Count >= GameLimits.MaxInventorySlots) return false;
        int plata = PlataDe(sentidos);
        bool pobre = NoLeAlcanzaParaLaComida(plata, ReservaPara(sentidos, comida: true, bebida: false), _plataQueNoAlcanzo);
        var fruta = FrutaMasCercana(sentidos, pobre ? RadioDeFrutaSinPlata : RadioDeFrutaDePaso);
        if (fruta is null)
        {
            // SIN PLATA Y SIN FRUTA EN ESTE MAPA, A OTRO: ver la clase.
            if (!pobre) return false;
            _proximaFruta = ahora + EsperaDeLaFrutaMs;
            // NI EN LA ZONA DE NOVATOS, que pasado el 15 no le sirve: en la ronda 224 dos fueron a buscarla al Dungeon Newbie (37).
            int nivel = sentidos.Nivel;
            bool MapaSirve(int m) => nivel <= GameLimits.NewbieMaxLevel
                                     || !string.Equals(_entorno.Datos.MapZone(m)?.Trim(), "NEWBIE", StringComparison.OrdinalIgnoreCase);
            if (_entorno.Mapas.DondeSeTrabaja(sentidos.Mapa, false, EsFrutaDelMapa, sentidos.Posicion, MapaSirve, CruzaSinPeligro(sentidos),
                                              SaltosHastaLaFruta) is not { } lejos || lejos.Mapa == sentidos.Mapa)
            {
                if (_sinFrutaAvisado.Add(sentidos.Mapa))
                    Console.WriteLine($"[bot {Nombre}] sin plata para comer: no hay fruta a {SaltosHastaLaFruta} mapas de m{sentidos.Mapa}");
                return false;
            }
            Console.WriteLine($"[bot {Nombre}] sin plata para comer: va a buscar fruta a m{lejos.Mapa} desde m{sentidos.Mapa}");
            await IrHastaAsync(transporte, sentidos, lejos.Mapa, lejos.X, lejos.Y, cerrada, ct, 2);
            return true;
        }
        if (!VaPorLaFruta(true, plata, fruta.Value.Pasos)) return false;
        _proximaFruta = ahora + EsperaDeLaFrutaMs / 4;
        var (x, y) = fruta.Value.Donde;
        int mapa = sentidos.Mapa;
        if (fruta.Value.Pasos > 0 && !await IrHastaAsync(transporte, sentidos, mapa, x, y, cerrada, ct, tolerancia: 0)) return true;
        if (sentidos.Mapa != mapa || sentidos.Posicion != (x, y)) return true;
        // Juntada o vacía, la baldosa no vuelve a dar hasta que vuelva la fruta.
        _frutaJuntada[(mapa, x, y)] = Environment.TickCount64 + FrutaQueVuelve.MinutosParaVolver * 60_000L;
        int antes = sentidos.Suma(ComidaPropia);
        transporte.Mandar(Paquete(ClientPacketId.PickUp, _ => { }));
        for (int espera = 0; espera < 8 && sentidos.Suma(ComidaPropia) == antes; espera++) await Task.Delay(250, ct);
        if (sentidos.Suma(ComidaPropia) > antes)
            Console.WriteLine($"[bot {Nombre}] junta fruta en m{mapa} ({x},{y}): {sentidos.Suma(ComidaPropia) - antes} de comida");
        return true;
    }
}
