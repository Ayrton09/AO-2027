using CoverAO.Protocol;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// EL BANCO. Con la regla de la casa <c>OroQueSeCaeAlMorir</c> (el Server.ini que se distribuye la trae en 100000), el que muere en
/// un lugar inseguro con esa cantidad o menos encima pierde TODO el oro. Medido en las corridas del 01/10 al 06/10 (342): el que
/// muere así es el mid, que lleva encima 25 mil de mediana (el late lleva más de 100 mil y no pierde nada; el early muere en la
/// cuna, que es segura): 27 muertes, 20 mil de mediana cada una. Así que pasado el novato el bot hace lo que hace cualquier
/// jugador: al terminar las compras en un pueblo con banquero deja en la bóveda todo lo que no es de las compras
/// (<see cref="Bolsillo"/>), y cuando una compra necesita lo guardado, la va a hacer a un pueblo con banquero y retira antes del
/// mostrador.
///
/// <para>Las decisiones de compra miran TODA la plata (<see cref="PlataDe"/>); en el mostrador, sólo la de encima, que es la que
/// paga.</para>
/// </summary>
public sealed partial class Bot
{
    /// <summary>
    /// Con menos de esto de más encima no se va al banquero a depositar: el viaje por unas monedas no vale. Eran 2.000, y el bot pobre
    /// no guardaba nunca: en la base del tester del 16/12 Ilse, Sastre de nivel 20, salió de Rinkel con 500 encima y banco 0 y los
    /// perdió todos al morir en el 19 (debajo de <c>OroQueSeCaeAlMorir</c> se cae todo). Decisión del autor (16/12): con menos de
    /// 100.000 encima, guarda lo que no es de las compras.
    /// </summary>
    private const int MinimoParaDepositar = PlataDelPozo;

    /// <summary>El tipo de NPC del banquero (VB6 <c>eNPCType.Banquero</c>).</summary>
    private const int NpcTypeBanquero = 4;

    /// <summary>A cuántas baldosas del banquero alcanza: el doble clic que abre el panel del oro atiende a tres (Manhattan), como
    /// el mercader.</summary>
    private const int RadioDelBanquero = 3;

    /// <summary>Hasta cuándo se evita el banco de cada mapa después de un intento fallido. Una persona tapando el camino o un
    /// mostrador que no respondió no vuelven inaccesible ese pueblo para todas las vidas siguientes del bot.</summary>
    private readonly Dictionary<int, long> _bancoSinCamino = new();
    private const int EsperaDelBancoMs = 90_000;
    internal Func<long> RelojDelBanco { get; set; } = () => Environment.TickCount64;

    /// <summary>Mientras compra en el mostrador, la plata es sólo la de encima.</summary>
    private bool _enElMostrador;

    /// <summary>La plata con la que decide: la de encima más la de la bóveda; en el mostrador, sólo la de encima.</summary>
    private int PlataDe(SentidosDelBot sentidos) => _enElMostrador ? sentidos.Oro : sentidos.Oro + LoQueSePuedeRetirar(sentidos);

    /// <summary>Lo de la bóveda con lo que se puede comprar: todo menos la reserva para vestirse (<see cref="LoQueRetira"/>), que no se
    /// guarda si la ropa o el arma son esenciales (<see cref="ElArmaEsEsencial"/>); 0 si no lo sabe.</summary>
    private int LoQueSePuedeRetirar(SentidosDelBot sentidos) =>
        sentidos.Banco <= 0 ? 0
        : LoQueRetira(sentidos.Banco, LaRopaEsEsencial(sentidos.Nivel, TieneRopaPropia(sentidos)) || ArmaEsEsencial(sentidos),
                      ReservaParaVestirse(sentidos));

    /// <summary>La reserva para vestirse de este bot (<see cref="LoQueAlcanzaParaVestirse"/>); 0 si no hay ropa a la venta que le sirva.</summary>
    private int ReservaParaVestirse(SentidosDelBot sentidos)
    {
        int ropa = LaRopaMasBarata(sentidos);
        return ropa == int.MaxValue ? 0
            : LoQueAlcanzaParaVestirse(ropa, ReservaParaLoQueFalta(CostoPorPunto(esBebida: false), 0, ComidaMinima)
                                             + ReservaParaLoQueFalta(CostoPorPunto(esBebida: true), 0, BebidaMinima),
                                       CuestaLaHerramienta(sentidos));
    }

    /// <summary>
    /// LO QUE TIENE QUE QUEDAR EN LA BÓVEDA PARA VESTIRSE: la ropa más barata más lo que la compra del desnudo aparta antes de la ropa
    /// (<see cref="PlataQueSobra"/>, con la panza vacía: muerto en un lugar inseguro se le cae también la comida y la bebida), la
    /// herramienta si le falta y <see cref="MonedasDeApuro"/>. Con menos, la regla del desnudo no le da para la ropa y retira para comer.
    /// </summary>
    public static int LoQueAlcanzaParaVestirse(int laRopaMasBarata, int laPanzaDesdeCero, int laHerramienta) =>
        laRopaMasBarata + laPanzaDesdeCero + laHerramienta + MonedasDeApuro;

    /// <summary>
    /// LO DE LAS COMPRAS, lo que se lleva encima: el doble de lo que cuesta llenar de cero las pociones, la comida, la bebida y los
    /// antídotos (el precio de lista más barato del mundo; en caja y en el mostrador que le toque sale más), más la herramienta si le
    /// falta. Con eso el viaje de compras siguiente se paga sin pasar por el banco.
    /// </summary>
    private int Bolsillo(SentidosDelBot sentidos) =>
        LoDeLasCompras(ReservaParaLasPociones(0, CuestaLaPocion),
                       ReservaParaLoQueFalta(CostoPorPunto(esBebida: false), 0, ComidaQueSeLleva(sentidos.Nivel))
                       + ReservaParaLoQueFalta(CostoPorPunto(esBebida: true), 0, BebidaQueSeLleva(sentidos.Nivel)),
                       AntidotosQueQuiere * CuestaElAntidoto, CuestaLaHerramienta(sentidos));

    /// <inheritdoc cref="Bolsillo"/>
    public static int LoDeLasCompras(int pociones, int comidaYBebida, int antidotos, int herramienta) =>
        2 * (pociones + comidaYBebida + antidotos) + herramienta + MonedasDeApuro;

    /// <summary>
    /// ¿PASA POR EL BANQUERO A DEPOSITAR? Pasado el novato (el novato muere en la cuna, que es segura, y compra donde no hay banco), si
    /// le sobran por lo menos <see cref="MinimoParaDepositar"/> por encima de <paramref name="bolsillo"/> y lo de encima SE CAERÍA al
    /// morir: con la regla apagada (<paramref name="tope"/> en 0) o con más que el tope encima no se cae nada, y bajarlo al bolsillo
    /// lo expone. Medido en la ronda 42 (06/10) depositando siempre: Milo, Petra, Nadia y Aldo, que llevaban 150 a 240 mil a salvo,
    /// quedaban en 8878 y volvían a juntar decenas de miles expuestos; el oro en riesgo al final bajó sólo un 6 %.
    /// Y si no sabe lo que tiene guardado (<paramref name="banco"/> en -1), pasa igual a mirar: en una vida anterior pudo haber
    /// dejado plata, y sin saberlo se cree pobre.
    /// </summary>
    public static bool ValeDepositar(int nivel, int oro, int banco, int bolsillo, int tope) =>
        nivel > GameLimits.NewbieMaxLevel
        && (banco < 0 || (tope > 0 && oro <= tope && oro - bolsillo >= MinimoParaDepositar));

    /// <summary>
    /// ¿ESTA COMPRA NECESITA LO DE LA BÓVEDA? Si tiene algo guardado y lo de encima no alcanza para lo de las compras, o si va sólo
    /// por gustos (equipo, pergaminos) y lo guardado es más que lo que le sobra encima: el gusto se elige con toda la plata, y con
    /// la mayor parte en el banco no se paga con lo de encima. Entonces sólo sirve un pueblo con banquero, y ahí retira antes de ir
    /// al mostrador. Con "sólo por gustos" a secas, en la ronda 42 Elmo fue al banquero a retirar 2928 con 34656 encima.
    /// </summary>
    public static bool NecesitaElBanco(int banco, int oro, int bolsillo, bool soloGustos) =>
        banco > 0 && (oro < bolsillo || (soloGustos && banco > oro - bolsillo));

    /// <summary>
    /// ¿VA A MIRAR LO QUE TIENE EN LA BÓVEDA? Pasado el novato, si tiene menos de <see cref="MonedasDeApuro"/> o le falta plata
    /// para vestirse, consulta un saldo desconocido (<paramref name="banco"/> en -1) si hay banquero en el mapa.
    /// Sabiéndolo, la compra lo cuenta (<see cref="PlataDe"/>) y retira antes del mostrador (<see cref="NecesitaElBanco"/>).
    ///
    /// <para>Decisión del autor (17/10): el que revive sin nada, retira de la bóveda. Medido en `confm1` y `confm5` (16/10): Osmar,
    /// de nivel 22 y 23, murió en el 13 y revivió en Rinkel con 0 encima, sin pociones ni ropa, y pasó 1065 y 1052 segundos parado ahí, "nada
    /// que comprar", con 40.328 en la bóveda. En las corridas guardadas hasta la ronda 80, más de 300 de esas líneas son en Rinkel, que tiene dos
    /// banqueros.</para>
    /// </summary>
    public static bool MiraLaBoveda(int nivel, int oro, int banco, bool hayBanquero, bool faltaRopaQueNoPuedePagar) =>
        nivel > GameLimits.NewbieMaxLevel && banco < 0 && hayBanquero
        && (oro < MonedasDeApuro || faltaRopaQueNoPuedePagar);

    private bool EsBanquero(short ficha) => _entorno.Datos.Npc(ficha) is { NpcType: NpcTypeBanquero };

    /// <summary>Dónde nace el banquero de ese mapa, o null si no tiene.</summary>
    private (byte X, byte Y)? BanqueroDelMapa(int mapa) =>
        _entorno.Datos.MapSpawns.TryGetValue(mapa, out var nacen)
        && nacen.FirstOrDefault(q => EsBanquero((short)q.NpcIndex)) is { NpcIndex: > 0 } b
            ? ((byte)b.X, (byte)b.Y) : null;

    private bool TieneBanquero(int mapa)
    {
        if (BanqueroDelMapa(mapa) is null) return false;
        if (!_bancoSinCamino.TryGetValue(mapa, out long hasta)) return true;
        if (RelojDelBanco() < hasta) return false;
        _bancoSinCamino.Remove(mapa);
        return true;
    }

    /// <summary>Va hasta el banquero del mapa y le abre el panel del oro (que dice lo que hay en la bóveda). False si no llegó o no
    /// atendió.</summary>
    private async Task<bool> AbrirElBancoAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                               CancellationToken ct, Func<bool>? cortaAntesDePaso = null)
    {
        // Una ciudad puede tener varias ventanillas. En Nix la primera está encerrada y la segunda es accesible.
        var accesible = _entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, f => EsBanquero((short)f),
            m => m == sentidos.Mapa, topeDeSaltos: 0);
        var destino = accesible is { } a ? ((byte X, byte Y)?)(a.X,a.Y) : BanqueroDelMapa(sentidos.Mapa);
        if (destino is not { } nace) return false;
        // En el mapa 1 hay hasta tres puertas entre el interior de la subasta y el banco.
        // Buscar las ventanillas sólo si falla el viaje directo y recalcular tras cada apertura.
        short mapa = sentidos.Mapa;
        (byte X, byte Y)[]? metas = null;
        const int maxPuertas = 3;
        for (int abiertas = 0; sentidos.MasCercano(EsBanquero) is not { Pasos: <= RadioDelBanquero }; abiertas++)
        {
            if (await IrHastaAsync(transporte, sentidos, sentidos.Mapa, nace.X, nace.Y, cerrada, ct, RadioDelBanquero,
                                   cortaAntesDePaso: cortaAntesDePaso)) break;
            if (abiertas == maxPuertas || cerrada.IsCompleted || !sentidos.Vivo || sentidos.Mapa != mapa
                || !_entorno.Datos.MapSpawns.TryGetValue(mapa, out var nacen)) break;
            metas ??= nacen.Where(n => EsBanquero((short)n.NpcIndex)).Select(n => ((byte)n.X, (byte)n.Y)).ToArray();
            if (_entorno.Mapas.PuertasDelCamino(mapa, sentidos.Posicion, metas, RadioDelBanquero) is not { Count: > 0 } puertas
                || !await AbrirLaPuertaQueAsync(transporte, sentidos, d => d == puertas[0], cerrada, ct, cortaAntesDePaso)) break;
        }
        if (sentidos.MasCercano(EsBanquero) is not { } banquero) return false;
        if (banquero.Pasos > RadioDelBanquero
            && !await IrHastaAsync(transporte, sentidos, sentidos.Mapa, banquero.Quien.X, banquero.Quien.Y,
                                   cerrada, ct, RadioDelBanquero, cortaAntesDePaso: cortaAntesDePaso))
            return false;
        if (cortaAntesDePaso is not null)
        {
            Charlar(transporte, sentidos);
            if (cortaAntesDePaso()) return false;
        }
        if (sentidos.Donde(banquero.Quien.CharIndex) is { } delBanquero
            && !await EntrarAlMostradorAsync(transporte, sentidos, (delBanquero.X, delBanquero.Y), cerrada, ct)) return false;
        if (sentidos.Donde(banquero.Quien.CharIndex) is not { } donde) return false;
        int antes = sentidos.VecesQueVioElBanco;
        transporte.Mandar(Paquete(ClientPacketId.DoubleClick, w => w.WriteByte(donde.X).WriteByte(donde.Y)));
        for (int espera = 0; espera < 12 && sentidos.VecesQueVioElBanco == antes; espera++) await Task.Delay(250, ct);
        return sentidos.VecesQueVioElBanco != antes;
    }

    private async Task<bool> AbrirElBancoOAnotarloAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                                        CancellationToken ct, Func<bool>? cortaAntesDePaso = null)
    {
        if (!sentidos.Vivo || cerrada.IsCompleted || ct.IsCancellationRequested) return false;
        int mapaDelIntento = sentidos.Mapa;
        bool abierto = await AbrirElBancoAsync(transporte, sentidos, cerrada, ct, cortaAntesDePaso);
        // Un viaje interrumpido no es evidencia de que ese banco no tenga camino.
        if (cortaAntesDePaso?.Invoke() == true) return false;
        if (!sentidos.Vivo || cerrada.IsCompleted || ct.IsCancellationRequested || sentidos.Mapa != mapaDelIntento) return false;
        if (abierto)
        {
            _bancoSinCamino.Remove(mapaDelIntento);
            return true;
        }
        _bancoSinCamino[mapaDelIntento] = RelojDelBanco() + EsperaDelBancoMs;
        Console.WriteLine($"[bot {Nombre}] no llega al banquero de m{mapaDelIntento}; vuelve a probar en {EsperaDelBancoMs / 1000}s");
        return false;
    }

    /// <summary>Mueve oro entre lo de encima y la bóveda (positivo deposita, negativo retira) con el panel ya abierto, y espera a
    /// que el oro de encima lo confirme.</summary>
    private async Task<bool> MoverAlBancoAsync(TransporteDeBot transporte, SentidosDelBot sentidos, int monto, CancellationToken ct)
    {
        if (monto == 0) return false;
        int antes = sentidos.Oro;
        transporte.Mandar(Paquete(monto > 0 ? ClientPacketId.BankDepositGold : ClientPacketId.BankExtractGold,
                                  w => w.WriteLong(Math.Abs(monto))));
        for (int espera = 0; espera < 12 && sentidos.Oro == antes; espera++) await Task.Delay(250, ct);
        if (sentidos.Oro != antes - monto) return false;
        sentidos.MovioAlBanco(monto);
        Console.WriteLine($"[bot {Nombre}] {(monto > 0 ? "deposita" : "retira")} {Math.Abs(monto)} en m{sentidos.Mapa} "
                          + $"(encima {sentidos.Oro}, banco {sentidos.Banco})");
        await Task.Delay(_rng.Next(400, 900), ct);
        return true;
    }

    /// <summary>Al terminar las compras en un pueblo con banquero: deja en la bóveda lo que no es de las compras.</summary>
    private async Task DepositarLoQueSobraAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        int tope = _entorno.Ini.OroQueSeCaeAlMorir;
        if (!ValeDepositar(sentidos.Nivel, sentidos.Oro, sentidos.Banco, Bolsillo(sentidos), tope) || !TieneBanquero(sentidos.Mapa)) return;
        if (!await AbrirElBancoOAnotarloAsync(transporte, sentidos, cerrada, ct, () => _acompana is not null)) return;
        Charlar(transporte, sentidos);
        if (_acompana is not null) return;
        // Ya con el saldo a la vista (si era la visita para mirarlo): la misma cuenta, ahora sabiendo el banco.
        if (ValeDepositar(sentidos.Nivel, sentidos.Oro, Math.Max(0, sentidos.Banco), Bolsillo(sentidos), tope))
            await MoverAlBancoAsync(transporte, sentidos, sentidos.Oro - Bolsillo(sentidos), ct);
    }

    /// <summary>Antes del mostrador, cuando la compra necesita lo guardado: retira todo menos la reserva para vestirse
    /// (<see cref="LoQueRetira"/>); lo que sobre vuelve a la bóveda al terminar, con <see cref="DepositarLoQueSobraAsync"/>.</summary>
    private async Task RetirarParaComprarAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                                CancellationToken ct, Func<bool>? cortaAntesDePaso = null)
    {
        if (!await AbrirElBancoOAnotarloAsync(transporte, sentidos, cerrada, ct, cortaAntesDePaso)) return;
        if (cortaAntesDePaso is not null)
        {
            Charlar(transporte, sentidos);
            if (cortaAntesDePaso()) return;
        }
        if (LoQueSePuedeRetirar(sentidos) is > 0 and var retira) await MoverAlBancoAsync(transporte, sentidos, -retira, ct);
    }

    /// <summary>
    /// CUÁNTO RETIRA PARA COMPRAR: lo que pasa de <paramref name="reserva"/> (<see cref="LoQueAlcanzaParaVestirse"/>), que queda en la
    /// bóveda para la próxima vez que muera en un lugar inseguro, desnudo o no. Y DESNUDO, si lo que pasa no le alcanza para vestirse
    /// (menos que otra reserva), todo: es para eso.
    /// Muerto ahí se le cae la ropa, y desnudo no recupera energía (`Survival.RecuperaEnergia`, VB6 <c>RecStamina</c>): sin energía no
    /// pega, así que sin plata para vestirse no puede ni cazar algo flojo para juntarla.
    ///
    /// <para>Decisión del autor (17/10): el que revive sin nada retira de la bóveda; si no tiene, caza algo flojo. Medido en `medio1`
    /// (17/10): Elmo, nivel 24, murió en el 13, revivió desnudo, retiró los 12.728 que tenía y los gastó en pociones, ropa, arma y
    /// comida; volvió a morir y pasó los últimos quince minutos desnudo en el 794, con 0 encima y 0 en la bóveda, entre Murciélagos a
    /// los que no podía pegar.</para>
    /// </summary>
    public static int LoQueRetira(int banco, bool desnudo, int reserva) =>
        banco <= 0 ? 0 : desnudo ? (banco - reserva >= reserva ? banco - reserva : banco) : Math.Max(0, banco - reserva);
}
