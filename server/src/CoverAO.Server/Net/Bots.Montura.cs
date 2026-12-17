using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// LA MONTURA (pedido del autor, 2026-11-16). La montura suma golpe y defensa y se anda más rápido, y la vende un solo NPC en todo el
/// mundo: el Vendedor de Caballos de Tiama, que es otra tierra. Así que el bot que tiene con qué —Equitación para la que le sirve, la
/// Navegación que piden los pasajes que cruzan el agua (<c>NavegacionParaCruzar</c>) y el oro— va al pirata del puerto más cercano que
/// vende un pase a Tiama, cruza, la compra y se vuelve con la runa. Los puntos los junta <see cref="PuntosParaViajar"/>.
///
/// <para>En una cueva o bajo techo no se monta (el servidor lo baja del animal, VB6 <c>Modulo_UsUaRiOs.bas:718</c>): la montura es para
/// viajar y cazar afuera, y <see cref="Montarse"/> lo vuelve a subir al salir.</para>
/// </summary>
public sealed partial class Bot
{
    /// <summary>Desde este nivel piensa en la montura: antes la plata va al equipo y a las pociones.</summary>
    public const int NivelParaLaMontura = 20;

    /// <summary>Lo que se aparta para el pase, además del precio de la montura: el más caro de los que llegan a Tiama sale 15.000.</summary>
    public const int PlataDelPase = 15_000;

    /// <summary>Cada cuánto vuelve a pensar en el viaje si no salió, para no intentarlo en cada vuelta.</summary>
    private const int EsperaDeLaMonturaMs = 10 * 60_000;

    private const int TipoPirata = 7;   // eNPCType.transportadores

    /// <summary>Hasta cuántos mapas se busca al vendedor. En la ronda 106 Fabia, en el 18, no encontraba ningún pirata a los cinco
    /// del viaje común y no salía nunca.</summary>
    private const int SaltosHastaElVendedor = 12;

    private long _proximaMontura;
    private (int Mapa, NpcInfo Ficha)? _vendedorDeMonturas;   // se busca una vez: recorre todos los mapas

    /// <summary>¿Es una montura? (otMonturas, 44.)</summary>
    private bool EsMontura(short obj) => _entorno.Datos.Obj(obj) is { IsMount: true };

    /// <summary>¿La lleva puesta, o sea va montado? El servidor avisa la ranura al subir y al bajar.</summary>
    private bool VaMontado(SentidosDelBot sentidos) => sentidos.LlevaPuesto(EsMontura);

    /// <summary>
    /// ¿QUÉ MONTURA LE SIRVE? De las que vende <paramref name="vendedor"/>, la más cara que puede montar —la Equitación que pide, y el
    /// nivel, la clase y la raza, como el servidor (<see cref="Equipment.QueLeFaltaParaMontar"/>)— y que puede pagar. Null si ninguna.
    /// </summary>
    public static ObjInfo? MonturaQueLeSirve(GameData datos, NpcInfo? vendedor, int nivel, byte clase, byte raza, int equitacion, double plata)
    {
        if (vendedor?.StockItems is not { } stock) return null;
        return stock.Select(s => datos.Obj(s.ObjIndex))
            .Where(o => o is { IsMount: true } && o.MinSkill <= equitacion && o.Value <= plata
                        && Equipment.QueLeFaltaParaUsarlo(o, nivel, clase, raza) == 0)
            .OrderByDescending(o => o!.Value)
            .FirstOrDefault();
    }

    /// <summary>El que vende monturas y en qué mapa nace (el primero de la data: hoy es uno solo, el de Tiama).</summary>
    public static (int Mapa, NpcInfo Ficha)? VendedorDeMonturas(GameData datos)
    {
        foreach (var (mapa, spawns) in datos.MapSpawns.OrderBy(kv => kv.Key))
            foreach (var s in spawns)
                if (datos.Npc(s.NpcIndex) is { StockItems: { } stock } n
                    && stock.Any(it => datos.Obj(it.ObjIndex) is { IsMount: true }))
                    return (mapa, n);
        return null;
    }

    /// <summary>¿Es un pase que sale de <paramref name="desde"/> y llega a la tierra de <paramref name="mapaDestino"/>?</summary>
    public static bool EsPaseA(GameData datos, short obj, int desde, int mapaDestino) =>
        datos.Obj(obj) is { ObjType: 36 } o && o.PasajeDesdeMap == desde && o.PasajeHastaMap > 0
        && datos.MismaTierra(o.PasajeHastaMap, mapaDestino);

    /// <summary>
    /// ¿EL PASE LO DEJA DONDE NO HAY GUARDIAS QUE VAN POR ÉL? El de Tiama a la tierra de Rinkel desembarca en Ullathorpe: medido con 14
    /// bots de la base del tester (`tiamaD`, 05/12), siete se mudaron a Rinkel por ese pase y Quim, renegado, murió en el mapa 1 por
    /// el Asesino de la guardia.
    ///
    /// <para>Y SI HAY UNO QUE DESEMBARCA EN EL MAPA DEL DESTINO, ÉSE: la vitrina del pirata de Tiama pone primero el de Ullathorpe, y en
    /// `tiamaE` Aldo, ciudadano, cruzó ahí en vez de a Rinkel con el pase que va directo, y no llegó al sacerdote.</para>
    /// </summary>
    public static bool PaseQueSirve(GameData datos, short obj, int desde, int mapaDestino, Func<int, bool> entreGuardias) =>
        EsPaseA(datos, obj, desde, mapaDestino) && datos.Obj(obj) is { } o && !entreGuardias(o.PasajeHastaMap)
        && (o.PasajeHastaMap == mapaDestino
            || !datos.Objects.Values.Any(d => d is { ObjType: 36 } && d.PasajeDesdeMap == desde && d.PasajeHastaMap == mapaDestino
                                              && !entreGuardias(d.PasajeHastaMap)));

    /// <summary>
    /// ¿EN ESA TIERRA NO LO ATIENDE NADIE? Ningún mapa de la misma tierra que <paramref name="mapa"/> tiene un mercader que le venda
    /// comida a su <paramref name="bando"/>. Orac son dos mapas, el 180 y el 181, donde al ciudadano no le vende nadie, sin
    /// criaturas ni guardias: en la base del tester de la 1.1.21 (07/12) Rocío, ciudadana sin runa y con 300 monedas, estaba varada ahí
    /// con el pase a Rinkel a 12.000. Decisión del autor (07/12): el bot no compra un pase a una tierra así, y si igual queda varado, el
    /// pirata lo cruza gratis (`PacketDispatcher.BotVarado`).
    /// </summary>
    public static bool TierraQueNoLoAtiende(GameData datos, ServerIni? ini, int mapa, byte bando) =>
        !datos.MapSpawns.Any(kv => datos.MismaTierra(kv.Key, mapa) && ElMercaderLeVende(ini, datos.MapBattleMode(kv.Key), bando)
            && kv.Value.Any(s => datos.Npc((short)s.NpcIndex) is { StockItems: { Count: > 0 } stock }
                                 && stock.Any(i => datos.Obj((short)i.ObjIndex) is { IsFood: true })));

    /// <summary>¿Hay algún pase de esta tierra a la de <paramref name="mapaDestino"/> que no lo deje entre guardias que van por él?</summary>
    public static bool HayPaseSinGuardias(GameData datos, int desde, int mapaDestino, Func<int, bool> entreGuardias) =>
        datos.Objects.Values.Any(o => o is { ObjType: 36, PasajeDesdeMap: > 0, PasajeHastaMap: > 0 }
            && datos.MismaTierra(o.PasajeDesdeMap, desde) && datos.MismaTierra(o.PasajeHastaMap, mapaDestino)
            && !entreGuardias(o.PasajeHastaMap));

    /// <summary>¿Es un pirata que vende, para salir del mapa donde nace, un pase a la tierra de <paramref name="mapaDestino"/>?</summary>
    public static bool EsPirataHacia(GameData datos, int ficha, int mapaDeLaFicha, int mapaDestino) =>
        datos.Npc(ficha) is { NpcType: TipoPirata, StockItems: { } stock }
        && stock.Any(it => EsPaseA(datos, (short)it.ObjIndex, mapaDeLaFicha, mapaDestino));

    internal static bool PuedeComprarlePasaje(GameData datos, ServerIni ini, int ficha, int desde, int destino, byte faccion) =>
        EsPirataHacia(datos, ficha, desde, destino)
        && (datos.PirataAtiendePorFaccion(desde, ficha, faccion) || ElMercaderLeVende(ini, datos.MapBattleMode(desde), faccion));

    /// <summary>
    /// SUBIRSE AL ANIMAL: si tiene una montura que puede usar, no va montado, está vivo y afuera (en una cueva o bajo techo el servidor
    /// no deja). Devuelve si mandó el pedido.
    /// </summary>
    private bool Montarse(TransporteDeBot transporte, SentidosDelBot sentidos)
    {
        if (!sentidos.Vivo || VaMontado(sentidos) || sentidos.Comerciando || sentidos.Meditando
            || Environment.TickCount64 < _proximoMontar) return false;
        var (x, y) = sentidos.Posicion;
        if (_entorno.Datos.NoSeMontaAca(sentidos.Mapa, x, y)) return false;
        int equitacion = sentidos.Skill(GameLimits.SkillEquitacion);
        byte ranura = sentidos.Ranura(obj => _entorno.Datos.Obj(obj) is { IsMount: true } o && o.MinSkill <= equitacion
                                             && !_noSeLoPone.Contains(obj));
        if (ranura == 0) return false;
        // UN PEDIDO CADA TANTO: si el servidor no lo deja (una baldosa que no se ve como techo, la raza), sin esto lo pediría en cada
        // vuelta.
        _proximoMontar = Environment.TickCount64 + EsperaParaMontarMs;
        Console.WriteLine($"[bot {Nombre}] se sube a la montura en m{sentidos.Mapa} ({x},{y})");
        // SE EQUIPA, NO SE USA: el servidor monta con el equipar (VB6 `EquiparInvItem`, `DoEquita`) y al usarla contesta "No puedes usar
        // ese objeto". Reportado por el tester (23/11): el bot anotaba que se subía y seguía a pie, y lo pedía cada veinte segundos.
        return transporte.Mandar(Paquete(ClientPacketId.EquipItem, w => w.WriteByte(ranura)));
    }

    private const int EsperaParaMontarMs = 20_000;
    private long _proximoMontar;

    /// <summary>
    /// IR POR LA MONTURA. Devuelve si se ocupó de esto (aunque no la haya conseguido).
    /// </summary>
    private async Task<bool> IrPorLaMonturaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        if (_acompana is not null || Environment.TickCount64 < _proximaMontura || sentidos.Nivel < NivelParaLaMontura) return false;
        if (sentidos.CuantoTiene(EsMontura) > 0 || sentidos.Identidad is not { } yo) return false;
        _vendedorDeMonturas ??= VendedorDeMonturas(_entorno.Datos) ?? (0, null!);
        if (_vendedorDeMonturas is not { Mapa: > 0 } vendedor) return false;
        bool enSuTierra = _entorno.Datos.MismaTierra(sentidos.Mapa, vendedor.Mapa);
        double plata = PlataParaGustos(sentidos) - (enSuTierra ? 0 : PlataDelPase);
        if (MonturaQueLeSirve(_entorno.Datos, vendedor.Ficha, sentidos.Nivel, yo.Clase, yo.Raza,
                              sentidos.Skill(GameLimits.SkillEquitacion), plata) is not { } montura) return false;
        int paraCruzar = _entorno.Ini.NavegacionParaCruzar;
        if (!enSuTierra && sentidos.Skill(GameLimits.SkillNavegacion) < paraCruzar) return false;
        _proximaMontura = Environment.TickCount64 + EsperaDeLaMonturaMs;

        // LA PLATA, ENCIMA: el mostrador y el pirata cobran de lo que lleva. Si está en la bóveda, se retira donde haya banquero.
        int hace = montura.Value + (enSuTierra ? 0 : PlataDelPase);
        if (sentidos.Oro < hace)
        {
            if (!TieneBanquero(sentidos.Mapa)) { _proximaMontura = 0; return false; }   // ya pasará por un pueblo con banquero
            await RetirarParaComprarAsync(transporte, sentidos, cerrada, ct);
            if (sentidos.Oro < hace) return false;
        }
        Console.WriteLine($"[bot {Nombre}] va por la montura {montura.Name} ({montura.Value}) desde m{sentidos.Mapa}");

        if (!enSuTierra && !await CruzarConUnPaseAsync(transporte, sentidos, vendedor.Mapa, cerrada, ct)) return true;
        if (!_entorno.Datos.MismaTierra(sentidos.Mapa, vendedor.Mapa)) return true;

        bool compro = await ComprarleAsync(transporte, sentidos, f => f == vendedor.Ficha.Index, obj => obj == montura.Index,
                                           cerrada, ct);
        Console.WriteLine($"[bot {Nombre}] {(compro ? "compró" : "no pudo comprar")} la montura {montura.Name} en m{sentidos.Mapa}");
        // DE VUELTA, CON LA RUNA: lo deja en su hogar, del lado donde caza.
        if (compro) UsarLaRuna(transporte, sentidos);
        return true;
    }

    /// <summary>
    /// CRUZAR EL AGUA CON UN PASE: al pirata más cercano que vende uno a la tierra de <paramref name="mapaDestino"/>, comprárselo,
    /// clickearlo y usar el pase. Devuelve si cambió de tierra.
    /// </summary>
    private async Task<bool> CruzarConUnPaseAsync(TransporteDeBot transporte, SentidosDelBot sentidos, int mapaDestino, Task cerrada,
                                                  CancellationToken ct, bool varado = false)
    {
        var datos = _entorno.Datos;
        int mapaAntes = sentidos.Mapa;
        bool PaseQueLeSirve(short obj) => PaseQueSirve(datos, obj, sentidos.Mapa, mapaDestino, HayGuardiaQueLoAtaca)
            && datos.Obj(obj) is { } o && !TierraQueNoLoAtiende(datos, _entorno.Ini, o.PasajeHastaMap, _miBando);
        // El pirata se reconoce por la ficha; que venda desde el mapa donde está parado lo dice `mapaQueVende`, y lo que se compra se
        // elige al llegar, con el mapa de ese momento.
        // CON LA MOCHILA LLENA EL PIRATA NO LE VENDE: ver `HacerLugarParaElPaseAsync`.
        if (sentidos.RanurasOcupadas().Count >= GameLimits.MaxInventorySlots && sentidos.Ranura(PaseQueLeSirve) == 0
            && !await HacerLugarParaElPaseAsync(transporte, sentidos, ct))
        {
            Console.WriteLine($"[bot {Nombre}] no tiene lugar en la mochila para el pase en m{sentidos.Mapa}");
            return false;
        }
        // Y NUNCA UN PASE QUE LO DEJE ENTRE GUARDIAS QUE VAN POR ÉL, y si hay uno directo, ése: ver `PaseQueSirve`.
        // NI A UNA TIERRA DONDE NO LO ATIENDE NADIE: ver `TierraQueNoLoAtiende`.
        // Y EL VARADO, AL PIRATA AUNQUE NO LO ATIENDA POR SU BANDO: el servidor lo cruza gratis (`PacketDispatcher.BotVarado`).
        bool compro = await ComprarleAsync(transporte, sentidos,
            f => datos.Npc(f) is { NpcType: TipoPirata }, PaseQueLeSirve, cerrada, ct,
            mapaQueVende: m => !HayGuardiaQueLoAtaca(m) && datos.MapSpawns.TryGetValue(m, out var sp)
                && sp.Any(s => varado ? EsPirataHacia(datos, s.NpcIndex, m, mapaDestino)
                                      : PuedeComprarlePasaje(datos, _entorno.Ini, s.NpcIndex, m, mapaDestino, _miBando)));
        if (!compro) return false;
        if (sentidos.MasCercano(f => datos.Npc(f) is { NpcType: TipoPirata }) is not { } pirata)
        { Console.WriteLine($"[bot {Nombre}] compró el pase y no ve al pirata en m{sentidos.Mapa}"); return false; }
        // EL CLIC MIRA LA BALDOSA DE ABAJO PRIMERO: parado justo debajo del pirata, el bot se clickea a sí mismo (ver
        // `IrAlSubastadorAsync`).
        if (sentidos.Posicion == (pirata.Quien.X, (byte)(pirata.Quien.Y + 1))
            && await UnPasoHaciaAsync(transporte, sentidos, 1, 0, ct) != Paso.Dado) return false;
        if (!transporte.Mandar(Paquete(ClientPacketId.LeftClick, w => w.WriteByte(pirata.Quien.X).WriteByte(pirata.Quien.Y)))) return false;
        await Task.Delay(_rng.Next(500, 1_200), ct);
        byte pase = sentidos.Ranura(PaseQueLeSirve);
        mapaAntes = sentidos.Mapa;   // el del pirata: el viaje hasta él ya cambió de mapa
        if (pase == 0 || !transporte.Mandar(Paquete(ClientPacketId.UseItem, w => w.WriteByte(pase))))
        { Console.WriteLine($"[bot {Nombre}] no pudo usar el pase en m{sentidos.Mapa} (ranura {pase})"); return false; }
        for (int espera = 0; espera < 20 && sentidos.Mapa == mapaAntes; espera++) await Task.Delay(250, ct);
        bool cruzo = datos.MismaTierra(sentidos.Mapa, mapaDestino);
        Console.WriteLine($"[bot {Nombre}] {(cruzo ? "cruzó" : "no pudo cruzar")} con el pase de m{mapaAntes} (ahora m{sentidos.Mapa})");
        return cruzo;
    }

    /// <summary>
    /// VARADO DONDE NO LO ATIENDE NADIE (<see cref="TierraQueNoLoAtiende"/>), sin comida o bebida y sin plata para el pase: primero la runa, si lo saca de ahí; si no, al pirata, que
    /// al bot así lo cruza gratis, a la tierra de su hogar o a la de una ciudad donde le venden. Devuelve si se ocupó de esto.
    /// </summary>
    private async Task<bool> SalirDeUnaTierraQueNoLoAtiendeAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                                              CancellationToken ct)
    {
        long ahora = Environment.TickCount64;
        if (ahora < _proximoVarado || _acompana is not null || !sentidos.Vivo || sentidos.Nivel <= GameLimits.NewbieMaxLevel) return false;
        _proximoVarado = ahora + EntreIntentosDelVaradoMs;
        var datos = _entorno.Datos;
        // SIN PIRATA NI RUNA, EL SACERDOTE LO MANDA A CASA: ver `SinSalidaNiPirata`. Antes de mirar la plata: la del banco no le sirve
        // donde nadie le vende.
        if (SinSalidaNiPirata(datos, _entorno.Ini, sentidos.Mapa, _miBando, sentidos.ConHambre || sentidos.ConSed,
                              sentidos.CuantoTiene(o => datos.Obj(o)?.ObjType == ObjTypeRuna) > 0))
            return await AlSacerdoteSinSalidaAsync(transporte, sentidos, cerrada, ct);
        // VARADO ES EL QUE ADEMÁS NO TIENE QUÉ COMER NI PLATA PARA EL PASE: el que caza con plata y provisiones donde no hay mercader (el 746, Umbral Negro) no
        // lo está. Sin esto, en `arreglo0712h` dieciséis bots dejaban la caza del 746 para usar la runa o ir al pirata.
        // Y EL RICO CON EL HAMBRE O LA SED EN CERO TAMBIÉN (decisión del autor del 16/12, sólo bots): en la base del tester de la 1.1.25,
        // Braulio, renegado con 1,5 millones en Orac, donde nadie le vende comida y el pirata no le vende el pase a su bando, se quedó
        // todo el día sin comer. El servidor ya lo cruza como varado (`BotVarado` no mira la plata).
        if (PlataDe(sentidos) >= PlataDelPase
            && !((sentidos.ConHambre || sentidos.ConSed) && TierraQueNoLoAtiende(datos, _entorno.Ini, sentidos.Mapa, _miBando))) return false;
        bool sinSalida = false;
        if (!(FaltaComida(sentidos) || FaltaBebida(sentidos)) || !TierraQueNoLoAtiende(datos, _entorno.Ini, sentidos.Mapa, _miBando))
        {
            // Y EL QUE NO TIENE SALIDA EN SU TIERRA: ver `SinSalidaEnSuTierra`.
            if (SinSalidaEnSuTierra(sentidos) is not { } porQue) return false;
            sinSalida = true;
            int? afuera = CiudadesParaElHogar().Where(c => !datos.MismaTierra(c.Mapa, sentidos.Mapa)
                                                          && !TierraQueNoLoAtiende(datos, _entorno.Ini, c.Mapa, _miBando))
                .OrderByDescending(c => c.Ciudad == Cities.Rinkel).Select(c => (int?)c.Mapa).FirstOrDefault();
            if (afuera is not { } a || !await AlPirataAsync(a, $"sin salida en m{sentidos.Mapa} ({porQue})")) return false;
            return true;
        }
        // LA RUNA, SÓLO DONDE LO SACA (`LaRunaLoSacaDe`): en el océano abierto (400 y 401, inseguros) no anda, y como el pedido salía
        // igual el bot la daba por usada. En `arreglo0712j` Petra dijo tres veces "usa la runa" en el 400 sin moverse de ahí.
        if (CiudadDeLaRuna() is { } casa && !TierraQueNoLoAtiende(datos, _entorno.Ini, Cities.SpawnTile(casa).Map, _miBando)
            && LaRunaLoSacaDe(datos, sentidos.Mapa, sentidos.Posicion, sentidos.Vivo) && UsarLaRuna(transporte, sentidos))
        {
            Console.WriteLine($"[bot {Nombre}] varado en m{sentidos.Mapa} donde no lo atienden: usa la runa");
            return true;
        }
        int? destino = _entorno.HogarDe(Nombre) is { } hogar && Cities.SpawnTile(hogar).Map is var h
                       && !TierraQueNoLoAtiende(datos, _entorno.Ini, h, _miBando) ? h
                       : CiudadesParaElHogar().Select(c => (int?)c.Mapa).FirstOrDefault();
        if (destino is not { } d) return false;
        return await AlPirataAsync(d, $"varado en m{sentidos.Mapa} donde no lo atienden");

        async Task<bool> AlPirataAsync(int d, string motivo)
        {
            // SIN PIRATA EN ESTA TIERRA (el océano abierto, el 400 y el 401) no hay nada que hacer acá: sigue con lo suyo.
            if (datos.MapSpawns.Where(kv => datos.MismaTierra(kv.Key, sentidos.Mapa) && kv.Value.Any(s => EsPirataHacia(datos, s.NpcIndex, kv.Key, d)))
                    .Select(kv => (int?)kv.Key).FirstOrDefault() is not { } delPirata) return false;
            Console.WriteLine($"[bot {Nombre}] {motivo}: al pirata, a m{d}");
            // ENCERRADO EN UN EDIFICIO, ABRE LA PUERTA QUE DA AL PIRATA: Rocío estaba en una casa de Orac con las cuatro puertas cerradas.
            if (delPirata != sentidos.Mapa
                && _entorno.Mapas.PuertaHacia(sentidos.Mapa, delPirata, sentidos.Posicion, pisable: Pisable(sentidos)) is null)
                await AbrirLaPuertaQueAsync(transporte, sentidos,
                    puerta => _entorno.Mapas.AbrirlaDaSalidaHacia(sentidos.Mapa, sentidos.Posicion, puerta, delPirata, null, Pisable(sentidos)), cerrada, ct);
            transporte.SinSalidaEnSuTierra = sinSalida;
            try { await CruzarConUnPaseAsync(transporte, sentidos, d, cerrada, ct, varado: true); }
            finally { transporte.SinSalidaEnSuTierra = false; }
            return true;
        }
    }

    /// <summary>
    /// ¿NO TIENE SALIDA EN SU TIERRA? En un mapa seguro, sin nada que cazar en ella (<see cref="NadaQueCazarEnSuTierra"/>) o desnudo y
    /// sin mercader al que llegue en la última salida de compras (<see cref="DesnudoSinMercaderMs"/>). Decisión del autor (09/12): sin
    /// plata para el pase, el pirata lo cruza gratis, como al varado. En la base del tester, Duna e Ilse no tenían presa en toda Tiama, y
    /// Gael y Zoe salían desnudos a comprar y volvían con "sin mercader al que se llegue": los cuatro, 30 minutos sin ganar nada en
    /// `arreglo0712i`, `arreglo0712j` y `suramei0912b`. Devuelve el porqué, o null.
    /// </summary>
    private string? SinSalidaEnSuTierra(SentidosDelBot sentidos)
    {
        var datos = _entorno.Datos;
        if (datos.IsPkMap(sentidos.Mapa)) return null;
        if (NadaQueCazarEnSuTierra(datos, _entorno.Ini, sentidos.Mapa, sentidos.Nivel, sentidos.VidaMaxima)) return "nada que cazar";
        return LaRopaEsEsencial(sentidos.Nivel, TieneRopaPropia(sentidos)) && _desnudoSinMercaderEn is var (m, cuando)
               && datos.MismaTierra(m, sentidos.Mapa) && Environment.TickCount64 - cuando < DesnudoSinMercaderMs
            ? "desnudo, sin mercader al que llegue" : null;
    }

    /// <summary>Dónde y cuándo salió desnudo a comprar y no llegó a ningún mercader (ver <see cref="SinSalidaEnSuTierra"/>).</summary>
    private (int Mapa, long Cuando)? _desnudoSinMercaderEn;
    private const int DesnudoSinMercaderMs = 15 * 60_000;

    /// <summary>
    /// ¿EN TODA SU TIERRA NO NACE NADA QUE SEA PRESA PARA ÉL (<see cref="EsPresaPara"/>, con pociones y antídoto) en un mapa al que lo
    /// dejan entrar? En Tiama sólo hay Lobos Invernales (pegan hasta 40) y Huargos y Golems que lo matan: con menos de 200 de vida, nada.
    /// </summary>
    public static bool NadaQueCazarEnSuTierra(GameData datos, ServerIni? ini, int mapa, int nivel, int vidaMaxima) =>
        !datos.MapSpawns.Any(kv => datos.MismaTierra(kv.Key, mapa) && PuedeEntrar(nivel, kv.Key, datos, ini)
                                   && kv.Value.Any(s => EsPresaPara(datos.Npc((short)s.NpcIndex), vidaMaxima, nivel, true, true)));

    private long _proximoVarado;
    private const int EntreIntentosDelVaradoMs = 3 * 60_000;

    /// <summary>
    /// ¿SIN SALIDA NI PIRATA? Vivo, con hambre o sed en cero, sin runa, en una tierra donde no le vende comida nadie
    /// (<see cref="TierraQueNoLoAtiende"/>) y sin pirata que lo cruce. Decisión del autor (16/12, regla de la casa sólo para los bots):
    /// el sacerdote lo manda a su hogar, como el pirata cruza gratis al varado (07/12). En la base del tester del 16/12 Pampa, Mago
    /// renegado de nivel 17, estaba en las Ruinas del Destino (839) con el hambre y la sed en cero, 28.400 en el banco y nada que
    /// comprar: ahí hay banqueros y sacerdote, pero ni mercader ni criaturas, y a pie no llega a ningún pueblo que le venda.
    /// El servidor mira lo mismo (<c>PacketDispatcher.BotSinSalidaNiPirata</c>).
    /// </summary>
    public static bool SinSalidaNiPirata(GameData datos, ServerIni? ini, int mapa, byte bando, bool conHambreOSed, bool tieneRuna) =>
        conHambreOSed && !tieneRuna && TierraQueNoLoAtiende(datos, ini, mapa, bando)
        && !datos.MapSpawns.Any(kv => datos.MismaTierra(kv.Key, mapa) && kv.Value.Any(s => datos.Npc((short)s.NpcIndex) is { NpcType: TipoPirata }));

    /// <summary>Va al sacerdote más cercano de su tierra y le hace doble clic: ver <see cref="SinSalidaNiPirata"/>.</summary>
    private async Task<bool> AlSacerdoteSinSalidaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        var datos = _entorno.Datos;
        int desde = sentidos.Mapa;
        if (!(sentidos.MasCercano(EsSacerdote) is { } c && AlAlcanceDelAltar(sentidos, c.Quien)))
        {
            if (_entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, f => EsSacerdote((short)f), m => datos.MismaTierra(m, desde),
                                        Pisable(sentidos)) is not { } templo)
            {
                Console.WriteLine($"[bot {Nombre}] sin salida ni pirata en m{desde}: no encuentra sacerdote");
                return false;
            }
            if (!await IrHastaAsync(transporte, sentidos, templo.Mapa, templo.X, templo.Y, cerrada, ct, RadioDelAltar)) return false;
        }
        Console.WriteLine($"[bot {Nombre}] sin salida ni pirata en m{desde}: el sacerdote lo manda a casa");
        PedirResurreccion(transporte, sentidos);
        await Task.Delay(_rng.Next(1_500, 2_500), ct);
        return true;
    }

    /// <summary>
    /// LO QUE TIRA PARA HACERLE LUGAR AL PASE: la ranura que menos vale en total (precio por cantidad), entre lo que no lleva puesto y no
    /// le hace falta: ni lo de novato, ni lo que no se tira, ni pociones, comida, bebida, oro, llaves, munición, barcos, monturas o runas,
    /// ni lo que le sirve (<paramref name="leSirve"/>: lo de su oficio, y la botella, que es el agua gratis del que se queda sin plata).
    /// No mira si es botín de esta sesión: lo que traía de antes también. En la base
    /// del tester todo lo de la mochila llena era de sesiones anteriores (ollas, tijeras, hachas de leñador, pieles). null si no hay nada.
    /// </summary>
    public static byte? LoQueTiraParaElPase(GameData datos, IEnumerable<(byte Ranura, short Obj, short Cantidad, bool Puesto)> mochila,
                                            Func<short, bool> leSirve) =>
        mochila.Where(m => !m.Puesto && m.Cantidad > 0 && datos.Obj(m.Obj) is { } o && !o.IsNewbie && !o.NoSeTira && !o.IsPotion
                           && !o.IsFood && !o.IsDrink && !o.IsGold && !o.IsKey && !o.IsAmmo && !o.IsBoat && !o.IsMount
                           && o.ObjType != ObjTypeRuna && !leSirve(m.Obj))
            .OrderBy(m => (long)Math.Max(0, datos.Obj(m.Obj)!.Value) * m.Cantidad).ThenBy(m => m.Ranura)
            .Select(m => (byte?)m.Ranura).FirstOrDefault();

    /// <summary>
    /// HACER LUGAR PARA EL PASE: con las 25 ranuras ocupadas el servidor no le vende nada que no se apile (`FindSlotFor` en
    /// `HandleCommerceBuy`), así que tira lo que menos vale (<see cref="LoQueTiraParaElPase"/>) y no lo vuelve a levantar. En la
    /// base del tester de la 1.1.21 (07/12), los republicanos que se mudaban a Suramei desde la tierra de Rinkel llegaban al pirata del
    /// 99 con la mochila llena (leña, pieles, ollas) y la bóveda también: "no le vendió" en cada intento. Devuelve si hizo lugar.
    /// </summary>
    private async Task<bool> HacerLugarParaElPaseAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        if (sentidos.Comerciando
            || LoQueTiraParaElPase(_entorno.Datos, sentidos.Mochila(),
                                   obj => obj == InsumoDeSuOficio || EsHerramientaDeSuOficio(obj) || EsInsumoMetalurgico(obj) || EsProduccionMetalurgica(obj)
                                          || EsBotella(obj))
               is not { } ranura) return false;
        // El servidor no tira sobre otra cosa (VB6 Protocol.bas:262): un paso al costado.
        if (sentidos.EnElPiso(sentidos.Posicion) != 0 && await UnPasoHaciaAsync(transporte, sentidos, 1, 0, ct) != Paso.Dado) return false;
        if (sentidos.EnElPiso(sentidos.Posicion) != 0) return false;
        short obj = sentidos.QueHayEn(ranura);
        int cuantos = sentidos.CuantoTiene(o => o == obj);
        _loQueTiro.Add(obj);
        if (!transporte.Mandar(Paquete(ClientPacketId.Drop, w => w.WriteByte(ranura).WriteLong(short.MaxValue)))) return false;
        for (int espera = 0; espera < 12 && sentidos.QueHayEn(ranura) == obj; espera++) await Task.Delay(250, ct);
        if (sentidos.QueHayEn(ranura) == obj) return false;
        Console.WriteLine($"[bot {Nombre}] tira {cuantos} de obj {obj} para hacerle lugar al pase en m{sentidos.Mapa}");
        return true;
    }

    /// <summary>Dónde nace un vendedor así, en un mapa donde le venden: el de este mapa si hay, y si no el del mapa más cercano por
    /// donde se pasa. Sirve para el que está detrás de una puerta, al que la búsqueda caminando no encuentra.</summary>
    private (int Mapa, byte X, byte Y)? DondeNaceElVendedor(SentidosDelBot sentidos, Func<int, bool> esElVendedor, Func<int, bool> mapaQueVende)
    {
        (int Mapa, byte X, byte Y)? mejor = null;
        int saltos = int.MaxValue;
        foreach (var (mapa, spawns) in _entorno.Datos.MapSpawns)
        {
            if (!mapaQueVende(mapa) || spawns.FirstOrDefault(s => esElVendedor(s.NpcIndex)) is not { NpcIndex: > 0 } s) continue;
            int cuantos = mapa == sentidos.Mapa ? 0
                : _entorno.Mapas.PuertaHacia(sentidos.Mapa, mapa, sentidos.Posicion, pisable: Pisable(sentidos),
                                             topeDeSaltos: SaltosHastaElVendedor) is { } p ? p.Saltos : int.MaxValue;
            if (cuantos < saltos) { saltos = cuantos; mejor = (mapa, (byte)s.X, (byte)s.Y); }
        }
        return mejor;
    }

    /// <summary>
    /// COMPRARLE A UN NPC UNA COSA: ir hasta él (caminando, con <see cref="IrAbriendoAsync"/>), abrirle la tienda con doble clic,
    /// comprar una de lo que <paramref name="queCompra"/> acepta y cerrar. Devuelve si la tiene.
    /// </summary>
    private async Task<bool> ComprarleAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Func<int, bool> esElVendedor,
                                            Func<short, bool> queCompra, Task cerrada, CancellationToken ct, Func<int, bool>? mapaQueVende = null)
    {
        bool Sirve(short f) => esElVendedor(f);
        // Las compras comunes siguen la regla de comercio por zona. Al buscar un pasaje se usa la del transportador.
        mapaQueVende ??= LeVendenAca;
        bool Corta(string porque) { Console.WriteLine($"[bot {Nombre}] no le compra en m{sentidos.Mapa} {sentidos.Posicion}: {porque}"); return false; }
        if (sentidos.MasCercano(Sirve) is null || !mapaQueVende(sentidos.Mapa))
        {
            var lugarCaminando = _entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, f => esElVendedor(f), mapaQueVende,
                                                         Pisable(sentidos), SaltosHastaElVendedor);
            // DETRÁS DE UNA PUERTA: el Vendedor de Caballos de Tiama está adentro de un edificio cerrado, y la búsqueda sólo encuentra
            // a quien se llega caminando (ronda 109: Elmo parado en el 218 y "no hay vendedor a mano"). Se va a su mapa y se abre la
            // puerta, como en las compras de siempre (`AbrirUnaPuertaAsync`).
            if (lugarCaminando is null && DondeNaceElVendedor(sentidos, esElVendedor, mapaQueVende) is { } nace)
            {
                if (sentidos.Mapa != nace.Mapa)
                    await IrHastaAsync(transporte, sentidos, nace.Mapa, nace.X, nace.Y, cerrada, ct, RadioDelMostrador,
                                       topeDeMapas: SaltosHastaElVendedor);
                if (sentidos.Mapa == nace.Mapa && await AbrirUnaPuertaAsync(transporte, sentidos, f => esElVendedor(f), cerrada, ct))
                    lugarCaminando = _entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, f => esElVendedor(f), mapaQueVende,
                                                             Pisable(sentidos), SaltosHastaElVendedor);
            }
            if (lugarCaminando is not { } lugar) return Corta("no hay vendedor a mano");
            if (!await IrHastaAsync(transporte, sentidos, lugar.Mapa, lugar.X, lugar.Y, cerrada, ct, RadioDelMostrador,
                                    topeDeMapas: Math.Max(Navegante.TopeDeMapas, lugar.Saltos))
                && !(sentidos.Mapa == lugar.Mapa && await AbrirUnaPuertaAsync(transporte, sentidos, f => esElVendedor(f), cerrada, ct)
                     && await IrHastaAsync(transporte, sentidos, lugar.Mapa, lugar.X, lugar.Y, cerrada, ct, RadioDelMostrador))
                && sentidos.Mapa != lugar.Mapa) return Corta($"no llegó a m{lugar.Mapa} ({lugar.X},{lugar.Y})");
        }
        if (sentidos.MasCercano(Sirve) is not { } v) return Corta("no ve al vendedor");
        if (v.Pasos > RadioDelMostrador
            && !await IrHastaAsync(transporte, sentidos, sentidos.Mapa, v.Quien.X, v.Quien.Y, cerrada, ct, RadioDelMostrador))
            return Corta($"no llega al mostrador ({v.Pasos} pasos)");
        if (sentidos.Donde(v.Quien.CharIndex) is { } delVendedor
            && !await EntrarAlMostradorAsync(transporte, sentidos, (delVendedor.X, delVendedor.Y), cerrada, ct))
            return Corta("no entra al mostrador");
        if (sentidos.Donde(v.Quien.CharIndex) is not { } mostrador) return Corta("lo perdió de vista");
        transporte.Mandar(Paquete(ClientPacketId.DoubleClick, w => w.WriteByte(mostrador.X).WriteByte(mostrador.Y)));
        for (int espera = 0; espera < 12 && !sentidos.Comerciando; espera++) await Task.Delay(250, ct);
        if (!sentidos.Comerciando) return Corta($"no le abrió la tienda (ficha {v.Quien.FichaNpc})");
        bool la = false;
        if (sentidos.EnLaTienda(queCompra) is not { } oferta) Corta("no tiene lo que busca en la vitrina");
        else
        {
            int antes = sentidos.CuantoTiene(queCompra);
            transporte.Mandar(Paquete(ClientPacketId.CommerceBuy, w => w.WriteByte(oferta.Ranura).WriteInteger(1)));
            for (int espera = 0; espera < 12 && sentidos.CuantoTiene(queCompra) <= antes; espera++) await Task.Delay(250, ct);
            la = sentidos.CuantoTiene(queCompra) > antes;
            if (!la) Corta($"no le vendió (ranura {oferta.Ranura}, precio {oferta.Precio}, oro {sentidos.Oro})");
        }
        transporte.Mandar(Paquete(ClientPacketId.CommerceEnd, _ => { }));
        await Task.Delay(_rng.Next(400, 900), ct);
        return la;
    }
}
