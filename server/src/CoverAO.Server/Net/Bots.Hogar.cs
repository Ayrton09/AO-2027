using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>
/// EL HOGAR DONDE HAY MENOS BOTS (pedido del tester, 27/11, decidido por el autor). Los bots se amontonaban en los mismos lugares, y los
/// más fuertes se quedaban con todo. En la base del tester del 28/11, 62 de los 100 hogares estaban en Rinkel. El bot pone el hogar
/// donde le venden (<see cref="PonerElHogarAsync"/>), y con el Server.ini que se distribuye eso es casi sólo Rinkel. Las otras ciudades
/// donde le venden (Tiama, Nueva Esperanza y, para el republicano, Illiandor, Lindos y Suramei) quedan en otras tierras: a pie no se
/// llega, así que va en pasaje como por la montura (<see cref="CruzarConUnPaseAsync"/>). Una mudanza por sesión, y sólo si en su hogar
/// hay <see cref="BotsDeMasParaMudarse"/> bots más que en el que menos tiene de los que puede elegir.
/// </summary>
public sealed partial class Bot
{
    /// <summary>Cuántos bots más que en la ciudad que menos tiene tiene que haber en su hogar para que se mude.</summary>
    public const int BotsDeMasParaMudarse = 3;

    /// <summary>Cada cuánto vuelve a mirar si se muda, y cuántas veces lo intenta por sesión si no llega.</summary>
    private const int EsperaDeLaMudanzaMs = 20 * 60_000, IntentosDeMudanza = 3;

    /// <summary>
    /// Hasta cuántos mapas camina para llegar al sacerdote del hogar nuevo en su misma tierra. El viaje de siempre corta a
    /// <see cref="Navegante.TopeDeMapas"/>, y de Illiandor a Suramei, sin pasar por el Dungeon de novatos, hay diez: en la base del
    /// tester de la 1.1.21 (07/12) los republicanos de Illiandor que se mudaban a Suramei no daban un paso ("no llegó al sacerdote").
    /// </summary>
    public const int SaltosHastaElHogarNuevo = 16;

    /// <summary>
    /// ¿LLEGA A PIE AL HOGAR NUEVO SIN CRUZAR LO QUE LO MATA? Por el camino de siempre del viaje (<paramref name="caminoDeSiempre"/>,
    /// <see cref="PorElCaminoDeSiempre"/>: ningún mapa donde nace lo que lo mata de dos golpes), en <see cref="SaltosHastaElHogarNuevo"/>,
    /// salvo el primer mapa que cruza: desde ahí el viaje vuelve a buscar el camino. De Illiandor a Suramei hay dos: el Sendero del este
    /// (277 a 279, con Ents, Tortugas Gigantes y Osos Pardos que pegan hasta 135) y la costa (421 a 499) con el Bosque de Suramei (282 y
    /// 283, con Ents que pegan hasta 90, 180 en dos golpes). En `suramei0912a`, Xena (201 de vida) fue por la costa, 12 mapas, y se mudó;
    /// los de 136 a 174 de vida (Anselmo, Nereo, Pancho, Queralt, Carmela, Urian) no pasaban ni uno ni otro, el viaje iba por el más
    /// corto, el Sendero, y lo cortaban: cinco con un Ent a tiro y Pancho sin tramos, esquivando Tortugas. La salida de Illiandor (193) tiene Osos y la cruzan todos. El primer mapa, siempre que lo deje entrar (<paramref name="pisable"/>):
    /// al lado de Illiandor está el Dungeon de novatos.
    /// </summary>
    public static bool SeLlegaSinPeligro(GameData datos, Navegante mapas, int desde, (byte X, byte Y) donde, int destino,
                                         Func<int, bool> pisable, Func<int, bool> caminoDeSiempre)
    {
        if (desde == destino) return true;
        var vecinos = datos.MapExits.Where(kv => kv.Key.Map == desde).Select(kv => kv.Value.DestMap).ToHashSet();
        return mapas.PuertaHacia(desde, destino, donde, pisable: m => m == destino || (vecinos.Contains(m) && pisable(m)) || caminoDeSiempre(m),
                                 topeDeSaltos: SaltosHastaElHogarNuevo) is not null;
    }

    private long _proximaMudanza;
    private int _intentosDeMudanza;

    /// <summary>
    /// LA MUDANZA QUE SE CORTÓ A MITAD DE CAMINO se retoma a los <see cref="VueltaDeLaMudanzaMs"/>, sin volver a decidir desde donde quedó, hasta
    /// <see cref="VueltasDeLaMudanza"/> veces por sesión. En `suramei0912a` los de nivel 22 a 25 que iban de Illiandor a Suramei cortaban
    /// el viaje en el Lago y en el Bosque de Suramei con un Ent que les pegaba (Chela, Flora, Milo, Druso, Gema, Gaspar, Dimas), y la
    /// mudanza no se volvía a mirar hasta 20 minutos después.
    /// </summary>
    private const int VueltaDeLaMudanzaMs = 2 * 60_000, VueltasDeLaMudanza = 5;

    private (int Mapa, byte Ciudad)? _mudanzaPendiente;
    private int _vueltasDeLaMudanza;
    private bool _seMudoDeHogar;

    /// <summary>
    /// ¿A QUÉ CIUDAD SE MUDA? A la de <paramref name="candidatas"/> con menos bots, si en la suya (<paramref name="miCiudad"/>) hay
    /// <see cref="BotsDeMasParaMudarse"/> o más que en ésa. <paramref name="bots"/> cuenta los OTROS bots por ciudad. Entre las que tienen
    /// lo mismo, la de su misma tierra (<paramref name="mismaTierra"/>), que no pide pasaje, y después la del sorteo por su nombre, así
    /// no van todos a la misma. Null si se queda.
    /// </summary>
    public static (int Mapa, byte Ciudad)? CiudadParaMudarse(IEnumerable<(int Mapa, byte Ciudad)> candidatas, byte miCiudad,
                                                           IReadOnlyDictionary<byte, int> bots, Func<int, bool> mismaTierra,
                                                           string nombre)
    {
        int enLaMia = bots.GetValueOrDefault(miCiudad);
        var mejor = candidatas.Where(c => c.Ciudad != miCiudad)
            .OrderBy(c => bots.GetValueOrDefault(c.Ciudad))
            .ThenByDescending(c => mismaTierra(c.Mapa))
            .ThenBy(c => (SemillaDelNombre(nombre) ^ c.Mapa * 7919) & 0x7FFF)
            .Cast<(int Mapa, byte Ciudad)?>()
            .FirstOrDefault();
        return mejor is { } m && enLaMia >= bots.GetValueOrDefault(m.Ciudad) + BotsDeMasParaMudarse ? m : null;
    }

    /// <summary>
    /// Cuántas veces más plazas de caza por bot (<see cref="PlazasPorBot"/>) tiene que darle otra ciudad para que se mude aunque allá
    /// haya más bots que en la suya.
    /// </summary>
    public const int VecesMasPlazasParaMudarse = 2;

    /// <summary>
    /// LAS PLAZAS DE CAZA desde un lugar: el cupo de cazadores (<see cref="CupoDeCazadores"/>) de cada mapa donde se caza
    /// (<paramref name="seCazaAhi"/>), contando las presas que nacen ahí, en el propio y en los que se llega a
    /// <paramref name="saltos"/> mapas o menos por <paramref name="pisable"/>. Es cuántos bots cazan bien alrededor de una ciudad.
    /// </summary>
    public static int PlazasDeCaza(GameData datos, Navegante mapas, int mapa, (byte X, byte Y) desde, Func<int, bool> esPresa,
                                   Func<int, bool> seCazaAhi, Func<int, bool>? pisable, int saltos)
    {
        int Plazas(int m)
        {
            if (!seCazaAhi(m) || !datos.MapSpawns.TryGetValue(m, out var nacen)) return 0;
            int presas = nacen.Count(n => esPresa(n.NpcIndex));
            return presas == 0 ? 0 : CupoDeCazadores(presas);
        }
        var vistos = new HashSet<int> { mapa };
        int suma = Plazas(mapa);
        foreach (var (m, _, _, _) in mapas.MapasAlcanzables(mapa, desde, saltos, pisable))
            if (vistos.Add(m)) suma += Plazas(m);
        return suma;
    }

    /// <summary>Las plazas de caza de una ciudad (<see cref="PlazasDeCaza"/>) que le tocan a cada bot con el hogar ahí, contándose él:
    /// <paramref name="otrosBots"/> son los demás.</summary>
    public static double PlazasPorBot(int plazas, int otrosBots) => plazas / (double)(otrosBots + 1);

    /// <summary>
    /// ¿A QUÉ CIUDAD SE MUDA POR LA CAZA? A la de <paramref name="candidatas"/> que más plazas por bot le da (<see cref="PlazasPorBot"/>),
    /// si son <see cref="VecesMasPlazasParaMudarse"/> veces o más las de la suya, aunque allá haya más bots. Base del tester de la
    /// 1.1.21 (07/12): 22 bots con el hogar en Tiama, una isla con pocos mapas de caza de cupo 1, y 86 en Rinkel, que tiene muchos más
    /// mapas. Por la cuenta de bots (<see cref="CiudadParaMudarse"/>) nadie se iba de Tiama, y en 41 horas los de la isla cazaron 34
    /// presas de mediana contra 1270 del resto. Null si se queda.
    /// </summary>
    public static (int Mapa, byte Ciudad)? CiudadConMasPlazas(IEnumerable<(int Mapa, byte Ciudad, int Plazas)> candidatas, byte miCiudad,
                                                            int plazasDeLaMia, IReadOnlyDictionary<byte, int> bots)
    {
        double mia = PlazasPorBot(plazasDeLaMia, bots.GetValueOrDefault(miCiudad));
        var mejor = candidatas.Where(c => c.Ciudad != miCiudad)
            .Select(c => (c.Mapa, c.Ciudad, PorBot: PlazasPorBot(c.Plazas, bots.GetValueOrDefault(c.Ciudad))))
            .OrderByDescending(c => c.PorBot)
            .Cast<(int Mapa, byte Ciudad, double PorBot)?>()
            .FirstOrDefault();
        return mejor is { } m && m.PorBot > 0 && m.PorBot >= mia * VecesMasPlazasParaMudarse ? (m.Mapa, m.Ciudad) : null;
    }

    /// <summary>
    /// ¿ESA CIUDAD LE DA AL MENOS LAS PLAZAS POR BOT DE LA SUYA? La mudanza a la que tiene menos bots (<see cref="CiudadParaMudarse"/>) sólo
    /// va adonde no le toca menos caza: si no, mandaba gente a Tiama, que con pocos bots ya está llena, y la de <see cref="CiudadConMasPlazas"/>
    /// la volvía a sacar.
    /// </summary>
    public static bool NoPierdePlazas(int plazasAlla, int botsAlla, int plazasDeLaMia, int botsEnLaMia) =>
        PlazasPorBot(plazasAlla, botsAlla) >= PlazasPorBot(plazasDeLaMia, botsEnLaMia);

    /// <summary>Las plazas de caza (<see cref="PlazasDeCaza"/>) alrededor de la llegada de una ciudad, para este bot.</summary>
    private int PlazasDeLaCiudad(SentidosDelBot s, byte ciudad)
    {
        int nivel = s.Nivel, vida = s.VidaMaxima;
        bool curaVeneno = AntidotosDe(s) > 0;
        var datos = _entorno.Datos;
        var llegada = Cities.SpawnTile(ciudad);
        Func<int, bool> seCazaAhi = m => !HayGuardiaQueLoAtaca(m)
            && SeCazaAhi(datos.IsPkMap(m), datos.MapSpawns.TryGetValue(m, out var nacen) ? nacen.Select(n => n.NpcIndex) : [],
                         f => EsPeligroso((short)f, vida, nivel, true, curaVeneno));
        return PlazasDeCaza(datos, _entorno.Mapas, llegada.Map, ((byte)llegada.X, (byte)llegada.Y),
                            f => EsPresa((short)f, vida, nivel, true, curaVeneno), seCazaAhi, CruzaSinPeligro(s), SaltosHastaElCotoQueSuma);
    }

    /// <summary>Las ciudades que pueden ser su hogar y donde le venden, con un sacerdote para pedírselo.</summary>
    private IEnumerable<(int Mapa, byte Ciudad)> CiudadesParaElHogar() =>
        PacketDispatcher.MapasDeHogar.Where(c => PacketDispatcher.PuedeSerHogarDe(c.Mapa, _miBando) && LeVendenAca(c.Mapa)
            && _entorno.Datos.MapSpawns.TryGetValue(c.Mapa, out var nacen) && nacen.Any(s => EsSacerdote((short)s.NpcIndex)));

    /// <summary>
    /// LO QUE SUMA LA CAZA DESDE UN LUGAR: lo mejor entre lo de ahí y el coto que más suma a <see cref="SaltosHastaElCotoQueSuma"/> mapas o
    /// menos sin cruzar peligro, contado como en <see cref="BuscarDondeCazarAsync"/>. Para no mudarse adonde no tiene qué cazar: en la ronda
    /// 199 (27/11) Ciro, Guerrero de nivel 29, se mudó a Nueva Esperanza y ganó 107 mil de experiencia contra 1,13 millones sin mudarse,
    /// yendo y viniendo entre el 111, el 112 y el 114.
    /// </summary>
    private int LoQueSumaDesde(SentidosDelBot s, int mapa, (byte X, byte Y) desde)
    {
        int nivel = s.Nivel, vida = s.VidaMaxima;
        bool curaVeneno = AntidotosDe(s) > 0;
        var datos = _entorno.Datos;
        Func<int, int> rinde = f => EsPresa((short)f, vida, nivel, true, curaVeneno) ? RecompensaDePresa(datos.Npc(f), nivel) : 0;
        Func<int, bool> seCazaAhi = m => !HayGuardiaQueLoAtaca(m)
            && SeCazaAhi(datos.IsPkMap(m), datos.MapSpawns.TryGetValue(m, out var nacen) ? nacen.Select(n => n.NpcIndex) : [],
                         f => EsPeligroso((short)f, vida, nivel, true, curaVeneno));
        return Math.Max(seCazaAhi(mapa) ? _entorno.Mapas.LoQueSuma(mapa, desde, rinde)?.Suma ?? 0 : 0,
                        _entorno.Mapas.CotoQueMasSuma(mapa, desde, rinde, SaltosHastaElCotoQueSuma, CruzaSinPeligro(s), seCazaAhi)?.Suma ?? 0);
    }

    /// <summary>
    /// ¿Su hogar de ahora es uno al que se mudó, en una ciudad donde le venden? Nix e Illiandor, adonde lo manda el servidor al
    /// graduarse, no cuentan: ésos se siguen cambiando al pasar por Rinkel, como siempre. En la ronda 199 a 203 (28/11), contándolos,
    /// Karim, Herrero republicano de nivel 15, se quedaba con el hogar en Illiandor, donde el banquero no le presta: 21 mil de
    /// experiencia contra 191 a 278 mil.
    /// </summary>
    private bool YaTieneElHogarDondeLeVenden() =>
        _entorno.HogarDe(Nombre) is { } ciudad && ciudad is not (Cities.Nix or Cities.Illiandor)
        && CiudadesParaElHogar().Any(c => c.Ciudad == ciudad);

    /// <summary>
    /// EL HOGAR ENTRE GUARDIAS QUE VAN POR ÉL (base del tester del 05/12, 1.1.18). El hogar se pide con el bando de ese momento, y el
    /// que lo puso en Ullathorpe o en Illiandor y después se hizo renegado queda con la runa y la vuelta del muerto apuntando a una
    /// ciudad cuyos guardias lo matan. En esa base, Nora (Cazadora renegada, hogar en Ullathorpe) tenía 823 muertes, Fiona (Clériga,
    /// mismo hogar) 291 y Raisa (hogar en Illiandor) 195: Fiona revivía al lado del sacerdote de Ullathorpe (51,31), entre el Bardo
    /// (46,33) y el Paladín (53,33) de la guardia. Con el hogar así no usa la runa ni vuelve al hogar de muerto, revive en una ciudad
    /// que pueda ser su hogar (las neutrales, para el renegado) y ahí lo cambia (<see cref="PonerElHogarAsync"/>).
    /// </summary>
    public static bool HogarEntreGuardias(byte? ciudad, Func<int, bool> hayGuardiaQueLoAtaca) =>
        ciudad is { } c && (hayGuardiaQueLoAtaca(Cities.SpawnTile(c).Map) || hayGuardiaQueLoAtaca(Cities.DeadTile(c).Map));

    /// <summary>¿Adonde lo llevan la runa y la vuelta del muerto hay guardias que van por él? Con la regla de la casa
    /// <c>VolverALaNeutral</c> el servidor lo lleva a una neutral (<see cref="PacketDispatcher.CiudadDeLaVuelta"/>), y entonces no.</summary>
    private bool HogarEntreGuardias() => _miBando != 0 && HogarEntreGuardias(CiudadDeLaRuna(), HayGuardiaQueLoAtaca);

    /// <summary>La ciudad adonde lo llevan la runa y la vuelta del muerto: su hogar, o la neutral de
    /// <see cref="PacketDispatcher.CiudadDeLaVuelta"/>. Sin el bando todavía, el hogar.</summary>
    private byte? CiudadDeLaRuna() =>
        _entorno.HogarDe(Nombre) is not { } hogar ? null
        : _miBando == 0 ? hogar
        : PacketDispatcher.CiudadDeLaVuelta(hogar, _miBando, _miNivel, _entorno.Datos, _entorno.Ini);

    /// <summary>¿El hogar que tiene puesto está entre guardias que van por él? Aunque la vuelta lo lleve a otra ciudad, ése lo
    /// cambia (<see cref="PonerElHogarAsync"/>) y, muerto, vuelve enseguida (<see cref="VuelveAlHogarDeMuerto"/>).</summary>
    private bool HogarPuestoEntreGuardias() => _miBando != 0 && HogarEntreGuardias(_entorno.HogarDe(Nombre), HayGuardiaQueLoAtaca);

    /// <summary>¿Tiene una runa que lo lleve a casa sin dejarlo entre guardias? Ver <see cref="HogarEntreGuardias"/>.</summary>
    private bool TieneRunaQueSirve(SentidosDelBot sentidos) =>
        sentidos.Ranura(obj => _entorno.Datos.Obj(obj) is { ObjType: ObjTypeRuna }) != 0 && !HogarEntreGuardias();

    /// <summary>
    /// ¿LA RUNA LO SACA DE ACÁ? Vivo, sólo en un mapa seguro o parado en una arena: en otro lado el servidor contesta el 468 y no lo mueve
    /// (VB6 InvUsuario.bas:1356-1372, ver `PacketDispatcher`).
    /// </summary>
    public static bool LaRunaLoSacaDe(GameData datos, int mapa, (byte X, byte Y) donde, bool vivo) =>
        !vivo || !datos.IsPkMap(mapa) || datos.IsArena(mapa, donde.X, donde.Y);

    /// <summary>Usar la runa, salvo con el hogar entre guardias (<see cref="HogarEntreGuardias"/>).</summary>
    private bool UsarLaRuna(TransporteDeBot transporte, SentidosDelBot sentidos) =>
        !HogarEntreGuardias() && Usar(transporte, sentidos, o => o.ObjType == ObjTypeRuna);

    /// <summary>Los otros bots conectados, por la ciudad de su hogar.</summary>
    private Dictionary<byte, int> HogaresDeLosOtros()
    {
        var cuenta = new Dictionary<byte, int>();
        foreach (var nombre in _entorno.EnElMundo.Keys)
            if (!string.Equals(nombre, Nombre, StringComparison.OrdinalIgnoreCase) && _entorno.HogarDe(nombre) is { } c)
                cuenta[c] = cuenta.GetValueOrDefault(c) + 1;
        return cuenta;
    }

    /// <summary>
    /// MUDARSE DE HOGAR a la ciudad con menos bots (<see cref="CiudadParaMudarse"/>): cruza en pasaje si es otra tierra, camina hasta el
    /// sacerdote y le pide el hogar. Devuelve si se ocupó de esto.
    /// </summary>
    private async Task<bool> MudarseDeHogarAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        long ahora = Environment.TickCount64;
        if (_acompana is not null || _seMudoDeHogar || (_intentosDeMudanza >= IntentosDeMudanza && _mudanzaPendiente is null)
            || ahora < _proximaMudanza
            || !sentidos.Vivo || _miBando == 0 || sentidos.Nivel <= GameLimits.NewbieMaxLevel) return false;
        _proximaMudanza = ahora + EsperaDeLaMudanzaMs;
        if (_entorno.HogarDe(Nombre) is not { } miCiudad) return false;
        var datos = _entorno.Datos;
        int desde = sentidos.Mapa;
        bool puedeCruzar = sentidos.Skill(GameLimits.SkillNavegacion) >= _entorno.Ini.NavegacionParaCruzar
                           && PlataDe(sentidos) >= PlataDelPase;
        (int Mapa, byte Ciudad) destino;
        if (_mudanzaPendiente is { } pendiente && datos.MismaTierra(pendiente.Mapa, desde))
        {
            destino = pendiente;
            Console.WriteLine($"[bot {Nombre}] sigue la mudanza a m{destino.Mapa} desde m{desde}");
        }
        else if (_intentosDeMudanza < IntentosDeMudanza && ElegirLaMudanza() is { } elegida) destino = elegida;
        else { _mudanzaPendiente = null; return false; }
        _mudanzaPendiente = null;
        (int Mapa, byte Ciudad)? ElegirLaMudanza()
        {
            // Y SÓLO ADONDE DESDE LA LLEGADA DE LA CIUDAD TIENE PARA CAZAR LO MISMO QUE DESDE DONDE ESTÁ: ver `LoQueSumaDesde`. Se medía desde
            // el sacerdote, y los de Rinkel y Nueva Esperanza están detrás de puertas cerradas: desde ahí la cuenta daba 0 y ninguna ciudad le
            // ganaba a la propia. En la base del tester de la 1.1.18 había 22 bots con el hogar en Tiama, una isla con unos ocho mapas de caza
            // de cupo 1, y medido con 14 de ellos (`tiamaC`, 05/12), Tiama sumaba 3920 contra Rinkel y Nueva Esperanza en 0: no se iba nadie.
            // La llegada (`Cities.SpawnTile`) es donde lo deja la runa, afuera del templo.
            int aca = LoQueSumaDesde(sentidos, desde, sentidos.Posicion);
            // EN SU MISMA TIERRA, SÓLO ADONDE LLEGA SIN CRUZAR LO QUE LO MATA: ver `SeLlegaSinPeligro`.
            var candidatas = CiudadesParaElHogar()
                .Where(c => datos.MismaTierra(c.Mapa, desde)
                            ? SeLlegaSinPeligro(datos, _entorno.Mapas, desde, sentidos.Posicion, c.Mapa, Pisable(sentidos),
                                                PorElCaminoDeSiempre(datos, Pisable(sentidos), _ => true, c.Mapa, sentidos.VidaMaxima, false))
                            : puedeCruzar && HayPaseSinGuardias(datos, desde, c.Mapa, HayGuardiaQueLoAtaca))
                .Where(c => Cities.SpawnTile(c.Ciudad) is var llegada
                            && LoQueSumaDesde(sentidos, llegada.Map, ((byte)llegada.X, (byte)llegada.Y)) >= aca)
                .ToList();
            // Y POR LA CAZA QUE LE TOCA: ver `NoPierdePlazas` y `CiudadConMasPlazas`.
            var bots = HogaresDeLosOtros();
            int plazasDeLaMia = PlazasDeLaCiudad(sentidos, miCiudad), botsEnLaMia = bots.GetValueOrDefault(miCiudad);
            var conPlazas = candidatas.Select(c => (c.Mapa, c.Ciudad, Plazas: PlazasDeLaCiudad(sentidos, c.Ciudad))).ToList();
            var sinPerder = conPlazas.Where(c => NoPierdePlazas(c.Plazas, bots.GetValueOrDefault(c.Ciudad), plazasDeLaMia, botsEnLaMia))
                .Select(c => (c.Mapa, c.Ciudad));
            var porLosBots = CiudadParaMudarse(sinPerder, miCiudad, bots, m => datos.MismaTierra(m, desde), Nombre);
            bool porLaCaza = porLosBots is null;
            if ((porLosBots ?? CiudadConMasPlazas(conPlazas, miCiudad, plazasDeLaMia, bots)) is not { } elegida) return null;
            _intentosDeMudanza++;
            Console.WriteLine($"[bot {Nombre}] se muda de hogar a m{elegida.Mapa} (ciudad {elegida.Ciudad}) desde m{desde}" +
                              (porLaCaza ? $" por la caza: {plazasDeLaMia} plazas para {botsEnLaMia + 1} bots en la suya" : ""));
            return elegida;
        }
        var templo = datos.MapSpawns[destino.Mapa].First(s => EsSacerdote((short)s.NpcIndex));
        if (!datos.MismaTierra(sentidos.Mapa, destino.Mapa))
        {
            if (sentidos.Oro < PlataDelPase && TieneBanquero(sentidos.Mapa)) await RetirarParaComprarAsync(transporte, sentidos, cerrada, ct);
            if (sentidos.Oro < PlataDelPase || !await CruzarConUnPaseAsync(transporte, sentidos, destino.Mapa, cerrada, ct)) return true;
        }
        // Y LEJOS A PIE TAMBIÉN: ver `SaltosHastaElHogarNuevo`.
        int mapaDelViaje = sentidos.Mapa;
        int saltos = _entorno.Mapas.PuertaHacia(sentidos.Mapa, destino.Mapa, sentidos.Posicion, pisable: Pisable(sentidos),
                                                topeDeSaltos: SaltosHastaElHogarNuevo)?.Saltos ?? Navegante.TopeDeMapas;
        if (!await IrHastaAsync(transporte, sentidos, destino.Mapa, (byte)templo.X, (byte)templo.Y, cerrada, ct, RadioDelHogar,
                                topeDeMapas: Math.Max(Navegante.TopeDeMapas, saltos), porCualquierCamino: true)
            && sentidos.Mapa != destino.Mapa)
        {
            Console.WriteLine($"[bot {Nombre}] no llegó al sacerdote de m{destino.Mapa} para mudarse (quedó en m{sentidos.Mapa})");
            // Y SI AVANZÓ, LA RETOMA AL RATO (ver `VueltaDeLaMudanzaMs`), salvo que lo haya cortado lo que lo mata o se le hayan ido los
            // tramos esquivando peligros.
            if (sentidos.Mapa != mapaDelViaje && !_cortoPorLoQueLoMata && !_agotadoPorPeligro && _vueltasDeLaMudanza < VueltasDeLaMudanza)
            {
                _vueltasDeLaMudanza++;
                _mudanzaPendiente = destino;
                _proximaMudanza = Environment.TickCount64 + VueltaDeLaMudanzaMs;
            }
            return true;
        }
        _proximoHogar = 0;
        await PedirElHogarAsync(transporte, sentidos, cerrada, ct);
        _seMudoDeHogar = _entorno.HogarDe(Nombre) == destino.Ciudad;
        Console.WriteLine($"[bot {Nombre}] {(_seMudoDeHogar ? "se mudó" : "no pudo mudarse")} de hogar a m{destino.Mapa}");
        return true;
    }
}
