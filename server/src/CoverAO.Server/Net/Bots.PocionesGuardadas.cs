using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// LAS POCIONES DE LA BÓVEDA, ANTES QUE COMPRARLAS. Con más de <see cref="RojasQueGuarda"/> rojas (o <see cref="AzulesQueGuarda"/> azules)
/// encima, el bot guarda la mitad en la bóveda (<see cref="LoQueGuarda"/>), y de ahí no las sacaba nunca: cuando le faltaban, iba al
/// Alquimista y las volvía a comprar. En la base del tester del 28/11 había 81.769 rojas guardadas entre los 100 bots, casi todas del
/// botín de otros bots: Ines tenía 27.945, Celia 23.695, Cosme 18.575 y Flora 17.893, con una moneda encima. A 20 cada una, son más de
/// un millón y medio que se volvían a pagar. En un mapa con banquero, si le faltan (<see cref="FaltanPociones"/>, o la mitad de las
/// azules que quiere el que usa maná) y en la bóveda hay, saca hasta las que quiere.
/// </summary>
public sealed partial class Bot
{
    private const int EsperaDeLasPocionesGuardadasMs = 90_000;
    private long _proximasPocionesGuardadas;

    /// <summary>Cuántas saca: hasta llegar a las que quiere, con lo que haya en la bóveda.</summary>
    public static int PocionesParaSacar(int propias, int quiere, int enLaBoveda) => Math.Clamp(quiere - propias, 0, Math.Max(0, enLaBoveda));

    /// <summary>¿La ficha es una poción de ese subtipo que se guarda (la de novato no va a la bóveda)?</summary>
    private bool EsPocionGuardable(short obj, int subTipo) =>
        _entorno.Datos.Obj(obj) is { IsPotion: true, DropsOnDeath: true, IsNewbie: false } p && p.SubType == subTipo;

    /// <summary>Lo que saca de cada tipo: (subtipo, cuántas). Vacío si no le falta nada o en la bóveda no hay.</summary>
    private List<(int SubTipo, int Cuantas)> PocionesQueSaca(SentidosDelBot s)
    {
        var boveda = s.Boveda();
        int EnLaBoveda(int subTipo) => boveda.Where(b => EsPocionGuardable(b.Obj, subTipo)).Sum(b => b.Cantidad);
        var saca = new List<(int, int)>();
        int rojas = s.Suma(PocionPropia);
        if (FaltanPociones(rojas) && PocionesParaSacar(rojas, PocionesQueQuiere, EnLaBoveda(3)) is var r and > 0) saca.Add((3, r));
        int azules = s.Suma(PocionDeManaPropia);
        if (s.UsaMana && azules < PocionesDeManaQueQuiere / 2
            && PocionesParaSacar(azules, PocionesDeManaQueQuiere, EnLaBoveda(4)) is var a and > 0) saca.Add((4, a));
        return saca;
    }

    /// <summary>Saca de la bóveda las pociones que le faltan (ver la clase). Devuelve si se ocupó de esto.</summary>
    private async Task<bool> SacarLasPocionesDeLaBovedaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        long ahora = Environment.TickCount64;
        if (!sentidos.Vivo || _acompana is not null || sentidos.Comerciando || ahora < _proximasPocionesGuardadas
            || cerrada.IsCompleted || ct.IsCancellationRequested || !TieneBanquero(sentidos.Mapa)
            || sentidos.RanurasOcupadas().Count >= GameLimits.MaxInventorySlots || PocionesQueSaca(sentidos).Count == 0) return false;
        _proximasPocionesGuardadas = ahora + EsperaDeLasPocionesGuardadasMs;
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
            // Con la bóveda recién vista: lo que se miró antes de ir pudo cambiar.
            foreach (var (subTipo, cuantas) in PocionesQueSaca(sentidos))
            {
                int falta = cuantas;
                foreach (var (ranura, obj, cantidad) in sentidos.Boveda().Where(b => EsPocionGuardable(b.Obj, subTipo)).ToList())
                {
                    if (falta <= 0 || !SigueEnElBanco()) break;
                    short va = (short)Math.Min(falta, (int)cantidad);
                    int antes = sentidos.CuantoTiene(o => o == obj);
                    if (!transporte.Mandar(Paquete(ClientPacketId.BankExtractItem, w => w.WriteByte(ranura).WriteInteger(va)))) return true;
                    for (int espera = 0; espera < 12 && sentidos.CuantoTiene(o => o == obj) == antes && SigueEnElBanco(); espera++) await Task.Delay(250, ct);
                    int saco = sentidos.CuantoTiene(o => o == obj) - antes;
                    if (saco <= 0) break;   // la mochila llena o no atendió: lo que falta, otra vez
                    falta -= saco;
                    Console.WriteLine($"[bot {Nombre}] saca de la bóveda {saco} pociones (obj {obj}) en m{mapa}");
                    await Task.Delay(_rng.Next(300, 700), ct);
                }
            }
        }
        finally
        {
            if (pidioAbrir && !cerrada.IsCompleted) transporte.Mandar(Paquete(ClientPacketId.BankEnd, _ => { }));
        }
        return true;
    }
}
