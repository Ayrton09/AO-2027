using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// SALIR DEL POZO CON LO QUE TIENE GUARDADO (pedido del tester, 28/11: "lo principal es buscar que no pierdan los bots"). En la base del
/// tester del 28/11, 47 de los 100 bots estaban así: con 0 a 5 monedas, nada en el banco y los 300 del préstamo ya pedidos, sin comida ni
/// bebida, con el hambre, la sed y la energía en cero, parados al lado del banquero o del de Comidas. Sin energía no se pelea, así que no
/// juntaban nada. Y en la bóveda tenían de todo: Flora, Gladiadora de nivel 20, una moneda y 74 Escudos de Plata +2 (a 14.000), 11
/// Escudos de Hierro +2 y 11 Cimitarras. Lo que no se pone va a la bóveda (<see cref="LoQueGuarda"/>), y de ahí no lo sacaba nada: ni la
/// subasta, que pide el depósito en oro. Murieron en promedio 106 veces, contra 30 del resto: cada muerte les saca la plata y lo puesto.
/// Con menos de <see cref="PlataDelPozo"/> y sin con qué comer o tomar, va al banquero, saca de la bóveda lo que más vale de lo que se
/// vende, y la venta (<see cref="IrDeComprasAsync"/>) hace el resto.
/// </summary>
public sealed partial class Bot
{
    /// <summary>Con menos que esto entre el oro y el banco, y sin con qué comer o tomar, vende lo de la bóveda.</summary>
    public const int PlataDelPozo = 100;

    /// <summary>Cuántas ranuras de la bóveda saca por vez, y cada cuánto lo vuelve a intentar.</summary>
    private const int RanurasParaVender = 4, EsperaDelPozoMs = 3 * 60_000;

    /// <summary>Hasta cuántos mapas va a buscar un banquero.</summary>
    private const int SaltosHastaElBanquero = 3;

    private long _proximoPozo;

    /// <summary>¿Está en el pozo? Poca plata y le falta la comida o la bebida.</summary>
    public static bool SinPlataParaComer(int plata, bool faltaComida, bool faltaBebida) =>
        plata < PlataDelPozo && (faltaComida || faltaBebida);

    /// <summary>
    /// LO QUE SACA DE LA BÓVEDA PARA VENDER: las ranuras que más valen de lo que <paramref name="seVende"/>, salvo las de un objeto que ya
    /// tiene encima (en la mochila se apilaría sobre el que lleva puesto, y vender la ranura entera se lo sacaría), hasta
    /// <paramref name="libres"/> y <see cref="RanurasParaVender"/>.
    /// </summary>
    public static List<(byte Ranura, short Obj, short Cantidad)> LoQueSacaParaVender(GameData datos,
        IEnumerable<(byte Ranura, short Obj, short Cantidad)> boveda, Func<short, bool> seVende, Func<short, bool> loTieneEncima, int libres)
    {
        var vistos = new HashSet<short>();
        return boveda.Where(b => b.Cantidad > 0 && seVende(b.Obj) && !loTieneEncima(b.Obj))
            .OrderByDescending(b => Comercio.PrecioDeVenta(datos.Obj(b.Obj), b.Cantidad))
            .Where(b => vistos.Add(b.Obj))
            .Take(Math.Max(0, Math.Min(libres, RanurasParaVender)))
            .ToList();
    }

    private bool FaltaComida(SentidosDelBot s) => s.Suma(ComidaPropia) < ComidaMinima;
    private bool FaltaBebida(SentidosDelBot s) => s.Suma(BebidaPropia) < BebidaMinima;

    /// <summary>Saca de la bóveda lo que va a vender (ver la clase). Devuelve si se ocupó de esto.</summary>
    private async Task<bool> VenderLoDeLaBovedaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        long ahora = Environment.TickCount64;
        // EL NOVATO TAMBIÉN: en la base del tester, Tulio, de nivel 15, estaba igual que los otros.
        if (!sentidos.Vivo || _acompana is not null || sentidos.Comerciando
            || ahora < _proximoPozo || cerrada.IsCompleted || ct.IsCancellationRequested
            || !SinPlataParaComer(PlataDe(sentidos), FaltaComida(sentidos), FaltaBebida(sentidos))) return false;
        int libres = GameLimits.MaxInventorySlots - sentidos.RanurasOcupadas().Count;
        if (libres <= 0) return false;
        // YA VIO LA BÓVEDA Y NO HAY NADA QUE VENDER: no vuelve a ir.
        List<(byte Ranura, short Obj, short Cantidad)> Que() => LoQueSacaParaVender(_entorno.Datos, sentidos.Boveda(),
            obj => EsBotin(sentidos, obj), obj => sentidos.CuantoTiene(o => o == obj) > 0, libres);
        if (sentidos.VecesQueVioLaBoveda > 0 && Que().Count == 0) return false;
        _proximoPozo = ahora + EsperaDelPozoMs;
        // SIN BANQUERO EN EL MAPA, AL MÁS CERCANO: en el 99 doce de ellos esperaban frente al Tabernero, a un mapa del banco de Rinkel.
        if (!TieneBanquero(sentidos.Mapa))
        {
            if (_entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, f => EsBanquero((short)f), null, Pisable(sentidos),
                                        SaltosHastaElBanquero) is not { } banco) return false;
            Console.WriteLine($"[bot {Nombre}] sin plata para comer: va al banquero de m{banco.Mapa} desde m{sentidos.Mapa}");
            if (!await IrHastaAsync(transporte, sentidos, banco.Mapa, banco.X, banco.Y, cerrada, ct, RadioDelBanquero)
                && sentidos.Mapa != banco.Mapa) return true;
            if (!TieneBanquero(sentidos.Mapa)) return true;
        }
        int mapa = sentidos.Mapa;
        bool SigueEnElBanco() => sentidos.Vivo && !cerrada.IsCompleted && !ct.IsCancellationRequested && sentidos.Mapa == mapa;
        if (!await AbrirElBancoAsync(transporte, sentidos, cerrada, ct, () => _acompana is not null) || !SigueEnElBanco()) return true;
        bool pidioAbrir = false;
        try
        {
            int vistas = sentidos.VecesQueVioLaBoveda;
            if (!(pidioAbrir = transporte.Mandar(Paquete(ClientPacketId.BankStart, _ => { })))) return true;
            for (int espera = 0; espera < 12 && sentidos.VecesQueVioLaBoveda == vistas && SigueEnElBanco(); espera++) await Task.Delay(250, ct);
            if (!SigueEnElBanco() || sentidos.VecesQueVioLaBoveda == vistas) return true;
            foreach (var (ranura, obj, cantidad) in Que())
            {
                if (!SigueEnElBanco()) return true;
                int antes = sentidos.CuantoTiene(o => o == obj);
                if (!transporte.Mandar(Paquete(ClientPacketId.BankExtractItem, w => w.WriteByte(ranura).WriteInteger(cantidad)))) return true;
                for (int espera = 0; espera < 12 && sentidos.CuantoTiene(o => o == obj) == antes && SigueEnElBanco(); espera++) await Task.Delay(250, ct);
                if (sentidos.CuantoTiene(o => o == obj) > antes)
                    Console.WriteLine($"[bot {Nombre}] sin plata para comer: saca de la bóveda {sentidos.CuantoTiene(o => o == obj) - antes} de obj {obj} para vender en m{mapa}");
                await Task.Delay(_rng.Next(400, 900), ct);
            }
        }
        finally
        {
            if (pidioAbrir && !cerrada.IsCompleted) transporte.Mandar(Paquete(ClientPacketId.BankEnd, _ => { }));
        }
        return true;
    }
}
