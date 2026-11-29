using CoverAO.Protocol;

namespace CoverAO.Server.Net;

/// <summary>
/// EL AGUA DEL RÍO EN LA BOTELLA. Sin la sed arriba de cero la energía no vuelve (<c>EfectosDeLaVuelta</c>: hambre y sed mayores a cero),
/// y sin energía no se pelea, así que el bot sin plata para la bebida quedaba en el pozo aunque comiera la fruta del bosque
/// (<see cref="JuntarFrutaAsync"/>): medido en la ronda 220 (29/11). La botella vacía (10 monedas, en el Vendedor General) se llena en
/// el agua de la baldosa clickeada y da 90 de sed por trago, y vuelve vacía (VB6 InvUsuario.bas:1770-1817). El bot que no tiene
/// compra una con <see cref="PlataParaLaBotella"/> o más, no la vende ni la guarda, y con sed y sin otra bebida toma del agua que
/// tenga a <see cref="RadioDelAgua"/> pasos.
/// </summary>
public sealed partial class Bot
{
    /// <summary>Con cuánta plata se compra la botella, y a cuántos pasos va a buscar el agua.</summary>
    public const int PlataParaLaBotella = 200, RadioDelAgua = 20;

    private const int ObjTypeBotellaVacia = 33, ObjTypeBotellaLlena = 34, EsperaDelAguaMs = 20_000;
    private long _proximaAgua;

    private bool EsBotella(short obj) => _entorno.Datos.Obj(obj) is { ObjType: ObjTypeBotellaVacia or ObjTypeBotellaLlena };
    private bool TieneBotella(SentidosDelBot s) => s.CuantoTiene(EsBotella) > 0;

    /// <summary>¿Compra la botella? Si no tiene y le sobra la plata.</summary>
    public static bool ComprarLaBotella(bool tieneBotella, int plata) => !tieneBotella && plata >= PlataParaLaBotella;

    /// <summary>En el mostrador: la botella vacía, si la vende y no tiene (ver la clase).</summary>
    private async Task<bool> ComprarLaBotellaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        if (!sentidos.Comerciando || !ComprarLaBotella(TieneBotella(sentidos), sentidos.Oro)) return false;
        if (sentidos.LoMejorDeLaVitrina(obj => _entorno.Datos.Obj(obj) is { ObjType: ObjTypeBotellaVacia } ? 1 : 0, sentidos.Oro)
            is not { } botella) return false;
        transporte.Mandar(Paquete(ClientPacketId.CommerceBuy, w => w.WriteByte(botella.Ranura).WriteInteger(1)));
        await Task.Delay(_rng.Next(600, 1_400), ct);
        if (!TieneBotella(sentidos)) return false;
        Console.WriteLine($"[bot {Nombre}] compra una botella en m{sentidos.Mapa}");
        return true;
    }

    /// <summary>Con sed y sin otra bebida, toma de la botella; vacía, la llena en el agua de cerca. Devuelve si se ocupó de esto.</summary>
    private async Task<bool> TomarDelAguaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        if (!sentidos.Vivo || _acompana is not null || sentidos.Comerciando || !TieneQueTomar(sentidos)
            || sentidos.Suma(BebidaPropia) > 0 || !TieneBotella(sentidos) || cerrada.IsCompleted || ct.IsCancellationRequested) return false;
        if (sentidos.CuantoTiene(o => _entorno.Datos.Obj(o) is { ObjType: ObjTypeBotellaLlena }) > 0)
        {
            int antes = sentidos.Sed;
            if (!Usar(transporte, sentidos, o => o.ObjType == ObjTypeBotellaLlena)) return false;
            await Task.Delay(_rng.Next(400, 800), ct);
            if (sentidos.Sed > antes) Console.WriteLine($"[bot {Nombre}] toma de la botella en m{sentidos.Mapa}: sed {sentidos.Sed}");
            return true;
        }
        long ahora = Environment.TickCount64;
        if (ahora < _proximaAgua) return false;
        _proximaAgua = ahora + EsperaDelAguaMs;
        if (_entorno.Mapas.DondeTrabajar(sentidos.Mapa, sentidos.Posicion, RadioDelAgua, agua: true) is not { } agua) return false;
        int mapa = sentidos.Mapa;
        var (x, y) = agua.Donde;
        if (agua.Pasos > 1 && !await IrHastaAsync(transporte, sentidos, mapa, x, y, cerrada, ct)) return true;
        if (sentidos.Mapa != mapa) return true;
        // EL CLIC SOBRE EL AGUA y después la botella: el servidor la llena con el agua de la última baldosa clickeada.
        transporte.Mandar(Paquete(ClientPacketId.LeftClick, w => w.WriteByte(x).WriteByte(y)));
        await Task.Delay(_rng.Next(300, 600), ct);
        if (!Usar(transporte, sentidos, o => o.ObjType == ObjTypeBotellaVacia)) return true;
        for (int espera = 0; espera < 8 && sentidos.CuantoTiene(o => _entorno.Datos.Obj(o) is { ObjType: ObjTypeBotellaLlena }) == 0; espera++)
            await Task.Delay(250, ct);
        _proximaAgua = 0;
        return true;
    }
}
