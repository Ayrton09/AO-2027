using System.Security.Cryptography;
using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;

namespace CoverAO.Server.Net;

/// <summary>Cómo va a intentar entrar el bot en su próxima vida. Mientras no haya entrado nunca, si un intento
/// falla se pasa a la siguiente, así que en tres vidas prueba las tres formas: la cuenta y el personaje ya
/// existen, la cuenta existe pero le falta el personaje, y no existe nada. Ver <c>Bot.DespuesDeUnFracaso</c>.</summary>
public enum ComoEntrar { Entrar, SoloPersonaje, Alta }

/// <summary>Cómo huye un bot de lo que lo asusta: alejándose, pidiéndole al sacerdote que tiene a mano o con la runa a casa.</summary>
public enum Huida { Alejarse, Sacerdote, Runa }

/// <summary>
/// Qué clase de jugador es este bot. Sale del nombre, así que cada uno es siempre el mismo.
///
/// <para>Existe porque la diferencia entre "hay gente jugando" y "hay bots" no está en lo que hace UNO sino
/// en que todos hagan lo mismo. Seis personajes que salen a cazar con el mismo ritmo, la misma pausa y el
/// mismo radio se leen como seis copias; uno que caza, otro que da vueltas por el pueblo y otro que se
/// conecta un rato corto se leen como tres personas.</para>
/// </summary>
internal enum Temperamento
{
    /// <summary>Sale a matar criaturas y vuelve. Es el que sube de nivel.</summary>
    Cazador,
    /// <summary>Caza, pero con menos ganas: pasea más, se aleja menos y descansa seguido.</summary>
    Tranquilo,
    /// <summary>Casi no pelea: da vueltas, se queda parado, mira. El que está conectado haciendo nada.</summary>
    Paseante,
}

/// <summary>
/// Un bot: una cuenta, un personaje y una conducta. Habla el protocolo AO por un
/// <see cref="TransporteDeBot"/>, así que para el resto del servidor es un jugador más — pasa por el mismo
/// login, los mismos intervalos, el mismo anticheat y los mismos topes de cadencia.
///
/// <para><b>Lo que sabe hacer</b>: entrar, pasear por su zona, cazar criaturas que le queden chicas —a mano o
/// con hechizos, si sabe—, levantar lo que dejan, tomar pociones, comer, beber, meditar, repartir los puntos
/// que da subir de nivel, ir a un mercader a vender el botín y reponer, cortar la pelea cuando queda débil,
/// buscar un sacerdote si muere, irse a dormir cuando se le hizo tarde y volver más tarde. Lo que ve del
/// mundo se lo arma <see cref="SentidosDelBot"/> con los paquetes que le manda el servidor — los mismos que
/// recibe el cliente de una persona, ni uno más. Lo único que no hace es HABLAR.</para>
///
/// <para><b>El orden de las decisiones ES la conducta</b>, y va de lo urgente a lo opcional: no morirse,
/// comer, repartir puntos, juntar lo que quedó tirado, ir a vender, recuperar maná, pelear, y pasear sólo si
/// no hay nada mejor. Cada bot además tiene un <see cref="Temperamento"/> que sale de su nombre, así que dos
/// no hacen la misma mezcla.</para>
///
/// <para><b>El ritmo no es decorativo.</b> Un bot que camina a intervalos clavados se distingue de un humano
/// desde la primera pantalla, y además choca contra los relojes del servidor: el paso mínimo lo pone
/// <c>IntervaloParaCaminar</c> y el techo de paquetes por segundo lo corta la sesión. Los números de acá
/// están holgados contra los dos.</para>
/// </summary>
public sealed partial class Bot
{
    // ── El ritmo humano ───────────────────────────────────────────────────────────────────────────────
    private const int PasoMinMs = 180, PasoMaxMs = 420;         // entre dos pasos de una misma caminata
    private const int PasosMin = 2, PasosMax = 7;               // largo de una caminata antes de doblar
    private const int PausaMinMs = 1_500, PausaMaxMs = 9_000;   // parado entre caminata y caminata
    private const int QuedoMinMs = 15_000, QuedoMaxMs = 60_000; // el rato largo sin hacer nada
    private const int UnaDeCadaTantas = 8;                      // cada cuántas pausas toca una larga
    // Cazando sin nada al alcance, más corto: ver `LaPausaDespuesDelPaseo`.
    public const int PausaCazandoMinMs = 500, PausaCazandoMaxMs = 2_000;
    public const int UnaDeCadaTantasCazando = 30;
    private const int MirarAlrededorMs = 900;                   // lo que tarda en dar el primer paso al entrar

    /// <summary>Cuánto se le da al servidor para contestar un paso del login. Generoso a propósito: verificar
    /// una contraseña son 210.000 vueltas de PBKDF2 y, con varios bots entrando a la vez, esperan en fila.</summary>
    private const int PlazoDeRespuestaMs = 20_000;

    /// <summary>Intentos seguidos de entrar sin lograrlo antes de que el bot se dé por vencido y lo diga. No
    /// se reintenta para siempre: si el nombre lo tiene un jugador de verdad, o el mundo está lleno, insistir
    /// cada quince segundos hasta que alguien apague el servidor no arregla nada y ensucia el log. El servidor que
    /// manda a volver más tarde no cuenta (<see cref="EsCartelDeVolverMasTarde"/>), y el nombre que ya es de otro lo
    /// deja antes de intentar (<see cref="VivirAsync"/>).</summary>
    private const int IntentosAntesDeRendirse = 3;

    private const int ReconectaMinS = 5, ReconectaMaxS = 20;

    /// <summary>Cuánto espera para volver a probar el que el servidor mandó a volver más tarde: de 2 a 5 minutos, lo que
    /// propone la auditoría del 13/10. Insistir cada pocos segundos no lo abre antes.</summary>
    private const int VolverMasTardeMinS = 120, VolverMasTardeMaxS = 300;

    /// <summary>Cómo terminó una vida: adentro del mundo, rechazado, o con el servidor cerrado por un rato.</summary>
    internal enum FinDeLaVida { Entro, NoEntro, VolverMasTarde }

    // ── La caza ───────────────────────────────────────────────────────────────────────────────────────
    /// <summary>Vida (de 0 a 1) a la que toma una poción roja, a la que corta la pelea y se aleja, y a la que
    /// vuelve a pelear. Los tres están holgados a propósito: un bot que muere se queda cadáver donde cayó
    /// —revivir necesita un sacerdote— así que la conducta cuidadosa no es prolijidad, es lo que lo mantiene
    /// en el mundo.</summary>
    private const double TomaPocion = 0.60, SeRetira = 0.35, VuelveAPelear = 0.80;

    /// <summary>Con esta cantidad en la mochila, una poción deja de ser un recurso que se cuida.</summary>
    private const int PocionesDeSobra = 20;

    /// <summary>
    /// ¿SE TOMA UNA POCIÓN? Con pocas, sólo para no morirse. Con la mochila llena, también para volver a pelear.
    ///
    /// <para>Entre <see cref="TomaPocion"/> y <see cref="VuelveAPelear"/> el bot no hacía ninguna de las dos cosas:
    /// no se curaba —porque le sobraba vida— y no peleaba —porque le faltaba—, así que esperaba la curación
    /// natural, que DE PIE devuelve dos puntos cada sesenta y cuatro segundos (`Survival.HealIntervalTicks`).
    /// Medido en `verdad7`: rachas de nueve, ocho y siete minutos sin matar nada, en un mapa con diecinueve
    /// murciélagos y nueve escorpiones, con mil quinientas pociones rojas encima. Un jugador con la mochila así
    /// se toma una y sigue.</para>
    /// </summary>
    public static bool HoraDeTomarPocion(double salud, int pociones) =>
        salud < TomaPocion ||
        (pociones >= PocionesDeSobra && salud < VuelveAPelear);

    /// <summary>Energía mínima para pegar. El golpe la gasta (VB6 <c>StaRequerido</c>) y sin ella el servidor
    /// no swingea, así que seguir mandando golpes sería mandar paquetes al vacío.</summary>
    private const double FuelleMinimo = 0.20;

    /// <summary>Pasos hasta la presa: más lejos que esto no vale la pena, y encima probablemente esté del otro
    /// lado de algo. Es la mitad de lo que el jugador ve en pantalla.</summary>
    private const int RadioDeCaza = 12;

    /// <summary>Pasos gastados persiguiendo antes de soltar la presa. Sin esto, un bot separado por una pared
    /// empuja contra ella para siempre.</summary>
    private const int PacienciaPersiguiendo = 30;

    /// <summary>Lo mismo contra una persona: la persigue mucho más (ver el corte en <see cref="CazarAsync"/>).</summary>
    public const int PacienciaConGente = 200;

    /// <summary>Cuánto se le puede animar: el golpe máximo de la criatura no puede pasar de esta parte de su
    /// vida. Es el equivalente a que una persona mire al bicho y calcule.</summary>
    private const int GolpeTolerable = 5;

    private const int GolpeMinMs = 1_100, GolpeMaxMs = 1_700;
    private const int PocionMinMs = 700, PocionMaxMs = 1_400;

    /// <summary>Cada cuánto, estando muerto, insiste con la resurrección. Es CORTO a propósito: el sacerdote
    /// del original CAMINA (<c>Movement=1</c> en su ficha), así que pedírselo una vez cada veinte segundos es
    /// apuntarle a donde estaba. Una persona tirada en el piso clica hasta que la levantan.</summary>
    private const int PruebaRevivirMs = 4_000;

    /// <summary>En cuánto se parte una pausa larga para poder reaccionar en el medio. NINGUNA espera puede ser
    /// un solo <c>Delay</c> largo: la primera versión se quedaba quieta hasta un minuto entero y en ese rato
    /// una criatura lo mataba sin que llegara a tomar una poción — dos de seis bots muertos en cuatro minutos,
    /// con mil quinientas pociones en la mochila.</summary>
    private const int RebanadaDePausaMs = 400;

    /// <summary>Radio de la zona propia, en baldosas. Más lejos que esto vuelve para adentro.
    ///
    /// <para>No es prolijidad: sin correa los bots se iban caminando de mapa en mapa y terminaban en cuevas
    /// que los mataban —medido, aparecieron en los mapas 20, 34 y 208 a los pocos minutos—. Un jugador de
    /// nivel uno se queda cerca de donde nació, y además un bot que se aleja deja de verse en la zona donde el
    /// que hostea quiere que se vea gente.</para></summary>
    private const int RadioDeCasa = 20;

    /// <summary>Desde cuántas baldosas se asusta de una criatura grande, y de cuántos golpes suyos se muere
    /// para considerarla grande. Tres golpes es poco margen a propósito: con la vida de un personaje nuevo,
    /// para cuando reacciona ya le pegaron uno.</summary>
    private const int RadioDeSusto = 3, GolpesQueAguanta = 3;

    /// <summary>Desde cuántas baldosas se da vuelta a mirar a alguien, y cada cuántas decisiones le pasa.</summary>
    private const int RadioDeMirar = 6, ChanceDeMirar = 25;

    /// <summary>
    /// ¿EL VIAJE SE AGOTÓ ESQUIVANDO PELIGROS? Sí, si se gastaron los tramos y la mitad o más se cortaron por algo que lo mata a la vista
    /// (<see cref="LoArrimaAlPeligro"/>). Es lo que dispara el rescate (<see cref="RescatarseAsync"/>) igual que el "desde acá no se
    /// llega": el viaje de compras que se agota así, con lo esencial faltando, y el que va al mapa seguro.
    ///
    /// <para>Pedido por el autor el 10/10 (la "opción C" de Fabia). Medido en `early181` (09/10): Fabia, nivel 16, sin pociones y con
    /// 40 mil monedas, salía del 27 a comprar a Rinkel y gastaba los 12 tramos en un segundo, 10 cortados por un peligro; se iba a
    /// descansar y volvía a cazar sin pociones.</para>
    /// </summary>
    public static bool AgotadoPorPeligro(int cortesPorPeligro, int tramosDelViaje) =>
        tramosDelViaje > 0 && cortesPorPeligro * 2 >= tramosDelViaje;

    /// <summary>Si el último viaje (<see cref="IrHastaAsync"/>) se agotó esquivando peligros (<see cref="AgotadoPorPeligro"/>).</summary>
    private bool _agotadoPorPeligro;

    /// <summary>Tramos de un viaje: cada uno es "caminar hasta la próxima puerta, o hasta el destino". Doce
    /// alcanzan para cruzar varios mapas y recalcular unas cuantas veces en el camino.</summary>
    private const int TramosPorViaje = 12;
    private const int EsperaTrabaMinMs = 800, EsperaTrabaMaxMs = 2_000;

    /// <summary>
    /// LO QUE TAPA EL PASO NO GASTA EL VIAJE, hasta tantas veces (<see cref="IrHastaAsync"/>): rodear al que se paró en el camino o
    /// esperar a que se corra no es un tramo nuevo. Con cada traba gastando uno —y la espera que sigue, otro—, el viaje que cruzaba
    /// un pasillo con otros bots se terminaba a mitad de camino: medido en `mid14` (01/10), Fabia, Ciro, Elmo, Milo y Lira yendo a
    /// Rinkel por el Río Otoren, con 9 a 12 trabas, ningún peligro y los doce tramos gastados. El tope queda para lo que no se corre
    /// nunca. Escapando no: ahí lo que tapa es lo que lo persigue, y se prueba otra salida.
    /// </summary>
    public const int TrabasPorViaje = 24;

    /// <summary>
    /// AL CRUZARSE CON ALGUIEN, CADA UNO POR SU DERECHA (<see cref="IrHastaAsync"/>). El camino sale de una búsqueda con el orden de
    /// los vecinos fijo, así que dos que venían de frente por el mismo camino calculaban el mismo desvío, se corrían para el mismo
    /// lado y se volvían a chocar una y otra vez (lo vio el tester, 03/12). Además de la baldosa del que tapa se evita la de su
    /// izquierda: el desvío sale por la derecha, y el que viene de frente, con la misma regla, por la otra. Es una traba BLANDA:
    /// vale sólo para calcular el camino siguiente, y si con ella no hay camino (un pasillo o un puente de dos de ancho) se
    /// calcula sin ella, como antes.
    /// </summary>
    public static (byte X, byte Y)? IzquierdaDelQueTapa((byte X, byte Y) desde, (byte X, byte Y) tapa)
    {
        int dx = tapa.X - desde.X, dy = tapa.Y - desde.Y;
        if (Math.Abs(dx) + Math.Abs(dy) != 1) return null;
        int x = tapa.X + dy, y = tapa.Y - dx;   // girar el paso a la izquierda (la Y crece hacia abajo)
        return x is >= 1 and <= 100 && y is >= 1 and <= 100 ? ((byte)x, (byte)y) : null;
    }

    /// <summary>
    /// EL RUMBO DE UN PASO SUELTO (<see cref="UnPasoHaciaAsync"/>). Por el eje más largo; trabado en diagonal, por el otro eje. Y
    /// trabado de frente contra una persona en línea recta, un paso a su derecha: ahí no hay otro eje y empujaba contra el otro
    /// para siempre. Es la regla del viaje (<see cref="IzquierdaAEvitar"/>), así que el que viene de frente se corre para el otro
    /// lado. El viaje (<paramref name="puedeSalir"/>) no la usa: recalcula su camino con la suya, que mira salidas y peligros.
    /// </summary>
    public static byte RumboDelPaso(int dx, int dy, bool trabado, bool puedeSalir, bool personaAdelante)
    {
        byte porElOtroEje = dx != 0 && dy != 0
            ? SentidosDelBot.RumboHacia(Math.Abs(dx) > Math.Abs(dy) ? 0 : dx, Math.Abs(dx) > Math.Abs(dy) ? dy : 0)
            : (byte)0;
        if (trabado && porElOtroEje != 0) return porElOtroEje;
        if (trabado && !puedeSalir && personaAdelante && DerechaDelPaso(dx, dy) is { } derecha) return derecha;
        return SentidosDelBot.RumboHacia(dx, dy);
    }

    /// <summary>El rumbo de un paso a la derecha de un paso en línea recta (<see cref="RumboDelPaso"/>), o <c>null</c> si el paso
    /// es en diagonal o nulo. Con la Y hacia abajo, yendo al este la derecha es el sur.</summary>
    public static byte? DerechaDelPaso(int dx, int dy)
    {
        int sx = Math.Sign(dx), sy = Math.Sign(dy);
        if (Math.Abs(sx) + Math.Abs(sy) != 1) return null;
        return SentidosDelBot.RumboHacia(-sy, sx);
    }

    /// <summary>
    /// El camino evitando además la traba BLANDA (<see cref="IzquierdaAEvitar"/>), si sale y no es más de
    /// <see cref="RodeoPorLaDerecha"/> pasos más largo que el de siempre; si no, el de siempre. En un pasillo de dos de ancho la
    /// blanda cierra el paso y el único camino con ella es dar la vuelta entera: ahí se pasa como antes. La blanda no queda en
    /// <paramref name="trabas"/>: vale para este cálculo y nada más.
    /// </summary>
    public static IReadOnlyList<(byte X, byte Y)>? ConLaTrabaBlanda(HashSet<(byte X, byte Y)> trabas, (byte X, byte Y)? blanda,
                                                                  (byte X, byte Y) meta, Func<IReadOnlyList<(byte X, byte Y)>?> calcular)
    {
        var deSiempre = calcular();
        if (blanda is not { } b || b == meta || !trabas.Add(b)) return deSiempre;
        IReadOnlyList<(byte X, byte Y)>? conElla;
        try { conElla = calcular(); }
        finally { trabas.Remove(b); }
        return conElla is { Count: > 0 } && (deSiempre is not { Count: > 0 } || conElla.Count <= deSiempre.Count + RodeoPorLaDerecha)
            ? conElla : deSiempre;
    }

    /// <summary>Cuántos pasos de más se aceptan para pasar por la derecha (<see cref="ConLaTrabaBlanda"/>).</summary>
    public const int RodeoPorLaDerecha = 4;

    /// <summary>La baldosa que se evita además de la del que tapa (<see cref="IzquierdaDelQueTapa"/>), o <c>null</c>: sólo si lo
    /// que tapa es una persona, no escapando (lo que tapa ahí es lo que lo persigue) y nunca la meta del tramo.</summary>
    public static (byte X, byte Y)? IzquierdaAEvitar((byte X, byte Y) desde, (byte X, byte Y) tapa, SentidosDelBot.Visible? quien,
                                                    (byte X, byte Y) meta, bool escapando) =>
        escapando || quien is not { EsNpc: false } ? null
        : IzquierdaDelQueTapa(desde, tapa) is { } izquierda && izquierda != meta ? izquierda : null;

    /// <summary>¿Esta traba gasta un tramo del viaje? Escapando, sí; si no, sólo pasadas <see cref="TrabasPorViaje"/>.</summary>
    public static bool LaTrabaGastaElViaje(bool escapando, int trabasDelViaje) => escapando || trabasDelViaje > TrabasPorViaje;

    /// <summary>
    /// LO QUE LE TAPA EL PASO Y SE MATA, SE MATA, hasta tantas veces por viaje (<see cref="IrHastaAsync"/>): es presa y le pega, y
    /// esperar a que se corra no sirve con lo que lo persigue, que rodeado vuelve a quedar adelante. La pelea no gasta el viaje.
    /// Medido con `editar_sonda_traba.py` en `mid22`, `mid23`, `alto17` y `early33` (01/10): de los 1315 pasos trabados de los viajes
    /// con diez trabas o más, 785 los tapaba un Lobo, 141 una Serpiente, 70 un Murciélago, 58 un Zombie y 41 un Esqueleto, contra 49
    /// una persona y 25 una salida. Ciro, de nivel 21, se quedó sin tramos en (88,8) del 18 con dos Zombies y un Lobo en las tres
    /// baldosas libres, y Petra, de nivel 8, estuvo dieciocho segundos encerrada por tres Serpientes y un Murciélago. Escapando o de
    /// muerto, no: lo que tapa es lo que lo persigue, y al fantasma no lo atacan.
    ///
    /// <para>NI EN EL ÚLTIMO NIVEL DE NOVATO: la pelea lo puede graduar en el camino a comprar, y en el 16 el servidor se lleva lo de
    /// novato y cambia por dónde puede pasar. Medido en `alto18` (01/10): Gonzo, Cazador de 15 sin nada propio, mató un Esqueleto
    /// que le tapaba el paso yendo a Illiandor, subió ahí mismo, se quedó sin pociones ni arco, el viaje no tuvo más por dónde
    /// seguir y murió envenenado.</para>
    /// </summary>
    public const int PeleasPorViaje = 8;

    /// <summary>
    /// ¿SE TOMA LA POCIÓN PARA PELEAR CON LO QUE LE TAPA EL PASO? Cuando la toma el ciclo (<see cref="HoraDeTomarPocion"/>): con la
    /// vida entre la poción y la pelea, el viaje ni se curaba —eso es bajo <see cref="TomaPocion"/>— ni peleaba con lo que lo tapaba
    /// —eso pide <see cref="VuelveAPelear"/>—, y rodeándolo gastaba los tramos. Medido en `mid67` (05/10): Aldo, nivel 19, con
    /// 139 de 199 de vida, encerrado en (10,63) del 271 entre una salida al 195 y tres Hormigas, cortó el rescate con "se acabaron
    /// los tramos (61/33) trabas=48", y apenas cortado se tomó una poción. En todas las corridas guardadas, 692 viajes cortados
    /// así, con más de 24 trabas; en 135 de 255 la vida al cortar estaba entre el 60 y el 80 %.
    /// </summary>
    public static bool SeCuraParaPelearLoQueTapa(bool escapando, bool deMuerto, bool loTapaUnaCriatura, double salud, int pociones) =>
        !escapando && !deMuerto && loTapaUnaCriatura && HoraDeTomarPocion(salud, pociones);

    /// <summary>¿Pelea con lo que le tapa el paso? Ver <see cref="PeleasPorViaje"/>.</summary>
    public static bool PeleaConLoQueTapa(bool escapando, bool deMuerto, int peleasDelViaje, int nivel) =>
        !escapando && !deMuerto && peleasDelViaje < PeleasPorViaje && nivel != GameLimits.NewbieMaxLevel;

    /// <summary>Cuántas baldosas alrededor se busca dónde trabajar, cuántas unidades se hacen de una sentada,
    /// cuánto tarda cada una, y cuánto se descansa entre tandas. Trabajar sin parar toda la sesión no lo hace
    /// nadie, y además el servidor cobra energía por cada unidad.</summary>
    private const int RadioDeFaena = 25, FaenasPorTanda = 12;

    /// <summary>Baldosas (Manhattan) a las que hay que estar del árbol o del yacimiento para que el clic
    /// cuente. El agua no lleva tope; estos dos sí (HandleWorkLeftClick: "Estás demasiado lejos").</summary>
    private const int DistanciaParaFaenar = 2;
    private const int FaenaMinMs = 1_100, FaenaMaxMs = 2_000;
    private const int EnfriamientoFaenaMinS = 60, EnfriamientoFaenaMaxS = 240;

    /// <summary>
    /// EL QUE VIAJA PARA TRABAJAR SE QUEDA VARIAS TANDAS, Y DESPUÉS NO VUELVE POR UN BUEN RATO. Con el descanso de uno a cuatro
    /// minutos, el que tenía el agua o los árboles en otro mapa iba, trabajaba veinte segundos, se volvía a cazar y a los dos
    /// minutos otra vez: medido en `early2`, Quim (Leñador) alternó diecisiete veces en la hora entre el viaje a trabajar y el de
    /// cazar, y Dalia (Pescadora) dieciséis; los dos terminaron entre los más atrasados, en el 14 y el 12, con los demás del 16 al
    /// 19. Donde el trabajo queda a mano, como siempre.
    /// </summary>
    private const int TandasAlViajar = 3, EnfriamientoFaenaLejosMinM = 10, EnfriamientoFaenaLejosMaxM = 20;

    /// <summary>Cuántas faenas hace de una sentada: una tanda, o <see cref="TandasAlViajar"/> si viajó para trabajar.</summary>
    public static int FaenasDeLaSentada(bool viajo) => FaenasPorTanda * (viajo ? TandasAlViajar : 1);

    /// <summary>Entre cuántos y cuántos milisegundos vuelve a trabajar (ver <see cref="TandasAlViajar"/>).</summary>
    public static (long Min, long Max) EsperaParaVolverATrabajar(bool viajo) =>
        viajo ? (EnfriamientoFaenaLejosMinM * 60_000L, EnfriamientoFaenaLejosMaxM * 60_000L)
              : (EnfriamientoFaenaMinS * 1_000L, EnfriamientoFaenaMaxS * 1_000L);

    /// <summary>Cuánto dura una sesión y cuánto se queda afuera después, en minutos.
    ///
    /// <para>Que un personaje esté conectado DÍAS SEGUIDOS es de las cosas que más delatan: nadie juega así.
    /// Con esto la lista de conectados respira —entran unos, se van otros— que es lo que se ve en un servidor
    /// con gente. La sesión se cierra con <c>Quit</c>, o sea el mismo camino que usa el que se va del juego.</para></summary>
    private const int SesionMinM = 20, SesionMaxM = 90, AfueraMinM = 5, AfueraMaxM = 40;
    /// <summary>Cada cuánto vuelve a intentar ir a un mapa seguro el que tiene la sesión vencida en uno pk.</summary>
    private const int ReintentoDeRefugioMs = 60_000;

    /// <summary>Maná al que se sienta a meditar, y al que se levanta. Sólo lo hacen los que tienen maná.</summary>
    private const double MeditaBajo = 0.35, MeditaHasta = 0.90;

    /// <summary>Cuánto se aguanta meditando de una vez. Meditar se corta solo al caminar o al pelear, así que
    /// el tope es para no quedarse sentado toda la sesión si el maná no sube.</summary>
    private const int MeditaTopeMs = 45_000;

    /// <summary>Cuántas pociones de vida quiere tener encima, y desde cuántos pasos se acerca a un mercader. Mientras es novato
    /// cuentan las del kit, que trae mil quinientas; pasado el 16, sólo las propias (`PocionPropia`). Sale a buscarlas recién con
    /// menos de <see cref="PocionesMinimas"/> (<see cref="FaltanPociones"/>).</summary>
    private const int PocionesQueQuiere = 200, RadioDeCompras = 15;

    /// <summary>
    /// ¿SALE A COMPRAR POCIONES? Con menos de <see cref="PocionesMinimas"/>, y en el mostrador llena hasta
    /// <see cref="PocionesQueQuiere"/>, como la comida y la bebida (<see cref="ComidaMinima"/> y <see cref="ComidaQueQuiere"/>). Con
    /// el mismo número para salir y para llenar, una poción tomada ya era un viaje. Medido en `mid70` (05/10): Lira, nivel 23, con
    /// 218 a 301 mil monedas, fue del 18 a Rinkel a las 10:46, 10:57 y 11:05 con 187, 197 y 199 pociones, unos 4,6 minutos cada
    /// vez; en las once corridas mid de 20 minutos (mid60 a mid70), 32 viajes y 149 minutos salieron así con 190 o más.
    /// </summary>
    public static bool FaltanPociones(int propias) => propias < PocionesMinimas;

    private const int PocionesMinimas = 100;

    /// <summary>Cuántos antídotos lleva encima. Son pocos porque el veneno no es constante y cada uno cura
    /// del todo: lo que importa es no quedarse sin ninguno, no acumular.</summary>
    private const int AntidotosQueQuiere = 5;

    /// <summary>Con menos de lo primero de comida o de bebida sale a reponer, y compra hasta lo segundo. Se cuenta
    /// en PUNTOS de hambre y de sed, no en unidades: diez manzanas llenan cien y diez pollos setecientos cincuenta.
    /// El hambre baja diez cada tres minutos, así que cien puntos son media hora y cuatrocientos, dos horas.</summary>
    private const int ComidaMinima = 100, ComidaQueQuiere = 400;

    /// <summary>
    /// CUÁNTO CARGA EL QUE ESTÁ POR IRSE DE LA ZONA DE NOVATOS. Son unas diez horas de hambre y de sed, contra las dos
    /// de <see cref="ComidaQueQuiere"/>.
    ///
    /// <para>Mientras es novato tiene la tienda de la cuna a mano y puede volver cuando quiera, así que compra para
    /// un rato. Pasado <see cref="GameLimits.NewbieMaxLevel"/> la cuna no lo deja entrar más y, desde los Campos
    /// Abiertos, Ullathorpe o Nix, NINGÚN pueblo que le venda se alcanza sin cruzar mapas donde lo matan: los
    /// mercaderes de esos tres no le venden a un ciudadano porque su territorio no es de su facción, que es del
    /// original (VB6 Protocol.bas:5203) y no un hueco del port. Con <c>QuitarEquipoNovato</c> —prendido en el
    /// `Server.ini` que se distribuye— además pierde el kit en esa misma subida de nivel.</para>
    ///
    /// <para>Así que llena la mochila mientras todavía tiene a quién comprarle, que es lo que hace cualquiera antes
    /// de dejar la zona de novatos. En unidades son veintisiete pollos, o sea un casillero de la mochila.</para>
    /// </summary>
    private const int PuntosParaElCamino = 2_000;

    /// <summary>Cuánta comida compra, según si todavía puede volver a la tienda de la cuna.</summary>
    public static int ComidaQueSeLleva(int nivel) => PorDejarDeSerNovato(nivel) ? PuntosParaElCamino : ComidaQueQuiere;

    /// <inheritdoc cref="ComidaQueSeLleva"/>
    public static int BebidaQueSeLleva(int nivel) => PorDejarDeSerNovato(nivel) ? PuntosParaElCamino : BebidaQueQuiere;

    /// <summary>
    /// ¿HAY QUE REPONER LA BARRA? Se come y se toma con la barra por la mitad, que es cuando lo hace un jugador, y no
    /// esperando el cero.
    ///
    /// <para>Esperar el cero salía carísimo: el hambre baja diez cada tres minutos y una manzana da diez, así que el
    /// bot vivía oscilando entre cero y diez —comiendo una manzana cada tres minutos con noventa y nueve en la
    /// mochila— y pasaba una parte de cada ciclo EN CERO. Ahí el original no regenera energía (`RecStamina`), y sin
    /// energía no se pelea: medido en `verdad7`, los ocho bots terminaron los quince minutos con el hambre en 10 de
    /// 100, la sed en 20, y ninguno subió de nivel.</para>
    /// </summary>
    public static bool HayQueReponerLaBarra(int barra) => barra <= BarraParaReponer;

    /// <summary>¿Tiene que comer? La barra se la dice el servidor, con su propio reloj.</summary>
    public static bool TieneQueComer(SentidosDelBot sentidos) => HayQueReponerLaBarra(sentidos.Hambre);

    /// <inheritdoc cref="TieneQueComer"/>
    public static bool TieneQueTomar(SentidosDelBot sentidos) => HayQueReponerLaBarra(sentidos.Sed);

    /// <summary>La mitad de la barra: de ahí para abajo se come o se toma.</summary>
    private const int BarraParaReponer = 50;
    private const int BebidaMinima = 100, BebidaQueQuiere = 400;

    /// <summary>Con menos de lo primero no se sale a comprar —no alcanza para un agua, que en caja cuesta cuatro— y
    /// en un apuro se venden de a lo segundo las unidades de comida o de bebida que hace falta cambiar.</summary>
    private const int MonedasDeApuro = 4, UnidadesDeApuro = 2;

    /// <summary>Ventas por visita. Se corta para que la parada en la tienda dure lo que dura una parada y no
    /// se coma la sesión vaciando la mochila de a un objeto por vez.</summary>
    private const int VentasPorVisita = 6;

    /// <summary>A cuántas baldosas del mercader alcanza con pararse: el servidor atiende a tres y NO exige
    /// línea de vista, así que se le compra a través de la pared del negocio.</summary>
    private const int RadioDelMostrador = 3;

    /// <summary>A cuántas baldosas del sacerdote alcanza con quedar parado. El servidor atiende hasta diez
    /// (Manhattan, VB6 Acciones.bas:306); se para bastante más cerca a propósito, porque lo que para un
    /// jugador es un error de puntería en un bot es sistemático.</summary>
    private const int RadioDelAltar = 3;

    /// <summary>
    /// Hasta dónde se le puede PEDIR, y va POR EJE porque así lo mide el servidor.
    ///
    /// <para>El doble clic no lo gatea la distancia del sacerdote sino la VENTANA DE VISIÓN —ocho de ancho
    /// por seis de alto, cada eje por su cuenta— y fuera de ahí el original sale mudo, sin contestar nada.
    /// Acá había un tope de ocho en Manhattan, que no es lo mismo: un cadáver a siete baldosas EN Y le
    /// parecía cerca y para el servidor estaba afuera, así que el pedido se perdía en silencio. Medido con
    /// una sonda: el bot mandaba el doble clic a (55,51) desde (55,44) y `HandleDoubleClick` cortaba en su
    /// primer renglón. Es la MISMA trampa que la del casteo —que ya se había arreglado con 6 y 4— y no se
    /// había traído hasta acá.</para>
    /// </summary>
    private const int AlcanceDelAltarX = 6, AlcanceDelAltarY = 4;

    /// <summary>¿Está el sacerdote adentro de la ventana donde el servidor atiende el pedido?</summary>
    private static bool AlAlcanceDelAltar(SentidosDelBot sentidos, SentidosDelBot.Visible cura)
    {
        var (x, y) = sentidos.Posicion;
        return Math.Abs(cura.X - x) <= AlcanceDelAltarX && Math.Abs(cura.Y - y) <= AlcanceDelAltarY;
    }

    /// <summary>Minutos entre una visita a la tienda y la siguiente.</summary>
    private const int EnfriamientoCompraMinM = 5, EnfriamientoCompraMaxM = 15;

    /// <summary>Lo que se espera cuando la salida a comprar FRACASA: segundos, no minutos.</summary>
    private const int EnfriamientoFalloMinS = 45, EnfriamientoFalloMaxS = 120;


    /// <summary>Pasos que se aleja para levantar algo del piso. Más lejos que esto, no vale la pena.</summary>
    private const int RadioDeBotin = 8;

    /// <summary>
    /// Desde dónde tira un hechizo, POR EJE. El casteo va en dos paquetes —elegir la ranura y marcar la
    /// baldosa— así que no hace falta estar pegado, que es la gracia de pelear con magia.
    ///
    /// <para>Y va por eje, no por distancia total, porque así lo mide el servidor: la ventana de visión es 8
    /// de ancho y 6 de alto, y una baldosa fuera de ella queda anotada en el log de trampas como "ataque
    /// fuera de rango". Con un radio de 8 en distancia total, una criatura ocho baldosas al norte estaba
    /// adentro de mi cuenta y afuera de la del servidor: **medido, un bot llenó el log con nueve intentos**.
    /// No lo hacía banear —ese caso el servidor lo loguea sin contarlo, justamente porque un jugador que
    /// camina mientras castea cae ahí— pero le ensucia al que hostea el registro donde busca tramposos, que
    /// es casi peor. Los números de acá dejan margen adentro de los del servidor.</para>
    /// </summary>
    private const int AlcanceHechizoX = 6, AlcanceHechizoY = 4;

    /// <summary>La MAC que declara el cliente. Los bots declaran todos la misma y no molesta: el servidor la
    /// registra pero no cuenta cupos por ella (los cupos son por dirección, y cada bot tiene la suya).</summary>
    private const string Mac = "00-00-00-00-00-00";

    public string Nombre { get; }
    private readonly string _cuenta;
    private readonly EntornoDeBots _entorno;
    private readonly Random _rng;
    /// <summary>Multiplicador del paso de este bot. Ver el constructor.</summary>
    private readonly double _ritmo;
    private string? _clave;
    private ComoEntrar _como;
    /// <summary>Ya estuvo adentro del mundo desde que arrancó el servidor: la cuenta y el personaje existen.</summary>
    private bool _yaEntro;
    /// <summary>En la vida de ahora llegó a entrar al mundo (ver el error en <see cref="VivirAsync"/>).</summary>
    private bool _entroEstaVida;
    /// <summary>La sesión anterior la cerró él (se fue a dormir), no un corte.</summary>
    private bool _seFueSolo;
    /// <summary>El último cartel de volver más tarde, mientras lo siga recibiendo: para no repetirlo en el log.</summary>
    private string? _cartelDeVolver;

    /// <summary>Su bando y su nivel, leídos de los sentidos al empezar cada vuelta: con ellos sabe qué guardia va por él.</summary>
    private byte _miBando;
    private int _miNivel;
    /// <summary>Cuándo vuelve a intentar ir a un mapa seguro para irse a dormir.</summary>
    private long _proximoRefugio;

    /// <summary>Cómo es este bot. Sale de una semilla derivada del NOMBRE y no del azar del arranque, igual
    /// que su cara: así el que hostea reconoce a "Bruma, la que anda siempre por el pueblo" y no a un
    /// personaje que cada día juega distinto.</summary>
    private readonly Temperamento _temperamento;

    /// <summary>La semilla que sale del nombre: de ahí el temperamento, el paso y qué coto le gusta más entre los que rinden
    /// igual (<see cref="CuantoLeGusta"/>).</summary>
    private readonly int _propio;

    /// <summary>La semilla de un nombre: la misma cuenta para el mismo nombre, en cualquier arranque.</summary>
    public static int SemillaDelNombre(string nombre)
    {
        int propio = 17;
        foreach (char c in nombre) propio = unchecked(propio * 31 + c);
        return propio;
    }

    /// <summary>Identidad confirmada por MiniStats. El reparto sólo decide cómo crear un personaje nuevo.</summary>
    private byte _clase, _raza, _genero;

    public Bot(string nombre, string? clave, EntornoDeBots entorno, int semilla)
    {
        Nombre = nombre;
        _cuenta = nombre + "_bot";
        _clave = clave;
        _entorno = entorno;
        _rng = new Random(semilla);
        _como = clave is null ? ComoEntrar.Alta : ComoEntrar.Entrar;

        int propio = SemillaDelNombre(nombre);
        _propio = propio;
        _temperamento = (Temperamento)(Math.Abs(propio) % 3);
        // El paso propio: entre 0,8 y 1,3 veces el de referencia. Dos personas no caminan igual, y con el
        // mismo número para todos una fila de bots se mueve como un desfile.
        _ritmo = 0.8 + (Math.Abs(propio) % 6) * 0.1;
        (_raza, _genero, _clase, _, _) = Aspecto();
    }

    /// <summary>La vida del bot: entrar, vivir, y volver a entrar cuando se cae. Termina cuando se apaga el
    /// servidor, cuando se da por vencido o cuando su nombre ya es de otro: ahí devuelve true, y lo releva otro
    /// (<see cref="PobladoDeBots.VivirConRelevosAsync"/>).</summary>
    public async Task<bool> VivirAsync(CancellationToken ct)
    {
        int fracasos = 0;
        while (!ct.IsCancellationRequested && fracasos < IntentosAntesDeRendirse)
        {
            // EL NOMBRE SE MIRA ANTES DE CADA VIDA, no sólo al arrancar: un jugador que crea el personaje con su nombre
            // —o registra su cuenta _bot— después del arranque lo dejaba afuera hasta reiniciar (auditoría del 13/10).
            // Si la base no contesta, "no se supo" (null): un error ahí mataba la tarea del bot sin dejar rastro.
            bool? ajeno;
            try { ajeno = await _entorno.NombreAjenoAsync(Nombre, ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Console.Error.WriteLine($"[bot {Nombre}] no se pudo mirar el nombre: {ex.Message}"); ajeno = null; }
            if (ajeno == true)
            {
                Console.WriteLine($"[bot {Nombre}] el nombre (o la cuenta {_cuenta}) ya es de un jugador: deja el lugar.");
                return true;
            }
            FinDeLaVida fin;
            try { fin = await UnaVidaAsync(ct); }
            catch (OperationCanceledException) { break; }
            // UN ERROR YA ADENTRO NO ES "NO PUDO ENTRAR": contado como fracaso, tres seguidas lo dejaban afuera hasta reiniciar el
            // server con un mensaje que decía que no entraba. Va la traza entera, que el mensaje solo no dice dónde.
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[bot {Nombre}] error: {ex}");
                fin = _entroEstaVida ? FinDeLaVida.Entro : FinDeLaVida.NoEntro;
            }

            if (fin == FinDeLaVida.Entro) fracasos = 0;
            else if (fin == FinDeLaVida.NoEntro) { fracasos++; _como = DespuesDeUnFracaso(_como, _yaEntro, _porQueNoEntro); }
            if (ct.IsCancellationRequested) break;
            // El que se fue a dormir vuelve dentro de un rato LARGO; al que se le cortó, enseguida. Es la
            // diferencia entre una lista de conectados que respira y una donde están siempre los mismos.
            var espera = fin == FinDeLaVida.VolverMasTarde
                ? TimeSpan.FromSeconds(_rng.Next(VolverMasTardeMinS, VolverMasTardeMaxS + 1))
                : _seFueSolo
                ? TimeSpan.FromMinutes(_rng.Next(AfueraMinM, AfueraMaxM + 1))
                : TimeSpan.FromSeconds(_rng.Next(ReconectaMinS, ReconectaMaxS + 1));
            _seFueSolo = false;
            try { await Task.Delay(espera, ct); }
            catch (OperationCanceledException) { break; }
        }
        if (fracasos >= IntentosAntesDeRendirse)
            Console.WriteLine($"[bot {Nombre}] no pudo entrar {fracasos} veces seguidas; se queda afuera.");
        return false;
    }

    /// <summary>
    /// ¿SE VA AHÍ MISMO, EN UN MAPA PK? Con la vida alta (<see cref="VidaParaIrseAca"/>), nada pegado y nada hostil a
    /// <see cref="RadioDeSusto"/> pasos: el servidor lo deja en el mundo los segundos de la salida (<c>IntervaloCerrarConexion</c>), y
    /// en ese rato no tiene que llegarle nada. Si algo llega, la cancela y sigue (<see cref="SalirAcaAsync"/>).
    ///
    /// <para>Medido en las rondas 68 y 69 (14/10): al vencer la sesión caminaba al mapa seguro más cercano para salir sin la cuenta, y al
    /// volver aparecía ahí y caminaba de vuelta al coto: unos seis minutos por sesión de unos cincuenta y cinco (Ciro, del 24 a Rinkel,
    /// tres minutos de ida).</para>
    /// </summary>
    public static bool SeVaAca(double salud, bool algoPegado, bool hostilCerca) => salud >= VidaParaIrseAca && !algoPegado && !hostilCerca;

    private const double VidaParaIrseAca = 0.8;

    /// <summary>
    /// LA SALIDA AHÍ MISMO: pide salir y espera quieto la cuenta del servidor (más un margen). Si algo se le pega, le baja la vida o
    /// aparece algo hostil cerca, vuelve a pedirla —el segundo pedido la cancela (VB6 Cerrar_Usuario)— y sigue jugando. Devuelve si
    /// el servidor lo sacó.
    /// </summary>
    private async Task<bool> SalirAcaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        double vida = sentidos.Salud;
        if (!transporte.Mandar(Paquete(ClientPacketId.Quit, _ => { }))) return false;
        long hasta = Environment.TickCount64 + (_entorno.Ini?.IntervaloCerrarConexion ?? 10) * 1_000L + 3_000;
        while (Environment.TickCount64 < hasta)
        {
            await Task.Delay(RebanadaDePausaMs, ct);
            if (cerrada.IsCompleted) return true;
            if (!sentidos.Vivo || sentidos.AlgoPegado() || sentidos.Salud < vida || HostilCerca(sentidos))
            {
                transporte.Mandar(Paquete(ClientPacketId.Quit, _ => { }));
                return false;
            }
        }
        transporte.Mandar(Paquete(ClientPacketId.Quit, _ => { }));
        return false;
    }

    private long _proximaSalidaAca;

    /// <summary>Cada cuánto vuelve a probar irse ahí mismo, y cuánto después del fin de la sesión deja de probar y camina al
    /// mapa seguro como antes.</summary>
    private const int EntreSalidasAcaMs = 20_000, CaminaAlRefugioDespuesMs = 5 * 60_000;

    /// <summary>
    /// ¿EL CARTEL MANDA A VOLVER MÁS TARDE? Es lo que lee una persona que no puede entrar y vuelve después: el servidor en
    /// mantenimiento o sólo para GMs, la creación de personajes cerrada por un rato, la base que no contesta (los carteles de
    /// <see cref="PacketDispatcher"/> dicen "intente más tarde" o "probá de nuevo en un rato"). Nada de eso dice algo de su
    /// cuenta ni se arregla insistiendo: pasa con el tiempo o con un <c>/HABILITAR</c>, así que no cuenta para rendirse.
    /// </summary>
    internal static bool EsCartelDeVolverMasTarde(string cartel) =>
        cartel.Contains("más tarde", StringComparison.OrdinalIgnoreCase) || cartel.Contains("en un rato", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Con qué forma intenta la próxima vida, después de una que no llegó a estar adentro del mundo.
    ///
    /// <para>Mientras no entró nunca, pasa a la forma siguiente: es lo que saca a un bot que tiene la clave
    /// anotada pero cuya cuenta no está en los datos. Visto en una corrida de campo: tres bots en ese caso
    /// entraron así, los tres en el último intento que tenían.</para>
    ///
    /// <para>Una vez que entró, sigue con <c>Entrar</c>: la cuenta y el personaje existen, y lo que falle
    /// después —un plazo de respuesta vencido, una excepción de su conducta— no cambia eso. Pasar de forma
    /// ahí gastaba los dos intentos que le quedaban en crear un personaje con un nombre ya en uso y una cuenta
    /// que ya existe, y el bot se quedaba afuera hasta el próximo arranque del servidor.</para>
    ///
    /// <para>Y SIN RESPUESTA, LA MISMA FORMA; CON "YA EXISTE", A ENTRAR. Un intento que se corta sin ningún cartel (<paramref name="porQue"/>
    /// vacío: un plazo vencido, la conexión que se cae) no dice nada de la cuenta, y el "ya existe" del alta dice que la cuenta y el
    /// personaje están. Medido en la ronda 71 (16/10, `arma2`): Kael, con la cuenta y el personaje en el estado, no entró al primer
    /// intento y sin cartel, mientras entraban los otros; probó crear el personaje ("Ya existe el personaje"), después la cuenta
    /// ("Ya existe la cuenta"), y se quedó afuera la corrida entera.</para>
    /// </summary>
    public static ComoEntrar DespuesDeUnFracaso(ComoEntrar como, bool yaEntro, string? porQue = null) =>
        yaEntro || como == ComoEntrar.Alta || porQue?.Contains("ya existe", StringComparison.OrdinalIgnoreCase) == true ? ComoEntrar.Entrar
        : porQue is { Length: 0 } ? como
        : como + 1;

    /// <summary>El cartel o el aviso del último intento que no entró: ver <see cref="DespuesDeUnFracaso"/>.</summary>
    private string? _porQueNoEntro;

    /// <summary>Una conexión, de punta a punta. Devuelve si llegó a estar adentro del mundo, para distinguir
    /// "se cayó jugando" —que se reintenta sin castigo— de "no pudo entrar", que cuenta como fracaso, y de "volvé más
    /// tarde", que no.</summary>
    internal async Task<FinDeLaVida> UnaVidaAsync(CancellationToken ct)
    {
        _entroEstaVida = false;
        var transporte = new TransporteDeBot(Nombre) { SoloLoQueLee = true };
        var enElMundo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tieneCuenta = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cerrada = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string aviso = "", cartel = "";
        // Los sentidos son de ESTA vida: al reconectar el mundo se vuelve a armar desde cero con los paquetes
        // del login. Reusarlos arrastraría criaturas que ya no están y una posición vieja.
        var sentidos = new SentidosDelBot { MiNombre = Nombre };
        _manaAntesDeLaCura = null;
        _probarPocionDeVida = false;
        _equipoPedido = null;
        _proximoEquipo = 0;
        _repliegueHasta = 0;
        _proximoRepliegue = 0;
        _transporte = transporte;
        OlvidarLaCharla();

        transporte.VioCombateConCriatura += sentidos.ObservarAtaqueACriatura;
        transporte.RecibioAtaqueDeJugador += sentidos.ObservarAgresionDeJugador;
        transporte.Recibido += p =>
        {
            if (p.Length == 0) return;
            sentidos.Recibir(p);
            switch ((ServerPacketId)p[0])
            {
                case ServerPacketId.Logged: enElMundo.TrySetResult(); break;
                case ServerPacketId.AbrirFormularios: tieneCuenta.TrySetResult(); break;
                case ServerPacketId.ConsoleMsg: aviso = TextoDeConsola(p); break;
                case ServerPacketId.ShowMessageBox: cartel = TextoDeConsola(p); break;   // el texto va igual que en la consola
            }
        };
        transporte.Cerrado += motivo =>
        {
            cerrada.TrySetResult(motivo);
            // Destraba al que esté esperando un paso del login: sin esto, un rechazo se pagaría con el plazo
            // entero de espera aunque la sesión ya esté cerrada.
            enElMundo.TrySetException(new IOException(motivo));
            tieneCuenta.TrySetException(new IOException(motivo));
        };

        var ini = _entorno.Ini;
        var sesion = new ClientSession(transporte, _entorno.Dispatcher, _entorno.AuthTimeoutMs, _entorno.MaxInboundBytes,
            paquetesPorSegundo: ini.MaxPaquetesPorSegundo, rafagaDePaquetes: ini.RafagaDePaquetes,
            msPorMensaje: ini.MsEntreMensajes, rafagaMensajes: ini.RafagaDeMensajes,
            msPorConsulta: ini.MsEntreConsultas, rafagaConsultas: ini.RafagaDeConsultas);
        // El bucle de recepción corre aparte, igual que en el aceptador de TCP: es el que framea lo que manda
        // el bot y se lo pasa al dispatcher.
        var lector = Task.Run(() => sesion.ReceiveLoopAsync(ct), CancellationToken.None);

        try
        {
            if (!await EntrarAlMundoAsync(transporte, enElMundo, tieneCuenta, ct))
            {
                string porQue = cartel.Length > 0 ? cartel : aviso;
                _porQueNoEntro = porQue;
                bool volver = EsCartelDeVolverMasTarde(cartel);
                // El mismo "volvé más tarde" no se repite en el log: con el servidor cerrado un rato, serían todos los bots
                // cada pocos minutos.
                if (!volver || cartel != _cartelDeVolver)
                    Console.WriteLine($"[bot {Nombre}] no entró{(porQue.Length > 0 ? ": " + porQue : "")}" +
                                      (volver ? " Vuelve a probar en unos minutos." : ""));
                _cartelDeVolver = volver ? cartel : null;
                return volver ? FinDeLaVida.VolverMasTarde : FinDeLaVida.NoEntro;
            }
            _cartelDeVolver = null;
            _como = ComoEntrar.Entrar;   // ya existen la cuenta y el personaje: de acá en más entra como cualquiera
            _yaEntro = _entroEstaVida = true;
            _entorno.EnElMundo[Nombre] = this;
            // La clave que no llegó a data/bots.txt al crear la cuenta (el archivo tomado por otro programa) se vuelve a
            // escribir ahora: sin eso, en el próximo arranque nadie conoce la clave de esta cuenta. Si ya está, no escribe.
            if (_clave is not null) _entorno.GuardarClave(Nombre, _clave);
            await ComportarseAsync(transporte, sentidos, cerrada.Task, ct);
            return FinDeLaVida.Entro;
        }
        finally
        {
            _entorno.EnElMundo.TryRemove(new KeyValuePair<string, Bot>(Nombre, this));
            RetirarFicha();
            transporte.Terminar();
            // Cualquier error del lector acá ya no importa (la vida terminó): relanzado, pisaba el resultado de la vida.
            try { await lector.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); }
            catch (Exception) { }
        }
    }

    /// <summary>El login, por la forma que toque. false = el servidor lo rechazó, o no contestó.</summary>
    private async Task<bool> EntrarAlMundoAsync(TransporteDeBot transporte, TaskCompletionSource enElMundo,
        TaskCompletionSource tieneCuenta, CancellationToken ct)
    {
        if (_como == ComoEntrar.Alta)
        {
            _clave ??= NuevaClave();
            if (!transporte.Mandar(CrearCuenta())) return false;
            if (!await Espera(tieneCuenta.Task, ct)) return false;
            // La cuenta ya existe en el disco, así que la contraseña se guarda ACÁ y no al final. Si el
            // servidor se cayera entre la creación de la cuenta y la del personaje, sin este guardado quedaría
            // una cuenta cuya clave no conoce nadie y el bot no podría volver a entrar nunca.
            _entorno.GuardarClave(Nombre, _clave);
            _como = ComoEntrar.SoloPersonaje;
        }

        byte[] paquete = _como == ComoEntrar.SoloPersonaje ? CrearPersonaje() : Entrar();
        if (!transporte.Mandar(paquete)) return false;
        return await Espera(enElMundo.Task, ct);
    }

    /// <summary>
    /// La vida del personaje: cuidarse, cazar, y pasear cuando no hay nada que cazar. Termina cuando se cae la
    /// sesión o se apaga el servidor.
    ///
    /// <para>El orden de las decisiones ES la conducta, y va de lo urgente a lo opcional: primero no morirse,
    /// después comer, después pelear, y pasear sólo si no hay nada mejor. Un bot que revisara la caza antes que
    /// la vida seguiría pegando con la barra en rojo, que es lo que ningún jugador hace dos veces.</para>
    /// </summary>
    private async Task ComportarseAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                        CancellationToken ct)
    {
        _casa = null;            // la zona se elige de nuevo en cada vida: pudo entrar en otro lado
        _pasoTrabado = false;
        _viajesAlTemploFallidos = 0;
        _cotosFallidos = 0;
        _traidoDeCasa.Clear();
        _nadaQueHacerAca.Clear();   // las baldosas descartadas eran de la sesión anterior
        foreach (byte ranura in sentidos.RanurasOcupadas()) _traidoDeCasa.Add(sentidos.QueHayEn(ranura));
        await Task.Delay(_rng.Next(MirarAlrededorMs, MirarAlrededorMs * 4), ct);
        // El modo combate es un interruptor y hay que prenderlo: sin él, el servidor contesta el aviso 102 y no
        // swingea. Se prende una vez al entrar, como hace cualquiera que sale a cazar.
        transporte.Mandar(Paquete(ClientPacketId.CombatModeToggle, _ => { }));
        // Y MIRA SUS SKILLS, como el que abre la ventana de habilidades al entrar: el servidor las manda sólo si hay
        // puntos libres, y para fabricar hace falta saber qué receta le alcanza (ver `SentidosDelBot.Skill`).
        transporte.Mandar(Paquete(ClientPacketId.RequestSkills, _ => { }));
        // Y SUS BAJAS, para el enlistador (ver `Bots.Armadas.cs`).
        PedirLaFicha(transporte, ya: true);

        for (int espera = 0; espera < 40 && sentidos.Identidad is null && !cerrada.IsCompleted; espera++)
            await Task.Delay(100, ct);
        if (sentidos.Identidad is { } identidad)
        {
            (_clase, _raza, _genero) = identidad;
            _minimaParaFabricar = null;
        }
        else return; // sin confirmar la clase no se gasta el equipo de un personaje persistido

        int pausas = 0;
        long proximaResurreccion = 0;
        // Cuánto va a jugar esta vez. Cada bot elige distinto y en cada sesión distinto, como cualquiera.
        long finDeSesion = Environment.TickCount64 + _rng.Next(SesionMinM, SesionMaxM + 1) * 60_000L;
        // Y SI ESTA VEZ SE DEDICA AL OFICIO: ver `JornadasDeOficio`.
        _jornadaDeOficio = _rng.Next(100) < (TieneOficioPrincipal(_clase) ? JornadasDeOficio : _clase == ClaseDruida ? JornadasDelDruida : 0);
        if (_jornadaDeOficio) Console.WriteLine($"[bot {Nombre}] jornada de oficio");
        RetirarLoDelOficioAlEmpezar();

        while (!ct.IsCancellationRequested && !cerrada.IsCompleted)
        {
            if (!sentidos.Ubicado) { await Task.Delay(500, ct); continue; }
            _miBando = sentidos.MiEstado;
            _miNivel = sentidos.Nivel;
            // EL HERRERO SIN PLATA PARA LOS LINGOTES CAZA HASTA JUNTAR: ver `PlataParaLosLingotes`.
            if (_jornadaDeOficio && _clase == ClaseHerrero && sentidos.Vivo && PlataDe(sentidos) < PlataParaLosLingotes)
            {
                _jornadaDeOficio = false;
                Console.WriteLine($"[bot {Nombre}] sin plata para los lingotes: sale a cazar");
            }
            PublicarFicha(sentidos);
            ActualizarMetaDeNivel50(sentidos);
            // LO QUE LE DICEN, Y LO QUE CONTESTA: ver `Charlar`.
            Charlar(transporte, sentidos);

            // SE VA A DORMIR. Se cierra con `Quit`, el mismo camino del jugador que se va: el servidor le
            // guarda el personaje y lo saca del mundo como corresponde.
            // PERO NO EN UN MAPA PK: ahí el `Quit` no saca al personaje, arranca una cuenta de cinco segundos
            // (HandleQuit), y el bot cortaba a los 1,5 s sin tomar pociones con lo que tuviera encima. Medido: un
            // Minero cortó su sesión en el mapa 196 a los veinte minutos y cinco segundos —el vencimiento exacto de la
            // suya— después de doce pociones seguidas, y quedó guardado muerto. Se va a dormir en un mapa que no es
            // pk, y si no está en uno camina hasta el más cercano (la rama de abajo).
            if (Environment.TickCount64 >= finDeSesion && sentidos.Vivo && MapaSeguro(sentidos.Mapa))
            {
                transporte.Mandar(Paquete(ClientPacketId.Quit, _ => { }));
                await Task.Delay(1_500, ct);
                _seFueSolo = true;
                return;
            }
            // Y NO SE QUEDA ESPERANDO A PISAR UNO: camina hasta el mapa seguro más cercano, como el que se va a
            // desconectar a la ciudad. Según la data, de los 185 mapas con criaturas hostiles a seis saltos o menos de
            // la cuna, 176 son pk, y en tres de cada cuatro el mapa seguro más cercano queda a dos saltos o más:
            // esperando, la sesión de un bot que caza lejos se estiraba hasta el próximo viaje de compras. Si el viaje
            // se corta —una criatura, una traba— sigue jugando y lo vuelve a probar al rato.
            // SALVO QUE PUEDA IRSE AHÍ MISMO: ver `SeVaAca`. Si en `CaminaAlRefugioDespuesMs` no pudo, camina como antes.
            if (Environment.TickCount64 >= finDeSesion && sentidos.Vivo && Environment.TickCount64 >= _proximaSalidaAca
                && Environment.TickCount64 < finDeSesion + CaminaAlRefugioDespuesMs)
            {
                _proximaSalidaAca = Environment.TickCount64 + EntreSalidasAcaMs;
                if (SeVaAca(sentidos.Salud, sentidos.AlgoPegado(), HostilCerca(sentidos)) && await SalirAcaAsync(transporte, sentidos, cerrada, ct))
                {
                    _seFueSolo = true;
                    return;
                }
            }
            if (Environment.TickCount64 >= finDeSesion + CaminaAlRefugioDespuesMs && sentidos.Vivo && Environment.TickCount64 >= _proximoRefugio)
            {
                _proximoRefugio = Environment.TickCount64 + ReintentoDeRefugioMs;
                if (_entorno.Mapas.MapaMasCercano(sentidos.Mapa, sentidos.Posicion, MapaSeguro, Pisable(sentidos)) is { } refugio)
                {
                    await IrHastaAsync(transporte, sentidos, refugio.Mapa, refugio.X, refugio.Y, cerrada, ct);
                    if (cerrada.IsCompleted) return;
                    continue;
                }
            }

            // Un combate, un cambio de objetivo o una desconexión pueden cortar el cruce.
            if (sentidos.Navegando || _entorno.Datos.IsWater(sentidos.Mapa, sentidos.Posicion.X, sentidos.Posicion.Y))
            {
                if (sentidos.Vivo && sentidos.Salud < TomaPocion) await CuidarseAsync(transporte, sentidos, ct);
                if (!await CostaOBotinAsync(transporte, sentidos, null, ct))
                {
                    if (!sentidos.Vivo) SiNoSePuedeLlegar(transporte);
                    if (Barco(sentidos) == 0) transporte.Mandar(Paquete(ClientPacketId.RequestSkills, _ => { }));
                    await Task.Delay(1500, ct);
                }
                continue;
            }

            // MUERTO. El cadáver queda donde cayó y revivir necesita un sacerdote a la vista, así que lo único
            // que puede hacer es caminar buscando uno e insistir cada tanto. Es lo mismo que hace una persona.
            if (!sentidos.Vivo)
            {
                // Y LO QUE ESPERABA PARA COMPRAR SE CORTA: muerto en un mapa inseguro se le cae todo, y lo que hay que reponer no espera
                // un descanso de antes. Medido en `runa2` (17/10): Osmar murió en el 13 con unos diez minutos de descanso largo pendientes
                // por un viaje de gustos, revivió en Rinkel sin oro ni pociones y esperó doce minutos antes de ir a la bóveda.
                _descansoLargo = false;
                _proximaCompra = 0;
                _plataQueNoAlcanzo = -1;
                _pagaPrimeroProvisiones = false;
                // Y EL MAPA DONDE CAYÓ QUEDA ANOTADO: ver `MuertesPorMapa`.
                AnotarLaMuerte(sentidos);
                // NO ENTRE GUARDIAS QUE VAN POR ÉL, si la vuelta lo lleva a otro lado: revivía al lado del sacerdote y lo volvían a matar
                // (ver `HogarEntreGuardias`). Si la vuelta también es entre guardias (`VolverALaNeutral=0`), revive igual: no hay otra salida.
                if (Environment.TickCount64 >= proximaResurreccion && !(HayGuardiaQueLoAtaca(sentidos.Mapa) && !HogarEntreGuardias()))
                {
                    proximaResurreccion = Environment.TickCount64 + PruebaRevivirMs;
                    PedirResurreccion(transporte, sentidos);
                }
                if (!await BuscarSacerdoteAsync(transporte, sentidos, cerrada, ct)) return;
                continue;
            }
            AnotarLaMuerte(sentidos);

            // CURARSE NO CONSUME EL TURNO. Antes esto era `if (...) continue;` y ahí estaba la trampa: un bot
            // al que una criatura le pega sin parar se cura, vuelve a empezar el ciclo, se cura otra vez — y
            // nunca llega a la decisión de HUIR, que es tres líneas más abajo. Medido en el log del servidor:
            // el mismo bot tomando poción tras poción, con la barra volviendo a 16/16 cada vez, sin moverse ni
            // hacer nada más en toda la sesión. Se cura y SIGUE decidiendo.
            await CuidarseAsync(transporte, sentidos, ct);
            if (!sentidos.Vivo) continue;
            if (_pagaPrimeroProvisiones && !sentidos.ConHambre && !sentidos.ConSed) _pagaPrimeroProvisiones = false;
            // Y PARALIZADO, LO PRIMERO ES SACÁRSELA: quieto no huye ni caza. Ver `RemoverseLaParalisis`.
            if (RemoverseLaParalisis(transporte, sentidos)) { await Task.Delay(_rng.Next(GolpeMinMs, GolpeMaxMs), ct); continue; }

            // Al volver al juego junto a una criatura, la defensa podía postergar la ropa hasta agotar la energía.
            // Vestirse permite recuperarla y evita recorrer mapas desnudo teniendo la armadura en la mochila.
            if (sentidos.Salud >= TomaPocion && VestirseSiEstaDesnudo(transporte, sentidos))
                await Task.Delay(250, ct);

            // EN EL MAPA DE UN GUARDIA DEL OTRO BANDO NO SE QUEDA: se va apenas llega, antes de elegir coto y antes de que lo vean.
            // Medido en `tienda6`: un Guerrero que arrancó la sesión en la Cordillera del Norte (806) eligió cazar ahí mismo, caminó
            // hacia el sur —donde nacen sus cuatro guardias— y el Clérigo lo mató. Si no hay salida a la que se llegue, juega y lo
            // vuelve a probar al rato.
            if (HayGuardiaQueLoAtaca(sentidos.Mapa) && Environment.TickCount64 >= _proximaSalidaDelGuardia)
            {
                if (await SalirDelMapaAsync(transporte, sentidos, cerrada, ct)) continue;
                _proximaSalidaDelGuardia = Environment.TickCount64 + ReintentoDeSalidaDelGuardiaMs;
            }

            // HUIR DE LO QUE LE QUEDA GRANDE. Elegir bien a quién atacar no alcanza: las criaturas atacan
            // solas, y una que pega la mitad de la vida de un golpe mata a un personaje de nivel uno antes de
            // que alcance a tomar dos pociones. Un jugador que ve algo así se va, y esto es eso.
            int vidaTope = sentidos.VidaMaxima;
            int nivelAhora = sentidos.Nivel;
            _conQuePelea = (ArmaEnLaMano(sentidos), nivelAhora);
            _sinMagia = !sentidos.UsaMana;
            _defensaMinima = nivelAhora >= NivelParaEntrenar ? DefensaMinimaEquipada(sentidos) : 0;
            // Con qué se cura, leído ANTES de buscar por lo mismo que la vida: la búsqueda tiene el modelo bajo su candado.
            bool conPociones = SeAnimaComoConPociones(sentidos);
            bool conPocionesDeVerdad = PocionesDeVida(sentidos) >= PocionesParaPelear;   // la huida con la vida en rojo y el entrenamiento: ver `SeAnimaComoConPociones`
            bool curaVeneno = AntidotosDe(sentidos) > 0;
            // CON LA VIDA EN ROJO Y SIN POCIONES, TODO LO QUE PEGA ASUSTA: la pelea que queda no se gana sin nada que tomar. Medido en
            // `sano2`: las cinco muertes fueron de bots sin pociones contra el Águila, que para ellos es presa, con la vida ya en rojo.
            double saludAhora = sentidos.Salud;
            // Y LO QUE NO PUEDE LASTIMAR TAMBIÉN SE ESQUIVA: pegarle no sirve, y dejar que lo pique es tomar pociones para nada.
            var peligro = sentidos.MasCercano(ficha => EsPeligroso(ficha, vidaTope, nivelAhora, conPociones, curaVeneno)
                || AsustaConLaVidaEnRojo(_entorno.Datos.Npc(ficha), conPocionesDeVerdad, saludAhora) || NoLaLastima(ficha));
            // Y LO DEL HUECO QUE YA LE PEGA EN UN MAPA INSEGURO, O CON LA VIDA EN ROJO, TAMBIÉN: ver `LoDelHuecoEsLaAmenaza`.
            // Menos lo que se mata rápido, que se lo saca de encima: ver `EsDelHuecoQueAsusta`.
            if (sentidos.MasCercano(ficha => EsDelHuecoQueAsusta(ficha, vidaTope, nivelAhora, conPociones, curaVeneno)) is { } delHueco
                && LoDelHuecoEsLaAmenaza(_entorno.Datos.IsPkMap(sentidos.Mapa), _entorno.Datos.Npc(delHueco.Quien.FichaNpc),
                                         delHueco.Pasos, peligro?.Pasos, saludAhora))
                peligro = delHueco;
            if (peligro is { } amenaza && amenaza.Pasos <= RadioDeSusto)
            {
                // CON LA VIDA EN ROJO Y SIN POCIONES, HUIR ES EL SACERDOTE SI ESTÁ A MANO Y SI NO LA RUNA, que fuera de un mapa pk lleva
                // a casa en el acto (VB6 InvUsuario.bas:1356). Alejarse caminando no alcanza: medido en `rojo1`, un bot con la vida en
                // 24 % se alejó 46 veces del Águila, las últimas 27 sin poder moverse de la baldosa, y murió. La sanación que usa la
                // runa no llegaba nunca, porque la huida corta la vuelta antes.
                //
                // Y LA RUNA, AUNQUE LA VIDA NO ESTÉ EN ROJO, CONTRA LO QUE LO MATA DE UN GOLPE. Medido en `rojo2`: bots de nivel 1 con 18 de
                // vida murieron huyendo del Lobo, que pega hasta 18, con la vida entre 67 y 100 %.
                //
                // EL PEDIDO AL SACERDOTE TIENE SU PROPIA ESPERA. Se usaba la de `_proximaSanacion`, que es la de caminar hasta uno: medido en
                // `rojo2`, un bot al 44 % en diagonal al sacerdote de la cuna y con un Lobo pegado se alejó en vez de pedirle, porque el
                // viaje que se acababa de cortar le había dejado de uno a dos minutos de espera, y murió.
                bool sacerdoteAMano = Environment.TickCount64 >= _proximoPedidoAlSacerdote
                    && sentidos.MasCercano(EsSacerdote) is { } alLado && AlAlcanceDelAltar(sentidos, alLado.Quien);
                int vidaAhora = (int)Math.Round(saludAhora * vidaTope);
                bool unGolpeLoMata = UnGolpeLoMata(_entorno.Datos.Npc(amenaza.Quien.FichaNpc), vidaAhora);
                var huida = ComoHuye(conPocionesDeVerdad, saludAhora, unGolpeLoMata, sacerdoteAMano, !_entorno.Datos.IsPkMap(sentidos.Mapa),
                                     Environment.TickCount64 >= _proximaRunaDeHuida);
                if (huida == Huida.Sacerdote)
                {
                    PedirResurreccion(transporte, sentidos);   // el mismo doble clic de la sanación
                    await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
                    if (sentidos.Salud < TomaPocion)
                        _proximoPedidoAlSacerdote = Environment.TickCount64 + _rng.Next(EsperaSanarFallidoMinMs, EsperaSanarFallidoMaxMs);
                    continue;
                }
                if (huida == Huida.Runa && UsarLaRuna(transporte, sentidos))
                {
                    // En casa, al sacerdote sin esperar la vuelta de la sanación. Y una runa por vez: la llegada puede tener criaturas
                    // cerca, y rebotar de runa en runa no cura.
                    _proximaRunaDeHuida = Environment.TickCount64 + EsperaEntreRunasDeHuidaMs;
                    _proximaSanacion = 0;
                    _sanacionesSinCamino = 0;
                    await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
                    continue;
                }
                // DE UN GUARDIA DEL OTRO BANDO NO SE HUYE ALEJÁNDOSE: SE SALE DEL MAPA. El guardia (regla de la casa GuardiasAtacan)
                // persigue mientras uno siga en su mapa y tira hechizos de lejos, así que alejarse no lo saca nunca de encima, y
                // devolverle el golpe a uno de nivel 50 tampoco. Medido en `tienda4`: un Guerrero que arrancó la sesión en la
                // Cordillera del Norte (806), con cuatro guardias republicanos, se pasó 19 de sus 20 minutos huyendo adentro del
                // mapa y tomando pociones. Si no se pudo mover, la huida de siempre.
                if (NpcSystem.GuardiaVaPor(_entorno.Datos.Npc(amenaza.Quien.FichaNpc), _miBando, _miNivel, _entorno.Datos, _entorno.Ini)
                    && await SalirDelMapaAsync(transporte, sentidos, cerrada, ct)) continue;
                // DE LO QUE NO PUEDE LASTIMAR Y NO SE SACA DE ENCIMA, TAMBIÉN SE SALE DEL MAPA: devolverle el golpe no la mata nunca
                // (ver `NoLaVaAMatar`), y la persecución se suelta al cambiar de mapa. Y A ESE MAPA NO VUELVE POR UN RATO, como al
                // lugar lleno: la criatura se queda donde lo dejó de ver, que suele ser la entrada. Medido en `pelea_b2`: una Ladrona
                // echada del 262 por un Esqueleto guerrero volvió doce veces por la misma puerta a cazar los Zombies de ahí, y cada
                // vez la esperaba el mismo Esqueleto.
                // Y LO MISMO CON LO DEL HUECO, PERO SÓLO EN UN MAPA INSEGURO, y con lo peligroso que no le gana: ver `SeVaDelMapaPor`.
                // Y SI NO PUDO SALIR, NO LO REINTENTA EN LA VUELTA SIGUIENTE, como con el guardia: mientras tanto pelea o se aleja.
                // Medido en `hueco2`: un bot Pescador en (10,11) del 12, con un Goblin tapándole la esquina (9,7) por donde salía, lo
                // intentó cada doce segundos durante minutos sin moverse, devolviendo un golpe entre intento e intento.
                if (SeVaDelMapaPor(NoLaLastima(amenaza.Quien.FichaNpc),
                                   EsDelHueco(amenaza.Quien.FichaNpc, vidaTope, nivelAhora, conPociones, curaVeneno),
                                   _entorno.Datos.IsPkMap(sentidos.Mapa), _huidas.SerieDe(amenaza.Quien.CharIndex),
                                   laPeleaSeGana: SeGanaConEnergia(TieneFuelleParaPelear(sentidos),
                                                                   LaPeleaSeGanaAca(amenaza.Quien.FichaNpc, vidaAhora)))
                    && Environment.TickCount64 >= _proximaSalidaPorLaAmenaza)
                {
                    int deDonde = sentidos.Mapa;
                    // SIN FUELLE, AL MAPA SEGURO Y NO AL VECINO: ver `SinFuelleVaAlSeguro`. No anota la huida como la salida de abajo
                    // (`_llenoHasta`, `_huyoDe`, `_huidasDelNivel`): lo que lo saca es la energía, no el mapa, y con la energía de vuelta
                    // ese coto le sirve igual. Así se midió en las rondas 54 y 57.
                    if (SinFuelleVaAlSeguro(TieneFuelleParaPelear(sentidos), _entorno.Datos.IsPkMap(sentidos.Mapa))
                        && await SinFuelleAlSeguroAsync(transporte, sentidos, cerrada, ct))
                    {
                        if (sentidos.Mapa == deDonde) _proximaSalidaPorLaAmenaza = Environment.TickCount64 + ReintentoDeSalidaDelGuardiaMs;
                        else _huidas.OlvidarLaSerie();
                        continue;
                    }
                    if (await SalirDelMapaAsync(transporte, sentidos, cerrada, ct))
                    {
                        _llenoHasta[deDonde] = Environment.TickCount64 + LlenoMs;
                        // Y TAMPOCO SE LO VUELVE A CRUZAR DE VIAJE POR UN RATO: ver `NoVuelveACruzar`.
                        _huyoDe[deDonde] = Environment.TickCount64 + LlenoMs;
                        // Y A LA SEGUNDA, AHÍ NO VUELVE A CAZAR HASTA SUBIR DE NIVEL: ver `HuidasDelNivel`.
                        _huidasDelNivel.Anotar(deDonde, nivelAhora);
                        // Y LA SERIE QUEDA ATRÁS: ver `ContadoresDeHuida.SerieDe`.
                        _huidas.OlvidarLaSerie();
                        continue;
                    }
                    _proximaSalidaPorLaAmenaza = Environment.TickCount64 + ReintentoDeSalidaDelGuardiaMs;
                }
                // ACORRALADO SE PELEA. Si tres huidas seguidas no lo movieron de la baldosa, insistir es quedarse quieto recibiendo:
                // medido en `normal1`, un Mago de nivel 1 con pociones se pasó veinticinco de treinta minutos huyendo sin moverse en
                // dos bolsillos de la cuna, uno con un Escorpión pegado y otro junto al spawn de una Serpiente con un Lobo a dos
                // baldosas, y se tomó 159 pociones ahí. A lo que tiene pegado se le devuelve el golpe: mirar y pegar, como en
                // `CazarAsync`, sin llamarlo, que con la vida baja vuelve a `AlejarseAsync`.
                // Y EL QUE TIRA CON ARCO, LE TIRA (ver `TiraConArco`): con el arco puesto no se pega.
                // Y SÓLO SI LA PELEA SE GANA (ver `LaPeleaSeGana`), salvo que no pueda moverse de la baldosa: si no, sigue huyendo, y
                // en un mapa inseguro se va del mapa (`SeVaDelMapaPor`).
                if ((EstaAcorralado(_huidas.SinMoverse, _huidas.QueNoLoSacaron) || NoSeLoSacaDeEncima(_huidas.DeLaMismaCriatura))
                    && TieneFuelleParaPelear(sentidos)
                    && sentidos.MasCercano(f => LoEstaAtacando(_entorno.Datos.Npc(f), 1) && !NoLaLastima(f)) is { Pasos: <= 1 } pegado
                    && PeleaAcorralado(_huidas.SinMoverse,
                                       () => LaPeleaSeGanaContraTodas(LasQueLePegan(sentidos, pegado.Quien), vidaAhora),
                                       () => LaAmenazaDejaPelearParado(sentidos.Posicion, LoQueLoMataALaVista(sentidos),
                                                                       (pegado.Quien.X, pegado.Quien.Y))))
                {
                    // RODEADO Y CON LA VIDA BAJA, PRIMERO LA POCIÓN: ver `RodeadoSeCuraPrimero`.
                    if (RodeadoSeCuraPrimero(EstaRodeado(sentidos.Posicion, VecinasTapadas(sentidos.Posicion, sentidos.BaldosasOcupadas()),
                                                         (x, y) => !_entorno.Datos.IsBlockedTile(sentidos.Mapa, x, y)),
                                             sentidos.Salud, PocionesDeVida(sentidos))
                        && Usar(transporte, sentidos, o => o is { IsPotion: true, SubType: 3 }))
                    {
                        await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
                        continue;
                    }
                    // Y EL QUE SABE MAGIA LE TIRA UN HECHIZO, como en `CazarAsync`, mientras los hechizos salgan (ver `DejaDeLanzarle`).
                    // Medido: Bruma, Maga, murió acorralada en `hueco4`, `cadena2` y `alto2` devolviendo de veinte a treinta y ocho golpes
                    // de arma o de puño —a un Goblin en el 12, a Zombies y Esqueletos en el 13— con Proyectil Mágico en el libro.
                    int manaAntes = sentidos.ManaEnPuntos;
                    if (!DejaDeLanzarle(_huidas.HechizosEnVano) && LanzarAlgo(transporte, sentidos, pegado.Quien))
                    {
                        await Task.Delay(_rng.Next(GolpeMinMs, GolpeMaxMs), ct);
                        _huidas.HechizosEnVano = sentidos.ManaEnPuntos < manaAntes ? 0 : _huidas.HechizosEnVano + 1;
                        continue;
                    }
                    bool leTira = ConElArcoListo(sentidos);
                    if (leTira)
                    {
                        if (!Disparar(transporte, pegado.Quien.X, pegado.Quien.Y)) return;
                    }
                    else
                    {
                        var (px, py) = sentidos.Posicion;
                        byte haciaElQuePega = SentidosDelBot.RumboHacia(pegado.Quien.X - px, pegado.Quien.Y - py);
                        if (!transporte.Mandar(Paquete(ClientPacketId.ChangeHeading, w => w.WriteByte(haciaElQuePega)))) return;
                        if (!transporte.Mandar(Paquete(ClientPacketId.attack, _ => { }))) return;
                    }
                    await Task.Delay(leTira ? _rng.Next(TiroMinMs, TiroMaxMs) : _rng.Next(GolpeMinMs, GolpeMaxMs), ct);
                    continue;
                }
                // LA SERIE: cuántas veces seguidas huyó de ESTA criatura. La cortan el cambio de amenaza y el reloj, y NADA más:
                // el respiro que deja huir es parte de la persecución.
                _huidas.Huyo(amenaza.Quien.CharIndex, Environment.TickCount64, VentanaDeHuidasMs);

                var antesDeHuir = sentidos.Posicion;
                if (!await AlejarseAsync(transporte, sentidos, amenaza.Quien, cerrada, ct)) return;
                _huidas.SinMoverse = sentidos.Posicion == antesDeHuir ? _huidas.SinMoverse + 1 : 0;
                // Y SI SE MOVIÓ PERO LA SIGUE TENIENDO CERCA, tampoco le sirvió: huyendo corre (ver `UnPasoCorriendo`), y si así no se
                // la sacó de encima, el camino no le da para escaparse. Se cuenta aparte del rincón porque son dos problemas distintos con
                // la misma salida: dejar de correr. Ver `LaHuidaNoSirvio` para por qué el tope es el radio de susto y no la baldosa de al
                // lado.
                var despues = sentidos.Donde(amenaza.Quien.CharIndex);
                _huidas.QueNoLoSacaron = LaHuidaNoSirvio(despues is { } sigueAhi
                        ? Math.Abs(sigueAhi.X - sentidos.Posicion.X) + Math.Abs(sigueAhi.Y - sentidos.Posicion.Y) : -1)
                    ? _huidas.QueNoLoSacaron + 1 : 0;
                continue;
            }
            _huidas.SalioDelPeligro();

            var rival = RivalQueInterrumpeCaza(sentidos);
            // LO QUE YA LE PEGA SE LO SACA DE ENCIMA, aunque haya algo peligroso a la vista, la vida no esté para empezar una pelea o
            // no le den ganas: esas reglas son para ELEGIR a quién atacar, no para dejarse picar. Medido en `normal1`: un Minero de
            // nivel 1 con 16 de vida se tomó 67 pociones seguidas en la llegada de la cuna sin cazar ni huir, y terminó la media hora
            // sin matar nada.
            // Y LO QUE NO ES PRESA PERO SE MATA RÁPIDO, TAMBIÉN: ver `SeLaSacaDeEncima`.
            if (rival is null && sentidos.AgresorReciente(LePeganHaceMs) is null
                && (_acompana is null || (sentidos.Salud < TomaPocion && sentidos.HaceCuantoLeBajoLaVida <= LePeganHaceMs))
                && TieneFuelleParaPelear(sentidos)
                && sentidos.MasCercano(f => (EsPresa(f, vidaTope, nivelAhora, conPociones, curaVeneno)
                                             || LaMataRapido(f, vidaTope, nivelAhora, conPociones, curaVeneno))
                                            && LoEstaAtacando(_entorno.Datos.Npc(f), 1)) is { Pasos: <= 1 } picando)
            {
                if (!await CazarAsync(transporte, sentidos, picando.Quien.CharIndex, cerrada, ct)) return;
                continue;
            }
            // Y LA PERSONA QUE LE PEGA, TAMBIÉN: ver `AQuienSeDefiende`.
            if (AQuienSeDefiende(sentidos) is { } agresor)
            {
                if (!await PelearConGenteAsync(transporte, sentidos, agresor, cerrada, ct)) return;
                continue;
            }
            if (await ReplegarseDelAtaqueAsync(transporte, sentidos, cerrada, ct)) continue;

            // CON UN RIVAL A LA VISTA, PELEA O SE ALEJA antes de retomar la caza o el oficio.
            if (rival is { } enfrente)
            {
                if (!await AtenderRivalAsync(transporte, sentidos, enfrente, cerrada, ct)) return;
                continue;
            }

            // ENCERRADO EN UNA SALIDA, LA PISA: ver `Navegante.RumboParaSalirDeUnaSalida`. Sólo si lleva un rato parado ahí
            // (`EncerradoEnLaSalidaMs`): a una esquina así se llega también viajando, y el viaje sigue solo.
            if (_entorno.Mapas.RumboParaSalirDeUnaSalida(sentidos.Mapa, sentidos.Posicion) is > 0 and var rumbo)
            {
                long ahoraEnLaSalida = Environment.TickCount64;
                var aca = (sentidos.Mapa, sentidos.Posicion);
                if (_enLaSalida.Donde != aca) _enLaSalida = (aca, ahoraEnLaSalida);
                else if (ahoraEnLaSalida - _enLaSalida.Desde >= EncerradoEnLaSalidaMs)
                {
                    _enLaSalida = (aca, ahoraEnLaSalida);
                    var (dx, dy) = SentidosDelBot.Paso(rumbo);
                    Console.WriteLine($"[bot {Nombre}] encerrado en la salida {sentidos.Posicion} de m{sentidos.Mapa}: la pisa");
                    if (await UnPasoHaciaAsync(transporte, sentidos, dx, dy, ct, puedeSalir: true) == Paso.SinConexion) return;
                    await Task.Delay(_rng.Next(600, 1_200), ct);
                    continue;
                }
            }
            if (Equiparse(transporte, sentidos)) { await Task.Delay(_rng.Next(400, 900), ct); continue; }
            // A CABALLO, AFUERA: ver `Montarse`.
            if (Montarse(transporte, sentidos)) { await Task.Delay(_rng.Next(400, 900), ct); continue; }
            if (await CurarVenenoAsync(transporte, sentidos, cerrada, ct)) continue;
            if (await SanarseAsync(transporte, sentidos, cerrada, ct)) continue;
            // AL LLEGAR AL ÚLTIMO NIVEL DE NOVATO SE SALE DE COMPRAS YA: ver `EmpiezaAAbastecerse`.
            if (EmpiezaAAbastecerse(_nivelParaLoNovato, sentidos.Nivel)) _proximaCompra = 0;
            _nivelParaLoNovato = sentidos.Nivel;
            if (RepartirPuntos(transporte, sentidos)) { await Task.Delay(_rng.Next(900, 2_500), ct); continue; }
            if (await AprenderHechizosAsync(transporte, sentidos, ct)) continue;
            if (await HacerLugarAsync(transporte, sentidos, ct)) continue;
            if (await LevantarBotinAsync(transporte, sentidos, cerrada, ct)) continue;
            if (await RetomarElRescateAsync(transporte, sentidos, cerrada, ct)) continue;
            // EL QUE LE PIDIERON ESCOLTA, VA: ver `AtenderPedidoDeEscoltaAsync`.
            if (await AtenderPedidoDeEscoltaAsync(transporte, sentidos, cerrada, ct)) continue;
            // EL LADRÓN SE HACE RENEGADO Y ROBA, antes de salir a pelear: ver `RobarAsync`.
            if (HacerseRenegado(transporte, sentidos)) { await Task.Delay(_rng.Next(600, 1_200), ct); continue; }
            if (await RobarAsync(transporte, sentidos, cerrada, ct)) continue;
            // GENTE DEL BANDO ENEMIGO A LA VISTA, antes de irse de compras o a cazar criaturas: ver `AQuienSaleAPegarle`. Sin las
            // pociones de pelear no sale, así que la compra que hace falta no se pierde.
            if (AQuienSaleAPegarle(sentidos) is { } blanco)
            {
                // ANTES DE IR, LO MIRA (ver `SeLoBusca`): la ficha llega enseguida, y la vuelta que sigue decide.
                if (blanco.Mirarlo) { MirarA(transporte, sentidos, blanco.Quien); await Task.Delay(_rng.Next(600, 1_200), ct); continue; }
                if (!await PelearConGenteAsync(transporte, sentidos, blanco.Quien, cerrada, ct)) return;
                continue;
            }
            bool abastecido = sentidos.Suma(ComidaPropia) >= ComidaMinima
                && sentidos.Suma(BebidaPropia) >= BebidaMinima && PocionesDeVida(sentidos) >= PocionesParaPelear;
            if (_acompana is null && abastecido)
            {
                if (_metaDeNivel50 is { Rumbo: RumboDeBot.Faccion } && await IrAlEjercitoAsync(transporte, sentidos, cerrada, ct))
                    continue;
                // Entrega la carga antes de salir a buscar mejoras de equipo a otra ciudad.
                if (await FundirAsync(transporte, sentidos, cerrada, ct)) continue;
                if (EsFabricanteMetalurgico && await FabricarAsync(transporte, sentidos, cerrada, ct)) continue;
                if (EsFabricanteMetalurgico && await MercadoDelOficioAsync(transporte, sentidos, cerrada, ct)) continue;
            }
            // LA MONTURA ANTES QUE LAS COMPRAS: con el oro juntado, la compra de gustos se lo llevaba primero. Medido en la ronda 106:
            // Elmo tenía 317.400 y dejó 230.000 en el Hechicero de Rinkel. Ver `IrPorLaMonturaAsync`.
            // EL EQUIPO QUE TIENE GUARDADO, ANTES QUE COMPRAR O PEDIR PRESTADO: ver `SacarElEquipoDeLaBovedaAsync`.
            if (await SacarElEquipoDeLaBovedaAsync(transporte, sentidos, cerrada, ct)) continue;
            // SIN PLATA PARA COMER, VENDE LO DE LA BÓVEDA: ver `VenderLoDeLaBovedaAsync`.
            if (await VenderLoDeLaBovedaAsync(transporte, sentidos, cerrada, ct)) continue;
            // Y LAS POCIONES GUARDADAS, ANTES QUE COMPRARLAS: ver `SacarLasPocionesDeLaBovedaAsync`.
            if (await SacarLasPocionesDeLaBovedaAsync(transporte, sentidos, cerrada, ct)) continue;
            // EL AGUA DEL RÍO EN LA BOTELLA, Y LA FRUTA DEL BOSQUE, QUE SON GRATIS: ver `TomarDelAguaAsync` y `JuntarFrutaAsync`.
            if (await TomarDelAguaAsync(transporte, sentidos, cerrada, ct)) continue;
            if (await JuntarFrutaAsync(transporte, sentidos, cerrada, ct)) continue;
            if (await IrPorLaMonturaAsync(transporte, sentidos, cerrada, ct)) continue;
            // VARADO DONDE NO LO ATIENDE NADIE: ver `SalirDeUnaTierraQueNoLoAtiendeAsync`.
            if (await SalirDeUnaTierraQueNoLoAtiendeAsync(transporte, sentidos, cerrada, ct)) continue;
            // SIN NADA, EL PRÉSTAMO DEL BANCO: ver `PedirPrestamoAsync`.
            if (await PedirPrestamoAsync(transporte, sentidos, cerrada, ct)) continue;
            if (await HacerElMandadoAsync(transporte, sentidos, cerrada, ct)) continue;
            if (await IrDeComprasAsync(transporte, sentidos, cerrada, ct)) continue;
            if (_acompana is null && await MercadoDelOficioAsync(transporte, sentidos, cerrada, ct)) continue;
            // AL ENLISTADOR, a enlistarse o a cobrar la recompensa: ver `IrAlEjercitoAsync`.
            if (_acompana is null && await IrAlEjercitoAsync(transporte, sentidos, cerrada, ct)) continue;
            if (_acompana is null && await PonerElHogarAsync(transporte, sentidos, cerrada, ct)) continue;
            // Y SI EN SU HOGAR HAY DEMASIADOS BOTS O POCA CAZA PARA TANTOS, SE MUDA: ver `MudarseDeHogarAsync`.
            if (await MudarseDeHogarAsync(transporte, sentidos, cerrada, ct)) continue;
            if (await MeditarAsync(transporte, sentidos, ct)) continue;
            // ACOMPAÑANDO A ALGUIEN NO SE PONE A TRABAJAR: ver `AcompanarAsync`.
            if (_acompana is null && await FundirAsync(transporte, sentidos, cerrada, ct)) continue;
            if (_acompana is null && await FabricarAsync(transporte, sentidos, cerrada, ct)) continue;
            if (_acompana is null && await TrabajarAsync(transporte, sentidos, cerrada, ct)) continue;
            if (_acompana is null && abastecido && _pausaDeOficio.Mapa == sentidos.Mapa
                && Environment.TickCount64 < _pausaDeOficio.Hasta
                && HerramientaQueLeFalta(sentidos) == 0 && PlataDe(sentidos) > ReservaPara(sentidos, comida: true, bebida: true)
                && !HostilCerca(sentidos) && LoQueSaleACazarParaSuOficio(sentidos).Count == 0)
            {
                // Ya puede completar sus habilidades con el oficio. Deja pasar la pausa entre tandas cerca del trabajo.
                await QuedarseAsync(sentidos, _rng.Next(1_500, 3_500), ct);
                continue;
            }

            // DESNUDO Y SIN ARMA NO SALE A CAZAR: ver `NoCazaDesnudo`.
            if (NoCazaDesnudo(sentidos.Nivel, TieneRopaPropia(sentidos),
                              PeleaConHechizos(_clase) || LoMejorQueTiene(sentidos, EsArma) > 0 || LoMejorQueTiene(sentidos, o => o.IsKnuckles) > 0))
            {
                if (Environment.TickCount64 >= _avisoDesnudoSinCaza)
                {
                    Console.WriteLine($"[bot {Nombre}] desnudo y sin arma en m{sentidos.Mapa}: no sale a cazar (oro {sentidos.Oro})");
                    _avisoDesnudoSinCaza = Environment.TickCount64 + 5 * 60_000;
                }
                await QuedarseAsync(sentidos, _rng.Next(3_000, 6_000), ct);
                continue;
            }

            // La vida máxima se lee ANTES de buscar: adentro de la búsqueda el modelo está bajo su candado, y
            // preguntarle otra cosa desde ahí ata dos lecturas que no tienen por qué ir juntas.
            int vidaMaxima = sentidos.VidaMaxima;
            // LO QUE PAGA, PRIMERO. Elegir siempre lo más cercano dejaba al bot ciego al oro: en la cuna hay
            // nueve escorpiones que sueltan tres monedas cada uno entre treinta y siete criaturas que no sueltan
            // nada, así que lo más cercano casi nunca paga. Medido: diez minutos, ocho bots subiendo de nivel
            // —uno pasó de 6 a 7— y CERO monedas ganadas entre todos, con la herramienta del oficio a
            // doscientas. Quien necesita plata sale a cazar lo que la da. Si no hay nada que pague al alcance,
            // vale lo más cercano, como siempre.
            // Y LA QUE NO SE ALCANZA NO SE ELIGE DE NUEVO POR UN RATO (ver `NoSeLlegaA`).
            var salvo = SiguenSinCamino(_sinCamino, Environment.TickCount64);
            // Y DE LO QUE PAGA, LA QUE MÁS RINDE POR EL TIEMPO QUE CUESTA: ver `RindeLaPresa`. Sin ninguna al alcance, la más cercana.
            bool PuedeCazar(short ficha) => EsPresa(ficha, vidaMaxima, nivelAhora, conPociones, curaVeneno);
            var presaDeEntrenamiento = SaleAEntrenar(nivelAhora)
                ? sentidos.LaQueMasRinde(ficha => PuedeCazar(ficha) && RindeParaEntrenar(_entorno.Datos.Npc(ficha), nivelAhora) > 0,
                                         (ficha, pasos) => RindeEstaPresa(sentidos, ficha, pasos, paraEntrenar: true), RadioDeCaza, salvo)
                : null;
            var presa = presaDeEntrenamiento
                        ?? sentidos.LaQueMasRinde(ficha => PuedeCazar(ficha) && PagaOro(ficha),
                                               (ficha, pasos) => RindeEstaPresa(sentidos, ficha, pasos), RadioDeCaza, salvo)
                        ?? sentidos.MasCercano(ficha => PuedeCazar(ficha) && PagaOro(ficha), salvo);
            // LO QUE PAGA SE VA A BUSCAR MÁS LEJOS. El radio del temperamento decide si vale la pena moverse por
            // cualquier cosa; por lo que da plata, cualquiera camina unas baldosas más. Medido con la sonda: una
            // Clériga tranquila —radio 6— con un escorpión a la vista a nueve pasos, pegándole al murciélago de al
            // lado, que no suelta nada.
            if (presa is not { } rica || rica.Pasos > RadioDeCaza)
                presa = sentidos.MasCercano(PuedeCazar, salvo);
            int alcance = presaDeEntrenamiento is not null || (presa is { } elegida && PagaOro(elegida.Quien.FichaNpc))
                ? RadioDeCaza : RadioDeCazaSuyo;
            // SIN ENERGÍA PARA PELEAR NO SE EMPIEZA UNA PELEA. `CazarAsync` se aleja apenas arranca si no la tiene, así
            // que empezar igual era ir y volver. Medido con la sonda: un bot con la energía en cero eligiendo presa y
            // alejándose cada pocos segundos, sin hacer otra cosa. Con la regeneración cortada alcanza con que le quede
            // algo, porque esperar no la devuelve.
            bool conFuelle = TieneFuelleParaPelear(sentidos);
            // NI A LA VISTA DE ALGO PELIGROSO, que viene. Medido en `rojo1`: un Minero de nivel 1 recién escapado de un Lobo se puso a
            // pegarle a un Murciélago con el Lobo a dos y tres baldosas, dos veces seguidas, y el Lobo lo mató las dos.
            bool peligroALaVista = peligro is { } temible && AlAlcanceDeSuVista(sentidos.Posicion, (temible.Quien.X, temible.Quien.Y));
            // ACOMPAÑANDO A LA PERSONA QUE LO INVITÓ, caza con ella en vez de elegir presa y coto: ver `AcompanarAsync`.
            if (await AcompanarAsync(transporte, sentidos, f => EsPresa(f, vidaMaxima, nivelAhora, conPociones, curaVeneno),
                                     SeEmpiezaUnaPelea(sentidos.Salud, conFuelle, peligroALaVista), cerrada, ct) is var acompano
                && acompano != false)
            {
                if (acompano is null) return;
                continue;
            }
            // Y EL QUE FRENÓ EL VIAJE PARA CAZAR, CAZA: ver `FrenaConGanas`.
            bool frenoParaCazar = _frenoParaCazar;
            _frenoParaCazar = false;
            if (!frenoParaCazar && SaleAEntrenar(nivelAhora) && Environment.TickCount64 >= _proximoEntrenamiento
                && SeEmpiezaUnaPelea(sentidos.Salud, conFuelle, peligroALaVista)
                && await BuscarDondeCazarAsync(transporte, sentidos, vidaMaxima, nivelAhora, presa is not null, cerrada, ct,
                                               soloEntrenamiento: true)) continue;
            if (presa is { } p && p.Pasos <= alcance && SeEmpiezaUnaPelea(sentidos.Salud, conFuelle, peligroALaVista)
                && (frenoParaCazar || LeDanGanas()))
            {
                // SI LO ÚNICO A MANO NO PAGA, ANTES DE PEGARLE SE PRUEBA IR A DONDE HAYA ALGO QUE SÍ. Sin esto,
                // tener cualquier presa a la vista cortaba el ciclo acá y nunca se llegaba a preguntar si convenía
                // mudarse. Medido: cinco bots amontonados en el mapa 1, que tiene UNA sola serpiente y paga cero,
                // subiendo de nivel de a poco y sin ganar una moneda — con nueve escorpiones que pagan a un salto.
                // Y AL SUBIR DE NIVEL SE REVISA EL COTO AUNQUE TENGA PRESA A LA VISTA. La paciencia de
                // `BuscarDondeCazarAsync` es para "no veo nada", y en la cuna siempre hay algo que cazar: nunca se
                // agotaba, así que el bot no se preguntaba jamás si eso todavía le rendía. Subir de nivel es
                // justamente cuando una persona mira alrededor y decide si se queda.
                // MENOS EL QUE FRENÓ EL VIAJE POR ESA PRESA: primero la pelea, y la revisión en la vuelta que sigue (`frenoParaCazar` ya está
                // en false). Medido en la ronda 51 (tres corridas de unos 23 minutos), sin este cambio: de 193 revisiones del nivel hechas
                // en la vuelta en que frenó por una presa, 55 terminaron en otro mapa (`se muda por nivel-tras-freno`, early169/171/173).
                if (!frenoParaCazar && HayQueRevisarElCoto(_nivelDelCoto, nivelAhora))
                {
                    _nivelDelCoto = nivelAhora;
                    _ultimaPresaQuePaga = 0;
                    if (await BuscarDondeCazarAsync(transporte, sentidos, vidaMaxima, nivelAhora, true, cerrada, ct)) continue;
                }
                if (presaDeEntrenamiento is not null || PagaOro(p.Quien.FichaNpc)) _ultimaPresaQuePaga = Environment.TickCount64;
                else if (await BuscarDondeCazarAsync(transporte, sentidos, vidaMaxima, nivelAhora, true, cerrada, ct)) continue;
                if (!await CazarAsync(transporte, sentidos, p.Quien.CharIndex, cerrada, ct)) return;
                continue;
            }

            if (MirarALaGente(transporte, sentidos)) { await QuedarseAsync(sentidos, _rng.Next(1_200, 3_500), ct); continue; }

            // ACÁ NO HAY NADA QUE CAZAR, ASÍ QUE SE MUDA. Un paseo que pisa una puerta cambia de mapa, y el
            // bot toma el mapa nuevo como su zona; si cae en un pueblo —que no tiene criaturas— se queda
            // paseando ahí para siempre. Medido: cuatro de ocho bots parados en Ullathorpe y en el 457 con la
            // experiencia congelada durante una hora entera, mientras los que se quedaron en la cuna subían
            // de nivel. Un jugador que se cansa de dar vueltas por el pueblo agarra y sale a cazar.
            if (await BuscarDondeCazarAsync(transporte, sentidos, vidaMaxima, nivelAhora,
                                            VeUnaPresaQueIriaABuscar(presa?.Pasos, alcance),
                                            cerrada, ct)) continue;

            // BUSCANDO: nada al alcance en un mapa donde nace lo que caza. En un pueblo, el ritmo de siempre.
            bool buscando = EstaBuscandoPresa(presa?.Pasos, alcance,
                _entorno.Datos.MapSpawns.TryGetValue(sentidos.Mapa, out var nacenAca) ? nacenAca.Select(sp => sp.NpcIndex) : null,
                f => EsPresa((short)f, vidaMaxima, nivelAhora, conPociones, curaVeneno));
            // Y BUSCANDO, AL SPAWN QUE SIGUE EN VEZ DE PASEAR AL AZAR: ver `ElSpawnQueSigue`.
            if (!(buscando && await AlSpawnQueSigueAsync(transporte, sentidos, vidaMaxima, nivelAhora, conPociones, curaVeneno, cerrada, ct))
                && !await PasearAsync(transporte, sentidos, cerrada, ct, presa?.Quien)) return;
            var (pausaMin, pausaMax) = LaPausaDespuesDelPaseo(++pausas, buscando);
            await QuedarseAsync(sentidos, _rng.Next(pausaMin, pausaMax), ct);
        }
    }

    /// <summary>
    /// ¿ESTÁ BUSCANDO PRESA? Sin ninguna al alcance (<see cref="VeUnaPresaQueIriaABuscar"/>) en un mapa donde nace algo que es presa
    /// para él. <paramref name="nacenAca"/> es lo que nace en el mapa (<c>null</c> si no figura); en un pueblo, nada.
    /// </summary>
    public static bool EstaBuscandoPresa(int? pasosHastaLaPresa, int alcance, IEnumerable<int>? nacenAca, Func<int, bool> esPresa) =>
        !VeUnaPresaQueIriaABuscar(pasosHastaLaPresa, alcance) && nacenAca is not null && nacenAca.Any(esPresa);

    /// <summary>
    /// CUÁNTO SE QUEDA PARADO DESPUÉS DE UN PASEO (la <paramref name="pausas"/>-ésima). Con una presa al alcance que no le dio ganas,
    /// el ritmo de siempre: de <see cref="PausaMinMs"/> a <see cref="PausaMaxMs"/>, y una de cada <see cref="UnaDeCadaTantas"/> el rato
    /// largo; y en un pueblo, igual. BUSCANDO, sin nada al alcance en un mapa donde nace lo que caza (<paramref name="buscando"/>), de <see cref="PausaCazandoMinMs"/> a
    /// <see cref="PausaCazandoMaxMs"/>, y el rato largo una de cada <see cref="UnaDeCadaTantasCazando"/>.
    ///
    /// <para>DECIDIDO POR EL AUTOR (07/10). Medido en `mid123`, `mid125` y `mid127` (ronda 49, con el ritmo de siempre; `fase5/campo`,
    /// sumadas con `fase5/herramientas/bots/analizar_pausas.py`): los bots pasaban 27-28 % del tiempo parados buscando presa en el
    /// coto, 30-31 % parados en total, con una pausa larga cada ocho (118-121 largas en 1008-1031 pausas). Una persona que caza y no ve
    /// nada sigue caminando a buscar; las pausas largas quedan para el pueblo y para la presa que no le dio ganas.</para>
    /// </summary>
    public static (int Min, int Max) LaPausaDespuesDelPaseo(int pausas, bool buscando)
    {
        bool larga = pausas % (buscando ? UnaDeCadaTantasCazando : UnaDeCadaTantas) == 0;
        if (larga) return (QuedoMinMs, QuedoMaxMs);
        return buscando ? (PausaCazandoMinMs, PausaCazandoMaxMs) : (PausaMinMs, PausaMaxMs);
    }

    /// <summary>
    /// ¿LO VE ESA CRIATURA? Las que persiguen miran un rectángulo de <see cref="NpcSystem.RangoVisionX"/> baldosas a los costados y
    /// <see cref="NpcSystem.RangoVisionY"/> arriba y abajo (VB6 RANGO_VISION_X/Y, AI_NPC.bas:50) y caminan hacia el primero que
    /// encuentran ahí: empezar una pelea a la vista de algo peligroso es pelear con los dos.
    /// </summary>
    public static bool AlAlcanceDeSuVista((byte X, byte Y) yo, (byte X, byte Y) ella) =>
        Math.Abs(yo.X - ella.X) <= NpcSystem.RangoVisionX && Math.Abs(yo.Y - ella.Y) <= NpcSystem.RangoVisionY;

    /// <summary>Dónde y desde cuándo está parado en una salida que lo encierra, y cuánto espera ahí antes de pisarla: ver
    /// <see cref="Navegante.RumboParaSalirDeUnaSalida"/>.</summary>
    private ((int Mapa, (byte X, byte Y) Posicion) Donde, long Desde) _enLaSalida;
    private const int EncerradoEnLaSalidaMs = 60_000;

    /// <summary>¿Tiene energía para pelear? La que pide `CazarAsync`; con la regeneración cortada (hambre o sed en
    /// cero) alcanza con que le quede algo, porque esperar no la devuelve.</summary>

    private static bool TieneFuelleParaPelear(SentidosDelBot s) =>
        s.Fuelle >= FuelleMinimo || ((s.ConHambre || s.ConSed) && s.Fuelle > 0);

    /// <summary>¿Esa criatura lo puede matar de pocos golpes? Es la que hay que esquivar, se la haya buscado
    /// o no.</summary>
    private bool EsPeligroso(short ficha, int vidaMaxima, int nivel, bool conPociones, bool curaVeneno) =>
        EsPeligrosoParaElBot(_entorno.Datos.Npc(ficha), vidaMaxima, nivel, conPociones, curaVeneno, _miBando,
                             _entorno.Datos, _entorno.Ini, _defensaMinima);

    /// <summary>
    /// <see cref="EsPeligrosoPara"/> y, además, EL GUARDIA DEL OTRO BANDO (regla de la casa `GuardiasAtacan`): no es hostil,
    /// así que la regla de las criaturas no lo ve, y a un bot que entra a una ciudad enemiga lo mata. Es peligro como
    /// cualquier otro: se lo esquiva, se huye de él y su ciudad no sirve de coto (<see cref="MapaSeguroPara"/> hace lo
    /// mismo con el refugio, el mercado y el templo).
    /// </summary>
    public static bool EsPeligrosoParaElBot(NpcInfo? n, int vidaMaxima, int nivel, bool conPociones, bool curaVeneno,
                                            byte bando, GameData datos, ServerIni? ini, int defensaMinima = 0) =>
        EsPeligrosoPara(n, vidaMaxima, nivel, conPociones, curaVeneno, defensaMinima) || NpcSystem.GuardiaVaPor(n, bando, nivel, datos, ini);

    private bool EsGuardiaQueVaPorEl(short ficha, int nivel) =>
        NpcSystem.GuardiaVaPor(_entorno.Datos.Npc(ficha), _miBando, nivel, _entorno.Datos, _entorno.Ini);

    /// <summary>¿Nace en ese mapa un guardia que va por alguien de este bando y nivel? Las ciudades del otro bando.</summary>
    public static bool HayGuardiaQueVaPor(int mapa, byte bando, int nivel, GameData datos, ServerIni? ini) =>
        datos.MapSpawns.TryGetValue(mapa, out var nacen)
        && nacen.Any(sp => NpcSystem.GuardiaVaPor(datos.Npc((short)sp.NpcIndex), bando, nivel, datos, ini));

    private bool HayGuardiaQueLoAtaca(int mapa) => HayGuardiaQueVaPor(mapa, _miBando, _miNivel, _entorno.Datos, _entorno.Ini);

    /// <summary>¿Asusta esta criatura a quien no tiene pociones y anda con la vida bajo el umbral de la poción? Toda la que pega.</summary>
    public static bool AsustaConLaVidaEnRojo(NpcInfo? n, bool conPociones, double salud) => !conPociones && salud < TomaPocion && n is { Hostile: true, MaxHit: > 0 };

    /// <summary>
    /// CÓMO HUYE de lo que asusta. Con pociones, alejándose, salvo contra lo que lo mata de un golpe. Sin pociones: con la vida en rojo,
    /// el sacerdote si está a mano; contra lo que lo mata de un golpe, o en rojo sin sacerdote, la runa, sólo fuera de un mapa pk y si
    /// no la acaba de usar. La runa va antes que el sacerdote contra un golpe que mata: el sacerdote cura hasta la vida máxima y ese
    /// golpe la alcanza. Sin runa lista y en rojo, el sacerdote igual, que sube la vida por encima del golpe más flojo; si no, alejándose.
    ///
    /// <para>CON POCIONES TAMBIÉN, CONTRA UN GOLPE QUE MATA: la poción cura lo que ya pegó, no el golpe que viene. Medido en `normal3`:
    /// bots de nivel 1 con pociones y 16 y 18 de vida murieron huyendo del Lobo con la vida llena, y en `normal1` otros dos igual.</para>
    /// </summary>
    public static Huida ComoHuye(bool conPociones, double salud, bool unGolpeLoMata, bool sacerdoteAMano, bool mapaSinPk, bool runaLista)
    {
        if (conPociones && !unGolpeLoMata) return Huida.Alejarse;
        bool enRojo = salud < TomaPocion;
        if (enRojo && sacerdoteAMano && !unGolpeLoMata) return Huida.Sacerdote;
        if ((enRojo || unGolpeLoMata) && mapaSinPk && runaLista) return Huida.Runa;
        return enRojo && sacerdoteAMano ? Huida.Sacerdote : Huida.Alejarse;
    }

    /// <summary>¿Lo puede matar de un golpe? El golpe máximo de su ficha contra la vida que le queda.</summary>
    public static bool UnGolpeLoMata(NpcInfo? n, int vida) => n is { MaxHit: > 0 } && n.MaxHit >= vida;

    /// <summary>
    /// ¿LO MATA DE DOS GOLPES? Lo hostil cuyo golpe máximo, dos veces, llega a su vida máxima: la poción cura lo que ya pegó, y entre
    /// dos golpes así no alcanza a tomar las que hacen falta. Es lo que el camino de siempre no cruza (ver <see cref="NaceLoQueLoMataDeDos"/>).
    /// </summary>
    public static bool LoMataDeDosGolpes(NpcInfo? n, int vidaMaxima) => n is { Hostile: true, MaxHit: > 0 } && n.MaxHit * 2 >= vidaMaxima;

    /// <summary>
    /// ¿NACE EN ESE MAPA ALGO QUE LO MATA DE DOS GOLPES (<see cref="LoMataDeDosGolpes"/>)? Ahí no entra, vivo, ni por el camino de
    /// siempre —el tercer escalón de <see cref="CaminoDelViaje"/>, que no mira lo peligroso—, salvo que sea el destino.
    ///
    /// <para>Medido en `early7` (30/09): Fabia, nivel 15 con 171 de vida y 1679 pociones, iba de compras del 263 a la cuna por el
    /// camino de siempre —el 261 lo tenía tapado por haberse ido de ahí huyendo (<see cref="NoVuelveACruzar"/>)— y cruzó el 186, el
    /// Lago de Suramei, donde nacen cuatro Ents que pegan hasta 90: uno la mató en cuatro segundos con la vida al 95 %. Cuatro
    /// minutos antes, en el nivel 13, lo había cruzado por lo mismo yendo a cazar al 262 (ver <see cref="CruzaSinHuidas"/>).</para>
    /// </summary>
    public static bool NaceLoQueLoMataDeDos(GameData datos, int mapa, int vidaMaxima) =>
        datos.MapSpawns.TryGetValue(mapa, out var nacen) && nacen.Any(s => LoMataDeDosGolpes(datos.Npc((short)s.NpcIndex), vidaMaxima));

    /// <summary>
    /// POR DÓNDE VA EL CAMINO DE SIEMPRE (el tercer escalón de <see cref="CaminoDelViaje"/>): lo que <paramref name="pisable"/> deja
    /// pisar y <paramref name="sinHuidas"/> deja cruzar, y, vivo, ningún mapa donde nace lo que lo mata de dos golpes salvo el destino
    /// (<see cref="NaceLoQueLoMataDeDos"/>). Al fantasma no lo ataca nadie.
    /// </summary>
    public static Func<int, bool> PorElCaminoDeSiempre(GameData datos, Func<int, bool> pisable, Func<int, bool> sinHuidas,
                                                      int mapaDestino, int vidaMaxima, bool deMuerto) =>
        m => pisable(m) && sinHuidas(m) && (deMuerto || m == mapaDestino || !NaceLoQueLoMataDeDos(datos, m, vidaMaxima));

    /// <summary>La regla de <see cref="EsPeligroso"/> sobre la ficha sola.</summary>
    public static bool EsPeligrosoPara(NpcInfo? n, int vidaMaxima, int nivel, bool conPociones, bool curaVeneno, int defensaMinima = 0)
    {
        if (n is null || !n.Hostile) return false;
        // Por lo que pega, o por lo que ES: el que reparte mucha experiencia es un bicho grande aunque su
        // golpe a mano diga 0 porque pelea con magia.
        if (GolpeQueRecibe(n, conPociones, defensaMinima) * GolpesQueAguanta >= Math.Max(1, vidaMaxima)
            || n.GiveExp > ExperienciaQueSeAnima(nivel) * 3)
            return true;
        // SIN POCIONES, LO QUE NO ES PRESA SE ESQUIVA. Entre la presa y lo peligroso quedaba un hueco —lo que ni se pelea ni se
        // esquiva— y el que no tiene con qué curarse se moría adentro: medido en `sano1`, 21 muertes en media hora, todas de los
        // cinco bots sin pociones y 17 contra el Escorpión y el Lobo, mientras los tres con pociones no murieron nunca. Una
        // Guerrera con 58 de vida no le pegaba al Lobo (golpe 18) ni se le iba, y el Lobo la mataba parada.
        // CON POCIONES QUEDA UN HUECO, Y ESTAS DOS REGLAS NO LO TAPAN: lo que no es presa pero tampoco asusta no se sale
        // a buscar ni se esquiva de antemano. Medido contra la data: son 3 criaturas de 111 a nivel 1 —Escorpión, Sierpe,
        // Sertlac—, 5 a nivel 10 —Zombie, Esqueleto Guerrero y los Fuegos elementales, que caen por la experiencia y no
        // por el golpe— y 8 a nivel 20.
        //
        // Taparlo acá es una decisión de balance, no un arreglo: ampliar `EsPeligrosoPara` le hace perder presas
        // legítimas y ampliar `EsPresaPara` lo manda a peleas largas contra cosas como el Zombie, que pega 30. Las dos
        // rompen un test que documenta la decisión contraria. DECIDIDO POR EL AUTOR (14/09): estas dos quedan como están.
        // PERO EL HUECO MATA, y se atiende aparte (ver `EsDelHuecoPara`, decidido por el autor el 29/09).
        return !conPociones && n.MaxHit > 0 && !EsPresaPara(n, vidaMaxima, nivel, conPociones, curaVeneno);
    }

    /// <summary>
    /// ¿ES DEL HUECO? Lo hostil que pega y que para él no es presa ni peligro (<see cref="EsPresaPara"/>,
    /// <see cref="EsPeligrosoPara"/>): no lo sale a buscar ni lo esquiva de antemano. Pero pega, y camina hacia el que ve.
    ///
    /// <para>Medido en `ropa1` (28/09, 18 bots desde el nivel 1): tres de las cinco muertes fueron del hueco, contra los Zombies
    /// del 13 (golpe de 25 a 30, 320 de vida) y con pociones encima: un Carpintero de 122 de vida, dos veces, y un Mago de 107.
    /// Con el Zombie pegándole no se le iba ni le devolvía el golpe: seguía con lo suyo tomando pociones —una de las veces,
    /// cuarenta y cinco— y se moría igual.</para>
    ///
    /// <para>DECIDIDO POR EL AUTOR (29/09): en un mapa inseguro, lo del hueco que ya le pega lo hace huir
    /// (<see cref="LoDelHuecoEsLaAmenaza"/>) y, si no se lo saca de encima, irse del mapa (<see cref="SeVaDelMapaPor"/>), al vecino
    /// donde nace menos de lo que lo puede matar (<see cref="CuantasLoPuedenMatar"/>); en uno seguro, nada cambia, salvo con la vida
    /// en rojo (02/10): huye, pero no se va del mapa. Lo que se elige
    /// de antemano —dónde cazar, por dónde viajar— queda como estaba:
    /// los de `ropa1` no eligieron el 13 para cazar, lo cruzaban de viaje a Ullathorpe y no tenían otro camino; y para un bot de
    /// 55 a 89 de vida el Lobo también es del hueco, así que esquivarlo de antemano le cerraba los mapas de Lobos y la cuna.</para>
    /// </summary>
    public static bool EsDelHuecoPara(NpcInfo? n, int vidaMaxima, int nivel, bool conPociones, bool curaVeneno, int defensaMinima = 0) =>
        n is { Hostile: true, MaxHit: > 0 } && !EsPresaPara(n, vidaMaxima, nivel, conPociones, curaVeneno, defensaMinima)
        && !EsPeligrosoPara(n, vidaMaxima, nivel, conPociones, curaVeneno, defensaMinima);

    /// <summary>La regla de <see cref="EsDelHuecoPara"/> para este bot.</summary>
    private bool EsDelHueco(short ficha, int vidaMaxima, int nivel, bool conPociones, bool curaVeneno) =>
        EsDelHuecoPara(_entorno.Datos.Npc(ficha), vidaMaxima, nivel, conPociones, curaVeneno, _defensaMinima);

    /// <summary>Lo del hueco que lo hace huir, cazando o de viaje: todo lo del hueco menos lo que se mata rápido, que se lo saca de
    /// encima (<see cref="SeLaSacaDeEncima"/>).</summary>
    private bool EsDelHuecoQueAsusta(short ficha, int vidaMaxima, int nivel, bool conPociones, bool curaVeneno) =>
        EsDelHueco(ficha, vidaMaxima, nivel, conPociones, curaVeneno) && !LaMataRapido(ficha, vidaMaxima, nivel, conPociones, curaVeneno);

    /// <summary>
    /// ¿LO DEL HUECO ES LA AMENAZA DE LA QUE HUYE? Sólo en un mapa inseguro, cuando ya le pega (<see cref="LoEstaAtacando"/>) y
    /// está más cerca que lo peligroso, salvo con la vida en rojo (02/10, abajo). En uno seguro y con la vida alta, lo del hueco se
    /// trata como siempre: ni se huye ni se pelea.
    ///
    /// <para>Medido en `hueco3` (29/09), cuando también huía de él en un mapa seguro: un Paladín de 79 de vida pasó cuarenta
    /// minutos entre el nivel 9 y el 10 en la cuna, con setenta y un episodios del Lobo —del hueco de 55 a 89 de vida—, huyendo y
    /// devolviéndole el golpe en vez de cazar. En la cuna los Lobos del hueco no habían matado a nadie (`ropa1`); los que matan
    /// son los Zombies del 13, que es inseguro. DECIDIDO POR EL AUTOR (29/09).</para>
    ///
    /// <para>Y EN UNO SEGURO, CON LA VIDA EN ROJO (menos de <see cref="SeRetira"/>), TAMBIÉN: DECIDIDO POR EL AUTOR (02/10). Las dos
    /// únicas muertes por Lobo en la cuna desde el nivel 5, en las 109 corridas early (`early1` a `early109`), fueron al lado de la
    /// guarida del noroeste, donde nacen cuatro: Quim, de nivel 8, en `early58`, y Rufo, Mago de nivel 10, en `early104`, trabado
    /// veinte segundos en un viaje mientras un Lobo le pegaba, del 80 al 9 % tomando pociones, sin tomarlo nunca como amenaza. Con la
    /// vida alta sigue como el 29/09, así que no vuelve lo del Paladín.</para>
    /// </summary>
    public static bool LoDelHuecoEsLaAmenaza(bool mapaInseguro, NpcInfo? delHueco, int pasos, int? pasosDelPeligro, double salud = 1.0) =>
        (mapaInseguro || salud < SeRetira) && LoEstaAtacando(delHueco, pasos) && (pasosDelPeligro is not { } otro || pasos < otro);

    /// <summary>
    /// ¿LO DEL HUECO CORTA EL VIAJE? Si ya le pega en un mapa inseguro, o con la vida en rojo (<see cref="LoDelHuecoEsLaAmenaza"/>),
    /// sí, y la vuelta siguiente del ciclo hace lo de siempre: se aleja y, si no se lo saca de encima en un mapa inseguro, se va del
    /// mapa (<see cref="SeVaDelMapaPor"/>). <paramref name="pasos"/> es null si no ve nada del hueco. Escapando o de muerto, el viaje sigue (lo decide el que llama).
    ///
    /// <para>La huida valía cazando y no viajando: el viaje seguía mientras la vida no bajara de <see cref="SeRetira"/>, tomando una
    /// poción por golpe. Medido en `early11` (01/10): Aldo, de nivel 6 y 61 de vida, cruzaba el 19 camino al 27; lo mordieron varios
    /// Lobos —del hueco para él— mientras caminaba, recién huyó con el 47 % y murió. DECIDIDO POR EL AUTOR (01/10).</para>
    /// </summary>
    public static bool LoDelHuecoCortaElViaje(bool mapaInseguro, NpcInfo? delHueco, int? pasos, double salud = 1.0) =>
        pasos is { } p && LoDelHuecoEsLaAmenaza(mapaInseguro, delHueco, p, null, salud);

    /// <summary><see cref="LoDelHuecoCortaElViaje"/> con lo que ve ahora.</summary>
    private bool LoDelHuecoLePega(SentidosDelBot sentidos)
    {
        int vida = sentidos.VidaMaxima, nivel = sentidos.Nivel;
        bool conPociones = SeAnimaComoConPociones(sentidos);
        bool curaVeneno = AntidotosDe(sentidos) > 0;
        var delHueco = sentidos.MasCercano(f => EsDelHuecoQueAsusta(f, vida, nivel, conPociones, curaVeneno));
        return LoDelHuecoCortaElViaje(_entorno.Datos.IsPkMap(sentidos.Mapa),
                                      delHueco is { } h ? _entorno.Datos.Npc(h.Quien.FichaNpc) : null, delHueco?.Pasos, sentidos.Salud);
    }

    /// <summary>
    /// CUÁNTAS DE LAS QUE NACEN EN ESE MAPA LO PUEDEN MATAR: lo peligroso (<see cref="EsPeligrosoParaElBot"/>) y lo del hueco
    /// (<see cref="EsDelHuecoPara"/>). Es con lo que se elige adónde salir huyendo de un mapa (<see cref="VecinosDelMenosPeligroso"/>):
    /// escapando de un Zombie no se sale a otro mapa de Zombies.
    /// </summary>
    public static int CuantasLoPuedenMatar(GameData datos, ServerIni? ini, byte bando, int mapa, int vida, int nivel, bool conPociones,
                                           bool curaVeneno) =>
        datos.MapSpawns.TryGetValue(mapa, out var nacen)
            ? nacen.Select(sp => datos.Npc((short)sp.NpcIndex))
                   .Count(n => EsPeligrosoParaElBot(n, vida, nivel, conPociones, curaVeneno, bando, datos, ini)
                               || EsDelHuecoPara(n, vida, nivel, conPociones, curaVeneno))
            : 0;

    /// <summary>
    /// GIRARSE A MIRAR AL QUE PASA. Si hay alguien cerca, el bot se da vuelta hacia esa persona y se queda un
    /// momento. Devuelve si lo hizo.
    ///
    /// <para>No cambia nada del juego y es de lo que más se nota: un mundo donde los personajes se ignoran
    /// entre sí no parece un mundo con gente. Es sólo un cambio de rumbo —el mismo paquete que manda el
    /// cliente cuando el jugador gira— y sale de vez en cuando, no siempre, porque nadie mira a todos.</para>
    /// </summary>
    private bool MirarALaGente(TransporteDeBot transporte, SentidosDelBot sentidos)
    {
        if (_rng.Next(100) >= ChanceDeMirar) return false;
        if (sentidos.PersonaMasCercana() is not { } quien || quien.Pasos > RadioDeMirar) return false;

        var (x, y) = sentidos.Posicion;
        int dx = quien.Quien.X - x, dy = quien.Quien.Y - y;
        if (dx == 0 && dy == 0) return false;
        return transporte.Mandar(Paquete(ClientPacketId.ChangeHeading,
            w => w.WriteByte(SentidosDelBot.RumboHacia(dx, dy))));
    }

    /// <summary>Cuánto lejos se va a buscar pelea, según cómo sea. El paseante ni mira.</summary>
    private int RadioDeCazaSuyo => _temperamento switch
    {
        Temperamento.Cazador => RadioDeCaza,
        Temperamento.Tranquilo => RadioDeCaza / 2,
        // EL PASEANTE TAMBIÉN CAZA. Acá había un 1: sólo peleaba con lo que tuviera PEGADO, o sea casi nunca.
        // Medido con la sonda: dos paseantes con `radio=1` sin presa en todas las vueltas. Y tiene que ser al
        // menos la tolerancia con la que se llega a un coto (`ToleranciaDelCoto`), o llegar no le sirve de
        // nada: se para a tres baldosas de la presa y no la alcanza.
        _ => RadioDeCaza / 3,
    };

    /// <summary>¿Se pelea o lo deja pasar? El cazador siempre; el tranquilo casi siempre; el paseante sólo si
    /// se lo lleva por delante. Es la diferencia entre un personaje que barre el mapa y uno que anda dando
    /// vueltas — y la que hace que seis bots no se muevan como seis copias.</summary>
    private bool LeDanGanas() => _temperamento switch
    {
        Temperamento.Cazador => true,
        Temperamento.Tranquilo => _rng.Next(100) < 70,
        _ => _rng.Next(100) < 15,
    };

    /// <summary>Lo que pide la montura común para subirse: 30 los Bajos y el Huargo, 25 los Altos (obj.dat <c>MinSkill</c>).</summary>
    public const int EquitacionParaMontar = 30;

    /// <summary>
    /// CUÁNTOS DE LOS PUNTOS QUE SOBRAN VAN A VIAJAR: primero a Navegación hasta <paramref name="navegacionParaCruzar"/> y después a
    /// Equitación hasta <see cref="EquitacionParaMontar"/>, contando lo que ya tiene y lo que ya va en el reparto. La skill propia
    /// no entra acá (ya tiene su parte), y con la regla del cruce apagada (0) no pone en Navegación.
    /// </summary>
    public static IEnumerable<(int Skill, int Dar)> PuntosParaViajar(int sobran, int propia, byte[] reparto,
                                                                    int navegacionParaCruzar, int navegacion, int equitacion)
    {
        foreach (var (skill, meta, tiene) in new[] { (GameLimits.SkillNavegacion, navegacionParaCruzar, navegacion),
                                                     (GameLimits.SkillEquitacion, EquitacionParaMontar, equitacion) })
        {
            if (skill == propia || sobran <= 0) continue;
            int dar = Math.Clamp(meta - tiene - reparto[skill], 0, sobran);
            if (dar == 0) continue;
            sobran -= dar;
            yield return (skill, dar);
        }
    }

    /// <summary>
    /// ¿LOS PUNTOS VAN PRIMERO A VIAJAR? Desde <see cref="NivelParaLaMontura"/> sí, también en el que castea o tiene oficio. Con la
    /// mitad para lo propio, ése juntaba Navegación 80 y Equitación 30 recién a nivel 36, y el que ya pasaba el 20 con los puntos
    /// gastados al azar, nunca antes del tope de 50 (medido sobre los 18 bots de campo, 16/11). Decisión del autor, 2026-11-16.
    /// </summary>
    public static bool ViajaPrimero(int nivel) => nivel >= NivelParaLaMontura;

    /// <summary>Reparte los puntos que dio el nivel. Devuelve si mandó algo.
    ///
    /// <para>Se reparten de a uno y en una skill al azar de las que el personaje puede subir. Pedir más de los
    /// que hay NO es un pedido a recortar: el servidor lo cuenta como intento de hackeo y cierra la conexión
    /// (<c>HandleModifySkills</c>), así que el bot lleva la cuenta él y descuenta lo que gastó.</para></summary>
    private bool RepartirPuntos(TransporteDeBot transporte, SentidosDelBot sentidos)
    {
        int libres = sentidos.PuntosLibres;
        if (libres <= 0) return false;

        // Un jugador no reparte de a uno cada vez que sube: junta y gasta. Y no los mete todos en la misma.
        var reparto = new byte[GameLimits.NumSkills + 1];
        int gastados = 0;
        // LO PROPIO PRIMERO. Repartir los diez puntos al azar entre veintisiete skills deja al Pescador con
        // menos de un tercio de chance de tocar Pesca alguna vez, y sin su skill el oficio rinde casi nada.
        // Un jugador que eligió una clase de oficio pone ahí sus primeros puntos.
        //
        // Y EL QUE ELIGIÓ UNA CLASE QUE CASTEA LOS PONE EN MAGIA, que es lo mismo por el otro lado y estaba
        // sin cubrir: un caster nace con un solo hechizo —el original le da `UserHechizos(1) = 2` en el alta,
        // TCP.bas:541— y ese hechizo pide **cinco puntos de Magia** (`MinSkill=5` del Proyectil Mágico). El
        // servidor lo gatea (`Skills[Magia] < spell.MinSkill` → LocaleMsg 221), así que con los puntos al azar
        // el bot no casteaba NUNCA y se quedaba pegando con el báculo, que no mata nada. Medido: el Mago, el
        // Bardo y la Clériga con el maná lleno y la experiencia congelada mientras los guerreros subían a
        // nivel 5. Se reconoce por tener maná, que es lo que el propio servidor le contó al entrar.
        //
        // Y EL QUE PELEA A GOLPES NO ENTRA ACÁ, que parece el caso simétrico y no lo es. Lo que las otras dos
        // ramas rompen es un CÍRCULO: sin la skill mínima el servidor no deja castear, y sin castear la skill no
        // sube nunca. Armas no tiene mínimo — con la skill en cero el acierto ya es
        // `clamp(50 + (0 − evasión) × 0,4; 10; 90)`, o sea 45% contra el Murciélago — así que el bot pega, acierta
        // y la entrena solo. Medido contra los .chr de una corrida: `RaiseChancePercent` es 100, cada acierto
        // suma un punto, y el uso lleva Armas al tope del nivel en seis golpes a nivel 1 y en cincuenta a nivel
        // 10 — menos de un minuto. Los puntos libres, en cambio, quedan POR DEBAJO de ese tope a partir del nivel
        // 5 (23 contra 25 a nivel 10): darle Armas en vez del azar cambia el acierto en UN punto porcentual a
        // nivel 1 y en nada después. Se probó y se sacó.
        byte suya = SkillPropia(sentidos);
        byte propia = suya != 0 ? suya
                    : sentidos.UsaMana ? (byte)GameLimits.SkillMagia
                    : (byte)0;
        // Y EL QUE CASTEA Y FABRICA —el Druida— pone primero en Magia lo que pide su hechizo de nacimiento: con los
        // puntos en la Alquimia desde el principio no casteaba, que es el mismo defecto de arriba por el otro lado.
        // Después, a la de fabricar; la Magia sigue subiendo sola con cada hechizo que tira.
        if (SuFabricacion is not null && sentidos.UsaMana
            && LeFaltaMagiaParaCastear(sentidos.Skill(GameLimits.SkillMagia), MagiaDelHechizoDeNacimiento))
            propia = (byte)GameLimits.SkillMagia;
        // HASTA 100 POR SKILL, como el cliente: un skill no pasa de 100, y el server cuenta como trampa el pedido de más
        // (PacketDispatcher.HandleModifySkills). Con más de 200 puntos libres, la mitad para la suya pasaba de 100.
        // LO QUE PIDE VIAJAR, ANTES QUE EL AZAR: Navegación hasta lo que piden los pasajes que cruzan el agua (`NavegacionParaCruzar`,
        // 80 por defecto) y después Equitación hasta lo que pide la montura común. Sin eso no llegaba nunca a Tiama, donde se venden
        // las monturas (pedido del autor, 2026-11-16). Sale de la parte al azar, que repartida entre las veintisiete casi no le
        // servía. Ver `PuntosParaViajar`.
        void ParaViajar()
        {
            foreach (var (skill, dar) in PuntosParaViajar(libres - gastados, propia, reparto,
                         _entorno.Ini.NavegacionParaCruzar, sentidos.Skill(GameLimits.SkillNavegacion), sentidos.Skill(GameLimits.SkillEquitacion)))
            {
                reparto[skill] += (byte)dar;
                gastados += dar;
            }
        }
        // Y DESDE EL NIVEL DE LA MONTURA, VIAJAR VA ANTES QUE LO PROPIO: ver `ViajaPrimero`.
        bool viajaPrimero = ViajaPrimero(sentidos.Nivel);
        if (viajaPrimero) ParaViajar();
        int quedan = libres - gastados;
        if (propia > 0 && quedan > 0)
        {
            byte suyos = (byte)Math.Min(100, Math.Min(quedan, Math.Max(1, quedan / 2)));
            reparto[propia] += suyos;
            gastados += suyos;
        }
        if (!viajaPrimero) ParaViajar();
        for (int i = gastados; i < libres; i++)
        {
            int skill = _rng.Next(1, GameLimits.NumSkills + 1);
            if (reparto[skill] >= 100) continue;
            reparto[skill]++;
            gastados++;
        }
        if (gastados == 0) return false;

        bool salio = transporte.Mandar(Paquete(ClientPacketId.ModifySkills, w =>
        {
            for (int i = 1; i <= GameLimits.NumSkills; i++) w.WriteByte(reparto[i]);
        }));
        if (salio)
        {
            sentidos.GastarPuntos(gastados);
            if (reparto[GameLimits.SkillNavegacion] > 0)
                transporte.Mandar(Paquete(ClientPacketId.RequestSkills, _ => { }));
            // LO QUE LE RECHAZARON SE VUELVE A PROBAR. Ver `VuelveAProbarLosHechizos`.
            if (propia > 0 && VuelveAProbarLosHechizos(propia)) _noLoPuedeLanzar.Clear();
        }
        return salio;
    }

    /// <summary>
    /// IR A UN MERCADER: vender lo que juntó y reponer pociones. Devuelve si se ocupó de esto.
    ///
    /// <para>Es la otra mitad del ciclo de cualquier jugador —matar, juntar, vender, reponer— y sin ella el
    /// botín se acumula sin sentido y las pociones se terminan sin reemplazo. Sólo se hace si hay un mercader
    /// A LA VISTA: el bot no sabe dónde queda la tienda, igual que alguien que recién empieza.</para>
    ///
    /// <para>Lo que está PUESTO no se vende nunca, y las pociones, la comida y la bebida tampoco: vender el
    /// arma que lleva encima, o el agua que va a necesitar, no lo hace nadie. Lo que queda es justamente lo
    /// que levantó del piso.</para>
    /// </summary>
    private async Task<bool> IrDeComprasAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                              CancellationToken ct)
    {
        int mapaAlSalir = sentidos.Mapa;
        // ENFRIAMIENTO. Sin esto el bot vuelve a la tienda en el instante siguiente: si el mercader NO le
        // compra lo que le ofrece —cada uno acepta un tipo de objeto y nada más— la mochila queda igual, la
        // condición se vuelve a cumplir, y el bot queda pegado al mostrador ofreciendo lo mismo para siempre.
        // Medido: ocho bots inmóviles en tres baldosas durante diez minutos, y dos muertos ahí parados porque
        // mientras negocian no miran la vida. Un jugador tampoco vuelve a entrar a la tienda a los cinco
        // segundos.
        // LO ESENCIAL NO ESPERA EL DESCANSO LARGO. Después de una compra el bot descansa de cinco a quince minutos, y si en ese
        // rato se le terminaban la comida o la bebida seguía esperando con el hambre o la sed en cero, sin regenerar. Medido en
        // `sano1`: un Gladiador compró dos pociones y pasó doce minutos sin volver, con 215 monedas encima y la comida y la
        // bebida en cero. El descanso corto de un viaje fallido sí se respeta: sin él reintentaría en cada vuelta.
        if (SaltaElDescanso(_descansoLargo, PlataDe(sentidos), sentidos.Suma(PuntosDeComida), sentidos.Suma(PuntosDeBebida)))
            _proximaCompra = 0;
        // Y RECIÉN CAÍDO CON LA RUNA DONDE LE VENDEN, COMPRA: ver `ComprarAlCaerConLaRuna`.
        if (_salto.Desde != 0 && sentidos.Mapa != _salto.Desde)
        {
            if (Environment.TickCount64 - _salto.Cuando < RecienCaidoMs
                && ComprarAlCaerConLaRuna(_descansoPorFracaso, LeVendenAca(sentidos.Mapa)))
                _proximaCompra = 0;
            _salto = default;
        }
        if (Environment.TickCount64 < _proximaCompra) return false;

        bool faltanPociones = FaltanPociones(sentidos.Suma(PocionPropia));
        // LA COMIDA Y LA BEBIDA SE REPONEN ANTES DE QUE SE ACABEN. El kit de novato trae cien de cada una y el bot
        // nunca compraba más: después de horas de juego se le terminaban, el hambre y la sed llegaban a cero, y
        // con cualquiera de las dos en cero el servidor deja de regenerar. Sin energía `CazarAsync` se aleja en
        // cuanto empieza, así que no juntaba oro para comer: un espiral cerrado. Medido: un Gladiador de nivel 7
        // con la mochila sin una manzana ni un agua, la energía en 20 de 130, y cada caza durando un segundo.
        // EL ANTÍDOTO ES UNA NECESIDAD PROPIA, y sin esto el bot no lo conseguía NUNCA. `Sirve` elige al
        // mercader por la necesidad, y el único que vende antídoto —el Alquimista— sólo tiene pociones y dos
        // herramientas: ni comida ni bebida. Así que sólo lo elegía yendo por pociones, y eso no pasa hasta
        // nivel 15 porque el kit de novato trae mil quinientas. Medido: treinta mostradores en treinta y cinco
        // minutos y ninguno vendía antídoto.
        bool faltaAntidoto = sentidos.Suma(AntidotoPropio) < AntidotosQueQuiere;
        bool faltaComida = sentidos.Suma(ComidaPropia) < ComidaMinima;
        bool faltaBebida = sentidos.Suma(BebidaPropia) < BebidaMinima;
        bool hayQueVender = sentidos.EnLaMochila(obj => EsBotin(sentidos, obj)) is not null;
        // Y SÓLO A VENDER SE SALE POR UN BOTÍN QUE VALE EL VIAJE, y por eso solo un mercader no sirve de destino (`Sirve`): ver
        // `ValeElViajeParaVender`. En el pueblo vende igual. Al rico `vaPorEquipo` le da siempre, y sin mejora en ninguna vitrina
        // `Sirve` lo mandaba al que le compra la leña: llegaba, no compraba nada y a los dos minutos volvía (ronda 40, 05/10).
        bool viajaPorGustos = _acompana is null;
        bool vaAVender = hayQueVender && (viajaPorGustos || PlataDe(sentidos) < MonedasDeApuro)
                         && (ValeElViajeParaVender(sentidos.LoQueVale(obj => EsBotin(sentidos, obj),
                                                                      (obj, n) => Comercio.PrecioDeVenta(_entorno.Datos.Obj(obj), n)),
                                                   PlataDe(sentidos))
                             || PescadorVaAVender(sentidos)
                             // Y CON LA MOCHILA LLENA, AUNQUE SEA RICO: ver `ConLaMochilaLlena`.
                             || ConLaMochilaLlena(sentidos.RanurasOcupadas().Count));
        short laQueFalta = HerramientaQueLeFalta(sentidos);
        bool faltaHerramienta = laQueFalta != 0;
        // EL ARMA PARA EL CAMINO: ver `LeFaltaElArmaDelCamino`.
        bool faltaArma = !TiraConArco(_clase) && LeFaltaElArmaDelCamino(sentidos.Nivel, LoMejorQueTiene(sentidos, EsArma));
        // Y LA ROPA DEL CAMINO: ver `LeFaltaLaRopaDelCamino`.
        bool faltaRopa = LeFaltaLaRopaDelCamino(sentidos.Nivel, TieneRopaPropia(sentidos));

        // EL PRECIO SALE DE LA DATA, no de un número a mano: hoy las tres herramientas valen 200, y el día que
        // la data cambie esto cambia solo.
        int cuestaLaHerramienta = laQueFalta > 0
            ? (_entorno.Datos.Obj(laQueFalta)?.Value ?? int.MaxValue) : int.MaxValue;

        // NO SE VIAJA A UNA TIENDA SI NO HAY NADA QUE HACER AHÍ, y ésta era la que le rompía la vida al bot de
        // oficio: que le faltara la herramienta alcanzaba para salir de compras, aunque tuviera CERO monedas.
        // Como no la puede pagar nunca, volvía con las manos vacías, esperaba el enfriamiento corto y salía
        // otra vez — la sesión entera yendo y viniendo del mostrador en vez de cazar.
        //
        // Medido a los quince minutos, ocho bots recién nacidos, experiencia acumulada:
        //   Gladiador 225, Guerrero 163  (no tienen oficio: nunca salen de compras)
        //   Pescador 60, Minero 30, Pescador 20  (los tres con oficio)
        // Cuatro a ocho veces menos, y la única diferencia de conducta era ésta. Sin oro no hay compra: primero
        // se junta cazando y vendiendo el botín, que es lo que hace cualquiera que empieza.
        // Y SÓLO SI HAY DÓNDE USARLA SIN JUGARSE LA VIDA: una herramienta que no se puede usar son doscientas monedas
        // tiradas, y se cae al morir. Medido: un Minero compró el piquete dos veces y los dos se le cayeron muriendo en el
        // camino a una mina; todas las minas del mundo están en mapas pk.
        // La de FABRICAR no pide lugar: se fabrica parado donde sea (el servidor no mira el mapa).
        bool vaPorLaHerramienta = !_pagaPrimeroProvisiones && viajaPorGustos && faltaHerramienta && PlataDe(sentidos) >= cuestaLaHerramienta
                                  && (laQueFalta != HerramientaDeSuOficio || HayDondeTrabajarSeguro(sentidos) || HayMinaConEscolta(sentidos)
                                      || ElMineroLoCompraDeNovato(_clase, sentidos.Nivel));
        // CON MENOS DE LO QUE CUESTA UN AGUA EN CAJA NO SE SALE A COMPRAR, sólo a vender: el viaje es para volver
        // con las manos vacías. Medido: un bot con una y dos monedas, tres viajes seguidos al mostrador de comidas
        // sin llevarse nada.
        bool enApuro = PlataDe(sentidos) < MonedasDeApuro;
        // Y POR LAS POCIONES, SÓLO SI LE ALCANZA PARA UNA, como el antídoto (ver `LeAlcanzaParaUna`).
        // Y NO VUELVE CON LA MISMA PLATA CON LA QUE NO LE ALCANZÓ: ver `VuelveAlMostrador`.
        // Y DESNUDO, PRIMERO LA ROPA: ver `PocionesParaLoEsencial`.
        bool vaPorPociones = !_pagaPrimeroProvisiones && faltanPociones && !enApuro && !LaRopaEsEsencial(sentidos.Nivel, TieneRopaPropia(sentidos))
                             && LeAlcanzaParaUna(PlataDe(sentidos), ReservaDeLasPociones(sentidos), CuestaLaPocion)
                             && VuelveAlMostrador(PlataDe(sentidos), _plataQueNoAlcanzo);
        // Y CON LO QUE SOBRA, EQUIPO MEJOR. Es el único gasto que no es de supervivencia, así que va con el
        // sobrante y sólo cuando hay bastante como para que el viaje valga la pena.
        // CON LA MOCHILA LLENA NO ENTRA NADA NUEVO, y el viaje es al pedo: ver `HacerLugarAsync`, que corre antes.
        bool hayLugar = sentidos.RanurasOcupadas().Count < GameLimits.MaxInventorySlots;
        bool vaPorEquipo = viajaPorGustos && !enApuro && hayLugar && PlataParaGustos(sentidos) >= OroParaMirarEquipo;
        // Y EL QUE CASTEA APRENDE HECHIZOS NUEVOS, que es su forma de mejorar: el arma no le sirve de mucho.
        bool vaPorHechizo = viajaPorGustos && PiezaDeLaMeta is null && !enApuro && hayLugar && sentidos.UsaMana
            && PlataParaGustos(sentidos) >= OroParaMirarHechizos;
        // No manda al bot lejos: replicando `DondeHay` contra los mapas, el Alquimista es el mercader
        // alcanzable MÁS CERCANO desde la cuna (un salto) y desde el mapa 1 y el 208 (dos).
        bool vaPorAntidoto = !_pagaPrimeroProvisiones && !enApuro && ValeSalirPorElAntidoto(faltaAntidoto, PlataDe(sentidos), CuestaElAntidoto)
                             && VuelveAlMostrador(PlataDe(sentidos), _plataQueNoAlcanzo);
        // Y EL ARCO DEL CAZADOR, que vende el Carpintero: ver `LeFaltaElArco`.
        double plataParaElArco = PlataParaElEquipo(sentidos);
        bool faltaElArco = LeFaltaElArco(sentidos);
        bool faltanFlechas = TiraConArco(_clase) && !faltaElArco && FlechasQueTiene(sentidos) < FlechasParaComprarEnLaTienda;
        bool vaPorElArco = !_pagaPrimeroProvisiones && !enApuro && hayLugar && (faltaElArco || faltanFlechas);
        bool VendeElArco(int ficha) => _entorno.Datos.Npc(ficha) is { StockItems: { Count: > 0 } suStock }
            && suStock.Any(s => faltaElArco ? ArcoQueLeSirve(sentidos, (short)s.ObjIndex, plataParaElArco) : FlechaPropia((short)s.ObjIndex) > 0);
        // Y LA VERDE Y LA AMARILLA DEL GUERRERO, que vende el mismo Alquimista: ver `LeFaltanLasDeAtributo`.
        bool vaPorAtributo = !_pagaPrimeroProvisiones && !enApuro && hayLugar && LeFaltanLasDeAtributo(sentidos)
                             && VuelveAlMostrador(PlataDe(sentidos), _plataQueNoAlcanzo);
        // Y NO VUELVE POR LA COMIDA NI LA BEBIDA CON LA MISMA PLATA CON LA QUE NO LE ALCANZÓ: ver `VuelveAlMostrador`. En la base del tester
        // de la 1.1.21 (07/12), Nadia, Bauti, Hernán y otros, con 5 a 11 monedas y el préstamo ya pedido, iban al de comidas cada
        // minuto y medio sin llevarse nada, y entre viaje y viaje no salían a cazar: con más plata, que la junta cazando, vuelve.
        bool vaPorComida = faltaComida && !enApuro && VuelveAlMostrador(PlataDe(sentidos), _plataQueNoAlcanzo);
        bool vaPorBebida = faltaBebida && !enApuro && VuelveAlMostrador(PlataDe(sentidos), _plataQueNoAlcanzo);
        // Y EL ARMA, SI HAY QUIEN LE VENDA UNA QUE SIRVA: ver `PrimeroElArma`. Alcanza con el MAPA, como con el pergamino
        // (ver `HayDondeComprarElPergamino`): los herreros están adentro de edificios.
        double sobraParaElArma = PlataParaElArma(sentidos);
        bool VendeElArma(int ficha) =>
            _entorno.Datos.Npc(ficha) is { StockItems: { Count: > 0 } suStock }
            && suStock.Any(s => ArmaQueLeSirve(sentidos, (short)s.ObjIndex, sobraParaElArma));
        bool vaPorElArma = (viajaPorGustos || ArmaEnLaMano(sentidos) == 0) && faltaArma && !enApuro;
        bool hayArmaAlAlcance = vaPorElArma && hayLugar && ArmaAlAlcance(sentidos, VendeElArma, MapaAtiende);
        // LA ROPA, CON LA PLATA DE LAS POCIONES SI HACE FALTA: ver `PlataParaLaRopa`.
        double sobraParaLaRopa = PlataParaLaRopa(sentidos);
        bool VendeRopa(int ficha) =>
            _entorno.Datos.Npc(ficha) is { StockItems: { Count: > 0 } suStock }
            && suStock.Any(s => RopaQueLeSirve(sentidos, (short)s.ObjIndex, sobraParaLaRopa));
        bool hayRopaAlAlcance = (viajaPorGustos || !TieneRopaPropia(sentidos))
            && faltaRopa && !enApuro && hayLugar && RopaAlAlcance(sentidos, VendeRopa, MapaAtiende);
        // Y DESNUDO, LA ROPA ES LO ESENCIAL: ver `LaRopaEsEsencial`.
        // Y SÓLO SI LE ALCANZA PARA LA MÁS BARATA: ver `LaRopaMasBarata`.
        bool necesitaVestirse = hayLugar && LaRopaEsEsencial(sentidos.Nivel, !faltaRopa);
        bool desnudo = necesitaVestirse && !enApuro && LoPuedePagar(LaRopaMasBarata(sentidos), sobraParaLaRopa);
        // SI NO LE ALCANZA PARA VESTIRSE, A MIRAR LA BÓVEDA: unas monedas encima no cubren la ropa esencial.
        // Una invitación cambia qué encargos tienen prioridad. La vuelta siguiente elige un destino con las nuevas prioridades.
        bool CortaParaAcompanar() => viajaPorGustos && _acompana is not null;
        if ((viajaPorGustos || faltaComida || faltaBebida || faltanPociones || !TieneRopaPropia(sentidos))
            && MiraLaBoveda(sentidos.Nivel, sentidos.Oro, sentidos.Banco, TieneBanquero(sentidos.Mapa), necesitaVestirse && !desnudo))
        {
            if (await AbrirElBancoOAnotarloAsync(transporte, sentidos, cerrada, ct, CortaParaAcompanar))
            {
                // El saldo recién leído puede hacer pagable la ropa que se descartó antes de ir al banco.
                if (necesitaVestirse && sentidos.Banco > 0) _ropaAlAlcanceHasta = 0;
                return true;
            }
            if (CortaParaAcompanar()) return true;
        }
        if (!vaAVender && !vaPorLaHerramienta && !vaPorPociones && !vaPorComida && !vaPorBebida && !vaPorEquipo
            && !vaPorHechizo && !vaPorAntidoto && !vaPorAtributo && !vaPorElArco && !hayArmaAlAlcance && !hayRopaAlAlcance && !desnudo) return false;
        // POR QUÉ SALE, en el log: para medir qué viajes pesan.
        Console.WriteLine($"[bot {Nombre}] sale de compras desde m{sentidos.Mapa} por" + (vaAVender ? " vender" : "") + (vaPorPociones ? " pociones" : "")
            + (vaPorComida ? " comida" : "") + (vaPorBebida ? " bebida" : "") + (vaPorEquipo ? " equipo" : "") + (vaPorHechizo ? " hechizo" : "")
            + (vaPorAntidoto ? " antidoto" : "") + (vaPorAtributo ? " atributo" : "") + (vaPorElArco ? " arco" : "") + (hayArmaAlAlcance ? " arma" : "")
            + (hayRopaAlAlcance ? " ropa" : "") + (desnudo ? " desnudo" : "") + (vaPorLaHerramienta ? " herramienta" : ""));

        // LO QUE ESTÁ EN CERO, PRIMERO. La comida se miraba antes que la bebida, así que con la sed en cero y el
        // hambre aguantando el bot igual iba al de comidas y gastaba ahí lo que era para el agua. Medido: cinco
        // viajes seguidos al de comidas y ninguno al tabernero, con la sed en cero y el hambre en 75. Sin tomar
        // no se recupera la energía; el hambre puede esperar.
        bool primeroLaBebida = vaPorBebida && sentidos.ConSed && !sentidos.ConHambre;
        // Y CON LAS DOS EN CERO, PRIMERO LA COMIDA: sin prioridad servía cualquier mercader, y en la base del tester de la 1.1.21 (07/12)
        // Hernán, con 115 monedas y el hambre y la sed en cero, iba al Herrero de Rinkel por el arma y volvía sin nada, cada vez.
        bool primeroLaComida = vaPorComida && sentidos.ConHambre && !primeroLaBebida;
        // Y SIN POCIONES PROPIAS PARA PELEAR, LAS POCIONES ANTES QUE TODO: ver `PrimeroLasPociones`.
        bool primeroLasPociones = PrimeroLasPociones(vaPorPociones, sentidos.Suma(PocionPropia));

        // QUÉ MERCADER SIRVE. Si va por la herramienta, uno que la venda; si no, uno que le compre lo que trae.
        // Con el filtro de la herramienta siempre puesto, el bot con oficio quedaba atado para siempre a los
        // cuatro que las venden — y como cuesta 200 y él tiene 0, tampoco podía vender botín ni comprar
        // pociones en ningún otro lado: el lazo se cerraba sobre sí mismo.
        // COMER ANTES QUE COMPRAR LA HERRAMIENTA. Con la herramienta en la lista, `Sirve` sólo aceptaba a quien
        // la vende — y si ese viaje fallaba, el bot nunca iba por comida aunque la tuviera al lado. Medido: un
        // Minero con 275 monedas y la comida a nueve pasos, veinte minutos sin comprar nada, mientras el
        // vendedor de piquetes quedaba detrás de una puerta sin camino. La herramienta se busca con la panza llena.
        short quiero = vaPorLaHerramienta && !vaPorComida && !vaPorBebida ? laQueFalta : (short)0;
        bool soloLaRopa = PrimeroLaRopa(hayRopaAlAlcance, vaPorComida, vaPorBebida, vaPorLaHerramienta);
        bool soloElArma = PrimeroElArma(vaPorElArma, hayArmaAlAlcance, vaPorComida, vaPorBebida, vaPorLaHerramienta,
                                        vaPorLaRopa: hayRopaAlAlcance);
        // Y SI VA A VENDER, QUE SEA A ALGUIEN QUE LE COMPRE. Cada mercader acepta UN tipo de objeto y rechaza
        // el resto en silencio (`TipoItems`, VB6 Comercio.bas:123), así que caer en el gremio equivocado es un
        // viaje entero para volver con lo mismo: el pollo se lo compra el de comidas, no el herrero. Eso lo
        // sabe cualquiera que jugó una tarde, y sale de la data.
        // SI NO LE FALTA NADA ESENCIAL, EL VIAJE ES AL QUE VENDE LO QUE BUSCA. `Sirve` acepta al mercader más
        // cercano que atienda CUALQUIERA de las necesidades, y el de comida siempre está más cerca —en la cuna hay
        // uno y herrero no hay ninguno—, así que al herrero no se llegaba nunca. Medido en `acelerada1`: una
        // Pescadora de nivel 11 con 4755 monedas seguía con el Martillo de Piedra del kit (golpe 5) mientras el
        // Herrero General de su mapa vendía una Espada Larga (golpe 8) a 350. Por una pieza de menos de 1000 como esa ya no se sale
        // de viaje: ver `CuestaComoParaElViaje`.
        bool soloGustos = SoloLeFaltanGustos(faltaComida, faltaBebida, faltanPociones, faltaHerramienta, faltaRopa: hayRopaAlAlcance);
        // Y EL MAPA TIENE QUE ATENDER: que su mercader le venda a la facción del bot, con la MISMA regla que el server
        // (`ElMercaderLeVende`: la del Server.ini, que por defecto es la del original — un ciudadano sólo compra donde el
        // `battleMode` es 2 o 3). Y sin guardias que vayan por él: la ciudad del otro bando atiende, pero ahí lo matan.
        bool MapaAtiende(int mapa) => ElMercaderLeVende(_entorno.Ini, _entorno.Datos.MapBattleMode(mapa), _miBando) && !HayGuardiaQueLoAtaca(mapa);
        // Y SI LA COMPRA NECESITA LO DE LA BÓVEDA, SÓLO DONDE HAY BANQUERO: ver `NecesitaElBanco`.
        bool conLaDelBanco = NecesitaElBanco(LoQueSePuedeRetirar(sentidos), sentidos.Oro, Bolsillo(sentidos), soloGustos);
        if (vaPorEquipo && PiezaDeLaMeta is { } pieza && _entorno.Datos.Obj(pieza) is { } o
            && LoQueSePuedeRetirar(sentidos) is > 0 and var guardado)
            conLaDelBanco |= o.Value <= PlataParaElEquipo(sentidos) && o.Value > PlataParaElEquipo(sentidos) - guardado;
        bool porLaPlata = conLaDelBanco;
        // Y SI VA POR POCIONES Y TIENE GUARDADAS, TAMBIÉN DONDE HAY BANQUERO, y las saca antes del mostrador: ver
        // `SacarLasPocionesDeLaBovedaAsync`. Mirándolas sólo al pasar por un banco, en la ronda 217 (29/11) los diez bots con 5000 rojas
        // guardadas las sacaron 8 veces y fueron igual 14 veces al Alquimista, lo mismo que sin sacarlas: la poción se termina cazando.
        bool pocionesGuardadas = vaPorPociones && PocionesQueSaca(sentidos).Count > 0;
        conLaDelBanco |= pocionesGuardadas;
        bool MapaDondeCompra(int mapa) => MapaAtiende(mapa) && (!conLaDelBanco || TieneBanquero(mapa));
        // EL VIAJE QUE NO CONSIGUIÓ NADA: ver `DescansoTrasElFracaso`. Y EL LOG DICE POR QUÉ, para ver dónde se traba.
        void Fracaso(string porque)
        {
            Console.WriteLine($"[bot {Nombre}] no llegó a comprar desde m{sentidos.Mapa}: {porque}");
            PostergarCompra(exito: DescansoTrasElFracaso(soloGustos, vaPorAntidoto || vaPorAtributo, vaPorElArma: hayArmaAlAlcance)
                                                 == DescansoDeCompras.Largo, porFracaso: true);
        }
        // Una sola vez: `Sirve` corre por cada mercader del mapa y esto recorre la mochila entera.
        double sobraParaEquipo = PlataParaGustos(sentidos);

        // EL QUE CASTEA VA PRIMERO POR EL PERGAMINO. `Sirve` aceptaba al mercader que atendiera CUALQUIERA de los dos
        // gustos, y gana siempre el más cercano —el herrero—, así que a los siete que venden pergaminos no se llegaba
        // nunca: ningún caster de ninguna corrida pasó del hechizo con el que nace. Para un mago el hechizo ES su arma.
        // Medido en `seguir4`: Fabia, maga con quince mil monedas y `hechizo=True`, viajando al Herrero Rinkel.
        bool VendePergamino(int ficha) =>
            _entorno.Datos.Npc(ficha) is { StockItems: { Count: > 0 } suStock }
            && suStock.Any(s => ValeElViajePorElPergamino(sentidos, (short)s.ObjIndex, sobraParaEquipo));
        bool hayUnoAlAlcance = vaPorHechizo && soloGustos && HayDondeComprarElPergamino(
            _entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, VendePergamino, MapaAtiende,
                                    Pisable(sentidos)) is not null,
            _entorno.Mapas.PuebloMasCercano(sentidos.Mapa, sentidos.Posicion, MapaAtiende, VendePergamino,
                                            Pisable(sentidos)) is not null);
        bool soloElPergamino = PrimeroElPergamino(vaPorHechizo, soloGustos, hayUnoAlAlcance);

        // Y VENDER NO ALCANZA PARA ELEGIRLO SI LE FALTA LO ESENCIAL: ver `VenderAlcanzaParaElegirlo`. Una sola
        // vez, igual que `sobraParaEquipo`: `Sirve` corre por cada mercader del mapa.
        bool venderAlcanza = VenderAlcanzaParaElegirlo(faltaComida || faltaBebida, PlataDe(sentidos),
                                                       ReservaPara(sentidos, comida: true, bebida: true));

        bool soloLosHechizos = false;
        bool Sirve(int ficha)
        {
            if (_entorno.Datos.Npc(ficha) is not { StockItems: { Count: > 0 } stock } mercader) return false;
            // CRUZANDO POR LOS HECHIZOS, SÓLO EL QUE LOS VENDE, O EL QUE VENDE LAS DE ATRIBUTO SI VA POR ELLAS: ver `CruzaPorLosHechizos`.
            if (soloLosHechizos) return stock.Any(s => ValeElViajePorElPergamino(sentidos, (short)s.ObjIndex, sobraParaEquipo))
                                        || (vaPorAtributo && stock.Any(s => EsDeAtributo((short)s.ObjIndex)));
            // DESNUDO, AL QUE VENDE ROPA ANTES QUE A NADIE: ver `ElDesnudoVaPorLaRopa`.
            if (ElDesnudoVaPorLaRopa(desnudo, hayRopaAlAlcance)) return VendeRopa(ficha);
            if (primeroLasPociones) return stock.Any(s => EsPocionDeVida((short)s.ObjIndex));
            if (quiero != 0) return stock.Any(s => s.ObjIndex == quiero);
            if (soloLaRopa) return VendeRopa(ficha);
            if (soloElArma) return VendeElArma(ficha);
            if (soloElPergamino) return VendePergamino(ficha);
            // EL ANTÍDOTO TAMBIÉN ELIGE EL DESTINO: con el antídoto como única falta el viaje es "sólo gustos", y acá no se lo
            // aceptaba, así que nunca se compraba y cada fracaso tomaba el descanso corto del antídoto (`DescansoTrasElFracaso`).
            // LAS DE ATRIBUTO DEL GUERRERO, PRIMERO: ver `LeFaltanLasDeAtributo`. Con plata, `vaPorEquipo` le da siempre, y el
            // mostrador de equipo más cercano no las vende.
            // Y EL ARCO DEL CAZADOR, A LA PAR: medido en la ronda 140 (23/11), Gonzo con las de atributo por comprar y sin Alquimista al
            // que llegar desde el 191 fracasó 28 veces seguidas, y el Carpintero que le vendía el arco no servía nunca.
            if (soloGustos && (vaPorAtributo || vaPorElArco))
                return (vaPorAtributo && stock.Any(s => EsDeAtributo((short)s.ObjIndex))) || (vaPorElArco && VendeElArco(ficha));
            if (soloGustos)
                return (vaPorAntidoto && stock.Any(s => EsPocionQueCuraElVeneno((short)s.ObjIndex)))
                    || (vaPorAtributo && stock.Any(s => EsDeAtributo((short)s.ObjIndex)))
                    || (vaPorEquipo && stock.Any(s => ValeElViajePorEso(sentidos, (short)s.ObjIndex, sobraParaEquipo)))
                    || (vaPorHechizo && stock.Any(s => ValeElViajePorElPergamino(sentidos, (short)s.ObjIndex, sobraParaEquipo)))
                    || (vaAVender && sentidos.EnLaMochila(obj => LeVendeA(sentidos, mercader.TipoItems, obj)) is not null);
            if (primeroLaBebida) return stock.Any(s => EsBebida((short)s.ObjIndex));
            if (primeroLaComida) return stock.Any(s => EsComida((short)s.ObjIndex));
            // CADA NECESIDAD, A QUIEN LA ATIENDE. Antes, sin nada que vender, servía cualquier mercader, y así se
            // podía viajar a buscar pociones hasta el herrero. Ahora el que va por comida busca a quien la vende,
            // y lo mismo la bebida y las pociones. Lo que hace falta para vivir, primero.
            if (vaPorComida && stock.Any(s => EsComida((short)s.ObjIndex))) return true;
            if (vaPorBebida && stock.Any(s => EsBebida((short)s.ObjIndex))) return true;
            if (vaPorPociones && stock.Any(s => EsPocionDeVida((short)s.ObjIndex))) return true;
            if (vaPorAntidoto && stock.Any(s => EsPocionQueCuraElVeneno((short)s.ObjIndex))) return true;
            if (vaPorAtributo && stock.Any(s => EsDeAtributo((short)s.ObjIndex))) return true;
            if (vaPorElArco && VendeElArco(ficha)) return true;
            if ((hayRopaAlAlcance || desnudo) && VendeRopa(ficha)) return true;
            if (hayArmaAlAlcance && VendeElArma(ficha)) return true;
            if (vaPorEquipo && stock.Any(s => ValeElViajePorEso(sentidos, (short)s.ObjIndex, sobraParaEquipo))) return true;
            if (vaPorHechizo && stock.Any(s => ValeElViajePorElPergamino(sentidos, (short)s.ObjIndex, sobraParaEquipo))) return true;
            return venderAlcanza
                   && vaAVender && sentidos.EnLaMochila(obj => LeVendeA(sentidos, mercader.TipoItems, obj)) is not null;
        }

        // Y PARA EL VIAJE LARGO, SÓLO LO ESENCIAL: ver `LoEsencialQueBusca`.
        var esencial = LoEsencialQueBusca(primeroLasPociones, primeroLaBebida, primeroLaComida, vaPorComida, vaPorBebida)
                       | (desnudo ? Esencial.Ropa : Esencial.Nada);
        bool LeFaltaLoEsencial() => (vaPorPociones && LeFaltanPocionesParaPelear(sentidos.Suma(PocionPropia))) || vaPorComida
                                    || vaPorBebida || desnudo;
        bool LoEsencial(int ficha) =>
            _entorno.Datos.Npc(ficha) is { StockItems: { Count: > 0 } stock }
            && ((esencial.HasFlag(Esencial.Comida) && stock.Any(s => EsComida((short)s.ObjIndex)))
                || (esencial.HasFlag(Esencial.Bebida) && stock.Any(s => EsBebida((short)s.ObjIndex)))
                || (esencial.HasFlag(Esencial.Pociones) && stock.Any(s => EsPocionDeVida((short)s.ObjIndex)))
                || (esencial.HasFlag(Esencial.Ropa) && VendeRopa(ficha)));

        // Y EL MAPA TIENE QUE ATENDER. Un mercader no le vende a un ciudadano donde el `battleMode` del mapa no
        // es 2 ni 3 (VB6 Protocol.bas:5205, portado igual), y TODOS los personajes nacen ciudadanos. Sin este
        // filtro el viaje terminaba siempre en el mapa vecino —que tiene los tres vendedores de herramientas y
        // battleMode 1— donde nadie lo atendía. De los 863 mapas del mundo, 55 tienen battleMode 2 o 3 y 23 de
        // ésos tienen mercader: destinos sobran.
        var tienda = MapaDondeCompra(sentidos.Mapa) ? sentidos.MasCercano(ficha => Sirve(ficha)) : null;
        // Y PASADO EL NOVATO, CON UNA RUNA QUE LO DEJA DONDE LE VENDEN, A COMPRAR NO SE CRUZA POR DONDE LO MATAN: si no hay tienda
        // por un camino sin peligro, lo esencial se va a buscar con la runa (ver `VolverACasaAsync`). Medido en `paso16b` (29/09):
        // tres bots de nivel 20 y 21 muertos por Arañas Gigantes en el Desierto de Rinkel (el 15 y el 16), yendo de compras a
        // Rinkel desde el 13, que queda a cinco mapas por el desierto; una de ellas llevaba 94 pociones.
        var pisableParaComprar = Pisable(sentidos);
        if (sentidos.Nivel > GameLimits.NewbieMaxLevel && !_runaNoSirveParaComprar
            && TieneRunaQueSirve(sentidos))
        {
            var pisable = pisableParaComprar;
            var sinPeligro = PasaSinPeligro(sentidos, NingunMapa);
            pisableParaComprar = m => pisable(m) && sinPeligro(m);
        }
        // Y NI POR UN MAPA DEL QUE RECIÉN HUYÓ: el viaje no lo cruza (`NoVuelveACruzar`), así que buscar el pueblo por ahí es elegir
        // un viaje que se corta en el primer tramo. Medido (investigación del 06/10, `early122` a `early138`): los casters de los
        // bolsones 382/394/66 y 275, que salen sólo por el 65 o el 195 y huyen de sus Lobos, salían a Rinkel cada minuto y medio y
        // el viaje daba "desde acá no se llega" en el acto: 89 de 89 dentro de los cinco minutos de una huida.
        pisableParaComprar = SinHuidas(pisableParaComprar, sentidos.Mapa);
        // Y POR LOS HECHIZOS, SI NO HAY POR DÓNDE SIN PELIGRO, COMO CUANDO CAZA: ver `CruzaPorLosHechizos`.
        // Y POR LAS DE ATRIBUTO, que también son para pelear. En las rondas 228, 230 y 232 Rufo y Kael, desde el 18, iban por hechizo y por
        // atributo, cruzaban, y `Sirve` sólo aceptaba al que vendía hechizos: diez veces "sin mercader al que se llegue" con el Alquimista
        // en el 20. Eso lo arregla `Sirve`; el viaje que va sólo por las de atributo también cruza, sin medir todavía.
        bool cruzaPorLosHechizos = CruzaPorLosHechizos(vaPorHechizo || vaPorAtributo, LeFaltaLoEsencial(), PocionesDeVida(sentidos));
        // NO HAY NINGUNO A LA VISTA: se viaja. Se intenta DOS veces porque el primer destino se elige sin
        // conocer el mapa de llegada —desde otro mapa no se puede saber por dónde se va a entrar— y muchos
        // mercaderes están adentro de un edificio al que no se llega caminando: medido, en el mapa donde nacen
        // los bots NINGUNO de los dos es alcanzable, y en el de al lado lo son tres de once. Ya en el mapa, la
        // segunda búsqueda sí exige camino y elige uno al que se llega.
        bool abrioUnaPuerta = false, llegoAlPueblo = false;
        for (int intento = 0; intento < 3 && (tienda is null || tienda.Value.Pasos > RadioDeCompras); intento++)
        {
            if (CortaParaAcompanar()) return true;
            if (_entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, Sirve, MapaDondeCompra, pisableParaComprar) is not { } lugar)
            {
                // Y SI PIDIENDO EL BANQUERO NO HAY NINGUNO, CON LO QUE TIENE ENCIMA: ver `NecesitaElBanco`. En Rinkel la comida y la bebida
                // se venden en el Puerto (99), que no tiene banquero, y el pueblo, que sí tiene, no las vende. Medido en las rondas 213 y
                // 215 (29/11): Elmo y Kael, con 3.172 encima y 24.158 en el banco, iban y venían entre el 99 y el 100 sin comer los 30
                // minutos, con la energía en cero, al lado del Tabernero.
                // Los dos reintentos NO GASTAN EL INTENTO: los caminos caros (la puerta, el viaje al pueblo) se prueban sólo en el
                // primero (`TocaProbarLosCaminosCaros`). Gastándolo, en la ronda 225 (29/11) Bruma cruzó 45 veces y no llegó nunca, y
                // los que antes aprendían (Rufo, Kael y Nadia) dejaron de aprender.
                if (conLaDelBanco)
                {
                    conLaDelBanco = false;
                    intento--;
                    continue;
                }
                if (cruzaPorLosHechizos && !soloLosHechizos)
                {
                    soloLosHechizos = true;
                    pisableParaComprar = SinHuidas(Pisable(sentidos), sentidos.Mapa);
                    Console.WriteLine($"[bot {Nombre}] cruza por {(vaPorHechizo ? "los hechizos" : "las de atributo")} desde m{sentidos.Mapa}");
                    intento--;
                    continue;
                }
                // SIN TIENDA A LA QUE SE LLEGUE CAMINANDO, LA RUNA. Hay mapas a los que se entra y de los que no se
                // sale a pie: medido, desde el mapa 62 no hay a pie ningún vendedor de piquetes ni de hachas, y la
                // única salida hacia la cuna está en un cuarto cerrado. Después de un par de intentos, a casa, igual
                // que con el coto; el contador es otro porque cazar bien no arregla no poder comprar.
                // Sólo si hay algo que COMPRAR: nadie vuelve a casa con la runa para ir a vender.
                // ANTES DE DARSE POR VENCIDO, LA PUERTA. Un mercader al que no se llega caminando casi siempre está
                // adentro de un edificio, y el bot no abría una sola puerta en todo el juego: seis de los ocho
                // vendedores de pergaminos del mapa 20 están detrás de sus once puertas cerradas, todas sin llave.
                // Es lo que hace cualquiera que no encuentra un negocio abierto: probar la puerta de al lado.
                // Y SÓLO DONDE ATIENDEN: ver `ValeBuscarLaPuertaAca`. Buscar la puerta en un mapa donde nadie le
                // vende es abrir el ropero más cercano, y era lo que pasaba en las ocho vueltas medidas.
                bool hayQuienLeVendaAca = _entorno.Datos.MapSpawns.TryGetValue(sentidos.Mapa, out var paraLaPuerta)
                                          && paraLaPuerta.Any(q => Sirve(q.NpcIndex));
                if (TocaProbarLosCaminosCaros(intento, abrioUnaPuerta, llegoAlPueblo)
                    && ValeBuscarLaPuertaAca(MapaDondeCompra(sentidos.Mapa), hayQuienLeVendaAca)
                    && await AbrirUnaPuertaAsync(transporte, sentidos, Sirve, cerrada, ct, CortaParaAcompanar))
                { abrioUnaPuerta = true; continue; }
                if (CortaParaAcompanar()) return true;

                // Y SI YA ESTÁ EN EL MAPA DEL MERCADER, SE CAMINA HACIA ÉL AUNQUE NO SE LLEGUE: el servidor sólo
                // manda los objetos del suelo que entran en la vista, así que la puerta del edificio recién aparece
                // de cerca. Ver `ValeAcercarseAunqueNoLlegue`.
                if (TocaProbarLosCaminosCaros(intento, abrioUnaPuerta, llegoAlPueblo)
                    && _entorno.Datos.MapSpawns.TryGetValue(sentidos.Mapa, out var losDeAca)
                    && losDeAca.FirstOrDefault(q => Sirve(q.NpcIndex)) is { NpcIndex: > 0 } elMercader
                    && ValeAcercarseAunqueNoLlegue(MapaDondeCompra(sentidos.Mapa), false)
                    && await IrHastaAsync(transporte, sentidos, sentidos.Mapa, (byte)elMercader.X, (byte)elMercader.Y,
                                          cerrada, ct, ParaQueLaPuertaEntreEnVista, cortaAntesDePaso: CortaParaAcompanar)
                    && await AbrirUnaPuertaAsync(transporte, sentidos, Sirve, cerrada, ct, CortaParaAcompanar)) continue;
                if (CortaParaAcompanar()) return true;

                // Y SI LA PUERTA NO ESTÁ ACÁ, SE VIAJA AL PUEBLO IGUAL. Buscar la puerta donde el bot está parado
                // sólo sirve si ya llegó: en el bosque no hay ninguna. Con el mercader adentro de un edificio,
                // `DondeHay` nunca devuelve nada y el viaje no salía — pero el MAPA sí se encuentra. Ver
                // `ValeViajarAlPueblo`.
                // Y SI A CINCO MAPAS NO HAY NINGUNO, MÁS LEJOS: ver `PuebloConMercader`.
                var conMercader = PuebloConMercader(_entorno.Mapas, sentidos.Mapa, sentidos.Posicion, MapaDondeCompra, Sirve,
                    pisableParaComprar, SinHuidas(PasaSinPeligro(sentidos, NingunMapa), sentidos.Mapa));
                if (TocaProbarLosCaminosCaros(intento, abrioUnaPuerta, llegoAlPueblo) && conMercader is { } pueblo
                    && ValeViajarAlPueblo(false, pueblo.Mapa != sentidos.Mapa)
                    && await IrHastaAsync(transporte, sentidos, pueblo.Mapa, pueblo.X, pueblo.Y, cerrada, ct, ToleranciaDelCoto,
                                          topeDeMapas: Math.Max(Navegante.TopeDeMapas, pueblo.Saltos), cortaAntesDePaso: CortaParaAcompanar,
                                          porCualquierCamino: soloLosHechizos))
                { llegoAlPueblo = true; continue; }
                if (CortaParaAcompanar()) return true;
                bool vaAComprar = HayAlgoQueComprar(vaPorLaHerramienta, vaPorComida, vaPorBebida, vaPorPociones,
                                                    vaPorAntidoto || vaPorAtributo || vaPorElArco,
                                                    vaPorEquipo || hayArmaAlAlcance || desnudo, vaPorHechizo);
                // Y POR LO ESENCIAL, DESDE UN MAPA INSEGURO TAMBIÉN: ver `VolverACasaAsync`. Si donde la deja la runa tampoco hay
                // tienda, no se la vuelve a usar para esto hasta cambiar de hogar. Las pociones son esenciales cuando no le quedan
                // para pelear, no cuando le faltan para las que quiere: el viaje con la runa es largo, y por unas pocas no vale.
                bool leFaltaLoEsencial = LeFaltaLoEsencial();
                // Y EL PIQUETE DEL MINERO NOVATO Y EL ARCO DEL CAZADOR, COMO LO ESENCIAL: ver `ElMineroVuelveACasaPorElPiquete` y
                // `ElCazadorVuelveACasaPorElArco`.
                bool porElPiquete = ElMineroVuelveACasaPorElPiquete(_clase, sentidos.Nivel, quiero, HerramientaDeSuOficio)
                                    || ElCazadorVuelveACasaPorElArco(TiraConArco(_clase), faltaElArco, vaPorElArco);
                if (leFaltaLoEsencial && sentidos.Mapa == _runaDejoEn) _runaNoSirveParaComprar = true;
                if (intento == 0 && vaAComprar
                    && ++_tiendasSinCamino >= FracasosAntesDeLaRuna(leFaltaLoEsencial || porElPiquete, hayPueblo: conMercader is not null))
                {
                    _tiendasSinCamino = 0;
                    if (leFaltaLoEsencial || porElPiquete
                            ? await VolverACasaAsync(transporte, sentidos, leFaltaLoEsencial ? LoEsencial : Sirve, cerrada, ct)
                                          : _acompana is null && !_entorno.Datos.IsPkMap(sentidos.Mapa)
                                            && UsarLaRuna(transporte, sentidos))
                    {
                        // Y SI LA RUNA LO DEJÓ DONDE LE VENDEN, COMPRA AHÍ MISMO, como el rescate. Con el descanso de la compra
                        // (`Fracaso`) salía a cazar recién llegado y el descanso vencía a mitad del viaje, ya afuera. Medido en
                        // `tardeN7` y `tardeN9` (03/10): Milo volvía con la runa a Illiandor con 3 pociones y el hambre en cero, y
                        // se iba al 275 sin comprarle a nadie, cinco a siete veces por corrida.
                        if ((leFaltaLoEsencial || porElPiquete) && LeVendenAca(sentidos.Mapa)) { llegoAlPueblo = true; continue; }
                        Fracaso("la runa no lo dejó donde le venden"); return true;
                    }
                }
                // Y SI LE FALTA LO ESENCIAL, NO HAY PUEBLO POR DONDE NO HAY PELIGRO Y LA RUNA NO LO LLEVA A DONDE LE VENDEN, ESTÁ
                // VARADO: ver `RescatarseAsync`.
                if (leFaltaLoEsencial && conMercader is null && intento == 0
                    && (_runaNoSirveParaComprar || !TieneRunaQueSirve(sentidos))
                    && await RescatarseAsync(transporte, sentidos, LoEsencial, cerrada, ct))
                { llegoAlPueblo = true; continue; }
                // Y DESNUDO, QUEDA ANOTADO: ver `SinSalidaEnSuTierra`.
                if (desnudo) _desnudoSinMercaderEn = (sentidos.Mapa, Environment.TickCount64);
                Fracaso("sin mercader al que se llegue"); return intento > 0;
            }
            // CRUZANDO POR LOS HECHIZOS, EL VIAJE TAMBIÉN: sin esto, en la ronda 227 Bruma encontró al Hechicero de Illiandor y 10 veces
            // "no llegó al mapa 194".
            if (!await IrAbriendoAsync(transporte, sentidos, lugar.Mapa, lugar.X, lugar.Y, cerrada, ct, RadioDelMostrador,
                                       Sirve, CortaParaAcompanar, porCualquierCamino: soloLosHechizos)
                && sentidos.Mapa != lugar.Mapa)
            {
                if (CortaParaAcompanar()) return true;
                // Y SI SE AGOTÓ ESQUIVANDO PELIGROS CON LO ESENCIAL FALTANDO, EL RESCATE: ver `AgotadoPorPeligro`. Y TAMBIÉN SI EL
                // VIAJE NI ARRANCÓ CON EL HAMBRE O LA SED EN CERO (decisión del autor del 16/12): en la base del tester de la 1.1.25,
                // Nereo y Gonzo, en el rincón del Puerto de Illiandor cuya única salida a la comida cruza los Osos Pardos del 193,
                // daban "no llegó al mapa 194" todo el día. El rescate cruza el peligro y puede morir, como el del varado.
                if ((_agotadoPorPeligro || sentidos.ConHambre || sentidos.ConSed) && LeFaltaLoEsencial() && sentidos.Vivo
                    && await RescatarseAsync(transporte, sentidos, LoEsencial, cerrada, ct))
                { llegoAlPueblo = true; continue; }
                Fracaso($"no llegó al mapa {lugar.Mapa}"); return true;
            }
            tienda = MapaDondeCompra(sentidos.Mapa) ? sentidos.MasCercano(ficha => Sirve(ficha)) : null;
        }
        if (CortaParaAcompanar()) return true;
        if (tienda is null || tienda.Value.Pasos > RadioDeCompras) { Fracaso(tienda is null ? "ningún mercader a la vista" : $"el mercader a {tienda.Value.Pasos} pasos"); return true; }
        _tiendasSinCamino = 0;
        var t = tienda.Value;

        // LO GUARDADO, ANTES DEL MOSTRADOR (ver `NecesitaElBanco`), y del banquero se vuelve adonde estaba el mercader.
        if (conLaDelBanco && sentidos.Donde(t.Quien.CharIndex) is { } antesDelBanco)
        {
            if (porLaPlata) await RetirarParaComprarAsync(transporte, sentidos, cerrada, ct, CortaParaAcompanar);
            if (CortaParaAcompanar()) return true;
            if (pocionesGuardadas)
            {
                _proximasPocionesGuardadas = 0;
                await SacarLasPocionesDeLaBovedaAsync(transporte, sentidos, cerrada, ct);
                if (CortaParaAcompanar()) return true;
            }
            if (sentidos.Donde(t.Quien.CharIndex) is null)
                await IrHastaAsync(transporte, sentidos, sentidos.Mapa, antesDelBanco.X, antesDelBanco.Y, cerrada, ct,
                                   RadioDelMostrador, cortaAntesDePaso: CortaParaAcompanar);
        }

        // Acercarse al mostrador. Va por el navegante y no a los tumbos: el mercader atiende hasta tres
        // baldosas (VB6 HandleCommerceStart) y el paso codicioso se traba con cualquier mesa en el medio, que
        // adentro de una tienda es lo normal.
        if (sentidos.Donde(t.Quien.CharIndex) is { } donde
            && Math.Abs(donde.X - sentidos.Posicion.X) + Math.Abs(donde.Y - sentidos.Posicion.Y) > RadioDelMostrador
            && !await IrHastaAsync(transporte, sentidos, sentidos.Mapa, donde.X, donde.Y, cerrada, ct, RadioDelMostrador,
                                   cortaAntesDePaso: CortaParaAcompanar))
        {
            if (!CortaParaAcompanar()) Fracaso("no llegó al mostrador");
            return true;
        }

        // Y SI EL MERCADER ESTÁ ADENTRO DE UNA CASA, DESDE ADENTRO: ver `EntrarAlMostradorAsync`.
        if (sentidos.Donde(t.Quien.CharIndex) is { } delMercader
            && !await EntrarAlMostradorAsync(transporte, sentidos, (delMercader.X, delMercader.Y), cerrada, ct, CortaParaAcompanar))
        {
            if (!CortaParaAcompanar()) Fracaso("no entró a la casa del mercader");
            return true;
        }

        Charlar(transporte, sentidos);
        if (CortaParaAcompanar() || sentidos.Donde(t.Quien.CharIndex) is not { } mostrador) return true;
        // SE ABRE CON DOBLE CLIC, no con clic + CommerceStart.
        //
        // El `LeftClick` del servidor sondea PRIMERO la baldosa de ABAJO del punto clickeado, y `PlayerAt` no
        // excluye al que clickea: cuando el bot quedaba parado justo debajo del mercader —que es donde lo deja
        // el camino más corto— se targeteaba A SÍ MISMO, `TargetNpc` quedaba en 0 y `HandleCommerceStart` salía
        // MUDO. Por eso en las corridas se veía llegar al bot y no abrirse nada. `HandleDoubleClick` resuelve
        // el NPC de la baldosa directo y abre la tienda él mismo.
        transporte.Mandar(Paquete(ClientPacketId.DoubleClick, w => w.WriteByte(mostrador.X).WriteByte(mostrador.Y)));

        for (int espera = 0; espera < 12 && !sentidos.Comerciando; espera++) await Task.Delay(250, ct);
        if (!sentidos.Comerciando) { Fracaso($"el {t.Quien.FichaNpc} no lo atendió"); return true; }   // no atendió (facción, distancia, o no era mercader)
        Charlar(transporte, sentidos);
        if (CortaParaAcompanar())
        {
            transporte.Mandar(Paquete(ClientPacketId.CommerceEnd, _ => { }));
            return true;
        }

        bool compro = await VenderYComprarAsync(transporte, sentidos, t.Quien.FichaNpc, ct);
        bool habiaLoQueBuscaba = !compro && MostradorOfreceReposicion(sentidos, vaPorPociones, vaPorAntidoto, vaPorComida, vaPorBebida);
        if (compro) _plataQueNoAlcanzo = -1;
        Console.WriteLine($"[bot {Nombre}] en el mostrador {t.Quien.FichaNpc} de m{sentidos.Mapa}: {(compro ? "compró" : "no compró nada")}");
        // Sólo el que viajó a comprar: el que fue a cazar y compró de paso sigue cazando (ver `SaleDelPozo`).
        if (compro && sentidos.Mapa != mapaAlSalir) _comproEn = (sentidos.Mapa, Environment.TickCount64);
        transporte.Mandar(Paquete(ClientPacketId.CommerceEnd, _ => { }));
        Charlar(transporte, sentidos);
        if (CortaParaAcompanar()) return true;
        // EL UMBRAL DEL MOSTRADOR, sólo si ofrecía lo que buscaba. Una visita también puede ser para vender o buscar equipo.
        // CON LA MOCHILA LLENA NO ES LA PLATA (mundo del tester del 16/12): el servidor no vende lo que no se apila sin una ranura
        // libre, y marcarlo como "no le alcanzó" lo dejaba sin volver al mostrador hasta juntar más oro, que sin comer no juntaba: aunque
        // después liberara ranuras tomando pociones, la marca seguía. Se guarda en la bóveda lo que no usa y se vuelve a intentar. Se mira
        // lo que le sigue faltando y no si compró: apilar la comida que ya tenía no le hace lugar a la bebida.
        bool sinLugar = ConLaMochilaLlena(sentidos.RanurasOcupadas().Count) && (FaltaComida(sentidos) || FaltaBebida(sentidos));
        if (sinLugar && _acompana is null && sentidos.Vivo)
        {
            Console.WriteLine($"[bot {Nombre}] con la mochila llena en m{sentidos.Mapa}: guarda en la bóveda para hacer lugar");
            await GuardarLoQueNoUsaAsync(transporte, sentidos, cerrada, ct);
        }
        else if (habiaLoQueBuscaba && sentidos.Vivo && sentidos.Salud >= TomaPocion)
            _plataQueNoAlcanzo = PlataDe(sentidos);
        await Task.Delay(_rng.Next(600, 1_500), ct);
        // Y AL SUBASTADOR, A PUBLICAR LO QUE NO LE VENDIÓ AL MERCADER Y A MIRAR QUÉ LE CONVIENE: ver `PasarPorLaSubastaAsync`.
        if (_acompana is null) await PasarPorLaSubastaAsync(transporte, sentidos, cerrada, ct);
        // Comprar es lo que se hace de vez en cuando; vender, cada vez que la mochila se llena. Al que sale
        // de la tienda con lo que fue a buscar se le da el descanso largo; al que sólo pasó a cambiar el
        // botín, el corto — si no, un Pescador que vive de vender pescado se pasaría la sesión esperando.
        // El descanso largo es para el que se llevó lo que fue a buscar. Si todavía le falta comer o tomar —la
        // comida la vende uno y la bebida otro—, se sale enseguida por lo que falta: con hambre o sed en cero no
        // se regenera nada, y quince minutos de espera son quince minutos sin poder pelear.
        // Y LO MISMO CON EL ARMA DEL CAMINO, si hay quien se la venda: ver `LeFaltaElArmaDelCamino`. El nivel 15 dura poco, y con
        // el descanso largo después de la comida el viaje al herrero llegaba ya en el 16. Medido en `oficios22`: los tres bots que
        // pasaron el 15 fueron del coto a la cuna por la comida y de vuelta al coto, y ninguno al herrero.
        // Y LAS POCIONES PROPIAS: ver `LeFaltanPocionesParaPelear`.
        bool sigueFaltando = sentidos.Suma(PuntosDeComida) < ComidaMinima || sentidos.Suma(PuntosDeBebida) < BebidaMinima
                             || (hayArmaAlAlcance && LeFaltaElArmaDelCamino(sentidos.Nivel, LoMejorQueTiene(sentidos, EsArma)))
                             || ((hayRopaAlAlcance || desnudo) && LeFaltaLaRopaDelCamino(sentidos.Nivel, TieneRopaPropia(sentidos)))
                             || LeFaltanPocionesParaPelear(sentidos.Suma(PocionPropia))
                             // Y EN EL PUEBLO, TODO DE UNA: ver `HayMasParaComprarAca`.
                             || (compro && HayMasParaComprarAca(sentidos));
        var descanso = DescansoTrasElViaje(compro, sigueFaltando);
        // Y LO QUE NO ES DE LAS COMPRAS, A LA BÓVEDA (Bots.Banco.cs), cuando ya no compra más acá: depositando al salir de cada
        // mostrador, con más para comprar en el pueblo lo retiraba en el viaje siguiente (Elmo en la ronda 42, en un minuto).
        if (_acompana is null && descanso != DescansoDeCompras.Ninguno)
        {
            await DepositarLoQueSobraAsync(transporte, sentidos, cerrada, ct);
            await GuardarLoQueNoUsaAsync(transporte, sentidos, cerrada, ct);
        }
        switch (descanso)
        {
            case DescansoDeCompras.Ninguno: _descansoLargo = false; _proximaCompra = 0; break;
            case DescansoDeCompras.Largo: PostergarCompra(exito: true); break;
            default: PostergarCompra(); break;
        }
        return true;
    }

    /// <summary>
    /// ¿HAY ACÁ MISMO MÁS PARA COMPRAR? Si en el mapa donde está, que lo atiende, hay quien le venda equipo o un pergamino que lo
    /// mejora y le alcanza la plata (<see cref="ValeElViajePorEso"/>, <see cref="ValeElViajePorElPergamino"/>). Entonces, después de
    /// comprar, no se toma el descanso largo: sigue comprando, como cualquiera que ya está en el pueblo.
    ///
    /// <para>El equipo es un gusto, y el gusto no se va a buscar lejos: pasado el novato la tienda se busca por donde no hay peligro,
    /// y desde los cotos buenos del late no hay camino así a ningún pueblo, así que el bot vuelve al pueblo sólo con la runa, por lo
    /// esencial —y después de comprar lo esencial, el descanso largo lo sacaba de ahí—. Medido en `early9` (30/09): Ciro, nivel 24
    /// con 230 mil monedas, seguía con la Daga de Corsario (golpe 4) que se compró apurado en el 16.</para>
    /// </summary>
    private bool HayMasParaComprarAca(SentidosDelBot sentidos)
    {
        if (!LeVendenAca(sentidos.Mapa) || !_entorno.Datos.MapSpawns.TryGetValue(sentidos.Mapa, out var nacen)) return false;
        double plata = PlataParaElEquipo(sentidos);
        return nacen.Any(q => _entorno.Datos.Npc((short)q.NpcIndex) is { StockItems: { Count: > 0 } stock }
                              && stock.Any(s => (plata >= OroParaMirarEquipo && ValeElViajePorEso(sentidos, (short)s.ObjIndex, plata))
                                                || (sentidos.UsaMana && plata >= OroParaMirarHechizos
                                                    && ValeElViajePorElPergamino(sentidos, (short)s.ObjIndex, plata))));
    }

    /// <summary>Cuánto se espera para la próxima compra después de un viaje. Ver <see cref="DescansoTrasElViaje"/>.</summary>
    public enum DescansoDeCompras { Ninguno, Corto, Largo }

    /// <summary>
    /// ¿Y EL QUE NO CONSIGUIÓ NADA? El descanso corto, para volver a probar pronto lo que le hace falta. SALVO QUE EL VIAJE
    /// FUERA SÓLO POR GUSTO —equipo mejor, un pergamino, vender lo que junta—: sin nada esencial que falte
    /// (<see cref="SoloLeFaltanGustos"/>), ni el antídoto, ni el arma del camino (<see cref="LeFaltaElArmaDelCamino"/>). Ése espera
    /// el largo, como el que compró. La comida o la bebida que falten después lo cortan igual (<see cref="SaltaElDescanso"/>).
    ///
    /// <para>Medido en `mid5` y `mid7` (01/10): Milo, Paladín de nivel 21 con 207 mil monedas y nada que le faltara, caminó siete
    /// veces en media hora del 97 a Rinkel por equipo o un pergamino; llegaba, no alcanzaba al mercader que buscaba y volvía a
    /// cazar.</para>
    /// </summary>
    public static DescansoDeCompras DescansoTrasElFracaso(bool soloGustos, bool vaPorAntidoto, bool vaPorElArma) =>
        soloGustos && !vaPorAntidoto && !vaPorElArma ? DescansoDeCompras.Largo : DescansoDeCompras.Corto;

    /// <summary>
    /// ¿CUÁNTO DESCANSA DESPUÉS DE UN VIAJE DE COMPRAS? El que se llevó todo lo que fue a buscar, el descanso largo; el que no
    /// compró nada, el corto (<see cref="EnfriamientoFalloMinS"/> a <see cref="EnfriamientoFalloMaxS"/> segundos), que es para
    /// no reintentar en cada vuelta un viaje que falla. Y EL QUE COMPRÓ PERO TODAVÍA LE FALTA ALGO, NINGUNO: sale ya por lo que
    /// falta. Iba al corto, como si hubiera fallado.
    ///
    /// <para>Medido en `oficios23`: Ciro llegó al nivel 15 al lado de la cuna, con nueve mil monedas, y ahí se abastece para el
    /// camino —la comida, la bebida y el arma, porque en el 16 el servidor le saca el kit de novato—. Compró la comida, esperó,
    /// compró la bebida, esperó, y cuando le tocaba el arma ya era 16: la cuna, y con ella el paso a Rinkel, le quedó cerrada, y
    /// siguió con el martillo de novato hasta el 20. Con la experiencia a 50 el nivel 15 le duró cuatro minutos, y las dos
    /// esperas se comieron casi la mitad. Cada viaje que sigue así compró algo, así que no puede quedar dando vueltas: cuando
    /// no compra nada, vuelve el descanso corto.</para>
    /// </summary>
    public static DescansoDeCompras DescansoTrasElViaje(bool compro, bool sigueFaltando) =>
        !compro ? DescansoDeCompras.Corto : sigueFaltando ? DescansoDeCompras.Ninguno : DescansoDeCompras.Largo;

    /// <summary>
    /// ¿LE FALTAN POCIONES PARA PELEAR? Menos de <see cref="PocionesParaPelear"/> propias, y entonces después de una compra no se
    /// descansa (<see cref="DescansoTrasElViaje"/>). Las de novato no cuentan desde que se prepara para dejar de serlo, porque en
    /// el 16 desaparecen: el que compraba la ropa y el arma se iba al descanso largo, y el 14 y el 15 se le pasaban adentro.
    /// Medido en `early2`: Ciro compró en el 13 y llegó al 16 a los once minutos, sin volver a salir y sin una poción.
    /// </summary>
    public static bool LeFaltanPocionesParaPelear(int propias) => propias < PocionesParaPelear;

    /// <summary>
    /// ¿LAS POCIONES ANTES QUE TODO? Si va por ellas y no tiene pociones PROPIAS ni para pelear: desde que se prepara para dejar de
    /// ser novato, las de novato no cuentan, porque en el 16 desaparecen. El mercader se elige por el más cercano que atienda
    /// CUALQUIER necesidad, y el de los gustos gana: medido en `paso16a` (29/09), Aldo llegó a Rinkel en el 16 con cero pociones y
    /// veintitrés mil monedas y le compró dos veces al Vendedor General, que vende anillos y no pociones, y seguía sin ninguna; y en
    /// `early3`, en el 13, Gonzo y Fabia —quince mil monedas, cero pociones propias y las mil cuatrocientas de novato encima— se
    /// gastaron casi todo en el Vendedor General y en comida, y se quedaron sin con qué comprarlas. Como la comida o la bebida en
    /// cero (ver <c>primeroLaBebida</c>).
    /// </summary>
    public static bool PrimeroLasPociones(bool vaPorPociones, int pocionesPropias) =>
        vaPorPociones && LeFaltanPocionesParaPelear(pocionesPropias);

    /// <summary>Lo que se busca en un viaje largo por lo esencial (<see cref="LoEsencialQueBusca"/>).</summary>
    [Flags]
    public enum Esencial { Nada = 0, Comida = 1, Bebida = 2, Pociones = 4, Ropa = 8 }

    /// <summary>
    /// ¿LA ROPA ES LO ESENCIAL? Pasado el último nivel de novato y sin ropa propia: el servidor le sacó la de novato
    /// (<c>QuitarEquipoNovato</c>) y el DESNUDO NO RECUPERA ENERGÍA (<see cref="Survival.RecuperaEnergia"/>), así que no pelea.
    /// Entonces la ropa va como la comida: si no hay sastre por donde no hay peligro, con la runa a casa o a pie (ver
    /// <see cref="VolverACasaAsync"/> y <see cref="RescatarseAsync"/>).
    ///
    /// <para>Medido el 04/10 en las corridas guardadas: de 142 muertes, 38 con la energía en cero, 28 en el nivel 16. Dalia, de nivel 16
    /// en `armar2.estado`, arranca desnuda con 222 monedas en los Bosques de Illiandor: sin sastre al que llegue sin peligro, cazó sin
    /// poder pegar, gastó 112 pociones en 25 minutos sin subir y la mató un Águila con la energía en cero (`tardeN24`).</para>
    /// </summary>
    public static bool LaRopaEsEsencial(int nivel, bool tieneRopaPropia) => nivel > GameLimits.NewbieMaxLevel && !tieneRopaPropia;

    /// <summary>
    /// EL DESNUDO SIN ARMA NO SALE A CAZAR (decisión del autor, 16/12): pasado el novato, sin ropa propia y sin con qué pegar (arma,
    /// nudillos, o hechizos si es de los que pelean con ellos, <see cref="PeleaConHechizos"/>). Primero junta para vestirse: el mandado
    /// (que al bot desnudo se le da aunque tenga energía, <c>MandadoParaVestirse.Necesita</c>), el préstamo o lo de la bóveda. En la
    /// base del tester del 16/12, 6 de los 10 Sastres estaban pobres, con deudas y de 29 a 77 muertes: Petra, desnuda y sin arma,
    /// cazaba en el 19 como el arruinado sin nada flojo (<see cref="ArruinadoSinNadaFlojo"/>) y moría una y otra vez. Defenderse de
    /// lo que lo ataca sigue igual.
    /// </summary>
    public static bool NoCazaDesnudo(int nivel, bool tieneRopaPropia, bool tieneConQuePegar) =>
        LaRopaEsEsencial(nivel, tieneRopaPropia) && !tieneConQuePegar;

    private long _avisoDesnudoSinCaza;

    /// <summary>
    /// ¿EN EL MOSTRADOR, LA ROPA ANTES QUE LA COMIDA Y LA BEBIDA? Desnudo (<see cref="LaRopaEsEsencial"/>), sí: la comida se compra con
    /// todo lo que no es de la bebida, y la ropa venía después con lo que quedara. La compra de la ropa ya aparta lo de comer y tomar
    /// (<see cref="PlataParaLaRopa"/>), así que yendo primero no deja a nadie sin comer. Es lo que hace servir la reserva del banco
    /// (<see cref="LoQueAlcanzaParaVestirse"/>): con la comida primero, el que revivía desnudo con 49 se los gastaba en comida.
    /// </summary>
    public static bool LaRopaVaPrimero(int nivel, bool tieneRopaPropia) => LaRopaEsEsencial(nivel, tieneRopaPropia);

    /// <summary>
    /// ¿EL VIAJE DEL DESNUDO VA SÓLO AL QUE VENDE ROPA? Sí, si le alcanza para la más barata (<paramref name="desnudo"/>) y hay quien se
    /// la venda a su alcance (<paramref name="hayRopaAlAlcance"/>): antes que las pociones y la comida, que desnudo no le sirven, porque
    /// no recupera energía y sin energía no pega. Sin quien se la venda, el viaje elige como siempre.
    ///
    /// <para>Medido en la ronda 89 (`desnudc1` a `desnudc4`, 19/10, bots desnudos en Rinkel con 0 encima y lo de su ropa en la bóveda):
    /// Ivo, con 110, fue primero al Alquimista y no se vistió en toda la corrida con el código de antes (`desnudc2` y `desnudc4`); con
    /// esto fue primero al Sastre, se vistió y volvió a cazar (`desnudc1` y `desnudc3`).</para>
    /// </summary>
    public static bool ElDesnudoVaPorLaRopa(bool desnudo, bool hayRopaAlAlcance) => desnudo && hayRopaAlAlcance;

    /// <summary>
    /// LO ESENCIAL QUE BUSCA EN UN VIAJE LARGO: a casa con la runa (<see cref="VolverACasaAsync"/>) o a pie cruzando peligro
    /// (<see cref="RescatarseAsync"/>) se va por la comida, la bebida o las pociones que faltan para pelear, no por equipo ni por
    /// vender; con el <c>Sirve</c> de la compra, el que tenía hambre y plata para equipo podía terminar en Rinkel, donde de lo
    /// esencial sólo se venden pociones. Con las mismas prioridades que la compra: sin pociones para pelear, sólo pociones; con
    /// la sed en cero y el hambre aguantando, sólo bebida; al revés, sólo comida; si no, la comida y la bebida que le falten.
    /// </summary>
    public static Esencial LoEsencialQueBusca(bool primeroLasPociones, bool primeroLaBebida, bool primeroLaComida,
                                              bool vaPorComida, bool vaPorBebida) =>
        primeroLasPociones ? Esencial.Pociones
        : primeroLaBebida ? Esencial.Bebida
        : primeroLaComida ? Esencial.Comida
        : (vaPorComida ? Esencial.Comida : Esencial.Nada) | (vaPorBebida ? Esencial.Bebida : Esencial.Nada);

    /// <summary>
    /// ¿LE ALCANZA PARA UNA? Con lo que gasta en una compra (lo mismo que <see cref="ReponerAsync"/>: el 80 %, o todo menos la moneda
    /// que redondea la caja) y sin tocar lo que guarda para lo otro esencial. Sin esto, "le faltan pociones" y "tiene más de lo del
    /// apuro" alcanzaban para viajar al Alquimista: medido en `early6` y `paso16c` (30/09), Milo, de nivel 13 y con 17 a 21 monedas,
    /// fue once y catorce veces seguidas a comprar pociones de a 20 sin llevarse ninguna. Un <paramref name="precio"/> en cero es
    /// que nadie las vende.
    /// </summary>
    public static bool LeAlcanzaParaUna(int oro, int reserva, int precio) =>
        precio > 0 && Math.Max(oro * 0.8, oro - 1) - reserva >= precio;

    /// <summary>
    /// ¿VUELVE POR POCIONES, EL ANTÍDOTO, LA COMIDA O LA BEBIDA? No con la misma plata (o menos) con la que llegó a un mostrador y no se llevó nada
    /// (<paramref name="laQueNoAlcanzo"/>, -1 si la última vez compró): <see cref="LeAlcanzaParaUna"/> mira el precio más barato del
    /// mundo, y en el mostrador que le toca sale más. Con más plata, sí.
    ///
    /// <para>Medido en la ronda 88 (`desnudb1`, 19/10): Elmo, nivel 24, se vistió, compró una poción y quedó con 22; de ahí fue al
    /// Alquimista de Rinkel cada minuto y medio sin llevarse nada ("compro=False"), hasta el final.</para>
    /// </summary>
    public static bool VuelveAlMostrador(int plata, int laQueNoAlcanzo) => laQueNoAlcanzo < 0 || plata > laQueNoAlcanzo;

    internal bool MostradorOfreceReposicion(SentidosDelBot sentidos, bool vaPorPociones, bool vaPorAntidoto,
                                            bool vaPorComida = false, bool vaPorBebida = false) =>
        (vaPorPociones && sentidos.EnLaTienda(obj => PocionPropia(obj) > 0) is not null)
        || (vaPorAntidoto && sentidos.EnLaTienda(obj => AntidotoPropio(obj) > 0) is not null)
        || (vaPorComida && sentidos.EnLaTienda(obj => ComidaPropia(obj) > 0) is not null)
        || (vaPorBebida && sentidos.EnLaTienda(obj => BebidaPropia(obj) > 0) is not null);

    /// <summary>La plata con la que salió del último mostrador que ofrecía la reposición y del que no se llevó nada.
    /// -1 si compró (ver <see cref="VuelveAlMostrador"/>).</summary>
    private int _plataQueNoAlcanzo = -1;

    /// <summary>Cuándo puede volver a intentar una compra. El ÉXITO descansa quince minutos —ya compró— pero
    /// un FRACASO no puede costar lo mismo: con el mismo castigo en las seis salidas, un tropiezo de tres
    /// segundos se comía el cupo de toda la sesión, y la corrida terminaba con cero compras sin que el bot
    /// hubiera llegado a intentarlo más de una vez.</summary>
    private void PostergarCompra(bool exito = false, bool porFracaso = false)
    {
        _descansoLargo = exito;
        _descansoPorFracaso = porFracaso;
        _proximaCompra = Environment.TickCount64 + (exito
            ? _rng.Next(EnfriamientoCompraMinM, EnfriamientoCompraMaxM + 1) * 60_000L
            : _rng.Next(EnfriamientoFalloMinS, EnfriamientoFalloMaxS + 1) * 1_000L);
    }

    /// <summary>¿Se corta el descanso largo? Sólo el que viene de una compra, con plata para comprar y con la comida o la
    /// bebida por debajo de lo mínimo.</summary>
    public static bool SaltaElDescanso(bool descansoLargo, int oro, int puntosDeComida, int puntosDeBebida) =>
        descansoLargo && oro >= MonedasDeApuro && (puntosDeComida < ComidaMinima || puntosDeBebida < BebidaMinima);

    private bool _descansoLargo;

    /// <summary>Si el descanso que corre viene de un viaje que no consiguió nada (ver <see cref="ComprarAlCaerConLaRuna"/>).</summary>
    private bool _descansoPorFracaso;

    /// <summary>
    /// LO QUE SE GUARDA PARA LO OTRO ESENCIAL. Comprando una cosa se gastaba todo menos una moneda, y si la otra también faltaba
    /// no quedaba con qué: medido en `sano1`, una Guerrera recién salida del pozo con 33 monedas se las gastó en pollos y siguió
    /// con la sed en cero, sin regenerar. Se guarda lo que cuesta llevar la comida o la bebida hasta su mínimo al precio por
    /// punto más barato del juego, que sale de la data.
    /// </summary>
    private int ReservaPara(SentidosDelBot sentidos, bool comida, bool bebida) =>
        (comida ? ReservaParaLoQueFalta(CostoPorPunto(esBebida: false), sentidos.Suma(ComidaPropia), ComidaMinima) : 0)
        + (bebida ? ReservaParaLoQueFalta(CostoPorPunto(esBebida: true), sentidos.Suma(BebidaPropia), BebidaMinima) : 0);

    /// <summary>Las monedas para llevar de <paramref name="tiene"/> a <paramref name="minimo"/> puntos a ese costo por punto. El
    /// épsilon es por la coma flotante: setenta por 0,1 da 7,000000000000001 y el techo lo volvía ocho.</summary>
    public static int ReservaParaLoQueFalta(double costoPorPunto, int tiene, int minimo) =>
        tiene >= minimo ? 0 : (int)Math.Ceiling((minimo - tiene) * costoPorPunto - 1e-9);

    /// <summary>El precio por punto más barato de la comida o de la bebida, calculado una vez: la data no cambia con el servidor
    /// andando.</summary>
    private double CostoPorPunto(bool esBebida)
    {
        if (esBebida) return _costoPorPuntoDeBebida ??= CostoPorPuntoEn(_entorno.Datos, esBebida: true);
        return _costoPorPuntoDeComida ??= CostoPorPuntoEn(_entorno.Datos, esBebida: false);
    }

    private double? _costoPorPuntoDeBebida, _costoPorPuntoDeComida;

    /// <summary>El precio de lista por punto más barato de la comida o de la bebida entre todo lo que venden los mercaderes del
    /// mundo. 0 si no hay ninguna.</summary>
    /// <summary>
    /// ¿VALE SALIR A COMPRAR ANTÍDOTO? Si le falta y le alcanza. Lo segundo no es un detalle: el archivo ya
    /// tropezó con eso en la herramienta — que faltara alcanzaba para salir de compras aunque tuviera CERO
    /// monedas, y como no la podía pagar nunca, volvía con las manos vacías y salía de nuevo.
    ///
    /// <para>Un <paramref name="cuesta"/> en cero quiere decir que NADIE lo vende: entonces tampoco se sale.</para>
    /// </summary>
    public static bool ValeSalirPorElAntidoto(bool falta, int oro, int cuesta) => falta && oro >= cuesta && cuesta > 0;

    /// <summary>Lo que cuesta el antídoto más barato que alguien venda, o 0 si no lo vende nadie. Sale de la
    /// DATA y no de un número a mano, igual que el precio de la herramienta.</summary>
    public static int PrecioDelAntidotoEn(GameData datos)
    {
        int mejor = int.MaxValue;
        foreach (var npc in datos.Npcs.Values)
            if (npc.StockItems is { } stock)
                foreach (var (obj, _) in stock)
                    if (datos.Obj((short)obj) is { Value: > 0 } o
                        && CuraElVeneno(o, datos.Spell((short)o.LanzaHechizo)))
                        mejor = Math.Min(mejor, o.Value);
        return mejor == int.MaxValue ? 0 : mejor;
    }

    private int _cuestaElAntidoto = -1;

    /// <inheritdoc cref="PrecioDelAntidotoEn"/>
    private int CuestaElAntidoto =>
        _cuestaElAntidoto >= 0 ? _cuestaElAntidoto : _cuestaElAntidoto = PrecioDelAntidotoEn(_entorno.Datos);

    /// <summary>Lo que cuesta la poción de vida más barata que alguien venda, o 0 si no la vende nadie. Sale de la DATA, igual que
    /// el antídoto.</summary>
    public static int PrecioDeLaPocionEn(GameData datos)
    {
        int mejor = int.MaxValue;
        foreach (var npc in datos.Npcs.Values)
            if (npc.StockItems is { } stock)
                foreach (var (obj, _) in stock)
                    if (datos.Obj((short)obj) is { Value: > 0, IsPotion: true, SubType: 3 } o)
                        mejor = Math.Min(mejor, o.Value);
        return mejor == int.MaxValue ? 0 : mejor;
    }

    private int _cuestaLaPocion = -1;

    /// <inheritdoc cref="PrecioDeLaPocionEn"/>
    private int CuestaLaPocion =>
        _cuestaLaPocion >= 0 ? _cuestaLaPocion : _cuestaLaPocion = PrecioDeLaPocionEn(_entorno.Datos);

    public static double CostoPorPuntoEn(GameData datos, bool esBebida)
    {
        double mejor = double.MaxValue;
        foreach (var npc in datos.Npcs.Values)
            if (npc.StockItems is { } stock)
                foreach (var (obj, _) in stock)
                    if (datos.Obj((short)obj) is { Value: > 0 } o)
                    {
                        int puntos = esBebida ? (o.IsDrink ? o.MinSed : 0) : (o.IsFood ? o.MinHam : 0);
                        if (puntos > 0) mejor = Math.Min(mejor, o.Value / (double)puntos);
                    }
        return mejor == double.MaxValue ? 0 : mejor;
    }

    /// <summary>Con la ventana abierta: primero vender —para tener con qué— y después comprar. Devuelve si
    /// se llevó algo.</summary>
    private async Task<bool> VenderYComprarAsync(TransporteDeBot transporte, SentidosDelBot sentidos,
                                                 short fichaDelMercader, CancellationToken ct)
    {
        _enElMostrador = true;
        try { return await VenderYComprarEnElMostradorAsync(transporte, sentidos, fichaDelMercader, ct); }
        finally { _enElMostrador = false; }
    }

    private async Task<bool> VenderYComprarEnElMostradorAsync(TransporteDeBot transporte, SentidosDelBot sentidos,
                                                              short fichaDelMercader, CancellationToken ct)
    {
        bool entroSolo = _acompana is null;
        bool SeSumoAUnaSalida()
        {
            Charlar(transporte, sentidos);
            return entroSolo && _acompana is not null;
        }

        bool compro = false;
        for (int i = 0; i < VentasPorVisita && sentidos.Comerciando; i++)
        {
            if (SeSumoAUnaSalida()) return compro;
            // La vida primero, también acá dentro: negociar son varios segundos y una criatura no espera a
            // que el bot termine de vender.
            if (!sentidos.Vivo || sentidos.Salud < TomaPocion) return compro;
            // LO QUE VALE MÁS QUE ESTO SE GUARDA PARA LA SUBASTA, acá en el mostrador y no al elegir adónde ir: decidido desde el
            // coto, el pueblo con Subastador quedaba sin mercader al llegar y el bot iba y volvía sin vender (ver `GuardaParaLaSubasta`).
            if (sentidos.EnLaMochila(obj => LeVendeA(sentidos, TipoDeMercader(fichaDelMercader), obj) && !GuardaParaLaSubasta(sentidos, obj))
                is not { } item) break;
            short queOfrezco = sentidos.QueHayEn(item.Ranura);
            short cuantas = CuantoVender(sentidos, queOfrezco, item.Cantidad);
            int teniaAntes = sentidos.CuantoTiene(obj => obj == queOfrezco);
            transporte.Mandar(Paquete(ClientPacketId.CommerceSell,
                w => w.WriteByte(item.Ranura).WriteInteger(cuantas)));
            await Task.Delay(_rng.Next(500, 1_200), ct);
            // SI SIGUE AHÍ, NO SE LO COMPRAN. El `TipoItems` ya se miró antes de venir, pero el original
            // rechaza además por otras razones (lo de novato, lo de facción) y siempre en silencio; sin
            // anotarlo, el bot volvería a ofrecer lo mismo para siempre.
            //
            // Se anota contra EL GREMIO, no contra el objeto a secas: el que no le compra el pollo al herrero
            // se lo compra el de comidas a doce baldosas. Anotado por objeto, un intento contra el mostrador
            // equivocado lo dejaba invendible para el resto de la vida del bot — y en la cuna el pollo es lo
            // único que tiene para vender.
            // Se mira la cantidad y no la ranura: de la comida se vende sólo una parte y el resto sigue ahí.
            if (sentidos.CuantoTiene(obj => obj == queOfrezco) >= teniaAntes) _noLoCompran.Add((TipoDeMercader(fichaDelMercader), queOfrezco));
        }

        // LA HERRAMIENTA PRIMERO: es lo que habilita el oficio, y sin oficio no hay con qué comprar lo demás. Las dos, la
        // de juntar y la de fabricar, si las vende el mismo mostrador: el Alquimista tiene las Tijeras y la Olla.
        foreach (short herramienta in _acompana is null && !_pagaPrimeroProvisiones
                     ? new[] { HerramientaDeSuOficio, HerramientaDeFabricar, CarroQueLeSirve(sentidos.Nivel) } : Array.Empty<short>())
        {
            if (SeSumoAUnaSalida()) return compro;
            // Y LA DE REPUESTO: ver `FaltaElRepuesto`.
            int tiene = sentidos.CuantoTiene(obj => obj == herramienta);
            if (herramienta == 0 || tiene > (herramienta == HerramientaConRepuesto && FaltaElRepuesto(sentidos) ? 1 : 0)
                || sentidos.EnLaTienda(obj => obj == herramienta) is not { } h) continue;
            transporte.Mandar(Paquete(ClientPacketId.CommerceBuy, w => w.WriteByte(h.Ranura).WriteInteger(1)));
            await Task.Delay(_rng.Next(600, 1_400), ct);
            compro |= sentidos.CuantoTiene(obj => obj == herramienta) > tiene;
        }

        // DESNUDO, LA ROPA ANTES QUE LA COMIDA: ver `LaRopaVaPrimero`.
        if (LaRopaVaPrimero(sentidos.Nivel, TieneRopaPropia(sentidos)))
            compro |= await ComprarLaRopaDelCaminoAsync(transporte, sentidos, ct);
        // Lo esencial primero: sin comer ni tomar no se recupera la energía, y sin energía no se pelea. Las pociones
        // sobran —el kit de novato trae más de mil—, así que van al final con lo que quede.
        // Sin una gota encima, con la sed en cero y el hambre aguantando, la plata es para el agua: la comida no
        // se compra aunque esté enfrente. Y al revés con el hambre.
        if (!(SinNadaQueTomar(sentidos) && !sentidos.ConHambre))
            compro |= await ReponerAsync(transporte, sentidos, ComidaPropia, ComidaQueSeLleva(sentidos.Nivel), ct,
                                         ReservaPara(sentidos, comida: false, bebida: true) + LoQueSeGuardaParaElArma(sentidos));
        if (!(SinNadaQueComer(sentidos) && !sentidos.ConSed))
            compro |= await ReponerAsync(transporte, sentidos, BebidaPropia, BebidaQueSeLleva(sentidos.Nivel), ct,
                                         ReservaPara(sentidos, comida: true, bebida: false) + LoQueSeGuardaParaElArma(sentidos));
        // La paga del mandado repone primero lo que permite volver a recuperar energía.
        if (_pagaPrimeroProvisiones) return compro;
        // LA ROPA DEL CAMINO, ANTES QUE LAS POCIONES: ver `LeFaltaLaRopaDelCamino` y `PlataParaLaRopa`.
        if (LeFaltaLaRopaDelCamino(sentidos.Nivel, TieneRopaPropia(sentidos)))
            compro |= await ComprarLaRopaDelCaminoAsync(transporte, sentidos, ct);
        compro |= await ReponerAsync(transporte, sentidos, PocionPropia, PocionesQueQuiere, ct, ReservaDeLasPociones(sentidos));
        // EL ANTIDOTO, que cuesta DIEZ monedas y es la diferencia entre seguir cazando y perder la vida de a
        // poco. Se compra acá, donde el bot ya está parado, y no se viaja por él: lo vende el Alquimista, que
        // tiene 21 puestos —uno en la cuna y otro en el 62, que es donde los bots cazan— mientras que criaturas
        // venenosas hay 709 repartidas en 93 mapas. Ver `CuraElVeneno`.
        compro |= await ReponerAsync(transporte, sentidos, AntidotoPropio, AntidotosQueQuiere, ct,
                                     ReservaPara(sentidos, comida: true, bebida: true) + LoQueSeGuardaParaElArma(sentidos));
        // LA VERDE Y LA AMARILLA DEL GUERRERO, en el mismo Alquimista: ver `TomarLasDeAtributoAsync`.
        compro |= await ReponerLasDeAtributoAsync(transporte, sentidos, ct);
        // Y LA BOTELLA PARA EL AGUA DEL RÍO: ver `ComprarLaBotellaAsync`.
        compro |= await ComprarLaBotellaAsync(transporte, sentidos, ct);
        // Y EL ARCO DEL CAZADOR, en el Carpintero: ver `ComprarElArcoAsync`.
        compro |= await ComprarElArcoAsync(transporte, sentidos, ct);
        // Y EL QUE USA MANÁ, LAS AZULES: ver `TomarPocionesDeManaAsync`. Las vende el mismo Alquimista, y no se viaja por ellas.
        if (sentidos.UsaMana)
            compro |= await ReponerAsync(transporte, sentidos, PocionDeManaPropia, PocionesDeManaQueQuiere, ct,
                                         ReservaPara(sentidos, comida: true, bebida: true));
        // EL ARMA DEL CAMINO, ANTES QUE LOS GUSTOS: ver `LeFaltaElArmaDelCamino`.
        if (LeFaltaElArmaDelCamino(sentidos.Nivel, LoMejorQueTiene(sentidos, EsArma)))
            compro |= await ComprarElArmaDelCaminoAsync(transporte, sentidos, ct);
        // EL QUE CASTEA GASTA PRIMERO EN EL PERGAMINO: ver <see cref="ElHechizoAntesQueElArma"/>. Las dos compras
        // salen de la MISMA bolsa, así que el orden decide cuál se queda sin plata.
        if (SeSumoAUnaSalida()) return compro;
        if (ElHechizoAntesQueElArma(sentidos.UsaMana))
        {
            compro |= await ComprarPergaminoAsync(transporte, sentidos, ct);
            if (!SeSumoAUnaSalida()) compro |= await MejorarElEquipoAsync(transporte, sentidos, ct);
        }
        else
        {
            compro |= await MejorarElEquipoAsync(transporte, sentidos, ct);
            if (!SeSumoAUnaSalida()) compro |= await ComprarPergaminoAsync(transporte, sentidos, ct);
        }
        return compro;
    }

    /// <summary>Compra lo que falte de algo hasta juntar <paramref name="quiere"/> puntos, según
    /// <paramref name="rinde"/> (lo que da una unidad; cero = no es de eso), eligiendo lo que MÁS RINDE POR MONEDA
    /// entre lo que le alcanza. Devuelve si se llevó algo.</summary>
    private async Task<bool> ReponerAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Func<short, int> rinde,
                                          int quiere, CancellationToken ct, int reserva = 0)
    {
        int faltan = quiere - sentidos.Suma(rinde);
        if (faltan <= 0 || !sentidos.Comerciando) return false;

        // No se gasta hasta el último cobre: dejar algo encima es lo que hace cualquiera, y además EL PRECIO
        // DE LA VITRINA NO ES EL DE LA CAJA — el mostrador canta la división cruda y la compra redondea para
        // arriba con la cantidad adentro (ver `Comercio`), así que la cuenta de acá queda siempre corta.
        // Precio 0 = gratis: se lleva lo que necesita. Con la cuenta de abajo un objeto gratis daba "puedo
        // comprar cero", que es justo al revés.
        // Con poca plata el 80 % deja afuera justo lo que hace falta —con ocho monedas, el pollo de siete de
        // vitrina y ocho en caja no entraba—, así que se puede gastar todo menos la moneda que redondea la caja.
        // Y LO QUE SE GUARDA PARA LO OTRO ESENCIAL NO SE GASTA ACÁ (ver `ReservaPara`).
        double plata = Math.Max(0, Math.Max(sentidos.Oro * 0.8, sentidos.Oro - 1) - reserva);
        if (sentidos.MejorOfertaEnLaTienda(rinde, plata) is not { } oferta) return false;
        int porUnidad = rinde(oferta.Obj);
        int unidades = (faltan + porUnidad - 1) / porUnidad;
        int puede = oferta.Precio > 0 ? (int)(plata / oferta.Precio) : unidades;
        int cuantas = Math.Clamp(Math.Min(unidades, puede), 0, short.MaxValue);
        if (cuantas <= 0) return false;

        int teniaAntes = sentidos.Suma(rinde);
        transporte.Mandar(Paquete(ClientPacketId.CommerceBuy,
            w => w.WriteByte(oferta.Ranura).WriteInteger((short)cuantas)));
        await Task.Delay(_rng.Next(600, 1_400), ct);
        return sentidos.Suma(rinde) > teniaAntes;
    }

    /// <summary>La herramienta con la que JUNTA su oficio, o 0 si no junta con herramienta. Los números son los del
    /// <c>obj.dat</c>, y son los que el servidor mira para saber qué oficio se está ejerciendo: el oficio lo
    /// declara la HERRAMIENTA EQUIPADA, no la skill que diga el cliente.
    ///
    /// <para>LOS QUE FABRICAN JUNTAN LO SUYO CON LA MISMA HERRAMIENTA QUE EL QUE LO VENDE: el Carpintero tala como el
    /// Leñador y el Druida corta raíces con las Tijeras (las dos sobre un árbol, PacketDispatcher `OficioDe`). El Sastre
    /// no junta con herramienta: sus pieles las suelta el Lobo que caza (RandomDrop 414 al 100 %).</para></summary>
    private short HerramientaDeSuOficio => _clase switch
    {
        ClasePescador => CanaDePesca,
        ClaseLenador or ClaseCarpintero => HachaDeLenador,
        ClaseMinero => PiqueteDeMinero,
        ClaseDruida => Tijeras,
        _ => 0,
    };

    private const byte ClasePescador = 11, ClaseLenador = 13, ClaseMinero = 14;
    private const byte ClaseDruida = 7, ClaseCarpintero = 15, ClaseSastre = 16;
    private const short CanaDePesca = 881, HachaDeLenador = 127, PiqueteDeMinero = 187, Tijeras = 885;

    /// <summary>Lo que saca su oficio PARA VENDER, con los mismos números que usa el servidor para saber qué da cada
    /// trabajo (el pez de la caña, la leña y el hierro). El que fabrica no vende lo que junta: ver <see cref="InsumoDeSuOficio"/>.</summary>
    private short ProductoDeSuOficio => _clase switch
    {
        ClasePescador => Pargo,
        ClaseLenador => Lena,
        ClaseMinero => Hierro,
        _ => 0,
    };

    private const short Pargo = 139, Lena = 58, Hierro = 192;

    /// <summary>Lo que junta para fabricar, y que por eso NO es botín aunque haya aparecido en la sesión: la leña del
    /// Carpintero, la raíz del Druida y la piel de lobo del Sastre (los números del servidor: <c>GameLimits.WoodObj</c>,
    /// <c>RootObj</c> y <c>SkinWolfObj</c>).</summary>
    private short InsumoDeSuOficio => _clase switch
    {
        ClaseCarpintero => Lena,
        ClaseDruida => (short)GameLimits.RootObj,
        ClaseSastre => (short)GameLimits.SkinWolfObj,
        _ => 0,
    };

    /// <summary>
    /// CÓMO FABRICA ESTA CLASE, o null si no fabrica. Los cuatro datos salen del handler del servidor, y son los que él
    /// mira: el paquete, las recetas que acepta, la herramienta que tiene que estar PUESTA (el Costurero y la Olla; la
    /// carpintería no pide ninguna, fiel al original) y la skill contra la que compara cada receta.
    ///
    /// <para>El Herrero compra los lingotes producidos por los mineros en el mercado.</para>
    /// </summary>
    private (ClientPacketId Paquete, IReadOnlySet<int> Recetas, Oficios.Fabricacion Regla)? SuFabricacion => _clase switch
    {
        ClaseCarpintero => (ClientPacketId.CraftCarpenter, _entorno.Datos.CarpenterItems, Oficios.Carpinteria),
        ClaseDruida => (ClientPacketId.Craftalquimia, _entorno.Datos.AlchemyItems, Oficios.Alquimia),
        ClaseSastre => (ClientPacketId.CraftSastre, _entorno.Datos.TailorItems, Oficios.Sastreria),
        ClaseHerrero => (ClientPacketId.CraftBlacksmith, _entorno.Datos.BlacksmithRecipes, Oficios.Herreria),
        _ => null,
    };

    /// <summary>La herramienta con la que fabrica, o 0 si no pide ninguna. El Herrero, el martillo: el servidor no lo pide para fabricar,
    /// pero sin él no se abre la herrería en el yunque (ver <see cref="PonerseAlYunqueAsync"/>).</summary>
    private short HerramientaDeFabricar => _clase == ClaseHerrero ? MartilloDeHerrero : (short)(SuFabricacion?.Regla.Herramienta ?? 0);

    /// <summary>
    /// LA HERRAMIENTA QUE LE FALTA, o 0: primero la de juntar y después la de fabricar. Ninguna clase nace con ellas —el
    /// Pescador, el Leñador y el Minero reciben todos el mismo martillo de piedra— así que hay que ir a comprarlas, igual
    /// que un jugador nuevo.
    /// </summary>
    private short HerramientaQueLeFalta(SentidosDelBot sentidos)
    {
        short juntar = HerramientaDeSuOficio, fabricar = HerramientaDeFabricar, carro = CarroQueLeSirve(sentidos.Nivel);
        if (juntar > 0 && sentidos.CuantoTiene(obj => obj == juntar) == 0) return juntar;
        if (fabricar > 0 && sentidos.CuantoTiene(obj => obj == fabricar) == 0) return fabricar;
        if (carro > 0 && sentidos.CuantoTiene(obj => obj == carro) == 0) return carro;
        if (FaltaElRepuesto(sentidos)) return HerramientaConRepuesto;
        return 0;
    }

    /// <summary>
    /// EL CARRO DE MINERÍA (objeto 880): con él en la mochila, al morir se salva el 70 % de los minerales
    /// (<c>PacketDispatcher.CarroMinero</c>). Lo vende el mismo NPC Minero que el piquete y pide el nivel de su ficha (12). Para el
    /// Minero cuenta como una herramienta más desde ese nivel: se junta la plata, se va a comprar y no se vende. Lo pidió el
    /// tester el 20/11, porque las minas están en mapas inseguros.
    /// </summary>
    private const short CarroDeMineria = 880;

    private short CarroQueLeSirve(int nivel) =>
        _clase == ClaseMinero && _entorno.Datos.Obj(CarroDeMineria) is { } carro && nivel >= carro.MinLevel ? CarroDeMineria : (short)0;

    /// <summary>¿Es una de las herramientas de su oficio? Ésas no se venden aunque las haya comprado en la sesión.</summary>
    private bool EsHerramientaDeSuOficio(short obj) => obj != 0
        && (obj == HerramientaDeSuOficio || obj == HerramientaDeFabricar || (obj == CarroDeMineria && _clase == ClaseMinero));

    /// <summary>Qué cuenta como lugar de trabajo para su oficio: null para el agua (la pesca mira el terreno), o qué
    /// objetos del mapa sirven (los árboles para el Leñador, los yacimientos para el Minero).</summary>
    private Func<int, bool>? RecursoDeSuOficio(SentidosDelBot sentidos)
    {
        byte skill = SkillDeSuOficio;
        if (skill == GameLimits.SkillPesca) return null;
        if (skill == GameLimits.SkillMineria) return YacimientoParaElMinero(sentidos);
        // La tala y la botánica trabajan las dos sobre un ÁRBOL (el hacha y las tijeras, PacketDispatcher `IniciarFaena`).
        bool arbol = skill is GameLimits.SkillTalar or GameLimits.SkillBotanica;
        return obj => _entorno.Datos.Obj(obj) is { } o && (arbol ? o.IsTree : o.IsDeposit);
    }

    private bool MapaSeguro(int mapa) => MapaSeguroPara(mapa, _miBando, _miNivel, _entorno.Datos, _entorno.Ini);

    /// <summary>Un mapa sin pk y sin guardias que vayan por él: donde se desconecta, se refugia, pesca y se sienta a fabricar.</summary>
    public static bool MapaSeguroPara(int mapa, byte bando, int nivel, GameData datos, ServerIni? ini) =>
        !datos.IsPkMap(mapa) && !HayGuardiaQueVaPor(mapa, bando, nivel, datos, ini);

    /// <summary>
    /// ¿SE PUEDE EJERCER SU OFICIO EN ESE MAPA? El agua, en un mapa sin pk, como siempre. El ÁRBOL, al revés: sólo en un
    /// mapa PK, porque el original no deja talar ni juntar raíces en zona segura (Acciones.bas: "No puedes talar en zona
    /// segura"), y ahí sólo donde no nace nada que lo pueda matar — la misma regla con la que caza, que el autor aprobó
    /// para trabajar. Los bots talaban en la cuna, que es segura, por un clic de oficio que pagaba sin mirar la baldosa
    /// ni el mapa: el servidor ya no lo deja.
    ///
    /// <para>ES UNO SOLO para las tres preguntas —si hay dónde, adónde viajar y si se trabaja acá—: con filtros
    /// distintos el bot viaja a un lugar donde después no puede trabajar (memoria `filtro-del-viaje-y-de-la-compra`).</para>
    /// </summary>
    private Func<int, bool> MapaParaSuFaena(SentidosDelBot sentidos)
    {
        if (SkillDeSuOficio == GameLimits.SkillPesca) return MapaSeguro;
        int vida = sentidos.VidaMaxima, nivel = sentidos.Nivel;
        bool conPociones = SeAnimaComoConPociones(sentidos);
        bool curaVeneno = AntidotosDe(sentidos) > 0;
        Func<int, bool> esPeligroso = f => EsPeligroso((short)f, vida, nivel, conPociones, curaVeneno);
        // Una mina despejada por jugadores se evalúa con lo que ve al llegar; los spawns no prueban que el guardián siga vivo.
        bool minaDespejada = _clase == ClaseMinero && !HostilCerca(sentidos)
            && sentidos.MasCercano(f => esPeligroso(f)) is null;
        int mapaActual = sentidos.Mapa;
        return m => (minaDespejada && m == mapaActual && _entorno.Datos.IsPkMap(m)) || SeTrabajaElArbolAhi(_entorno.Datos.IsPkMap(m),
            _entorno.Datos.MapSpawns.TryGetValue(m, out var nacen) ? nacen.Select(sp => sp.NpcIndex) : Enumerable.Empty<int>(),
            esPeligroso);
    }

    /// <summary>La regla de <see cref="MapaParaSuFaena"/> para el ÁRBOL, sobre el mapa solo: pk, y sin nada que le
    /// quede grande naciendo ahí.</summary>
    public static bool SeTrabajaElArbolAhi(bool mapaPk, IEnumerable<int> loQueNace, Func<int, bool> esPeligroso) =>
        mapaPk && SeCazaAhi(true, loQueNace, esPeligroso);

    /// <summary>
    /// A QUÉ MAPAS PUEDE ENTRAR. A partir del nivel 16 el servidor no deja entrar a la zona NEWBIE (la cuna y el 208): al que pisa la
    /// puerta lo rebota a la baldosa estable de al lado sin cambiar de mapa (PacketDispatcher, con `GameLimits.NewbieMaxLevel`). Sin
    /// esto el bot la seguía eligiendo para comprar, dormir, trabajar o curarse —la cuna es a la vez segura, atiende y tiene taberna y
    /// sacerdote— y chocaba contra la misma puerta para siempre. Encontrado leyendo: hoy ningún bot llegó a 16.
    /// </summary>
    private Func<int, bool> Pisable(SentidosDelBot sentidos)
    {
        int nivel = sentidos.Nivel;
        return mapa => PuedeEntrar(nivel, mapa, _entorno.Datos, _entorno.Ini);
    }

    /// <summary>
    /// ¿SE PASA POR ESE MAPA CAMINO A OTRO? Si deja entrar y no nace ahí nada peligroso para él; el destino, siempre que deje
    /// entrar. <see cref="IrHastaAsync"/> busca primero el camino por mapas así, y si no hay, va por el de siempre.
    ///
    /// <para>Medido en `oficios7`: una Cazadora de nivel 7 murió en el 4, a dos baldosas de donde nace uno de sus tres Señores
    /// de las sombras (pega de 60 a 75), yendo del 32 al 23: el camino de siempre cruza el 4, y por el 29 se llega igual. Y en
    /// `oficios5` el Sastre murió cruzando el 10 (la Aparición) camino al 242, donde no hay otro camino a cinco mapas.</para>
    /// </summary>
    public static bool PasaPorAhi(int mapa, int mapaDestino, bool dejaEntrar, bool naceAlgoPeligroso) =>
        dejaEntrar && (mapa == mapaDestino || !naceAlgoPeligroso);

    /// <summary>
    /// POR DÓNDE SE BUSCA ADÓNDE IR A TRABAJAR O A CAZAR: por donde cazaría (<see cref="SeCruzaBuscando"/>). Con
    /// <see cref="Pisable"/> la búsqueda encontraba lugares seguros a los que sólo se llega cruzando uno que no lo es, y el viaje,
    /// sin camino sin peligro, iba por el de siempre. Medido en `tienda4`: una Pescadora de nivel 14 pescaba en el 101 y eligió
    /// cazar en el 551, al que sólo se llega por el 17, donde nacen cinco Arañas gigantes (nivel 24, pegan hasta 115); murió
    /// cruzándolo. El viaje prueba este mismo filtro antes que el de siempre (<see cref="IrHastaAsync"/>): un solo filtro para
    /// decidir y para viajar (memoria `filtro-del-viaje-y-de-la-compra`).
    /// </summary>
    private Func<int, bool> CruzaSinPeligro(SentidosDelBot sentidos) =>
        SeCruzaBuscando(_entorno.Datos, _entorno.Ini, _miBando, sentidos.Nivel, sentidos.VidaMaxima,
                        SeAnimaComoConPociones(sentidos), AntidotosDe(sentidos) > 0,
                        _defensaMinima);

    /// <summary>
    /// ¿SE CRUZA ESE MAPA BUSCANDO DÓNDE CAZAR O TRABAJAR? Si deja entrar, no nacen ahí guardias que vayan por él y ahí cazaría
    /// (<see cref="SeCazaAhi"/>): un mapa inseguro donde nace algo que lo mata no se cruza, y uno seguro sí, como se caza en él.
    ///
    /// <para>Con el filtro del viaje (<see cref="PasaPorAhi"/>: ningún mapa donde nazca algo peligroso) la cuna no pasaba para
    /// un bot de poca vida, por sus Lobos, y el que la dejaba no volvía. Medido en `oficios15`: un Druida y un Clérigo de nivel 3
    /// a 5 dejaron la cuna llena por el 58, que tiene cuatro presas, y se quedaron ahí cuarenta minutos sin pasar del nivel 5:
    /// desde el 58 la búsqueda llegaba a doce mapas, y con la cuna a sesenta y seis.</para>
    ///
    /// <para>NI UNO, SEGURO O NO, DONDE NACE UNA CRIATURA HOSTIL QUE LO MATA DE UN GOLPE (<see cref="UnGolpeLoMata"/> contra su
    /// vida máxima): de eso la runa no lo saca. Medido en `oficios18` y `oficios20`: dos casters de nivel 7 salían del pueblo del
    /// 20 a cazar Escorpiones al 208, donde nace el Señor de las sombras (pega de 60 a 75 y tenían unos 70 de vida), y murieron
    /// peleando con él en nivel 8. El 208 mató bots desde la primera corrida (nueve en `oficios6`). En un mapa inseguro no cambia
    /// nada: lo que mata de un golpe ya es peligroso. Lo que no es hostil no cuenta: los Guerreros y Asesinos de Ullathorpe pegan
    /// de 260 a 350, y sin esa condición el 1 —el paso del 58 a la cuna— se cerraba. Y donde ya está no se mira: el Lobo de la
    /// cuna pega 18 y un nivel 1 nace con 16 a 19 de vida, así que el que la deja no vuelve hasta el nivel 2.</para>
    /// </summary>
    public static Func<int, bool> SeCruzaBuscando(GameData datos, ServerIni? ini, byte bando, int nivel, int vida, bool conPociones,
                                                  bool curaVeneno, int defensaMinima = 0)
    {
        Func<int, bool> esPeligroso = f => EsPeligrosoParaElBot(datos.Npc((short)f), vida, nivel, conPociones, curaVeneno, bando, datos, ini, defensaMinima);
        return m =>
        {
            var nacen = datos.MapSpawns.TryGetValue(m, out var sp) ? sp.Select(s => s.NpcIndex) : Enumerable.Empty<int>();
            return PuedeEntrar(nivel, m, datos, ini) && !HayGuardiaQueVaPor(m, bando, nivel, datos, ini)
                   && SeCazaAhi(datos.IsPkMap(m), nacen, esPeligroso)
                   && !nacen.Any(f => datos.Npc((short)f) is { Hostile: true } n && UnGolpeLoMata(n, vida));
        };
    }

    /// <summary><see cref="CruzaSinPeligro"/> camino a un mapa: el destino, siempre que deje entrar, como en <see cref="PasaPorAhi"/>.</summary>
    private Func<int, bool> CruzaSinPeligroHacia(SentidosDelBot sentidos, int mapaDestino)
    {
        var cruza = CruzaSinPeligro(sentidos);
        var pisable = Pisable(sentidos);
        return m => m == mapaDestino ? pisable(m) : cruza(m);
    }

    /// <summary><see cref="PasaPorAhi"/> para este bot, con su vida, su nivel y lo que lleva encima.</summary>
    private Func<int, bool> PasaSinPeligro(SentidosDelBot sentidos, int mapaDestino)
    {
        var pisable = Pisable(sentidos);
        int vida = sentidos.VidaMaxima, nivel = sentidos.Nivel;
        bool conPociones = SeAnimaComoConPociones(sentidos);
        bool curaVeneno = AntidotosDe(sentidos) > 0;
        return m => PasaPorAhi(m, mapaDestino, pisable(m),
            _entorno.Datos.MapSpawns.TryGetValue(m, out var nacen)
            && nacen.Any(sp => EsPeligroso((short)sp.NpcIndex, vida, nivel, conPociones, curaVeneno)));
    }

    /// <summary>¿Deja el servidor entrar con ese nivel a un mapa de esa zona? La misma cuenta que hace al pisar la puerta.</summary>
    public static bool PuedeEntrar(int nivel, string? zona) =>
        nivel <= GameLimits.NewbieMaxLevel || !string.Equals(zona?.Trim(), "NEWBIE", StringComparison.OrdinalIgnoreCase);

    /// <summary>Lo mismo con el NIVEL MÍNIMO DEL MAPA del Server.ini (<c>[NIVELMINIMO]</c>, <see cref="ServerIni.DejaEntrarAlMapa"/>),
    /// que el servidor también mira al pisar la puerta. Sin esto el bot elegía una cueva que no lo deja entrar (el Dungeon Cristal
    /// pide 40) y se quedaba rebotando en la salida.</summary>
    public static bool PuedeEntrar(int nivel, int mapa, GameData datos, ServerIni? ini) =>
        PuedeEntrar(nivel, datos.MapZone(mapa)) && (ini is null || ini.DejaEntrarAlMapa(mapa, nivel, esGm: false));

    /// <summary>¿Hay un lugar a salvo donde ejercer su oficio? Se recalcula al cambiar de mapa o cada cinco minutos:
    /// buscarlo es recorrer varios mapas, y esto se pregunta en cada vuelta.</summary>
    private bool HayDondeTrabajarSeguro(SentidosDelBot sentidos)
    {
        if (sentidos.Mapa == _trabajoSeguroMapa && Environment.TickCount64 < _trabajoSeguroHasta) return _trabajoSeguro;
        bool agua = SkillDeSuOficio == GameLimits.SkillPesca;
        _trabajoSeguro = SkillDeSuOficio != 0
            && _entorno.Mapas.DondeSeTrabaja(sentidos.Mapa, agua, RecursoDeSuOficio(sentidos), sentidos.Posicion, MapaParaSuFaena(sentidos), CruzaSinPeligro(sentidos),
                _clase == ClaseMinero ? SaltosDelOficio : Navegante.TopeDeMapas) is not null;
        _trabajoSeguroMapa = sentidos.Mapa;
        _trabajoSeguroHasta = Environment.TickCount64 + 5 * 60_000;
        return _trabajoSeguro;
    }

    private int _trabajoSeguroMapa = -1;
    private long _trabajoSeguroHasta;
    private bool _trabajoSeguro;

    /// <summary>¿Hay quien le venda el arma del camino, cerca o LEJOS? Ver <see cref="HayArmaAlAlcance"/>. Se recalcula al
    /// cambiar de mapa o cada cinco minutos: la búsqueda larga recorre hasta doce mapas, y esto se pregunta en cada vuelta.</summary>
    private bool ArmaAlAlcance(SentidosDelBot sentidos, Func<int, bool> vendeElArma, Func<int, bool> mapaAtiende)
    {
        long ahora = Environment.TickCount64;
        if (sentidos.Mapa == _armaAlAlcanceMapa && ahora < _armaAlAlcanceHasta) return _armaAlAlcance;
        _armaAlAlcanceMapa = sentidos.Mapa;
        _armaAlAlcanceHasta = ahora + 5 * 60_000;
        return _armaAlAlcance = HayArmaAlAlcance(_entorno.Mapas, sentidos.Mapa, sentidos.Posicion,
            vendeElArma, mapaAtiende, Pisable(sentidos), PasaSinPeligro(sentidos, NingunMapa));
    }

    private int _armaAlAlcanceMapa = -1;
    private long _armaAlAlcanceHasta;
    private bool _armaAlAlcance;

    /// <summary>¿Hay quien le venda la ropa del camino, cerca o lejos? Como <see cref="ArmaAlAlcance"/>, con su propia memoria.</summary>
    private bool RopaAlAlcance(SentidosDelBot sentidos, Func<int, bool> vendeRopa, Func<int, bool> mapaAtiende)
    {
        long ahora = Environment.TickCount64;
        if (sentidos.Mapa == _ropaAlAlcanceMapa && ahora < _ropaAlAlcanceHasta) return _ropaAlAlcance;
        _ropaAlAlcanceMapa = sentidos.Mapa;
        _ropaAlAlcanceHasta = ahora + 5 * 60_000;
        return _ropaAlAlcance = HayArmaAlAlcance(_entorno.Mapas, sentidos.Mapa, sentidos.Posicion,
            vendeRopa, mapaAtiende, Pisable(sentidos), PasaSinPeligro(sentidos, NingunMapa));
    }

    private int _ropaAlAlcanceMapa = -1;
    private long _ropaAlAlcanceHasta;
    private bool _ropaAlAlcance;

    /// <summary>¿Le falta alguna herramienta de su oficio? Ver <see cref="HerramientaQueLeFalta"/>.</summary>
    private bool LeFaltaLaHerramienta(SentidosDelBot sentidos) => HerramientaQueLeFalta(sentidos) != 0;

    /// <summary>¿Es botín? Todo lo que apareció durante la sesión menos las pociones y el oro. Lo que lleva
    /// puesto ya lo descarta la mochila.</summary>
    private bool EsBotin(SentidosDelBot sentidos, short obj)
    {
        // LA BOTELLA NO SE VENDE: es el agua gratis del que se queda sin plata. Ver `TomarDelAguaAsync`.
        if (EsBotella(obj) || EsBarcoPropio(sentidos, obj)) return false;
        // LAS ROJAS QUE HACEN FALTA PARA EL ARMA ESENCIAL SÍ: ver `PocionesParaElArma`. Antes que lo de casa, porque las suyas lo son.
        if (PocionesParaLoEsencial(sentidos, obj) > 0) return true;
        // LO QUE TRAJO DE CASA NO SE VENDE. La regla anterior era por descarte —todo lo que no fuera poción,
        // comida, bebida ni oro— y con eso el bot le ofrecía al mercader su propia arma: medido en los
        // `.chr`, terminaban peleando con el martillo en la mochila. Acá se invierte: se vende lo que
        // APARECIÓ durante la sesión, que es exactamente el botín.
        // LA HERRAMIENTA DEL OFICIO TAMPOCO. Se compra a mitad de sesión, así que no está en lo que trajo de
        // casa — y a un salto de la cuna, en el mapa 20, el Vendedor General compra de todo, herramientas
        // incluidas. Sin esto, la caña recién pagada caía desequipada en la mochila y, en cuanto vencía el
        // enfriamiento de compras, el bot se la volvía a vender: doscientas monedas de caza tiradas por una
        // regla de "qué es botín".
        // LO QUE SACÓ DE SU OFICIO SÍ SE VENDE, aunque venga de otra sesión. `_traidoDeCasa` es una foto de la mochila
        // al entrar, así que el pescado de la sesión anterior quedaba "de casa" y no se vendía nunca: medido, una
        // Pescadora que entró con 135 pargos, llegó a 158, y en toda la corrida no salió una sola vez a vender. La
        // comida que necesita la sigue guardando la reserva.
        // Y EN EL POZO, LO DE CASA TAMBIÉN (`EnElPozo`). Sin plata y sin nada que comer o tomar la energía no vuelve y no
        // se puede cazar para salir: dos bots quedaron así corrida tras corrida, con el hambre y la sed en cero y en la
        // mochila una Runa del kit de valor 100, que el Vendedor General del mapa 20 —a un salto de la cuna— paga 33,
        // cuando la comida y la bebida cuestan del orden de una moneda cada diez puntos. Lo de novato, las pociones y lo
        // que no vale nada siguen afuera (abajo), y lo puesto ya lo descarta la mochila.
        bool enElPozo = EnElPozo(PlataDe(sentidos), SinNadaQueComer(sentidos), SinNadaQueTomar(sentidos));
        // EL MERCADO DEL OFICIO ADMINISTRA SU RESERVA, salvo la leña del Leñador que pasa de `LenaQueGuardaElLenador`: ésa va al mercader.
        // Y LAS PIELES DE MÁS DE `PielesQueGuarda`, también al mercader. El Sastre no vende ninguna de las tres: cose con todas.
        if (EsInsumoMetalurgico(obj) || (EsProduccionMetalurgica(obj)
            && !(EsLenaParaVender(obj) && sentidos.CuantoTiene(i => i == obj) > LenaQueGuardaElLenador)
            && !(EsPielParaVender(obj) && sentidos.CuantoTiene(i => i == obj) > PielesQueGuarda))) return false;
        if (_clase == ClaseSastre && EsPielDeSastre(obj)) return false;
        // SALVO LO QUE SU CLASE NO PUEDE USAR: botín de otra sesión que quedó "de casa" y le llena la mochila. Ver `SuClaseNoLoUsa`.
        if ((_traidoDeCasa.Contains(obj) && obj != ProductoDeSuOficio && !EsCosturaParaElMercader(obj) && !enElPozo && !SuClaseNoLoUsa(obj))
            || EsHerramientaDeSuOficio(obj))
            return false;
        // NI LA MONTURA: se compra a mitad de sesión, así que no está en lo que trajo de casa, y vale 280.000. Medido en la ronda 110:
        // los cuatro que volvieron de Tiama con la suya la pusieron en subasta al minuto. Ver `IrPorLaMonturaAsync`.
        // SALVO EN EL POZO: es lo único que vale de verdad, y sin comer no la va a usar.
        if (EsMontura(obj) && !enElPozo) return false;
        // NI LO QUE JUNTA PARA FABRICAR: la leña del Carpintero o la piel del Sastre aparecen durante la sesión como
        // cualquier botín, y vendiéndolas no fabricaría nunca.
        if (obj == InsumoDeSuOficio && obj != 0) return false;
        var o = _entorno.Datos.Obj(obj);
        // LA COMIDA Y LA BEBIDA DEL BOTÍN SÍ SE VENDEN, y era lo único que tenían. En el Dungeon Newbie —donde
        // nace TODO personaje— las criaturas que un recién nacido puede matar dan CERO oro: murciélagos,
        // serpientes, gallinas y gallos. El escorpión da 3 y recién se le anima en nivel 2; el lobo da 50 y
        // hay que llegar a nivel 10. Pero las siete gallinas y los cinco gallos sueltan un Pollo cada uno con
        // probabilidad 100 y el Pollo vale 7, y el mercader de Comidas está a doce pasos de la baldosa de
        // nacimiento, en un mapa que atiende. O sea que los doscientos de la herramienta están ahí, en unos
        // treinta pollos, y con la comida en la lista de "no se vende" el bot los pisaba y seguía de largo:
        // el oro cerraba cada corrida en CERO y el oficio no arrancaba nunca.
        //
        // Vender el pollo y quedarse las manzanas no es una excepción: lo que come salió del kit de novato y
        // ya lo protege `_traidoDeCasa`, que son otros números de objeto. Las pociones sí quedan afuera,
        // porque son de lo que depende para no morirse, y lo de novato porque el mercader no lo acepta
        // (VB6 Comercio.bas:120) y encima `SalePrice` lo paga a cero.
        // Y LO QUE NO VALE NADA TAMPOCO. Con `Valor=0` el mercader lo paga a cero, y dejarlo como botín tenía un
        // costo escondido: la mochila nunca se vaciaba de "cosas para vender", así que el bot tenía siempre un
        // motivo para salir de compras. Medido: un Gladiador con 96 Anillos del Bardo encima, que pagan cero.
        // Y DE LA COMIDA Y LA BEBIDA, SÓLO LO QUE SOBRA. El pollo que se compró y el que soltó una gallina son el
        // mismo objeto, así que sin reserva el bot vendía a dos lo que acababa de pagar siete, y volvía a comprar.
        // Medido: un bot que gastó cuatro de sus cinco monedas en dos tartas y en el viaje siguiente las vendió por
        // una. Se vende lo que pasa de la reserva, y por debajo sólo en un apuro: sin una gota encima, con la sed
        // en cero y sin plata para el agua, la comida se cambia por agua (y al revés). Y LA RESERVA ES LO MISMO QUE SE
        // COMPRA (`ComidaQueSeLleva`): con 400 contra los 2000 que se lleva desde el 13, vendía todo lo que pasaba de 400 y
        // lo volvía a comprar en la misma visita. Medido en `tardeN6`, `N8` y `N10` (03/10): Milo, Paladín de nivel 23 que
        // entra sin comida, se quedaba frente al de Comidas de Illiandor (o del 815) la corrida entera, perdiendo unas 820
        // monedas por minuto y terminando con 6 o 27 pollos, sin salir nunca a cazar.
        if (o is { IsFood: true }
            && !SobraOSeCambia(sentidos, ComidaPropia, obj, ComidaQueSeLleva(sentidos.Nivel),
                               SinNadaQueTomar(sentidos) && PlataDe(sentidos) < MonedasDeApuro)) return false;
        if (o is { IsDrink: true }
            && !SobraOSeCambia(sentidos, BebidaPropia, obj, BebidaQueSeLleva(sentidos.Nivel),
                               SinNadaQueComer(sentidos) && PlataDe(sentidos) < MonedasDeApuro)) return false;
        // Y LO MEJOR QUE TIENE DE CADA CLASE DE EQUIPO TAMPOCO: ver `EsLoMejorQueTieneDeEsaClase`. Sin esto el bot
        // vendía la armadura que acababa de comprar —o la que se le desequipó al morir— y la recompraba en el mismo
        // segundo, perdiendo dos tercios del valor en cada vuelta.
        if (o is not null && LoPuedeUsar(o, sentidos.Nivel)
            && QueSePone.Any(esDeEso => esDeEso(o)
                             && EsLoMejorQueTieneDeEsaClase(ValorDeCombate(o), LoMejorQueTiene(sentidos, esDeEso))))
            return false;
        // Y EL ARCO DEL QUE TIRA CON ARCO: ver `LeFaltaElArco`. No es de los `QueSePone`, así que nada lo protegía.
        if (o is { IsBow: true } && TiraConArco(_clase)) return false;
        return o is not null && !o.IsPotion && !o.IsGold && !o.IsNewbie && o.Value > 0;
    }

    /// <summary>¿ESE mercader se lo compra? Tiene que ser botín, el gremio tiene que aceptar ese tipo de
    /// objeto —o comprar de todo— y no puede estar anotado como ya rechazado por ese mismo gremio.</summary>
    private bool LeVendeA(SentidosDelBot sentidos, int tipoDeMercader, short obj) =>
        EsBotin(sentidos, obj)
        && _entorno.Datos.Obj(obj) is { } o
        && (tipoDeMercader == o.ObjType || tipoDeMercader == TipoItemsCualquiera)
        && !_noLoCompran.Contains((tipoDeMercader, obj));

    /// <summary>VB6 <c>otCualquiera</c> (Declares.bas:498): el mercader que compra de todo. Lo traen cinco.</summary>
    private const int TipoItemsCualquiera = 1000;

    /// <summary>Lo que tenía encima al entrar al mundo. Se anota una vez por sesión.</summary>
    private readonly HashSet<short> _traidoDeCasa = new();

    /// <summary>Lo que ya se probó vender y ese tipo de mercader no quiso. Es por bot y sobrevive a la
    /// sesión: lo que no le compra un herrero tampoco se lo compra otro herrero, porque los dos miran el
    /// mismo <c>TipoItems</c>.</summary>
    private readonly HashSet<(int TipoDeMercader, short Obj)> _noLoCompran = new();

    /// <summary>Qué acepta comprar ese mercader (<c>TipoItems</c>). Es lo que hace que el rechazo se anote
    /// contra el gremio y no contra el objeto.</summary>
    private int TipoDeMercader(short ficha) => _entorno.Datos.Npc(ficha)?.TipoItems ?? 0;

    /// <summary>Cuándo puede volver a una tienda.</summary>
    private long _proximaCompra;

    /// <summary>Búsquedas de tienda seguidas sin ninguna a la que se llegue caminando.</summary>
    private int _tiendasSinCamino;

    private bool EsPocionDeVida(short obj) => _entorno.Datos.Obj(obj) is { IsPotion: true, SubType: 3 };

    // LO QUE SALE DEL INVENTARIO Y SE PREGUNTA EN CADA PASO: las pociones de vida y las que curan el veneno. Se recuenta sólo si
    // cambió algo de lo que recibe (SentidosDelBot.Version); la regla de cada poción depende nada más que de la data.
    private SentidosDelBot? _pocionesDe;
    private long _pocionesVersion;
    private int _pocionesDeVida, _antidotos;

    private void PocionesAlDia(SentidosDelBot s)
    {
        long version = s.Version;
        if (ReferenceEquals(_pocionesDe, s) && _pocionesVersion == version) return;
        _pocionesDeVida = s.CuantoTiene(EsPocionDeVida);
        _antidotos = s.CuantoTiene(EsPocionQueCuraElVeneno);
        _pocionesDe = s;
        _pocionesVersion = version;
    }

    /// <summary>Cuántas pociones de vida lleva.</summary>
    internal int PocionesDeVida(SentidosDelBot s) { PocionesAlDia(s); return _pocionesDeVida; }

    /// <summary>Cuántas pociones que curan el veneno lleva.</summary>
    internal int AntidotosDe(SentidosDelBot s) { PocionesAlDia(s); return _antidotos; }

    /// <summary>La poción azul: maná (SubTipo 4).</summary>
    private bool EsPocionDeMana(short obj) => _entorno.Datos.Obj(obj) is { IsPotion: true, SubType: 4 };

    private int PocionDeManaPropia(short obj) => CuentaComoPropio(obj) && EsPocionDeMana(obj) ? 1 : 0;

    /// <summary>
    /// LAS POCIONES AZULES EN VEZ DE MEDITAR: con el maná bajo, se toman de a una (al ritmo de las de vida) hasta llegar a
    /// <see cref="MeditaHasta"/> o hasta <see cref="PocionesDeManaSeguidas"/>, en vez de sentarse. Devuelve si tomó alguna.
    ///
    /// <para>Medido en las rondas 68 y 69 (14/10): los bots no compraban ni tomaban pociones de maná, y los que pelean con hechizos
    /// porque el arma les saca menos (Bruma, Rufo, Hilda, Nadia) se sentaban a meditar de 50 a 75 segundos por cada Zombi: el servidor
    /// devuelve unos 4 a 8 de maná por segundo meditando, y cada azul unos 36 a nivel 24 (Potions.cs). Cuestan 25 monedas, y un Zombi
    /// da 1750 de oro.</para>
    /// </summary>
    private async Task<bool> TomarPocionesDeManaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        int tomadas = 0;
        while (tomadas < PocionesDeManaSeguidas && sentidos.Mana < MeditaHasta && sentidos.Vivo && !HayAmenazaAlRecuperarMana(sentidos)
               && sentidos.CuantoTiene(EsPocionDeMana) > 0 && Usar(transporte, sentidos, o => o is { IsPotion: true, SubType: 4 }))
        {
            tomadas++;
            await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
        }
        return tomadas > 0;
    }

    /// <summary>Cuántas azules quiere llevar el que usa maná, y cuántas toma seguidas como mucho.</summary>
    private const int PocionesDeManaQueQuiere = 100, PocionesDeManaSeguidas = 20;
    private bool EsComida(short obj) => _entorno.Datos.Obj(obj) is { IsFood: true };
    private bool EsBebida(short obj) => _entorno.Datos.Obj(obj) is { IsDrink: true };
    private int PuntosDeComida(short obj) => _entorno.Datos.Obj(obj) is { IsFood: true } o ? o.MinHam : 0;
    private int PuntosDeBebida(short obj) => _entorno.Datos.Obj(obj) is { IsDrink: true } o ? o.MinSed : 0;
    private int UnaSiEsPocion(short obj) => EsPocionDeVida(obj) ? 1 : 0;

    /// <summary>
    /// ¿ESTÁ POR DEJAR DE SER NOVATO? Desde <see cref="NivelesDePreparacion"/> niveles antes del último de novato ya cuenta
    /// como que sí.
    ///
    /// <para>Al pasar <see cref="GameLimits.NewbieMaxLevel"/> el servidor le saca DE UNA todo lo de novato
    /// (<c>QuitarEquipoNovato</c>, prendido en el `Server.ini` que se distribuye), y de los ocho ítems del kit de
    /// nacimiento SIETE son de novato: el mapa, las pociones rojas y las azules, las manzanas, las botellas, el
    /// martillo y el báculo. El que no se preparó se queda sin comer, sin tomar, sin con qué curarse y sin arma en la
    /// misma subida de nivel. Un jugador lo ve venir y va de compras antes.</para>
    ///
    /// <para>Y ANTES QUIERE DECIR ANTES DEL ÚLTIMO NIVEL, no en él. Medido en `hueco2` (29/09, con las tasas en 50): dos bots
    /// subieron al 16 al minuto y medio y a los dos minutos de llegar al 15, sin haber comprado ropa, comida ni bebida; se
    /// quedaron sin energía y los mató un Lobo. En las cuatro corridas de ese día el 15 duró de mediana diez minutos y el más
    /// corto uno; el 13 y el 14, cinco y cuatro de mediana. Con esos dos niveles el viaje al pueblo entra.</para>
    /// </summary>
    public static bool PorDejarDeSerNovato(int nivel) => nivel >= GameLimits.NewbieMaxLevel - NivelesDePreparacion;

    /// <summary>Cuántos niveles antes del último de novato empieza a prepararse para dejar la cuna (ver <see cref="PorDejarDeSerNovato"/>).</summary>
    public const int NivelesDePreparacion = 2;

    /// <summary>
    /// ¿LE FALTA EL ARMA PARA EL CAMINO? Está por dejar de ser novato (<see cref="PorDejarDeSerNovato"/>) y no tiene un arma
    /// propia: la de novato ya no cuenta (<see cref="CuentaComoPropio"/>), y con <c>QuitarEquipoNovato</c> el servidor se la
    /// saca en la subida. Entonces el arma es una necesidad, como la comida para el camino, y no un gusto.
    ///
    /// <para>Pedido del autor (2026-09-27): que se compre un arma al dejar de ser novato. Medido en `oficios20` y `oficios21`:
    /// de los bots que pasaron el nivel 15 uno solo se había comprado un arma; los demás seguían con el Martillo de Piedra, el
    /// Báculo o la Daga de novato (golpe 5, 4 y 2) y de once mil a setenta mil monedas encima. El arma iba con el equipo —lo que
    /// sobra, cuando no falta nada más—, y en el 15 lo primero que falta es la comida y la bebida del camino: el viaje al
    /// herrero llegaba ya en el 16, cuando desde el campo ningún pueblo que le venda se alcanza sin cruzar peligro.</para>
    /// </summary>
    public static bool LeFaltaElArmaDelCamino(int nivel, int mejorArmaPropia) => PorDejarDeSerNovato(nivel) && mejorArmaPropia <= 0;

    /// <summary>
    /// ¿ACABA DE EMPEZAR A PREPARARSE PARA DEJAR DE SER NOVATO (<see cref="PorDejarDeSerNovato"/>)? Entonces el descanso de la
    /// compra anterior —hasta quince minutos, si fue un éxito— no vale: se abastece para el camino (la comida, la bebida, la
    /// ropa y el arma), y los últimos niveles de novato duran poco.
    /// </summary>
    public static bool EmpiezaAAbastecerse(int nivelAntes, int nivelAhora) =>
        !PorDejarDeSerNovato(nivelAntes) && PorDejarDeSerNovato(nivelAhora);

    /// <summary>
    /// ¿EL VIAJE VA POR EL ARMA DEL CAMINO? Cuando le falta, hay quien le venda una que pueda usar y pagar, y ya tiene la
    /// comida, la bebida y la herramienta: se busca con la panza llena, como la herramienta, y antes que las pociones y los
    /// gustos, porque los últimos niveles de novato duran poco. Sin <paramref name="hayUnaAlAlcance"/>, el que no puede usar ninguna de las que se
    /// venden cerca dejaría de comprar todo lo demás.
    /// </summary>
    public static bool PrimeroElArma(bool vaPorElArma, bool hayUnaAlAlcance, bool vaPorComida, bool vaPorBebida,
                                     bool vaPorLaHerramienta, bool vaPorLaRopa = false) =>
        vaPorElArma && hayUnaAlAlcance && !vaPorComida && !vaPorBebida && !vaPorLaHerramienta && !vaPorLaRopa;

    /// <summary>
    /// ¿LE FALTA LA ROPA DEL CAMINO? Está por dejar de ser novato (<see cref="PorDejarDeSerNovato"/>) o ya dejó, y no tiene ropa
    /// de cuerpo propia —la de novato no cuenta, ver <see cref="CuentaComoPropio"/>—. Con <c>QuitarEquipoNovato</c>, prendido en el
    /// <c>Server.ini</c> que se distribuye, el servidor se la saca en el 16, y el DESNUDO NO RECUPERA ENERGÍA
    /// (<see cref="Survival.RecuperaEnergia"/>): sin energía no pelea, y lo que lo ataca lo mata parado. Va con lo esencial, antes
    /// que el arma (<see cref="PrimeroElArma"/>), y sigue valiendo después del 16 para el que quedó desnudo.
    ///
    /// <para>Medido en `salir1` (28/09, 18 bots desde el nivel 1, con el Server.ini de ejemplo): tres de los primeros bots que
    /// pasaron el 16 murieron enseguida con la energía en cero, desnudos —dos de ellos con la comida, la bebida y el arma ya
    /// compradas—. Las corridas anteriores no lo veían: el Server.ini del arnés no traía la clave.</para>
    /// </summary>
    public static bool LeFaltaLaRopaDelCamino(int nivel, bool tieneRopaPropia) => PorDejarDeSerNovato(nivel) && !tieneRopaPropia;

    /// <summary>¿El viaje va por la ropa del camino? Cuando hay quien se la venda y ya tiene la comida, la bebida y la herramienta:
    /// es lo que sigue en el orden de lo esencial, antes que el arma.</summary>
    public static bool PrimeroLaRopa(bool hayUnaAlAlcance, bool vaPorComida, bool vaPorBebida, bool vaPorLaHerramienta) =>
        hayUnaAlAlcance && !vaPorComida && !vaPorBebida && !vaPorLaHerramienta;

    /// <summary>¿Tiene ropa de cuerpo propia, puesta o en la mochila, que se pueda poner? La de novato no cuenta desde el último
    /// nivel de novato (<see cref="CuentaComoPropio"/>).</summary>
    private bool TieneRopaPropia(SentidosDelBot sentidos)
    {
        foreach (byte ranura in sentidos.RanurasOcupadas())
        {
            short obj = sentidos.QueHayEn(ranura);
            if (_entorno.Datos.Obj(obj) is { IsArmor: true } o && LoPuedeUsar(o, sentidos.Nivel) && CuentaComoPropio(obj))
                return true;
        }
        return false;
    }

    /// <summary>
    /// ¿Eso cuenta COMO PROPIO para decidir qué comprar? Lo de novato deja de contar cuando está por perderlo.
    ///
    /// <para>Es sólo para COMPRAR. Para usarlo sigue contando: mientras las tenga, esas pociones se las toma y esas
    /// manzanas se las come — tirarlas sería peor que perderlas.</para>
    /// </summary>
    private bool CuentaComoPropio(short obj) =>
        !PorDejarDeSerNovato(_nivelParaLoNovato) || _entorno.Datos.Obj(obj) is not { IsNewbie: true };

    /// <summary>El nivel que mira <see cref="CuentaComoPropio"/>; se refresca en cada vuelta del ciclo.</summary>
    private int _nivelParaLoNovato;

    /// <summary>Lo mismo que los contadores de al lado, pero mirando SÓLO lo propio: con esto se decide qué comprar.</summary>
    private int PocionPropia(short obj) => CuentaComoPropio(obj) && EsPocionDeVida(obj) ? 1 : 0;

    /// <inheritdoc cref="PocionPropia"/>
    private int AntidotoPropio(short obj) => CuentaComoPropio(obj) && EsPocionQueCuraElVeneno(obj) ? 1 : 0;

    /// <inheritdoc cref="PocionPropia"/>
    private int ComidaPropia(short obj) => CuentaComoPropio(obj) ? PuntosDeComida(obj) : 0;

    /// <inheritdoc cref="PocionPropia"/>
    private int BebidaPropia(short obj) => CuentaComoPropio(obj) ? PuntosDeBebida(obj) : 0;
    private bool SinNadaQueTomar(SentidosDelBot s) => s.ConSed && s.Suma(PuntosDeBebida) == 0;
    private bool SinNadaQueComer(SentidosDelBot s) => s.ConHambre && s.Suma(PuntosDeComida) == 0;

    /// <summary>¿Está en el pozo? Con menos de <see cref="PlataDelPozo"/> y sin nada que comer o tomar: con el hambre o la sed en cero
    /// la energía no vuelve, sin energía no se caza, y sin cazar no hay con qué comprar. Era con menos de lo que cuesta un agua
    /// (<see cref="MonedasDeApuro"/>), y en la base del tester de la 1.1.21 (07/12) Hernán con 6 monedas, Nadia con 5 y Enzo con 11, sin
    /// comida ni préstamo, no vendían lo que traían de antes: con eso no compraban nada y quedaban igual de trabados.</summary>
    public static bool EnElPozo(int oro, bool sinNadaQueComer, bool sinNadaQueTomar) =>
        oro < PlataDelPozo && (sinNadaQueComer || sinNadaQueTomar);

    /// <summary>¿Se puede vender una unidad de esta comida o bebida? Si sobra por encima de la reserva, sí; si no,
    /// sólo cuando hace falta cambiarla por lo otro.</summary>
    private static bool SobraOSeCambia(SentidosDelBot s, Func<short, int> rinde, short obj, int reserva, bool hayApuro) =>
        hayApuro || s.Suma(rinde) - rinde(obj) >= reserva;

    /// <summary>Cuánto vender de una ranura: del botín que no se come ni se toma, todo; de la comida y la bebida,
    /// lo que pasa de la reserva, y en un apuro un par; de las pociones, las justas para el arma esencial.</summary>
    private short CuantoVender(SentidosDelBot s, short obj, short enLaRanura)
    {
        // DE LAS POCIONES, SÓLO LAS QUE HACEN FALTA PARA EL ARMA ESENCIAL: ver `PocionesParaElArma`.
        if (PocionesParaLoEsencial(s, obj) is > 0 and var pociones) return (short)Math.Min(pociones, enLaRanura);
        bool esComida = PuntosDeComida(obj) > 0, esBebida = PuntosDeBebida(obj) > 0;
        if ((!esComida && !esBebida) || enLaRanura <= 1) return enLaRanura;
        Func<short, int> rinde = esComida ? PuntosDeComida : PuntosDeBebida;
        // Contra lo PROPIO, lo mismo que mira la compra (`ReponerAsync` con `ComidaPropia`): lo de novato no se vende ni cuenta para
        // la reserva. Medido en `alto45` (03/10): Elmo, Clérigo de nivel 15 con 98 botellas de novato (2.940 puntos), vendía toda
        // el agua que compraba porque ya pasaba los 2000, y la volvía a comprar: cuatro visitas seguidas, 4.640 monedas.
        int reserva = esComida ? ComidaQueSeLleva(s.Nivel) : BebidaQueSeLleva(s.Nivel);
        int sobran = (s.Suma(esComida ? ComidaPropia : BebidaPropia) - reserva) / rinde(obj);
        return (short)Math.Clamp(sobran > 0 ? sobran : UnidadesDeApuro, 1, enLaRanura);
    }

    /// <summary>Levanta lo que quedó tirado cerca. Es lo primero que hace cualquiera después de matar algo, y
    /// su ausencia se nota: un personaje que mata y sigue de largo dejando el oro en el piso no existe.</summary>
    internal async Task<bool> LevantarBotinAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                                CancellationToken ct)
    {
        // EL BOTÍN QUE QUEDA AL LADO DE LO PELIGROSO NI SE ELIGE (ver `ArrimaAlPeligroAlBotin`). Si se lo eligiera y después se lo cortara,
        // el que seguía más cerca no se miraba mientras el peligro estuviera a la vista. Medido en `early175` (08/10): Petra se cortó 23
        // veces contra el mismo botín, en (75,44).
        // LO MISMO CON LA BALDOSA QUE YA NO SIRVIÓ (`_nadaQueHacerAca`): descartarla después de elegirla dejaba sin mirar el botín que
        // seguía. La baldosa queda anotada cinco minutos (ver `SigueSinServir`).
        var yo = sentidos.Posicion;
        var peligros = LoQueLoHaceHuirALaVista(sentidos);
        short mapa = sentidos.Mapa;
        long ahora = Environment.TickCount64;
        bool SePuedeLevantar(short obj, short cantidad) => ConvieneLevantar(obj, sentidos, cantidad);
        if (sentidos.BotinMasCercano(SePuedeLevantar, baldosa => !SigueSinServir(_nadaQueHacerAca, (mapa, baldosa.X, baldosa.Y), ahora)
                                                                  && BotinNavegable(sentidos, baldosa)
                                                                  && !ArrimaAlPeligroAlBotin(yo, baldosa, peligros),
                                    esOro: obj => _entorno.Datos.Obj(obj)?.IsGold == true,
                                    radio: RadioDeBotin) is not { } botin) return false;

        bool llego = false;
        if (_entorno.Datos.IsWater(mapa, botin.Donde.X, botin.Donde.Y)
            && !await CostaOBotinAsync(transporte, sentidos, botin.Donde, ct))
        {
            _nadaQueHacerAca[(mapa, botin.Donde.X, botin.Donde.Y)] = Environment.TickCount64 + OlvidoDeLaBaldosaMs;
            return false;
        }
        short queHabia = 0, hayAhora = 0;
        for (int intentos = 0; intentos < RadioDeBotin * 2 && !cerrada.IsCompleted; intentos++)
        {
            // NI UN PASO HACIA EL BOTÍN SI LO DEJA AL LADO DE ALGO PELIGROSO (ver `ArrimaAlPeligroAlBotin`): se lo deja en el piso, sin
            // anotar la baldosa, y se vuelve a mirar en la vuelta siguiente. Medido en `early147`: Elmo, Clérigo de nivel 12 en el 208,
            // escapaba del Señor de las sombras, que estaba a cinco baldosas, y caminó a levantar un objeto; un Lobo lo mató unos tres
            // segundos después, con el 87 % de vida al empezar.
            // Parado encima, ver `ArrimaAlPeligroAlBotin`.
            if (ArrimaAlPeligroAlBotin(sentidos.Posicion, botin.Donde, LoQueLoHaceHuirALaVista(sentidos))) return false;
            var (x, y) = sentidos.Posicion;
            int dx = botin.Donde.X - x, dy = botin.Donde.Y - y;
            if (dx == 0 && dy == 0)
            {
                llego = true;
                var actual = sentidos.MontonEnElPiso(botin.Donde);
                if (sentidos.Mapa != mapa || !SePuedeLevantar(actual.Obj, actual.Cantidad)) return false;
                queHabia = actual.Obj;
                transporte.Mandar(Paquete(ClientPacketId.PickUp, _ => { }));
                await Task.Delay(_rng.Next(400, 900), ct);
                hayAhora = sentidos.EnElPiso(botin.Donde);
                break;
            }
            if (await UnPasoHaciaAsync(transporte, sentidos, dx, dy, ct) is var r && r != Paso.Dado)
                return r != Paso.SinConexion;
        }
        if (BaldosaQueNoSirve(llego, queHabia, hayAhora))
            _nadaQueHacerAca[(sentidos.Mapa, botin.Donde.X, botin.Donde.Y)] = Environment.TickCount64 + OlvidoDeLaBaldosaMs;
        return true;
    }

    /// <summary>
    /// ¿QUEDA LA BALDOSA ANOTADA COMO QUE NO SIRVE? Si se llegó, cuando agacharse no levantó nada: la mochila llena, o algo
    /// que el servidor no deja levantar. <b>Y SI NO SE LLEGÓ, SIEMPRE.</b>
    ///
    /// <para>El paso hacia el botín es codicioso, así que cualquier pared en el medio deja la baldosa inalcanzable. Sin
    /// anotarla, la vuelta siguiente elige el MISMO botín —es el más cercano— y vuelve a gastar los mismos
    /// <see cref="RadioDeBotin"/> por dos pasos sin llegar, para siempre. Medido con la sonda del ciclo: levantar botín se
    /// llevó el 63 % del tiempo de ocho bots en veinticinco minutos, con el tiempo por vuelta clavado por bot —3,9 s los de
    /// ritmo bajo, 5,9 s los de ritmo alto—, que es la firma de una cuenta de pasos fija y no de una distancia que varía. Un
    /// Gladiador terminó la corrida en nivel 1, con cero de experiencia y cero de oro, después de 198 vueltas.</para>
    /// </summary>
    public static bool BaldosaQueNoSirve(bool llego, short habiaAntes, short hayAhora) => !llego || habiaAntes == hayAhora;

    /// <summary>
    /// ¿Es algo que se pueda levantar? El servidor manda como "objeto del piso" lo tirado Y LAS PUERTAS
    /// (ModAreas: el decorado fijo no viaja, pero las puertas sí, para que se sepa si están abiertas).
    ///
    /// <para>Sin este filtro el bot trataba a cada puerta del pueblo como botín: caminaba hasta ella, se
    /// agachaba, no levantaba nada, y volvía a empezar. Medido: ocho bots con oro en CERO después de nueve
    /// minutos, porque ninguno llegó nunca a un botín de verdad.</para>
    /// </summary>
    internal bool ConvieneLevantar(short obj, SentidosDelBot s, short cantidad = 1)
    {
        if (obj <= 0 || _loQueTiro.Contains(obj) || _entorno.Datos.Obj(obj) is not { } o || !SeLevantaDelPiso(o)) return false;
        if (o.IsMagicItem && o.Value == 0)
        {
            int valor = PuntajeMagico(o, _clase);
            if (cantidad != 1 || valor == 0 || _noSeLoPone.Contains(obj) || !LoPuedeUsar(o, s.Nivel)) return false;
            return s.CuantoTiene(i => _entorno.Datos.Obj(i) is { IsMagicItem: true } otro
                && !_noSeLoPone.Contains(i) && LoPuedeUsar(otro, s.Nivel) && PuntajeMagico(otro, _clase) >= valor) == 0;
        }
        if (MaterialDeTransformacion(o))
            return SePuedeRepublicar(obj) && !_publicadas.Contains(obj)
                && cantidad > 0 && cantidad + s.CuantoTiene(i => i == obj) <= TopeDeMaterial(_clase)
                && s.RanurasOcupadas().Count < GameLimits.MaxInventorySlots - 2;
        return !NoValeLaPenaLevantarlo(obj);
    }

    internal byte? MagicoParaPoner(SentidosDelBot s) => MejorParaPoner(s, o => o.IsMagicItem);

    // El nombre del anillo no siempre coincide con lo que sube. El del Bardo suma Tácticas.
    public static int PuntajeMagico(ObjInfo o, byte clase)
    {
        if (!o.IsMagicItem || o.CuantoAumento <= 0) return 0;
        int prioridad = o.EfectoMagico switch
        {
            2 when o.QueAtributo == GameLimits.AttrAgilidad => 4,
            2 when o.QueAtributo == GameLimits.AttrFuerza => 3,
            2 when o.QueAtributo == GameLimits.AttrCarisma => clase is ClaseDruida or GameLimits.ClaseBardo ? 3 : 1,
            3 when o.QueSkill == GameLimits.SkillTacticas => 2,
            3 when o.QueSkill == GameLimits.SkillMagia && clase is GameLimits.ClaseMago or GameLimits.ClaseClerigo
                or GameLimits.ClaseNigromante or GameLimits.ClaseBardo or ClaseDruida => 5,
            3 when o.QueSkill == GameLimits.SkillMineria && clase == ClaseMinero => 5,
            3 when o.QueSkill == GameLimits.SkillTalar && clase == ClaseLenador => 5,
            3 when o.QueSkill == GameLimits.SkillArmas && clase is GameLimits.ClaseGuerrero or GameLimits.ClasePaladin
                or GameLimits.ClaseAsesino or GameLimits.ClaseMercenario => 4,
            3 when o.QueSkill == GameLimits.SkillWrestling && clase == GameLimits.ClaseGladiador => 4,
            6 when Combat.BonoDelItemMagico(o, true) > 0 => 5,
            _ => 0,
        };
        return prioridad == 0 ? 0 : prioridad * 100 + Math.Min(o.CuantoAumento, 99);
    }

    public static bool MaterialDeTransformacion(ObjInfo? o) =>
        o is { ObjType: 47, Subastable: true, IsNewbie: false, NoSeTira: false };

    // Una reserva para el druida y un lote chico para el Centro, sin llenar la mochila.
    public static int TopeDeMaterial(byte clase) => clase == ClaseDruida ? 4 : 3;
    public static int LoteDeMaterial(byte clase, int cantidad) => Math.Clamp(cantidad - (clase == ClaseDruida ? 1 : 0), 0, 3);

    /// <summary>
    /// LO QUE TIRARÍA PARA HACER LUGAR NI SE LEVANTA: lo que no vale nada y no le sirve (<see cref="EsParaTirar"/>, con su oficio y lo que
    /// se podría poner a su nivel). Se levantaba igual y se tiraba recién con la mochila llena. En la base del tester del 28/11 Elmo
    /// cargaba 3.422 Anillos del Bardo, que el mercader paga a cero; y cada agachada en un mapa inseguro es tiempo quieto al lado de lo
    /// que mató: en las rondas 117 a 127, el 15 % de las muertes tenía como última acción levantar o tirar botín.
    /// </summary>
    private bool NoValeLaPenaLevantarlo(short obj) =>
        _entorno.Datos.Obj(obj) is { } o
        && EsParaTirar(o, obj == InsumoDeSuOficio || EsHerramientaDeSuOficio(obj) || EsInsumoMetalurgico(obj) || EsProduccionMetalurgica(obj),
                       SeLoPodriaPoner(o, (short)Math.Max(1, _miNivel)));

    /// <summary>¿Se lo podría poner a ese nivel? Lo de <see cref="QueSePone"/> y, para el que tira con arco, el arco, que
    /// <see cref="QueSePone"/> deja afuera (el arma de ahí es la de golpe).</summary>
    private bool SeLoPodriaPoner(ObjInfo o, short nivel) =>
        (PuntajeMagico(o, _clase) > 0 || QueSePone.Any(esDeEso => esDeEso(o)) || (o.IsBow && TiraConArco(_clase))) && LoPuedeUsar(o, nivel);

    /// <summary>
    /// HACER LUGAR EN LA MOCHILA LLENA: tira una cosa que no vale nada y no le sirve (<see cref="EsParaTirar"/>), y no la vuelve a
    /// levantar. Con las 25 ranuras ocupadas el servidor rechaza toda compra que no se apile (`FindSlotFor` en `HandleCommerceBuy`),
    /// y el bot no se enteraba: viajaba, no compraba y volvía a salir.
    ///
    /// <para>Medido en `alto45` y `alto46` (03/10): Hilda, Druida de nivel 14 con la plata para la Daga +2 y la +3, fue cinco o seis veces
    /// al Herrero Armas del 815 y volvió con las manos vacías, cazando sin arma unos trece minutos, hasta que en el 16 el servidor
    /// le sacó el kit de novato y le hizo lugar. Llevaba tres anillos de botín y una Pluma de Águila, que no valen nada. En los 184
    /// logs con la sonda del arma: 129 compras fallidas con la plata para pagarlas, todas de ella, en 23 corridas.</para>
    /// </summary>
    private async Task<bool> HacerLugarAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        if (Environment.TickCount64 < _proximoLugar) return false;
        var ocupadas = sentidos.RanurasOcupadas();
        // El servidor no tira en medio de un comercio ni sobre otra cosa (VB6 Protocol.bas:2021 y el 262).
        if (ocupadas.Count < GameLimits.MaxInventorySlots || sentidos.Comerciando || sentidos.EnElPiso(sentidos.Posicion) != 0)
            return false;
        foreach (byte ranura in ocupadas)
        {
            short obj = sentidos.QueHayEn(ranura);
            if (sentidos.EstaPuesto(ranura) || _entorno.Datos.Obj(obj) is not { } o
                || (MaterialDeTransformacion(o) && (_clase == ClaseDruida || ParaPublicar(sentidos, obj)))
                || !EsParaTirar(o, obj == InsumoDeSuOficio || EsHerramientaDeSuOficio(obj) || EsInsumoMetalurgico(obj) || EsProduccionMetalurgica(obj),
                                SeLoPodriaPoner(o, sentidos.Nivel))) continue;
            _loQueTiro.Add(obj);
            transporte.Mandar(Paquete(ClientPacketId.Drop, w => w.WriteByte(ranura).WriteLong(short.MaxValue)));
            await Task.Delay(_rng.Next(400, 900), ct);
            // Si no se fue (el piso no lo dejó), no se insiste en cada vuelta.
            _proximoLugar = Environment.TickCount64 + (sentidos.QueHayEn(ranura) == obj ? EsperaSiNoTiraMs : 0);
            return true;
        }
        // Y SI LE FALTAN LAS DE ATRIBUTO, EL BOTÍN QUE MENOS VALE: ver `BotinParaHacerLugar`.
        if (LeFaltanLasDeAtributo(sentidos) && BotinParaHacerLugar(sentidos) is { } tirar)
        {
            short obj = sentidos.QueHayEn(tirar);
            _loQueTiro.Add(obj);
            transporte.Mandar(Paquete(ClientPacketId.Drop, w => w.WriteByte(tirar).WriteLong(short.MaxValue)));
            await Task.Delay(_rng.Next(400, 900), ct);
            _proximoLugar = Environment.TickCount64 + (sentidos.QueHayEn(tirar) == obj ? EsperaSiNoTiraMs : 0);
            return true;
        }
        _proximoLugar = Environment.TickCount64 + EsperaSiNoTiraMs;
        return false;
    }

    /// <summary>
    /// ¿Eso se tira para hacer lugar? Lo que no vale nada (el mercader lo paga a cero, así que no es botín: ver <see cref="EsBotin"/>)
    /// y no le sirve: ni lo de novato (el servidor no deja tirarlo, VB6 InvUsuario.bas:440, y se va solo en el 16), ni lo que no se
    /// tira (<c>Destruir=1</c>), ni lo que come, toma o se cura, ni el insumo o la herramienta de su oficio, ni lo que se podría
    /// poner, ni las llaves, la munición, los barcos o las monturas. Quedan los anillos y las plumas del botín.
    /// </summary>
    public static bool EsParaTirar(ObjInfo o, bool esDeSuOficio, bool seLoPodriaPoner) =>
        o.Value <= 0 && !o.IsNewbie && !o.NoSeTira && !o.IsPotion && !o.IsFood && !o.IsDrink && !o.IsGold && !o.IsKey
        && !o.IsAmmo && !o.IsBoat && !o.IsMount && !esDeSuOficio && !seLoPodriaPoner;

    /// <summary>Lo que tiró para hacer lugar: no se vuelve a levantar.</summary>
    private readonly HashSet<short> _loQueTiro = new();

    private long _proximoLugar;
    private const int EsperaSiNoTiraMs = 60_000;

    /// <summary>
    /// La regla de <see cref="ConvieneLevantar"/> sobre el objeto solo, que es la del servidor al levantar: `Agarrable` distinto de 1
    /// (<see cref="ObjInfo.IsPickable"/>, VB6 InvUsuario.bas:619). El decorado fijo también viaja como objeto del piso, y no sólo
    /// las puertas: los Teleports de la cuna están encima de las salidas. Medido en `normal2`: una Pescadora de nivel 1 pasó
    /// veinticuatro de treinta minutos sin matar nada y terminó al lado del Teleport de (66,74) de la cuna, que es la salida al
    /// 208. `LevantarBotinAsync` camina hacia lo que ve a levantar y sólo anota la baldosa inútil al agacharse encima: con el paso
    /// a la salida sin entrar, devolvía que hizo algo en cada vuelta.
    /// </summary>
    public static bool SeLevantaDelPiso(ObjInfo? o) => o is not null && !o.IsDoor && o.IsPickable;

    /// <summary>Baldosas donde ya se agachó y no levantó nada, con hasta cuándo no se las vuelve a elegir.</summary>
    private readonly Dictionary<(short Mapa, byte X, byte Y), long> _nadaQueHacerAca = new();

    /// <summary>
    /// ¿LA BALDOSA SIGUE ANOTADA COMO QUE NO SIRVE? Hasta que pasa <see cref="OlvidoDeLaBaldosaMs"/> desde que se la anotó: después vuelve
    /// a valer, por si cayó otro botín ahí. DECIDIDO POR EL AUTOR (09/10): antes quedaba anotada toda la sesión, de 20 a 90 minutos.
    /// </summary>
    public static bool SigueSinServir(IReadOnlyDictionary<(short Mapa, byte X, byte Y), long> anotadas, (short Mapa, byte X, byte Y) baldosa,
                                      long ahora) =>
        anotadas.TryGetValue(baldosa, out long hasta) && ahora < hasta;

    /// <summary>Cuánto queda anotada una baldosa que no sirvió: ver <see cref="SigueSinServir"/>.</summary>
    public const long OlvidoDeLaBaldosaMs = 5 * 60_000;

    /// <summary>
    /// TRABAJAR EL OFICIO: pescar, talar o minar. Devuelve si se ocupó de esto.
    ///
    /// <para>La secuencia es la del cliente: se equipa la herramienta —el servidor decide QUÉ oficio se está
    /// ejerciendo por la herramienta que llevás puesta, no por lo que diga el paquete—, se manda
    /// <c>Work</c> con la skill, el servidor contesta pidiendo el objetivo, y se marca la baldosa con
    /// <c>WorkLeftClick</c>. Ese clic ARRANCA la faena, igual que el doble clic de un jugador, y el servidor junta de a
    /// una vuelta por intervalo mientras el bot se quede ahí; caminar la corta. Los clics que siguen la mantienen
    /// prendida si algo la cortó (la energía, por ejemplo), pero ya no cobran por su cuenta.</para>
    ///
    /// <para>Sólo lo hacen las tres clases que tienen oficio, y sólo si ya consiguieron la herramienta —que
    /// ninguna trae de nacimiento y hay que ir a comprar—. Es lo que hace que un Pescador se distinga de un
    /// Guerrero mirándolo, en vez de ser el mismo bot con otro nombre de clase.</para>
    /// </summary>
    private async Task<bool> TrabajarAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                           CancellationToken ct)
    {
        short herramienta = HerramientaDeSuOficio;
        // Para juntar alcanza con la herramienta de juntar: al Druida sin la Olla todavía le sirven las raíces.
        if (herramienta == 0 || sentidos.CuantoTiene(obj => obj == herramienta) == 0) return false;
        // EL CARPINTERO CON PLATA NO TALA: la compra (ver `CarpinteroCompraLaLena`).
        if (CarpinteroCompraLaLena(sentidos)) return false;
        // CON LA ESCOLTA AL LADO SALE YA, aunque le toque esperar: ver `EscoltaCerca`.
        if (Environment.TickCount64 < _proximaFaena && !EscoltaCerca(sentidos)) return false;
        if (MineroTieneReserva(sentidos)) return false;
        // EL QUE JUNTA PARA FABRICAR NO JUNTA DE MÁS: un acierto de tala da de diez a treinta leñas y la cuchara gasta dos, así
        // que sin tope el Carpintero se pasaría la vida talando. Con la reserva hecha, lo que falta es fabricar —o subir de
        // nivel para destrabar la receta siguiente—, y mientras tanto sale a cazar como cualquiera.
        if (InsumoDeSuOficio != 0 && sentidos.CuantoTiene(obj => obj == InsumoDeSuOficio) >= InsumoQueGuardaDe(sentidos)) return false;
        if (sentidos.Fuelle < FuelleMinimo) return false;   // trabajar cuesta energía

        byte skill = SkillDeSuOficio;
        bool agua = skill == GameLimits.SkillPesca;
        Func<int, bool>? recurso = RecursoDeSuOficio(sentidos);

        // ¿Hay dónde trabajar acá cerca? Si no, se viaja hasta donde haya.
        // Y SÓLO DONDE NO SE MATA A LA GENTE: nada de mapas pk. Medido: un Minero de nivel 5 al que se mandaba a la mina
        // del mapa 33, a cinco mapas, cruzando zonas pk con gladiadores que pegan 282 y trece lobos, murió al menos dos
        // veces en veinte minutos y perdió los dos piquetes, que se caen al morir. Todas las minas del mundo están en
        // mapas pk; el agua y los árboles de la cuna, no.
        var sirve = MapaParaSuFaena(sentidos);
        var punto = sirve(sentidos.Mapa)
            ? _entorno.Mapas.DondeTrabajar(sentidos.Mapa, sentidos.Posicion, RadioDeFaena, agua, recurso) : null;
        // Y SI VIAJÓ A OTRO MAPA PARA TRABAJAR, SE QUEDA: ver `TandasAlViajar`.
        bool viajo = false;
        if (punto is null)
        {
            var segura = _entorno.Mapas.DondeSeTrabaja(sentidos.Mapa, agua, recurso, sentidos.Posicion, sirve, CruzaSinPeligro(sentidos),
                _clase == ClaseMinero ? SaltosDelOficio : Navegante.TopeDeMapas);
            // SIN MINA SEGURA, LA DE CUALQUIER MAPA INSEGURO, PERO ACOMPAÑADO: ver `MinaConEscolta` y `EscoltaCerca`.
            var acompanado = segura is null && EscoltaCerca(sentidos) ? MinaConEscolta(sentidos) : null;
            if ((segura ?? acompanado) is not { } lejos)
            {
                // Y SI YA LA PIDIÓ, LA ESPERA donde está: ver `EsperaLaEscolta`.
                if (segura is null && EsperaLaEscolta(sentidos)) { await QuedarseAsync(sentidos, _rng.Next(1_500, 3_000), ct); return true; }
                // Y SI LA HAY CON ESCOLTA, LA PIDE: la vuelta que sigue sale, si el que aceptó ya está al lado.
                if (segura is null && MinaConEscolta(sentidos) is { } conEscolta && PedirEscolta(transporte, sentidos, conEscolta.Mapa))
                { await Task.Delay(_rng.Next(1_500, 3_000), ct); return true; }
                PostergarFaena(); return false;
            }
            // A LA MINA, ACOMPAÑADO: ver `PedirEscolta`. La vuelta que sigue sale, y el que aceptó ya lo sigue.
            if (acompanado is null && PedirEscolta(transporte, sentidos, lejos.Mapa)) { await Task.Delay(_rng.Next(1_500, 3_000), ct); return true; }
            if (!await IrHastaAsync(transporte, sentidos, lejos.Mapa, lejos.X, lejos.Y, cerrada, ct,
                topeDeMapas: Math.Max(Navegante.TopeDeMapas, lejos.Saltos))) { PostergarFaena(); return true; }
            viajo = lejos.Saltos > 0;
            punto = _entorno.Mapas.DondeTrabajar(sentidos.Mapa, sentidos.Posicion, RadioDeFaena, agua, recurso);
            if (punto is null) { PostergarFaena(); return true; }
        }

        // La herramienta va PUESTA, y equiparla es un interruptor: sólo se manda si no la lleva.
        if (sentidos.EnLaMochila(obj => obj == herramienta) is { } enMochila)
        {
            transporte.Mandar(Paquete(ClientPacketId.EquipItem, w => w.WriteByte(enMochila.Ranura)));
            await Task.Delay(_rng.Next(400, 900), ct);
        }

        // CUÁNTO HAY QUE ACERCARSE, y no es lo mismo para los tres.
        //
        // Pescar no tiene tope de distancia: al servidor le alcanza con que la baldosa tenga agua y caiga en
        // la ventana de visión. Pero MINAR y TALAR exigen DOS baldosas contadas en Manhattan —"Estás demasiado
        // lejos"— y el bot se acercaba a seis: para el Minero y el Leñador el clic se rechazaba SIEMPRE, y las
        // doce faenas de la tanda se perdían contra ese aviso.
        //
        // Y AL ÁRBOL O AL YACIMIENTO SE LLEGA POR EL CAMINO, no de a un paso en línea recta. Medido en `oficios2`: el Druida,
        // recién comprada la tijera, eligió un árbol del mapa 20 a seis baldosas en línea recta, con una pared de cuatro filas
        // en el medio —por el camino son cuarenta y un pasos—, y los pasos contra la pared lo dejaron donde estaba. Fue su
        // único intento de la corrida.
        if (!agua)
        {
            if (!await IrHastaAsync(transporte, sentidos, sentidos.Mapa, punto.Value.Donde.X, punto.Value.Donde.Y, cerrada, ct,
                                    DistanciaParaFaenar)) { PostergarFaena(); return true; }
        }
        else
            for (int i = 0; i < RadioDeFaena * 2 && !cerrada.IsCompleted; i++)
            {
                var (x, y) = sentidos.Posicion;
                int dx = punto.Value.Donde.X - x, dy = punto.Value.Donde.Y - y;
                if (Math.Abs(dx) <= AlcanceHechizoX && Math.Abs(dy) <= AlcanceHechizoY) break;
                if (await UnPasoHaciaAsync(transporte, sentidos, dx, dy, ct) != Paso.Dado) { PostergarFaena(); return true; }
            }

        // ¿QUEDÓ A TIRO? El acercamiento corta por intentos, no por haber llegado: si una pared lo dejó lejos,
        // los doce clics caen fuera de la ventana de visión del servidor y se pierden contra un PosUpdate mudo.
        var (fx, fy) = sentidos.Posicion;
        bool llego = agua
            ? Math.Abs(punto.Value.Donde.X - fx) <= AlcanceHechizoX && Math.Abs(punto.Value.Donde.Y - fy) <= AlcanceHechizoY
            : Math.Abs(punto.Value.Donde.X - fx) + Math.Abs(punto.Value.Donde.Y - fy) <= DistanciaParaFaenar;
        if (!llego) { PostergarFaena(); return true; }

        bool priorizaOficio = PriorizaTandasDeOficio(sentidos.Nivel);
        short producto = InsumoDeSuOficio != 0 ? InsumoDeSuOficio : ProductoDeSuOficio;
        bool EsLoQueJunta(short obj) => obj == producto || (_clase == ClaseMinero && EsInsumoMetalurgico(obj));
        int cargaAntes = priorizaOficio ? sentidos.CuantoTiene(EsLoQueJunta) : 0;
        for (int golpe = 0; golpe < FaenasDeLaSentada(viajo || _clase == ClaseMinero) && !cerrada.IsCompleted; golpe++)
        {
            if (Urge(sentidos) || HostilCerca(sentidos) || MineroTieneReserva(sentidos) || RivalQueInterrumpeCaza(sentidos) is not null) break;
            transporte.Mandar(Paquete(ClientPacketId.Work, w => w.WriteByte(skill)));
            transporte.Mandar(Paquete(ClientPacketId.WorkLeftClick,
                w => w.WriteByte(punto.Value.Donde.X).WriteByte(punto.Value.Donde.Y).WriteByte(skill)));
            await Task.Delay(_rng.Next(FaenaMinMs, FaenaMaxMs), ct);
        }
        PostergarFaena(viajo);
        if (priorizaOficio && sentidos.CuantoTiene(EsLoQueJunta) > cargaAntes) AnotarPausaDeOficio(sentidos.Mapa, ref _proximaFaena);
        return true;
    }

    private void PostergarFaena(bool viajo = false)
    {
        var (min, max) = EsperaParaVolverATrabajar(viajo);
        _proximaFaena = Environment.TickCount64 + min + (long)(_rng.NextDouble() * (max - min));
    }

    /// <summary>
    /// FABRICAR LO SUYO con lo que juntó: el Carpintero con la leña, el Druida con las raíces y la Olla, el Sastre con las
    /// pieles y el Costurero. Devuelve si hizo algo.
    ///
    /// <para>Cada vez, lo más difícil que ya sabe hacer (<see cref="QueFabricar"/>), y de a una por paquete: la energía y
    /// la subida de la skill se cobran por PAQUETE y no por unidad (VB6 CarpinteroConstruirItem), así que de a una es lo
    /// que más sube el oficio por material. El servidor rechaza en silencio (sin <c>Else</c> en el original) lo que no
    /// llega, así que la skill sale de lo que él mandó (<see cref="SentidosDelBot.Skill"/>) y lo que salió se mira en
    /// la mochila.</para>
    ///
    /// <para>En un mapa seguro y sin nada hostil cerca, como cualquiera que se sienta a coser, y con la energía que sobra:
    /// es la misma que hace falta para pelear. Si tiene qué fabricar y está en un mapa inseguro, va al seguro más cercano
    /// (<see cref="Navegante.MapaMasCercano"/>, que entra al mapa y no a una franja de afuera). Con criaturas o sin ellas: fabricar
    /// ya pide que no haya nada hostil cerca.</para>
    /// </summary>
    private async Task<bool> FabricarAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        if (SuFabricacion is not { } fab) return false;
        if (Environment.TickCount64 < _proximaFabricacion) return false;
        if (HostilCerca(sentidos)) return false;
        if (sentidos.Fuelle < FuelleParaFabricar || sentidos.EnergiaEnPuntos < fab.Regla.Energia) return false;
        int skill = sentidos.Skill(fab.Regla.Skill);
        if (skill < 0) return false;   // todavía no le llegaron sus skills
        Func<int, int> tiene = obj => sentidos.CuantoTiene(o => o == obj);
        if (ElegirFabricacion(sentidos, fab.Recetas, fab.Regla, skill, tiene) is not { } primera) { PostergarFabricacion(); return false; }
        // FABRICA PARA APRENDER, O PARA LO QUE LE FALTA. Con la skill en el tope de su nivel otra cuchara no le enseña nada
        // y le come la energía de pelear; el Druida igual se hace el antídoto que le falta.
        bool leFalta = FabricaParaVender(sentidos) || DruidaSeLaHace(sentidos, primera)
                       || (EsPocionQueCuraElVeneno(primera) && sentidos.Suma(AntidotoPropio) < AntidotosQueQuiere);
        if (!ValeFabricar(skill, SkillProgression.CapForLevel(sentidos.Nivel), leFalta)) { PostergarFabricacion(); return false; }

        short herramienta = HerramientaDeFabricar;
        if (herramienta != 0 && tiene(herramienta) == 0) return false;

        // EN UN MAPA INSEGURO SE VA A FABRICAR A UNO SEGURO, como el que vuelve al pueblo a coser. Medido en `oficios3`: el
        // Sastre cazó Lobos en el 19 y el 24, los dos pk, juntó 49 pieles y no fabricó nada en toda la corrida: no volvió
        // a un mapa seguro, y fabricar sólo se hacía en el mapa donde estaba parado.
        // Y SE VIAJA CON MATERIAL PARA UNA TANDA: ver `ValeViajarAFabricar`.
        if (!MapaSeguro(sentidos.Mapa))
        {
            if (_entorno.Mapas.MapaMasCercano(sentidos.Mapa, sentidos.Posicion, MapaSeguro, Pisable(sentidos)) is not { } lugar
                || (!FabricaParaVender(sentidos) && !ValeViajarAFabricar(CuantasAlcanzan(_entorno.Datos, primera, fab.Regla, tiene),
                                        SkillProgression.CapForLevel(sentidos.Nivel) - skill, leFalta, lugar.Saltos)))
            { PostergarFabricacion(); return false; }
            if (!await IrHastaAsync(transporte, sentidos, lugar.Mapa, lugar.X, lugar.Y, cerrada, ct, ToleranciaDelCoto))
                PostergarFabricacion();
            return true;   // llegó: la vuelta que viene fabrica, ya en el mapa seguro
        }

        // EL HERRERO, AL LADO DEL YUNQUE: ver `PonerseAlYunqueAsync`.
        if (_clase == ClaseHerrero && !await PonerseAlYunqueAsync(transporte, sentidos, cerrada, ct)) { PostergarFabricacion(); return true; }

        // LA HERRAMIENTA VA PUESTA (el Costurero, la Olla): equiparla es un interruptor, así que sólo se manda si la
        // tiene guardada. El Druida la cambia por las Tijeras para juntar, y acá vuelve a ponerse la Olla.
        if (herramienta != 0 && sentidos.EnLaMochila(obj => obj == herramienta) is { } guardada)
        {
            transporte.Mandar(Paquete(ClientPacketId.EquipItem, w => w.WriteByte(guardada.Ranura)));
            await Task.Delay(_rng.Next(400, 900), ct);
        }

        bool fabrico = false;
        for (int vez = 0; vez < FabricacionesPorTanda; vez++)
        {
            if (Urge(sentidos)) break;
            // SIN ENERGÍA, SE ESPERA A QUE VUELVA: sentado se recupera en segundos (`RecStamina`, cada 2 s), y cortar la tanda
            // ahí dejaba con una o dos hechas al que había viajado a fabricar. Cada Vestimenta cuesta 50.
            if (!await EsperarEnergiaAsync(sentidos, fab.Regla.Energia, ct)) break;
            // Se vuelve a elegir cada vez: la skill sube con cada una y los materiales bajan.
            int ahora = sentidos.Skill(fab.Regla.Skill);
            if (ElegirFabricacion(sentidos, fab.Recetas, fab.Regla, ahora, tiene) is not { } receta) break;
            // Y SE LEVANTA CUANDO YA NO APRENDE: medido en `oficios1`, la primera de la tanda llevó al Carpintero al tope del
            // nivel y las otras cinco se fabricaron igual, gastando leña y energía por nada.
            bool leSirve = FabricaParaVender(sentidos) || DruidaSeLaHace(sentidos, receta)
                           || (EsPocionQueCuraElVeneno(receta) && sentidos.Suma(AntidotoPropio) < AntidotosQueQuiere);
            if (!ValeFabricar(ahora, SkillProgression.CapForLevel(sentidos.Nivel), leSirve)) break;
            int antes = tiene(receta);
            short cantidad = CantidadPorPaquete(sentidos, receta, fab.Regla, tiene);
            if (!transporte.Mandar(Paquete(fab.Paquete, w => w.WriteInteger(receta).WriteInteger(cantidad)))) return false;
            await Task.Delay(_rng.Next(FabricarMinMs, FabricarMaxMs), ct);
            if (tiene(receta) <= antes) break;   // no salió, y el servidor no dice por qué
            fabrico = true;
            if (_clase == ClaseHerrero) {
                _recetasFabricadas.Add(receta);
                if (_recetaDeHerreria == receta)
                {
                    _recetaDeHerreria = null;
                    _mercadosSinMaterial = 0;
                }
                _proximoMercadoDelOficio = 0; // la producción nueva se entrega antes de otra salida
            }
        }
        PostergarFabricacion();
        if (fabrico && PriorizaTandasDeOficio(sentidos.Nivel)) AnotarPausaDeOficio(sentidos.Mapa, ref _proximaFabricacion);
        return true;
    }

    /// <summary>
    /// QUÉ FABRICAR: de las recetas de su oficio, la de mínimo más alto que le alcanza la skill y para la que tiene los
    /// materiales de UNA unidad; entre dos que piden lo mismo, la que gasta menos. Null si ninguna. Es lo que hace
    /// cualquiera que sube un oficio, y la regla es la del servidor (<see cref="Oficios.Fabricacion"/>), no una copia.
    ///
    /// <para>Una receta sin ningún material queda afuera: el servidor la daría gratis, y eso es una rareza de la data,
    /// no un oficio.</para>
    /// </summary>
    public static short? QueFabricar(GameData datos, IReadOnlySet<int> recetas, Oficios.Fabricacion regla, int skill,
                                     Func<int, int> cuantoTiene)
    {
        short? mejor = null;
        int mejorPide = -1, mejorGasta = int.MaxValue;
        foreach (int item in recetas.OrderBy(x => x))
        {
            if (datos.Obj(item) is not { } o) continue;
            int pide = regla.Pide(o);
            if (pide > skill) continue;
            var materiales = regla.Materiales(o).Where(m => m.PorUnidad > 0).ToArray();
            if (materiales.Length == 0 || materiales.Any(m => cuantoTiene(m.Obj) < m.PorUnidad)) continue;
            int gasta = materiales.Sum(m => m.PorUnidad);
            if (pide < mejorPide || (pide == mejorPide && gasta >= mejorGasta)) continue;
            mejor = (short)item; mejorPide = pide; mejorGasta = gasta;
        }
        return mejor;
    }

    /// <summary>Cuántas unidades de esa receta alcanzan con los materiales que tiene.</summary>
    public static int CuantasAlcanzan(GameData datos, short receta, Oficios.Fabricacion regla, Func<int, int> cuantoTiene) =>
        datos.Obj(receta) is not { } o ? 0
        : regla.Materiales(o).Where(m => m.PorUnidad > 0).Select(m => cuantoTiene(m.Obj) / m.PorUnidad).DefaultIfEmpty(0).Min();

    /// <summary>
    /// ¿VALE IR A UN MAPA SEGURO A FABRICAR? Con material para una tanda entera (<see cref="FabricacionesPorTanda"/>): el que se
    /// sienta a coser junta antes de volver al pueblo, y con lo que tenga cose igual cuando pasa por un mapa seguro a otra cosa.
    /// Medido en la ronda 39 (05/10): Petra, Sastre de nivel 22, hizo cuatro viajes por corrida del 19 o el 24 a Rinkel con dos a
    /// cuatro Pieles de Lobo, y se le fueron ocho de los veinte minutos.
    ///
    /// <para>Y CON UNA TANDA PARA APRENDER: si al tope de su nivel le faltan menos de <see cref="FabricacionesPorTanda"/> puntos
    /// (<paramref name="lePuedeEnsenar"/>), el viaje espera a que suba más niveles, salvo que lo que fabrica le haga falta
    /// (<paramref name="leFalta"/>, el antídoto del Druida). Medido en mid111-128 (06 y 07/10, `viajes_a_fabricar.py`): Osmar, Carpintero,
    /// viajaba del 13 al 1 cada vez que subía de nivel (35 viajes; de 29 se vio la vuelta y la caza, unos 160 s en promedio hasta
    /// volver a cazar) para hacer las 2 o 3 Flechas que le dejaba el tope nuevo.</para>
    ///
    /// <para>Sólo en un viaje de <see cref="SaltosQuePidenAprender"/> mapas o más (<paramref name="saltos"/>): al de al lado se va igual.
    /// Medido en la ronda 52: Hilda, Druida, iba del 823 al 815 de al lado en 25 a 30 s, y con la regla dejó de ir y terminó cinco
    /// puntos abajo, por un ahorro de 55 s.</para>
    /// </summary>
    public static bool ValeViajarAFabricar(int unidadesQueAlcanzan, int lePuedeEnsenar = int.MaxValue, bool leFalta = false,
                                           int saltos = SaltosQuePidenAprender) =>
        (leFalta || saltos < SaltosQuePidenAprender ? unidadesQueAlcanzan : Math.Min(unidadesQueAlcanzan, lePuedeEnsenar))
        >= FabricacionesPorTanda;

    /// <summary>Desde cuántos mapas el viaje a fabricar pide una tanda que enseñe: ver <see cref="ValeViajarAFabricar"/>.</summary>
    public const int SaltosQuePidenAprender = 2;

    /// <summary>¿Vale sentarse a fabricar? Mientras la skill pueda subir —el tope es por nivel, <see cref="SkillProgression"/>—
    /// o si lo que sale le hace falta.</summary>
    public static bool ValeFabricar(int skill, int topeDelNivel, bool leHaceFalta) => skill < topeDelNivel || leHaceFalta;

    /// <summary>
    /// LO QUE LE FALTA PARA FABRICAR: los materiales de las recetas que ya sabe hacer, cuando no le alcanza para ninguna. Vacío si
    /// puede fabricar algo o si todavía no sabe hacer nada.
    /// </summary>
    public static IReadOnlySet<int> MaterialesQueLeFaltan(GameData datos, IReadOnlySet<int> recetas, Oficios.Fabricacion regla,
                                                         int skill, Func<int, int> cuantoTiene)
    {
        var falta = new HashSet<int>();
        if (QueFabricar(datos, recetas, regla, skill, cuantoTiene) is not null) return falta;
        foreach (int item in recetas)
        {
            if (datos.Obj(item) is not { } o || regla.Pide(o) > skill) continue;
            foreach (var m in regla.Materiales(o))
                if (m.PorUnidad > 0 && cuantoTiene(m.Obj) < m.PorUnidad) falta.Add(m.Obj);
        }
        return falta;
    }

    /// <summary>¿Suelta esa criatura alguno de esos objetos? El Lobo, la piel del Sastre (<c>RandomDrop 414</c> al 100 %).</summary>
    public static bool SueltaAlgoDe(NpcInfo? criatura, IReadOnlySet<int> objetos) =>
        objetos.Count > 0 && criatura?.Drops is { } lo && lo.Any(d => d.ProbTirar > 0 && objetos.Contains(d.ObjIndex));

    /// <summary>
    /// EL COTO PARA SU OFICIO: el mapa con más criaturas de las que <paramref name="sirve"/> a <see cref="SaltosHastaElCoto"/> mapas o
    /// menos, y si no hay, el más cercano donde nazca alguna. SÓLO donde se caza sin peligro (<paramref name="seCazaAhi"/>): por un
    /// material no se arriesga lo que sí se arriesga por no tener dónde cazar. null si no hay ninguno.
    ///
    /// <para>Por cantidad y no por lo que rinde: lo que se busca es juntar, y por lo que rinde todos los Lobos empatan.</para>
    /// </summary>
    public static (int Mapa, byte X, byte Y, int Saltos)? CotoParaSuOficio(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                                                           Func<int, bool> sirve, Func<int, bool>? pisable,
                                                                           Func<int, bool> seCazaAhi)
    {
        if (mapas.CotoMasPoblado(mapa, desde, sirve, SaltosHastaElCoto, pisable, seCazaAhi) is { } poblado)
            return (poblado.Mapa, poblado.X, poblado.Y, poblado.Saltos);
        return mapas.DondeHay(mapa, desde, sirve, seCazaAhi, pisable);
    }

    /// <summary>
    /// LO QUE SALE A CAZAR PARA SU OFICIO: los materiales que le faltan para fabricar lo que ya sabe (<see cref="MaterialesQueLeFaltan"/>).
    /// Vacío si no fabrica, si todavía no tiene la herramienta —primero la plata para comprarla— o si en su nivel ya no aprende nada.
    ///
    /// <para>Sólo mueve al Sastre: la piel de lobo la suelta el Lobo, y la leña y la raíz no las suelta nadie, se juntan. Medido en
    /// `oficios2`: el Sastre cazaba donde cazaba cualquiera y en tres cuartos de hora juntó UNA piel de las seis que pide la
    /// primera receta, con el Costurero comprado desde el nivel 9.</para>
    /// </summary>
    private IReadOnlySet<int> LoQueSaleACazarParaSuOficio(SentidosDelBot sentidos)
    {
        if (SuFabricacion is not { } fab) return NadaQueCazar;
        if (fab.Regla.Herramienta != 0 && sentidos.CuantoTiene(o => o == fab.Regla.Herramienta) == 0) return NadaQueCazar;
        int skill = sentidos.Skill(fab.Regla.Skill);
        if (skill < 0) return NadaQueCazar;
        // Y LAS PIELES DE LA PRENDA QUE FABRICA PARA VENDER: ver `PrendaDeSastreria`.
        if (SastreFabricaParaVender(sentidos) && _prendaDeSastreria is { } prenda && _entorno.Datos.Obj(prenda) is { } o
            && Oficios.Sastreria.Materiales(o).Where(m => m.PorUnidad > sentidos.CuantoTiene(i => i == m.Obj)).Select(m => m.Obj).ToHashSet()
                is { Count: > 0 } pieles)
            return pieles;
        if (!ValeFabricar(skill, SkillProgression.CapForLevel(sentidos.Nivel), leHaceFalta: false)) return NadaQueCazar;
        return MaterialesQueLeFaltan(_entorno.Datos, fab.Recetas, fab.Regla, skill, obj => sentidos.CuantoTiene(o => o == obj));
    }

    private static readonly IReadOnlySet<int> NadaQueCazar = new HashSet<int>();

    /// <summary>Espera, sentado, a tener la energía de una fabricación más. Devuelve si la tiene; corta si algo urge o se
    /// acerca algo hostil.</summary>
    private async Task<bool> EsperarEnergiaAsync(SentidosDelBot sentidos, int energia, CancellationToken ct)
    {
        for (int i = 0; i < EsperasDeEnergia && sentidos.EnergiaEnPuntos < energia; i++)
        {
            if (Urge(sentidos) || HostilCerca(sentidos)) return false;
            await Task.Delay(EsperaDeEnergiaMs, ct);
        }
        return sentidos.EnergiaEnPuntos >= energia;
    }

    private const int EsperasDeEnergia = 15, EsperaDeEnergiaMs = 2_000;

    private void PostergarFabricacion() =>
        _proximaFabricacion = Environment.TickCount64 + _rng.Next(EnfriamientoFaenaMinS, EnfriamientoFaenaMaxS + 1) * 1_000L;

    private long _proximaFabricacion;

    /// <summary>Cuántas fabrica de una sentada, cuánto tarda cada una (lo que se tarda en apretar "construir" otra vez) y
    /// con cuánta energía se sienta a fabricar: la mitad larga, porque la otra mitad es para pelear.</summary>
    public const int FabricacionesPorTanda = 6;
    private const int FabricarMinMs = 900, FabricarMaxMs = 2_200;
    private const double FuelleParaFabricar = 0.6;

    /// <summary>Cuánto de lo que junta para fabricar guarda antes de dejar de juntar.</summary>
    private const int InsumoQueGuarda = 100;

    private long _proximaFaena;

    private (int Mapa, long Hasta) _pausaDeOficio;

    private bool PriorizaTandasDeOficio(int nivel) => (TieneOficioPrincipal(_clase) || _clase == ClaseDruida)
        && (_jornadaDeOficio || (TieneOficioPrincipal(_clase) && SkillProgression.CapForLevel(nivel) == SkillProgression.MaxSkillPoints));

    /// <summary>
    /// LAS JORNADAS DE OFICIO (pedido del tester, 25/11: "que cada tanto farmeen para pasar de nivel y cada tanto se pongan a hacer sus
    /// respectivos trabajos"): en este porcentaje de las sesiones, el de oficio trabaja con las pausas cortas del que ya llegó a 100
    /// (<see cref="AnotarPausaDeOficio"/>) en vez de salir a cazar entre tanda y tanda. La skill igual no pasa del tope del nivel.
    /// </summary>
    public const int JornadasDeOficio = 40;

    private bool _jornadaDeOficio;

    /// <summary>Con menos que esto (encima y en el banco) el Herrero no hace jornada de oficio: no le alcanza para los lingotes, y sale
    /// a cazar como cualquiera hasta juntar (el autor, 26/11; en las rondas 180 y 181 Karim terminó con 1 y 3 monedas).</summary>
    public const int PlataParaLosLingotes = 5_000;

    private void AnotarPausaDeOficio(int mapa, ref long proximaTanda)
    {
        proximaTanda = Environment.TickCount64 + _rng.Next(20_000, 45_000);
        _pausaDeOficio = (mapa, proximaTanda);
    }

    /// <summary>La skill del oficio de esta clase.</summary>
    private byte SkillDeSuOficio => _clase switch
    {
        ClasePescador => (byte)GameLimits.SkillPesca,
        ClaseLenador or ClaseCarpintero => (byte)GameLimits.SkillTalar,
        ClaseMinero => (byte)GameLimits.SkillMineria,
        ClaseDruida => (byte)GameLimits.SkillBotanica,
        _ => 0,
    };

    /// <summary>
    /// DÓNDE VAN LOS PUNTOS DE NIVEL: la de su oficio, y el que fabrica, a la skill de FABRICAR sólo hasta la mínima de su
    /// primera receta. Es el mismo círculo que el de la magia (ver <see cref="RepartirPuntos"/>): cada receta pide una
    /// skill mínima —la cuchara 5, la Poción Violeta y las Vestimentas 10— y el servidor la rechaza en silencio si no
    /// llega, así que sin puntos no fabrica y sin fabricar la skill no sube.
    ///
    /// <para>PASADA LA MÍNIMA, LA SUBE FABRICANDO —un punto por cada una, hasta el tope del nivel— y los puntos van a la de
    /// juntar, que es de donde sale el material. Medido en `oficios1`: con todos los puntos a Carpintería, un Carpintero
    /// de nivel 12 tenía la skill en 30, que es justo el tope del nivel, y no fabricaba nunca: ya no le enseñaba nada, y
    /// en esta data lo fabricado vale menos que lo que gasta (seis pieles se venden a más que unas Vestimentas).</para>
    /// </summary>
    private byte SkillPropia(SentidosDelBot sentidos) =>
        SuFabricacion is { } f && LeFaltaParaFabricar(sentidos.Skill(f.Regla.Skill), MinimaParaFabricar(f.Recetas, f.Regla))
            ? (byte)f.Regla.Skill : SkillDeSuOficio;

    /// <summary>¿Le falta skill para su primera receta? Una skill que todavía no sabe (-1) cuenta como que falta.</summary>
    public static bool LeFaltaParaFabricar(int skill, int minima) => skill < minima;

    /// <summary>La skill que pide la receta más fácil de ese oficio (entre las que gastan algo): la cuchara, la Violeta o las
    /// Vestimentas. Se calcula una vez: la data no cambia con el servidor andando.</summary>
    private int MinimaParaFabricar(IReadOnlySet<int> recetas, Oficios.Fabricacion regla) =>
        _minimaParaFabricar ??= MinimaDeLasRecetas(_entorno.Datos, recetas, regla);

    private int? _minimaParaFabricar;

    /// <summary><see cref="MinimaParaFabricar"/> sobre la data. <c>int.MaxValue</c> si no hay ninguna receta.</summary>
    public static int MinimaDeLasRecetas(GameData datos, IReadOnlySet<int> recetas, Oficios.Fabricacion regla) =>
        recetas.Select(i => datos.Obj(i)).Where(o => o is not null && regla.Materiales(o).Any(m => m.PorUnidad > 0))
               .Select(o => regla.Pide(o!)).DefaultIfEmpty(int.MaxValue).Min();

    /// <summary>Meditar para recuperar maná. Sólo los que tienen maná, y sólo cuando les falta bastante:
    /// sentarse a meditar con la barra llena es de las cosas que no hace nadie.</summary>
    private async Task<bool> MeditarAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        // CON UNA AMENAZA PEGADA NO SE SIENTA: el primer golpe corta la meditación, y sentarse otra vez en cada vuelta era comer
        // golpes sin recuperar maná.
        if (!sentidos.UsaMana || sentidos.Mana >= MeditaBajo || HayAmenazaAlRecuperarMana(sentidos)) return false;
        // CON POCIONES AZULES, NO SE SIENTA: ver `TomarPocionesDeManaAsync`.
        if (await TomarPocionesDeManaAsync(transporte, sentidos, ct)) return true;

        // EL PAQUETE ES UN INTERRUPTOR, así que se manda según lo que dice el servidor y no a ciegas: si el servidor ya
        // había cortado la meditación por un golpe o un paso, el pedido de levantarse la volvía a prender.
        if (!sentidos.Meditando) transporte.Mandar(Paquete(ClientPacketId.Meditate, _ => { }));
        for (int pasado = 0; pasado < MeditaTopeMs; pasado += RebanadaDePausaMs)
        {
            await Task.Delay(RebanadaDePausaMs, ct);
            Charlar(transporte, sentidos);
            // Meditar se corta solo al caminar o al pelear, así que cualquier urgencia levanta al bot igual.
            if (!sentidos.Vivo || sentidos.Salud < TomaPocion || HayAmenazaAlRecuperarMana(sentidos)) break;
            if (sentidos.Mana >= MeditaHasta) break;
            if (!sentidos.Meditando) break;   // la cortó el servidor
        }
        if (sentidos.Meditando) transporte.Mandar(Paquete(ClientPacketId.Meditate, _ => { }));   // el mismo paquete la apaga
        return true;
    }

    /// <summary>Para recuperar maná no confunde un servicio seguro con una amenaza. La ficha no informa si una
    /// criatura pacífica fue provocada: salvo los servicios no atacables y los guardias que no van por su bando,
    /// conserva la precaución con todo NPC adyacente.</summary>
    private bool HayAmenazaAlRecuperarMana(SentidosDelBot sentidos)
    {
        byte bando = sentidos.MiEstado;
        int nivel = sentidos.Nivel;
        bool EsSeguro(short ficha)
        {
            var n = _entorno.Datos.Npc(ficha);
            if (n is null || n.Hostile) return false;
            if (n.NpcType == 2 && n.Status is ServerIni.GuardiaImperial or ServerIni.GuardiaRepublicano or ServerIni.GuardiaDelCaos)
                return !NpcSystem.GuardiaVaPor(n, bando, nivel, _entorno.Datos, _entorno.Ini);
            return !n.Attackable && (n.NpcType is 1 or 4 || n.StockItems is { Count: > 0 });
        }
        return sentidos.MasCercano(ficha => !EsSeguro(ficha)) is { Pasos: <= 1 };
    }

    /// <summary>
    /// De muerto: ir hasta un sacerdote. Es lo único que le queda por hacer, y no hay otra forma de volver.
    ///
    /// <para><b>Se VIAJA, no se da vueltas.</b> Antes esto miraba sólo lo que tenía a la vista —la ventana de
    /// visión son ocho baldosas por cuatro— y si no había ninguno se ponía a pasear adentro de su zona, veinte
    /// baldosas. O sea que un cadáver a treinta baldosas del templo, o en el mapa de al lado, no volvía nunca.
    /// Medido: tres de siete bots muertos y quietos durante cuarenta y cinco minutos, y uno estaba en un mapa
    /// que TIENE sacerdote. El navegante sabe dónde están —salen de los puntos de aparición del mundo, igual
    /// que los mercaderes—, así que se le pregunta y se camina hasta ahí.</para>
    /// </summary>
    private async Task<bool> BuscarSacerdoteAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                                  CancellationToken ct)
    {
        // YA ESTÁ AL ALCANCE: no se camina más. Caminar hacia un sacerdote que se tiene al lado es empujarle
        // la baldosa —que está ocupada por él— y quedarse ahí forcejeando; lo único que falta es insistir con
        // el pedido, que es lo que hace el ciclo de arriba. El alcance se mide POR EJE, igual que lo mide el
        // servidor: con Manhattan, un cadáver a siete baldosas en Y se quedaba quieto pidiendo algo que nunca
        // iba a llegar.
        // Y DONDE NADIE LE VENDE, NI EL SACERDOTE: vuelve a casa (ver `VuelveAlHogarDeMuerto`).
        if (VuelveAlHogarDeMuerto(transporte, sentidos))
        {
            await Task.Delay(RebanadaDePausaMs, ct);
            return !cerrada.IsCompleted;
        }
        // Salvo en la ciudad del otro bando: ahí revive entre los guardias que lo mataron.
        if (!HayGuardiaQueLoAtaca(sentidos.Mapa) && sentidos.MasCercano(EsSacerdote) is { } c)
        {
            if (AlAlcanceDelAltar(sentidos, c.Quien)) _viajesAlTemploFallidos = 0;
            else if (!await IrHastaAsync(transporte, sentidos, sentidos.Mapa, c.Quien.X, c.Quien.Y, cerrada, ct,
                                         RadioDelAltar, deMuerto: true) && !sentidos.Vivo)
                SiNoSePuedeLlegar(transporte);
            await Task.Delay(RebanadaDePausaMs, ct);
            return !cerrada.IsCompleted;
        }

        // Si lo ve, usa su posición actual y el navegante para rodear paredes. El spawn sólo orienta cuando
        // todavía no hay un sacerdote visible; llegar a su radio no confirma que haya alguien que lo atienda.

        // CON EL HOGAR ENTRE GUARDIAS, PRIMERO UNA CIUDAD QUE PUEDA SER SU HOGAR, la neutral más cercana para el renegado: ahí lo cambia
        // (ver `HogarEntreGuardias`). Si no hay ninguna a mano, el sacerdote sin guardias más cercano, como siempre.
        if (((HogarPuestoEntreGuardias()
                 ? _entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, f => EsSacerdote((short)f),
                                           m => PacketDispatcher.PuedeSerHogarDe(m, _miBando) && LeVendenAca(m), Pisable(sentidos))
                 : null)
             ?? _entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, f => EsSacerdote((short)f), m => !HayGuardiaQueLoAtaca(m),
                                        Pisable(sentidos))) is { } templo)
        {
            if (await IrHastaAsync(transporte, sentidos, templo.Mapa, templo.X, templo.Y, cerrada, ct,
                                   RadioDelAltar, deMuerto: true))
            {
                // Cerca del spawn IrHasta puede terminar sin caminar ni esperar. Ceder evita girar en vacío,
                // y da tiempo a que lleguen los paquetes del área o la confirmación de la resurrección.
                await Task.Delay(RebanadaDePausaMs, ct);
                if (sentidos.Vivo || (!HayGuardiaQueLoAtaca(sentidos.Mapa)
                    && sentidos.MasCercano(EsSacerdote) is { } visible && AlAlcanceDelAltar(sentidos, visible.Quien)))
                    _viajesAlTemploFallidos = 0;
                else SiNoSePuedeLlegar(transporte);
                return !cerrada.IsCompleted;
            }
            // NO LLEGÓ. Se sigue intentando —está muerto, no tiene otra cosa que hacer— pero CON UNA PAUSA:
            // sin ella este camino vuelve enseguida sin haber esperado nada y el ciclo de decisión gira sobre
            // sí mismo a toda velocidad. Medido con el perfilador: un bot muerto en un mapa desde el que no se
            // llega a ningún templo dio DOSCIENTAS SESENTA MIL vueltas en un minuto, un hilo entero quemado.
            await Task.Delay(RebanadaDePausaMs, ct);
            if (!sentidos.Vivo) SiNoSePuedeLlegar(transporte);
            // Y EL CICLO SIGUE: `false` quiere decir "se cayó la conexión", y el que llama corta la sesión entera. Acá
            // se devolvía `!sentidos.Vivo`, así que el bot que revivía justo después de un viaje fallido al templo —por
            // la vuelta al hogar, o porque el sacerdote lo alcanzó igual— terminaba su propia sesión. Medido: una
            // Guerrera que moría seguido cerró la sesión dos veces en quince minutos sin ningún aviso del servidor
            // ("receive loop ended") y volvió a entrar con otro índice de personaje.
            return !cerrada.IsCompleted;
        }

        await Task.Delay(RebanadaDePausaMs, ct);   // idem: PasearAsync también puede volver sin esperar
        if (!sentidos.Vivo) SiNoSePuedeLlegar(transporte);
        return await PasearAsync(transporte, sentidos, cerrada, ct);
    }

    /// <summary>
    /// DÓNDE CAZAR: el coto que paga más cercano, salvo que tenga pocas contra el más poblado a <see cref="SaltosHastaElCoto"/> mapas o
    /// menos; ahí, el poblado. Si los dos caen en el mismo mapa, lo que paga. <paramref name="porElOro"/> dice cuál eligió, que es lo
    /// que decide entre qué spawns se reparte al llegar.
    ///
    /// <para>Lo que paga primero salió de bots de nivel 5 a 7 que no ganaban una moneda. Para uno recién creado era al revés: medido en
    /// `sano3`, siete de ocho se mudaron de la cuna al mapa 62 en el primer minuto y pasaron ahí la media hora repartiéndose cuatro
    /// Águilas, y entre los ocho cazaron cuatro criaturas. En la cuna un nivel 1 tiene 38 presas y ninguna paga; recién en nivel 3
    /// pagan los Escorpiones, y ahí la cuna misma es el coto que paga.</para>
    ///
    /// <para>Y NO SE CAZA DONDE VIVE LO QUE LO MATA Y NO HAY RUNA: ver <see cref="SeCazaAhi"/>. Los mapas que no pasan
    /// <paramref name="seCazaAhi"/> no son coto, tampoco el propio; si con ese filtro no queda ninguno, se elige como
    /// siempre: mejor cazar con cuidado que quedarse sin dónde, la misma regla de <see cref="LejosDelPeligro"/>.</para>
    ///
    /// <para>SALVO LO QUE <paramref name="nunca"/> DESCARTA, que no entra ni como repuesto: el mapa de los guardias que van por él.
    /// Medido en `pelea_b2`: un Guerrero cortó en (28,40) la salida del 806 —cuatro guardias republicanos— y desde ahí la
    /// búsqueda sin peligro no llega a ninguno (los cuatro vecinos tienen algo que lo mata), así que el repuesto eligió cazar en
    /// el mismo 806, hacia donde nacen los guardias, y el Clérigo lo mató. Desde cualquier baldosa del 806 elegía el 806.</para>
    ///
    /// <para>Y ENTRE LOS QUE RINDEN IGUAL, EL SUYO: <paramref name="desempate"/> ordena los empates de lo que rinde (ver
    /// <see cref="CuantoLeGusta"/>). Sin él gana siempre el más cercano, y todos los que salen del mismo lugar van al mismo
    /// coto.</para>
    ///
    /// <para>Con <paramref name="porLoQueSuma"/>, lo que rinde es lo que suma el mapa entero: ver <see cref="EligePorLoQueSuma"/>.</para>
    /// </summary>
    public static (int Mapa, byte X, byte Y, int Saltos)? ElegirCoto(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                                                     Func<int, bool> esPresa, Func<int, bool> paga,
                                                                     Func<int, int> rinde,
                                                                     Func<int, bool>? pisable, out bool porElOro,
                                                                     out int porLoQueRinde, Func<int, bool>? seCazaAhi = null,
                                                                     Func<int, int>? desempate = null, Func<int, bool>? nunca = null,
                                                                     bool porLoQueSuma = false)
    {
        if (seCazaAhi is not null
            && ElegirCotoEntre(mapas, mapa, desde, esPresa, paga, rinde, pisable, seCazaAhi, desempate,
                               out porElOro, out porLoQueRinde, porLoQueSuma) is { } sinPeligro)
            return sinPeligro;
        return ElegirCotoEntre(mapas, mapa, desde, esPresa, paga, rinde, pisable, nunca is null ? null : m => !nunca(m), desempate,
                               out porElOro, out porLoQueRinde, porLoQueSuma);
    }

    /// <summary><see cref="ElegirCoto"/> entre los mapas que cumplen <paramref name="sirve"/> (todos, si es null).</summary>
    private static (int Mapa, byte X, byte Y, int Saltos)? ElegirCotoEntre(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                                                           Func<int, bool> esPresa, Func<int, bool> paga,
                                                                           Func<int, int> rinde, Func<int, bool>? pisable,
                                                                           Func<int, bool>? sirve, Func<int, int>? desempate,
                                                                           out bool porElOro, out int porLoQueRinde,
                                                                           bool porLoQueSuma = false)
    {
        porLoQueRinde = 0;
        // LO QUE RINDE MANDA CUANDO LA DIFERENCIA ES GRANDE, y va primero: ni la cantidad ni el oro sirven para salir
        // de la cuna. Preguntado a la data, lo más gordo que un bot se anima a cazar en la cuna es el Lobo —115 de
        // experiencia— y ahí se queda para siempre, mientras a dos mapas hay Esqueletos Guerreros de 270 desde el
        // nivel 13 y Orcos de 505 desde el 20. Con 53 presas, la cuna gana siempre por cantidad.
        // Donde está parado no rinde nada si ahí no se caza: con cualquier coto que sirva, se va.
        if (porLoQueSuma)
        {
            // PASADO EL NOVATO, LO QUE SUMA: ver `EligePorLoQueSuma`.
            int acaSuma = sirve is null || sirve(mapa) ? mapas.LoQueSuma(mapa, desde, rinde)?.Suma ?? 0 : 0;
            if (mapas.CotoQueMasSuma(mapa, desde, rinde, SaltosHastaElCotoQueSuma, pisable, sirve, desempate,
                                     LoMinimoParaMudarsePorLaSuma(acaSuma)) is { } rico && rico.Mapa != mapa)
            {
                porElOro = false;
                porLoQueRinde = rico.Rinde;
                return (rico.Mapa, rico.X, rico.Y, rico.Saltos);
            }
        }
        else
        {
            var acaRinde = sirve is null || sirve(mapa) ? mapas.LoQueMasRinde(mapa, desde, rinde) : null;
            if (mapas.CotoQueMasRinde(mapa, desde, rinde, SaltosHastaElCoto, pisable, sirve, desempate) is { } gordo && gordo.Mapa != mapa
                && ValeMudarsePorLoQueRinde(acaRinde?.Rinde ?? 0, gordo.Rinde))
            {
                porElOro = false;
                porLoQueRinde = gordo.Rinde;
                return (gordo.Mapa, gordo.X, gordo.Y, gordo.Saltos);
            }
        }

        Func<int, bool> conOro = f => esPresa(f) && paga(f);
        var quePaga = mapas.DondeHay(mapa, desde, conOro, sirve, pisable);
        var poblado = mapas.CotoMasPoblado(mapa, desde, esPresa, SaltosHastaElCoto, pisable, sirve);
        porElOro = true;
        if (quePaga is { } p && (poblado is not { } r || r.Mapa == p.Mapa
                                  || ValeMudarsePorElOro(mapas.CuantasSeAlcanzan(p.Mapa, (p.X, p.Y), conOro), r.Cuantas)))
            return p;
        porElOro = false;
        if (poblado is { } q) return (q.Mapa, q.X, q.Y, q.Saltos);
        return mapas.DondeHay(mapa, desde, esPresa, sirve, pisable);
    }

    /// <summary>
    /// ¿SE CAZA EN ESE MAPA? No si es inseguro y nace ahí algo peligroso para él. En un mapa inseguro la runa no saca a
    /// nadie vivo, y de lo que persigue no se escapa caminando: pelea o muere.
    ///
    /// <para>Medido en las nueve corridas de campo del 15 al 17/09: quince muertes, y TRECE en dos mapas inseguros con un
    /// bicho así — diez del Basilisco del 202 (golpe de hasta 150, contra bots de nivel 9 a 17), dos
    /// del Señor de las sombras del 4 y un Lobo en el mismo 202. Los bots iban al 202 por sus trece Lobos, que pagan. En
    /// una de esas muertes un Leñador de nivel 17 se tomó diez pociones de a treinta mientras le entraban golpes de 44, 49
    /// y 95.</para>
    ///
    /// <para>En un mapa seguro no se descarta nada: ahí la runa lo saca, y la cuna, que es donde viven los nivel 1, tiene
    /// Lobos que para ellos son peligrosos.</para>
    /// </summary>
    public static bool SeCazaAhi(bool mapaInseguro, IEnumerable<int> loQueNace, Func<int, bool> esPeligroso) =>
        !mapaInseguro || !loQueNace.Any(esPeligroso);

    /// <summary>
    /// ¿CUÁNTOS BOTS CAZAN BIEN EN UN MAPA? Uno cada <see cref="PresasPorCazador"/> presas de las que nacen ahí, y al menos uno.
    /// Pedido del tester (27/11, decidido por el autor): los bots se amontonaban en los mismos lugares, los fuertes se quedaban con
    /// todo y los débiles no progresaban. En su base del 28/11 había 14 bots en el Puerto de Rinkel, 14 republicanos en la Avanzada,
    /// 13 en Rinkel y 7 en el 18, con 62 de los 100 hogares en Rinkel. El lugar lleno de <see cref="EstaLleno"/> se reconoce sólo
    /// por la gente a la vista, y en un mapa grande los que se reparten las presas no se ven.
    /// </summary>
    public static int CupoDeCazadores(int presasQueNacen) => Math.Max(1, presasQueNacen / PresasPorCazador);

    /// <summary>Cuántas presas que nacen en un mapa le tocan a cada bot que caza ahí (<see cref="CupoDeCazadores"/>).</summary>
    public const int PresasPorCazador = 6;

    /// <summary>
    /// ¿SOBRAN CAZADORES EN ESE MAPA PARA ÉL? En otro mapa, si los bots que ya están ahí llenan el <paramref name="cupo"/>. En el suyo,
    /// si hay al menos <paramref name="cupo"/> que le ganan (más nivel, y entre iguales el nombre): se quedan los más fuertes y el
    /// resto se reparte, sin que se vayan todos a la vez. <paramref name="otrosAhi"/> son los otros bots vivos en ese mapa.
    /// </summary>
    public static bool SobranCazadores(bool esElSuyo, int cupo, IEnumerable<(int Nivel, string Nombre)> otrosAhi, int miNivel,
                                       string miNombre) =>
        esElSuyo
            ? otrosAhi.Count(o => o.Nivel > miNivel || (o.Nivel == miNivel && string.CompareOrdinal(o.Nombre, miNombre) < 0)) >= cupo
            : otrosAhi.Count() >= cupo;

    /// <summary>Los otros bots vivos, por el mapa donde están (de su ficha pública).</summary>
    internal Dictionary<int, List<(int Nivel, string Nombre)>> OtrosBotsPorMapaRecorriendo()
    {
        var porMapa = new Dictionary<int, List<(int Nivel, string Nombre)>>();
        foreach (var (nombre, bot) in _entorno.EnElMundo)
        {
            if (ReferenceEquals(bot, this) || bot._fichaPublica is not { Vivo: true, Mapa: > 0 } f) continue;
            if (!porMapa.TryGetValue(f.Mapa, out var lista)) porMapa[f.Mapa] = lista = new();
            lista.Add((f.Nivel, nombre));
        }
        return porMapa;
    }

    /// <summary>
    /// ¿ESTÁ LLENO EL LUGAR? Cuando se le acabó la paciencia sin nada que cazar a la vista y ve a <see cref="PersonasQueLlenan"/> o más
    /// personas, el mapa donde está se deja por <see cref="LlenoMs"/>, como el que llega a donde cazan muchos y se va a otro lado: el
    /// coto sale de <see cref="CotoSinVolverAlLleno"/>.
    ///
    /// <para>Medido en `oficios3` y `oficios4` (18 bots desde nivel 1): tres cuartos del tiempo de los bots en la cuna, casi siempre
    /// con diez a dieciocho juntos, y el 208 —el otro mapa de novatos— casi vacío. Sin nadie a la vista fue lo más grande del reparto
    /// del tiempo: entre un cuarto y un tercio del de todos. La cuna se elegía por cuántas criaturas nacen ahí, no por cuántos las
    /// cazan, y reaparecen a los treinta segundos y lejos de los jugadores.</para>
    /// </summary>
    public static bool EstaLleno(int personasALaVista) => personasALaVista >= PersonasQueLlenan;

    /// <summary>
    /// LAS BÚSQUEDAS DE COTO SEGUIDAS SIN GANAR NADA, en el mismo mapa: la cuenta sigue si desde la anterior no cambiaron el mapa, la
    /// experiencia ni el nivel, y vuelve a uno si cambió algo. A las <see cref="BusquedasSinGanar"/> el mapa se deja como el lleno
    /// (<see cref="EstaLleno"/>): la búsqueda llega cada medio minuto sin ninguna presa a la vista, y la experiencia sube con cada
    /// golpe, así que son unos tres minutos sin pegarle a nada.
    ///
    /// <para>El lugar lleno se reconocía sólo por la gente a la vista, y en un mapa grande los que se reparten las presas no se ven.
    /// Medido en `early9` y `early10` (30/09): los bots que salían de la cuna llena iban a Lindos por el oro de sus cuatro Águilas, y
    /// con dos o tres cazándolas se quedaban ahí: Osmar 28 minutos en nivel 3, y Rufo 14 sin subir del 3 con la experiencia por
    /// cincuenta, que es 900 por Águila. Cada búsqueda elegía otra vez Lindos.</para>
    /// </summary>
    public static (int Mapa, int Experiencia, int Nivel, int Seguidas) OtraBusquedaSinGanar(
        (int Mapa, int Experiencia, int Nivel, int Seguidas) antes, int mapa, int experiencia, int nivel) =>
        antes.Seguidas > 0 && antes.Mapa == mapa && antes.Experiencia == experiencia && antes.Nivel == nivel
            ? (mapa, experiencia, nivel, antes.Seguidas + 1)
            : (mapa, experiencia, nivel, 1);

    /// <summary>
    /// ¿LO ÚNICO QUE QUEDA ES QUEDARSE DONDE NO LE DA NADA? Si el coto que sale es el mismo mapa que <see cref="OtraBusquedaSinGanar"/>
    /// dejó como lleno, no hay otro al que se llegue: es estar encerrado, y sale con la runa (<see cref="SiEstaEncerrado"/>). Del lugar
    /// lleno de gente, en cambio, sin otro coto se queda: ahí algo caza.
    ///
    /// <para>Lindos es así para el que llega desde la cuna: se entra por un lado y la vuelta es un teleport detrás de una puerta que el
    /// bot no abre, así que desde las Águilas a pie sólo se llega al 63 y al 64.</para>
    /// </summary>
    public static bool LoUnicoEsQuedarseSinGanar(int? mapaDelCoto, int mapa, bool noDaNada) => noDaNada && mapaDelCoto == mapa;

    /// <summary>
    /// A DÓNDE IRSE DE UN LUGAR LLENO: <see cref="ElegirCoto"/> entre los mapas que <paramref name="sirve"/>
    /// (<see cref="SirveParaIrseDelLleno"/>), sin caer a elegir como siempre: null si no hay ninguno, y el bot se queda.
    /// </summary>
    public static (int Mapa, byte X, byte Y, int Saltos)? OtroCotoSinPeligro(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                                                             Func<int, bool> esPresa, Func<int, bool> paga,
                                                                             Func<int, int> rinde, Func<int, bool>? pisable,
                                                                             Func<int, bool> sirve, Func<int, int>? desempate,
                                                                             out bool porElOro, out int porLoQueRinde,
                                                                             bool porLoQueSuma = false) =>
        ElegirCotoEntre(mapas, mapa, desde, esPresa, paga, rinde, pisable, sirve, desempate, out porElOro, out porLoQueRinde,
                        porLoQueSuma);

    /// <summary>
    /// ¿SIRVE PARA IRSE AHÍ DE UN LUGAR LLENO? Si no está lleno también y no nace ahí NADA peligroso para él, sea el mapa seguro o
    /// no: por irse de un lugar lleno no se va a donde lo matan.
    ///
    /// <para>Medido en `oficios6`, con la regla del lugar lleno sin esto: nueve de las catorce muertes en el 208, el otro mapa de
    /// novatos, del Señor de las sombras (pega de 60 a 75 y no camina), a bots de nivel 4 a 11. El coto del 208 era siempre la
    /// baldosa (45,40), a cinco pasos de donde nace, y el 208 es seguro: <see cref="SeCazaAhi"/> no descarta nada en un mapa
    /// seguro, porque la cuna del nivel 1 tiene Lobos que para él son peligrosos.</para>
    /// </summary>
    public static bool SirveParaIrseDelLleno(bool tambienLleno, IEnumerable<int> loQueNace, Func<int, bool> esPeligroso) =>
        !tambienLleno && !loQueNace.Any(esPeligroso);

    /// <summary>¿Sigue lleno ese mapa? Hasta que pasa el rato desde que lo vio lleno.</summary>
    public static bool SigueLleno(IReadOnlyDictionary<int, long> llenoHasta, int mapa, long ahora) =>
        llenoHasta.TryGetValue(mapa, out long hasta) && ahora < hasta;

    /// <summary>
    /// EL COTO, CON LOS LUGARES LLENOS A LA VISTA. Parado en uno lleno, el otro coto sin peligro (<see cref="OtroCotoSinPeligro"/>);
    /// si no hay, el de siempre (<see cref="ElegirCoto"/>). Y si el de siempre cae en OTRO mapa que todavía está lleno para él, ahí no
    /// se vuelve mientras dura: el otro coto sin peligro, o null y se queda donde está.
    ///
    /// <para>Medido en `oficios9`: de 141 veces que un bot dejó un lugar lleno, 60 lo volvió a elegir en la búsqueda siguiente. El
    /// Sastre fue y vino seis veces entre la cuna y el 58 antes de llegar a nivel 5: en el 58 hay cuatro presas y en la cuna
    /// treinta y ocho, y el coto de siempre elige por cuántas hay.</para>
    /// </summary>
    public static (int Mapa, byte X, byte Y, int Saltos)? CotoSinVolverAlLleno(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                                                               Func<int, bool> esPresa, Func<int, bool> paga,
                                                                               Func<int, int> rinde, Func<int, bool>? pisable,
                                                                               Func<int, bool> seCazaAhi, Func<int, bool> sigueLleno,
                                                                               Func<int, bool> sirveParaIrseDelLleno,
                                                                               Func<int, int>? desempate,
                                                                               out bool porElOro, out int porLoQueRinde,
                                                                               Func<int, bool>? nunca = null, bool porLoQueSuma = false)
    {
        if (sigueLleno(mapa)
            && OtroCotoSinPeligro(mapas, mapa, desde, esPresa, paga, rinde, pisable, sirveParaIrseDelLleno, desempate,
                                  out porElOro, out porLoQueRinde, porLoQueSuma) is { } otro)
            return otro;
        var elegido = ElegirCoto(mapas, mapa, desde, esPresa, paga, rinde, pisable, out porElOro, out porLoQueRinde, seCazaAhi, desempate,
                                 nunca, porLoQueSuma);
        if (elegido is { } e && e.Mapa != mapa && sigueLleno(e.Mapa))
            return OtroCotoSinPeligro(mapas, mapa, desde, esPresa, paga, rinde, pisable, sirveParaIrseDelLleno, desempate,
                                      out porElOro, out porLoQueRinde, porLoQueSuma);
        return elegido;
    }

    private readonly Dictionary<int, long> _llenoHasta = new();
    private int _avisoDelCupo;
    private (int Mapa, int Experiencia, int Nivel, int Seguidas) _busquedasSinGanar;
    private readonly Dictionary<int, long> _noDaNadaHasta = new();

    /// <summary>
    /// ¿NO VUELVE A CRUZAR ESE MAPA? No lo cruza de viaje —salvo que sea el destino— si hace menos de un rato se fue de ahí
    /// huyendo de algo que no podía lastimar o de lo del hueco (<see cref="SeVaDelMapaPor"/>).
    ///
    /// <para>La huida ya dejaba ese mapa fuera de los cotos (<see cref="SigueLleno"/>), pero el VIAJE no lo miraba: medido en
    /// `hueco2` (29/09), una Ladrona de nivel 8 se fue del 19 por un Lobo al que no lastimaba, salió al 98 por el borde, eligió
    /// cazar en el 27, y el camino al 27 volvía a entrar al 19 por la misma baldosa, al lado del mismo Lobo. Treinta y cinco
    /// minutos de ida y vuelta, una por segundo: 520 viajes. Es el filtro del viaje que no mira lo mismo que la acción.</para>
    /// </summary>
    public static bool NoVuelveACruzar(IReadOnlyDictionary<int, long> huyoDe, int mapa, int mapaDestino, long ahora) =>
        mapa != mapaDestino && huyoDe.TryGetValue(mapa, out long hasta) && ahora < hasta;

    /// <summary>Lo pisable de una BÚSQUEDA con el mismo filtro de huidas que el viaje (<see cref="NoVuelveACruzar"/>): lo que se
    /// busca por un mapa que el viaje no va a cruzar es un viaje que se corta en el primer tramo. El mapa donde está no cuenta: de
    /// ahí se sale igual.</summary>
    private Func<int, bool> SinHuidas(Func<int, bool> pisable, int dondeEsta)
    {
        long ahora = Environment.TickCount64;
        return m => pisable(m) && (m == dondeEsta || !NoVuelveACruzar(_huyoDe, m, NingunMapa, ahora));
    }

    /// <summary>
    /// ¿LO CRUZA BUSCANDO COTO? Lo de <paramref name="cruza"/> (<see cref="SeCruzaBuscando"/>) y que no sea un mapa que el viaje no
    /// va a cruzar (<see cref="NoVuelveACruzar"/>): con filtros distintos, la búsqueda elegía un coto al que el viaje sólo llegaba por
    /// el camino de siempre. Medido en `early7` (30/09): Fabia se fue del 261 huyendo, eligió cazar en el 262, que desde el 185 queda
    /// justo detrás del 261, y el viaje la mandó por el Lago de Suramei, el de los Ents (ver <see cref="NaceLoQueLoMataDeDos"/>).
    /// </summary>
    public static Func<int, bool> CruzaSinHuidas(Func<int, bool> cruza, IReadOnlyDictionary<int, long> huyoDe, long ahora) =>
        m => cruza(m) && !NoVuelveACruzar(huyoDe, m, 0, ahora);

    /// <summary>
    /// ¿DESDE ESE MAPA TIENE CÓMO VOLVER A COMPRAR? Si a <see cref="Navegante.TopeDeMapas"/> mapas o menos, por donde
    /// <paramref name="pasa"/>, hay un mapa seguro donde usar la runa —y la runa lo lleva a donde le venden, <paramref name="conRuna"/>—
    /// o un pueblo con quien le venda lo esencial (<paramref name="tieneTienda"/>). Se prueba desde cada baldosa de
    /// <paramref name="desdeDonde"/>, que son de las zonas del mapa donde nacen las criaturas: un mapa puede tener zonas que no se tocan.
    ///
    /// <para>Ahí no se va a cazar (decisión del autor, 30/09: "que no se meta ahí", para todos). Medido en `tardeA` y `tardeB`:
    /// Milo, republicano de nivel 23, cazaba en el 19, del lado imperial; sin comida ni pociones, el mapa seguro para su runa quedaba
    /// a seis mapas —Ullathorpe, Nix y Banderbill tienen guardias imperiales que van por él— y el viaje largo va sólo por donde no hay
    /// peligro: se quedó sin energía y lo mató un Lobo en las dos corridas. Cinco mapas es el viaje que puede tomar el camino de
    /// siempre (<see cref="CaminoDelViaje"/>), que es el que queda cuando no hay pociones.</para>
    /// </summary>
    public static bool TieneComoVolver(Navegante mapas, int mapa, IEnumerable<(byte X, byte Y)> desdeDonde, Func<int, bool> pasa,
                                       Func<int, bool> mapaSeguro, Func<int, bool> tieneTienda, bool conRuna) =>
        (conRuna && mapaSeguro(mapa)) || tieneTienda(mapa)
        || desdeDonde.Any(d => (conRuna && mapas.MapaMasCercano(mapa, d, mapaSeguro, pasa) is not null)
                               || mapas.MapaMasCercano(mapa, d, tieneTienda, pasa) is not null);

    /// <summary>
    /// LOS FILTROS DE <see cref="TieneComoVolver"/> para un bando, un nivel y una vida: por dónde pasa —donde lo dejan entrar, sin
    /// guardias que vayan por él y sin nada que lo mate de dos golpes (<see cref="NaceLoQueLoMataDeDos"/>)—, dónde anda la runa y
    /// dónde le venden pociones, comida o bebida. Los usan el bot y los tests, para que sean los mismos.
    /// </summary>
    public static (Func<int, bool> Pasa, Func<int, bool> MapaSeguro, Func<int, bool> TieneTienda) FiltrosDeLaVuelta(
        GameData datos, ServerIni? ini, byte bando, int nivel, int vida)
    {
        Func<int, bool> guardias = m => HayGuardiaQueVaPor(m, bando, nivel, datos, ini);
        Func<int, bool> pasa = m => PuedeEntrar(nivel, m, datos, ini) && !guardias(m) && !NaceLoQueLoMataDeDos(datos, m, vida);
        Func<int, bool> seguro = m => MapaSeguroPara(m, bando, nivel, datos, ini);
        Func<int, bool> tienda = m => ElMercaderLeVende(ini, datos.MapBattleMode(m), bando) && !guardias(m)
            && datos.MapSpawns.TryGetValue(m, out var nacen)
            && nacen.Any(q => datos.Npc((short)q.NpcIndex) is { StockItems: { Count: > 0 } stock }
                              && stock.Any(s => datos.Obj((short)s.ObjIndex) is { IsPotion: true, SubType: 3 } or { IsFood: true }
                                                                                 or { IsDrink: true }));
        return (pasa, seguro, tienda);
    }

    /// <summary>Desde dónde se mira <see cref="TieneComoVolver"/> en un mapa: hasta tres de las baldosas donde nacen sus criaturas —la
    /// primera, la del medio y la última—, que suelen caer en las zonas que se cazan.</summary>
    public static IReadOnlyList<(byte X, byte Y)> DesdeDondeSeCaza(GameData datos, int mapa)
    {
        var baldosas = new List<(byte X, byte Y)>();
        if (datos.MapSpawns.TryGetValue(mapa, out var spawns) && spawns.Count > 0)
            foreach (int i in new[] { 0, spawns.Count / 2, spawns.Count - 1 }.Distinct())
                baldosas.Add(((byte)spawns[i].X, (byte)spawns[i].Y));
        return baldosas;
    }

    /// <summary>
    /// <see cref="TieneComoVolver"/> para este bot, con la runa si la tiene y lo lleva a donde le venden. Se guarda por mapa, nivel
    /// y runa: buscarlo es recorrer varios mapas, y la búsqueda de coto lo pregunta por cada uno.
    /// </summary>
    private bool TieneComoVolverDesde(int mapa, SentidosDelBot sentidos)
    {
        bool conRuna = !_runaNoSirveParaComprar && TieneRunaQueSirve(sentidos);
        // EN EL ÚLTIMO NIVEL DE NOVATO, LA VUELTA DEL QUE YA NO LO ES: ver `NivelParaLaVuelta`.
        int nivel = NivelParaLaVuelta(sentidos.Nivel);
        if (_comoVolver.TryGetValue((mapa, nivel, conRuna), out bool sabido)) return sabido;
        if (_comoVolver.Count > 2_000) _comoVolver.Clear();
        var (pasa, seguro, tienda) = FiltrosDeLaVuelta(_entorno.Datos, _entorno.Ini, _miBando, nivel, sentidos.VidaMaxima);
        var desde = DesdeDondeSeCaza(_entorno.Datos, mapa);
        bool puede = desde.Count == 0 || TieneComoVolver(_entorno.Mapas, mapa, desde, pasa, seguro, tienda, conRuna);
        _comoVolver[(mapa, nivel, conRuna)] = puede;
        return puede;
    }

    /// <summary>Lo que ya se supo de <see cref="TieneComoVolverDesde"/>, por mapa, nivel y runa.</summary>
    private readonly Dictionary<(int Mapa, int Nivel, bool ConRuna), bool> _comoVolver = new();

    /// <summary>Los mapas de los que se fue huyendo, hasta cuándo no los cruza de viaje (ver <see cref="NoVuelveACruzar"/>).</summary>
    private readonly Dictionary<int, long> _huyoDe = new();
    private const int PersonasQueLlenan = 3, LlenoMs = 5 * 60_000;

    /// <summary>
    /// HASTA CUÁNDO NO VUELVE A UN MAPA QUE DEJA: el lleno de gente a la vista (<see cref="EstaLleno"/>), un rato; el que no le dio nada
    /// —seis búsquedas sin ganar (<see cref="OtraBusquedaSinGanar"/>) o el pozo (<see cref="SaleDelPozo"/>)—, el triple. Con el mismo
    /// rato para los dos, volvía apenas se le vencía. Medido en la ronda 34 (05/10): en `early131` Rufo, Mago de nivel 1, salió del pozo
    /// de Lindos a las 09:06:01 y lo volvió a elegir a las 09:12:18; once viajes entre la cuna, el 58 y Lindos y casi veinte minutos
    /// hasta el nivel 5, contra 1,8 de la mediana. Y en `tardeR1` Ivo, nivel 25, dejó el 823 sin ganar a las 09:12:07 por el 824, dejó
    /// el 824 a las 09:18:26 y volvió al 823, con el 746 —que suma más que los dos— a dos mapas: los cinco republicanos se
    /// amontonaban en el 823 y el 824 a unos 5 mil por minuto cada uno, y Ivo solo en el 824 sacaba de 9 a 13 mil.
    /// </summary>
    public static long LoDejaHasta(long ahora, bool porqueNoLeDaNada) => ahora + (porqueNoLeDaNada ? NoLeDaNadaMs : LlenoMs);

    private const int NoLeDaNadaMs = 3 * LlenoMs;
    /// <summary>Cuántas búsquedas de coto seguidas sin ganar nada dejan el mapa como lleno: ver <see cref="OtraBusquedaSinGanar"/>.</summary>
    public const int BusquedasSinGanar = 6;

    /// <summary>
    /// ¿CAZA DONDE YA ESTÁ EL CUPO DE BOTS (<see cref="CupoDeCazadores"/>)? El que no tiene para comer (<see cref="SinPlataParaComer"/>), si
    /// no encuentra otro coto. En la base del tester de la 1.1.21 (07/12, 184 bots), Nadia, Bauti, Héctor, Senda, Rocío, Duna y Mirta, con
    /// energía pero sin plata ni préstamo, buscaban coto cada pocos segundos y no encontraban ninguno: los mapas con presas para ellos
    /// ya tenían su cupo. Parados en el pueblo no juntaban para comer, y sin comer la energía no vuelve.
    /// </summary>
    public static bool CazaSinMirarElCupo(int plata, bool faltaComida, bool faltaBebida) => SinPlataParaComer(plata, faltaComida, faltaBebida);

    /// <summary>
    /// ¿SALE DEL POZO? En un mapa seguro del que no se llega a pie a ningún otro coto (Lindos: se entra por un lado y la vuelta es un
    /// teleport detrás de una puerta que el bot no abre), el que acaba de llegar a comprar se va con la runa, y el que caza se va en cuanto
    /// pasa <see cref="PozoSinGanarMs"/> sin ganar experiencia, sin esperar las <see cref="BusquedasSinGanar"/> búsquedas, que con una
    /// presa a la vista llegan cada <see cref="PacienciaSinPresaMs"/>. La runa del que está en un mapa seguro lo lleva a casa.
    ///
    /// <para>Medido (02-03/10) en `early110` a `early121`: 60 estadías en Lindos, 36 minutos de bot por corrida, 31 de ellos después de
    /// la última subida de nivel; 27 eran de compras (Dalia por la Caña de Pesca, los que salían de Rinkel por el Sastre) y después de
    /// comprar se quedaban con las cuatro Águilas, y la salida esperaba 4,4 minutos de mediana hasta "sin ganar" y otro más hasta la
    /// runa. Salir caminando no ahorra nada: la runa del novato deja donde deja el teleport.</para>
    /// </summary>
    public static bool SaleDelPozo(bool recienCompro, long sinGanarMs) => recienCompro || sinGanarMs >= PozoSinGanarMs;

    /// <summary>Cuánto sin ganar experiencia en un pozo antes de irse: ver <see cref="SaleDelPozo"/>.</summary>
    public const int PozoSinGanarMs = 90_000;

    /// <summary>Cuánto dura "recién compró ahí" para <see cref="SaleDelPozo"/>.</summary>
    private const int RecienCompradoMs = 5 * 60_000;

    /// <summary>Desde cuándo no cambia la experiencia, el nivel ni el mapa (ver <see cref="SaleDelPozo"/>).</summary>
    public static (int Mapa, int Experiencia, int Nivel, long Desde) LaUltimaGanancia(
        (int Mapa, int Experiencia, int Nivel, long Desde) antes, int mapa, int experiencia, int nivel, long ahora) =>
        antes.Desde > 0 && antes.Mapa == mapa && antes.Experiencia == experiencia && antes.Nivel == nivel
            ? antes : (mapa, experiencia, nivel, ahora);

    private (int Mapa, int Experiencia, int Nivel, long Desde) _ganancia;

    /// <summary>Dónde y cuándo compró por última vez (ver <see cref="SaleDelPozo"/>).</summary>
    private (int Mapa, long Cuando) _comproEn;

    /// <summary>
    /// CUÁNTO LE GUSTA ESE MAPA A ESTE BOT, para desempatar entre cotos que rinden lo mismo. Sale de la semilla del nombre,
    /// así que es siempre el mismo para el mismo bot —cada uno tiene "su" lugar— y distinto entre bots.
    ///
    /// <para>Medido en `tarde2`: cinco de los ocho bots, de nivel 14 a 19, cazando en el mismo mapa (807), veintidós presas
    /// para cinco, peleando el 8 % del tiempo; mientras tanto Fabia, sola en el 261, peleaba el 28 % y subió tres niveles
    /// en catorce minutos. Los cinco salían de comprar en el 815, y a dos saltos de ahí lo que más rinde —la Rata Gigante,
    /// 220— empata en varios mapas: ganaba siempre el más cercano.</para>
    /// </summary>
    public static int CuantoLeGusta(int propio, int mapa)
    {
        uint h = unchecked((uint)propio * 0x9E3779B1u ^ (uint)mapa * 0x85EBCA77u);
        h ^= h >> 15;
        h = unchecked(h * 0x2C1B3C6Du);
        h ^= h >> 12;
        return (int)(h & int.MaxValue);
    }

    /// <summary>
    /// DE LOS SPAWNS DONDE CAZAR, LOS QUE NO TIENEN ALGO PELIGROSO NACIENDO A LA VISTA (<see cref="AlAlcanceDeSuVista"/>). Si no queda
    /// ninguno, todos: mejor ir a cazar que quedarse sin coto.
    /// </summary>
    public static List<(byte X, byte Y)> LejosDelPeligro(IReadOnlyList<(byte X, byte Y)> presas, IReadOnlyCollection<(byte X, byte Y)> peligros)
    {
        var lejos = presas.Where(t => !peligros.Any(o => AlAlcanceDeSuVista(t, o))).ToList();
        return lejos.Count > 0 ? lejos : presas.ToList();
    }

    /// <summary>
    /// EL DESTINO EN OTRO MAPA, LEJOS DEL PELIGRO: el spawn que eligió el navegante si no tiene nada peligroso naciendo a la vista; si
    /// lo tiene, el más cercano a él que no lo tenga y al que se llega desde ahí (la misma zona del mapa). Si no hay ninguno, el del
    /// navegante.
    ///
    /// <para>Para otro mapa el navegante da el spawn de presa más cercano a la entrada, sin mirar qué nace al lado, y el reparto de
    /// <see cref="LejosDelPeligro"/> recién corría al llegar. Medido en `oficios6`: el coto del 208 era siempre la baldosa (45,40), a
    /// cinco pasos de donde nace el Señor de las sombras (pega de 60 a 75), y fueron ahí tanto los que dejaban la cuna llena como
    /// los que iban por el oro: nueve de catorce muertes.</para>
    /// </summary>
    public static (byte X, byte Y) DestinoLejosDelPeligro(Navegante mapas, int mapa, (byte X, byte Y) elegido,
                                                          IReadOnlyList<(byte X, byte Y)> presas,
                                                          IReadOnlyCollection<(byte X, byte Y)> peligros)
    {
        if (!peligros.Any(o => AlAlcanceDeSuVista(elegido, o))) return elegido;
        (byte X, byte Y)? mejor = null;
        foreach (var t in presas.OrderBy(t => Math.Abs(t.X - elegido.X) + Math.Abs(t.Y - elegido.Y)))
        {
            if (peligros.Any(o => AlAlcanceDeSuVista(t, o))) continue;
            if (mapas.HayComoLlegar(mapa, elegido, t, ToleranciaDelCoto) is null) continue;
            mejor = t;
            break;
        }
        return mejor ?? elegido;
    }

    /// <summary>¿Vale ir por lo que paga? Si tiene al menos una que paga por cada <see cref="PresasPorCadaUnaQuePaga"/> presas del
    /// coto más poblado.</summary>
    public static bool ValeMudarsePorElOro(int quePagan, int presasDelPoblado) => quePagan * PresasPorCadaUnaQuePaga >= presasDelPoblado;

    /// <summary>
    /// ¿VALE MUDARSE POR LO QUE RINDE? Cuando el bicho más gordo que se anima a cazar allá da varias veces lo que el
    /// más gordo de acá. La comparación es contra lo que TIENE, no contra un número fijo: en la cuna un nivel 1 caza
    /// Escorpiones de 38 y lo mejor a dos mapas son Serpientes de 25, así que se queda —y hace bien—; el mismo bot en
    /// nivel 13 sigue con el Lobo de 115 teniendo Esqueletos Guerreros de 270 al lado, y ahí se muda.
    /// </summary>
    public static bool ValeMudarsePorLoQueRinde(int rindeAca, int rindeAlla) => rindeAlla >= LoMinimoParaMudarse(rindeAca);

    /// <summary>
    /// LO MENOS QUE TIENE QUE SUMAR OTRO MAPA PARA MUDARSE, pasado el novato (<see cref="EligePorLoQueSuma"/>): una vez y media lo de acá,
    /// no el doble. La suma premia los mapas con muchas presas flojas, y en el late las bajas por minuto son parejas (unas 1,3 por bot,
    /// medido en `tardeP1` a `P4`, 04/10): lo que decide es lo que da cada una. Kael, de nivel 25 en el 12 (Serpientes, Esqueletos y
    /// Goblins, suma 2510, 84 por presa) se quedaba con el 18 a un mapa (Zombies y Lobos, suma 4920, 205 por presa) por un 2 %, y hacía
    /// 5 mil de experiencia por minuto contra los 17 mil de Rufo en el 18. Para cruzar peligro sigue el doble (<see cref="CotoCruzandoPeligro"/>).
    /// </summary>
    public static int LoMinimoParaMudarsePorLaSuma(int sumaAca) => sumaAca <= 0 ? 1 : sumaAca * 3 / 2;

    /// <summary>Lo menos que tiene que rendir otro lugar para que valga mudarse (<see cref="ValeMudarsePorLoQueRinde"/>).</summary>
    public static int LoMinimoParaMudarse(int rindeAca) => rindeAca <= 0 ? 1 : rindeAca * VecesQueTieneQueRendir;

    /// <summary>
    /// ¿ELIGE EL COTO POR LO QUE SUMA EL MAPA? Desde el último nivel de novato, sí: la experiencia de todas las presas que nacen
    /// ahí, y hasta <see cref="SaltosHastaElCotoQueSuma"/> mapas. Antes, por la criatura más gorda a dos mapas, que es lo que lo saca
    /// de la cuna: por lo que suma, la cuna —cincuenta y tres criaturas— gana. En el último nivel de novato la cuna ya no cuenta
    /// (<see cref="NoSeGraduaAhi"/>).
    ///
    /// <para>Por la más gorda, en el late gana un mapa con dos Zombies y el resto de relleno. Medido en `tardeL1` y `tardeL2`
    /// (30/09): Elmo, de nivel 27, pasó las dos corridas enteras en el 14 —dos Zombies y diez Lobos— con el 18 a un mapa —doce Zombies y
    /// doce Lobos—: la criatura más gorda es la misma de los dos lados y no valía mudarse. Y Nadia, de nivel 24, en el 25 —dos
    /// Zombies entre Murciélagos y Serpientes— con el 18 a dos. Preguntado a la data: desde Rinkel, que es adonde vuelve a
    /// comprar, un nivel 26 elegía los Lobos del 19, a dos mapas, con doce Zombies en el 13 y en el 18, a tres.</para>
    ///
    /// <para>Y EN EL 15 LO MISMO, con el 261 y el 262: medido en `cadena2` (30/09), Gonzo pasó treinta y seis minutos en el 15 en
    /// el 261 —diecisiete Esqueletos de 66 y tres Esqueletos Guerreros, donde también cazaban Ciro, Lira e Ivo— sin juntar los trece
    /// Esqueletos que pide ese nivel, con el 262 al lado —trece Esqueletos Guerreros y diez Zombies—. Preguntado a la data: desde
    /// el 261, un nivel 15 se queda por la criatura más gorda y se va al 262 por lo que suma.</para>
    /// </summary>
    public static bool EligePorLoQueSuma(int nivel) => nivel >= GameLimits.NewbieMaxLevel;

    private const int SaltosHastaElCoto = 2, SaltosHastaElCotoQueSuma = 4, PresasPorCadaUnaQuePaga = 4, VecesQueTieneQueRendir = 2;

    private const int NivelParaEntrenar = 20, SaltosHastaLaMazmorra = 8;
    // En Minas Thyr hay que bordear las arañas. El goblin que parece a 26 pasos de la puerta queda a 68 por piso transitable.
    private const int UltimoNivelDeEntrada = 24, PasosEnLaEntradaDeMazmorra = 75, ExperienciaDeUnGoblin = 160;
    private long _proximoEntrenamiento;

    private bool SaleAEntrenar(int nivel) => SaleAEntrenar(_clase, nivel);

    internal static bool SaleAEntrenar(byte clase, int nivel) => nivel >= NivelParaEntrenar && !TieneOficioPrincipal(clase);

    private static bool TieneOficioPrincipal(byte clase) =>
        clase is ClasePescador or ClaseHerrero or ClaseLenador or ClaseMinero or ClaseCarpintero or ClaseSastre;

    private static bool EsMazmorra(GameData datos, int mapa) =>
        string.Equals(datos.MapZone(mapa), "DUNGEON", StringComparison.OrdinalIgnoreCase);

    // Son los pisos donde se entrena, no los mapas de superficie donde están las entradas.
    // Los niveles de transición sirven para las dos franjas; el acceso real lo decide el servidor.
    internal static bool EsDestinoDeLaGuia(int mapa, int nivel) =>
        (nivel is >= 20 and <= 30 && mapa is (>= 40 and <= 45) or 115 or 116 or 753)
        || (nivel is >= 30 and <= 40 && mapa is 48 or 113 or 117 or (>= 140 and <= 145) or 205 or 207)
        || (nivel >= 40 && mapa is (>= 209 and <= 211) or (>= 230 and <= 232));

    // En las mazmorras de nivel 20 se puede entrenar cerca de la entrada, aunque más adentro nazcan presas peligrosas.
    internal static (int Mapa, byte X, byte Y, int Saltos, IReadOnlySet<(byte X, byte Y)> Evitar)? EntradaParaEntrenar(
        GameData datos, Navegante mapas, ServerIni ini, int mapa, (byte X, byte Y) desde, int nivel, int vidaMaxima,
        Func<int, bool> esPresa, Func<int, bool> esPeligroso, Func<int, bool> cruza, Func<int, bool> nunca, bool explorar)
    {
        if (nivel is < NivelParaEntrenar or > UltimoNivelDeEntrada || ini.NivelMinimoPorMapa.Count == 0) return null;
        bool EsEntrada(int m) => ini.NivelMinimoPorMapa.GetValueOrDefault(m) == NivelParaEntrenar
            && EsMazmorra(datos, m) && !nunca(m);

        (int Mapa, byte X, byte Y, int Saltos, IReadOnlySet<(byte X, byte Y)> Evitar)? Probar(
            int m, (byte X, byte Y) entrada, int saltos)
        {
            if (!EsEntrada(m) || !datos.MapSpawns.TryGetValue(m, out var nacen)) return null;
            if (nacen.Any(s => datos.Npc(s.NpcIndex) is { Hostile: true } n && UnGolpeLoMata(n, vidaMaxima))) return null;
            var amenazas = nacen.Where(s => esPeligroso(s.NpcIndex)).Select(s => ((byte)s.X, (byte)s.Y)).ToArray();
            if (amenazas.Any(a => AlAlcanceDeSuVista(entrada, a))) return null;
            var evitar = ZonasQueEvitaElTransportista(entrada, amenazas);
            foreach (var s in nacen.OrderBy(s => Math.Abs(s.X - entrada.X) + Math.Abs(s.Y - entrada.Y)))
            {
                var presa = ((byte)s.X, (byte)s.Y);
                if (Math.Abs(s.X - entrada.X) + Math.Abs(s.Y - entrada.Y) > PasosEnLaEntradaDeMazmorra
                    || evitar.Contains(presa) || !esPresa(s.NpcIndex)
                    || datos.Npc(s.NpcIndex) is not { GiveExp: >= ExperienciaDeUnGoblin }) continue;
                if (mapas.HayComoLlegar(m, entrada, presa, ToleranciaDelCoto, evitar) is { Count: var pasos }
                    && pasos <= PasosEnLaEntradaDeMazmorra
                    && mapas.TieneSalidaCerca(m, presa, evitar, cruza, PasosEnLaEntradaDeMazmorra))
                    return (m, presa.Item1, presa.Item2, saltos, evitar);
            }
            return null;
        }

        if (Probar(mapa, desde, 0) is { } local) return local;
        if (!explorar) return null;
        // A una entrada que sólo sirve por el sector inicial se llega por mapas seguros. No se usa para atravesar la cueva.
        foreach (var (m, saltos, entrada, _) in mapas.MapasAlcanzables(mapa, desde, SaltosHastaLaMazmorra,
            m => cruza(m) || EsEntrada(m), soloDestino: m => !cruza(m)))
            if (Probar(m, entrada, saltos) is { } coto) return coto;
        return null;
    }

    // Conservar una mazmorra que todavía tiene presas útiles. Para salir a explorar, mirar más lejos que en una cacería común.
    internal static (int Mapa, byte X, byte Y, int Saltos)? CotoDeEntrenamiento(GameData datos, Navegante mapas, int mapa,
        (byte X, byte Y) desde, Func<int, int> rinde, Func<int, bool> cruza, Func<int, bool> sirve, bool explorar, int nivel,
        Func<int, int>? desempate = null, Func<int, (byte X, byte Y), int>? sumaComun = null)
    {
        bool Mazmorra(int m) => EsMazmorra(datos, m) || EsDestinoDeLaGuia(m, nivel);
        bool enMazmorra = Mazmorra(mapa);
        if (!explorar && !enMazmorra) return null;
        var aca = mapas.LoQueSuma(mapa, desde, rinde);
        if (aca is { } local && enMazmorra && sirve(mapa)) return (mapa, local.X, local.Y, 0);
        if (!explorar) return null;

        var pasos = new Dictionary<int, bool>();
        bool Pasa(int m) => pasos.TryGetValue(m, out bool puede) ? puede : pasos[m] = cruza(m);
        bool TienePresas(int m) => datos.MapSpawns.TryGetValue(m, out var spawns) && spawns.Any(sp => rinde(sp.NpcIndex) > 0);
        // Entre cotos cercanos con rendimiento comparable, primero la guía del nivel y después el gusto de cada bot.
        int Preferencia(int m) => (EsDestinoDeLaGuia(m, nivel) ? 1 << 30 : 0) + ((desempate?.Invoke(m) ?? 0) >>> 1);
        var destino = mapas.CotoQueMasSuma(mapa, desde, rinde, SaltosHastaLaMazmorra, Pasa,
                                          m => Mazmorra(m) && TienePresas(m) && sirve(m), Preferencia, soloMasCercanos: true);
        // Si no hay mazmorra adecuada, buscar presas acordes en el campo cuando acá no tenga ninguna.
        if (destino is null && (aca is null || !sirve(mapa)))
            destino = mapas.CotoQueMasSuma(mapa, desde, rinde, SaltosHastaElCotoQueSuma, Pasa,
                                          m => TienePresas(m) && sirve(m), desempate);
        // PERO NO A UN CAMPO QUE, CONTADO COMO SIEMPRE (<paramref name="sumaComun"/>), SUMA MENOS QUE ACÁ: medido en la ronda 100
        // (`late1`-`late7`, 12/11), Gonzo, de nivel 26, dejaba en el primer segundo el 746 —Manos Peludas, Sierpes y Crías, 2708,
        // que no pasan el umbral del entrenamiento— por el 823 (2604), y ganaba 269 mil por corrida contra 789 en octubre, cuando
        // cazaba el 746 y de ahí saltaba con la runa al 191. Sin mirar lo de acá (ronda 101, `lateb1`-`lateb7`) Gonzo volvía a
        // 633 mil, pero los otros catorce perdían: la vuelta al campo es la que mueve al resto a presas más gordas. Y frenándola de
        // campo a campo (ronda 103, `lated1`-`lated7`), los diez que no eran del bolsón seguían perdiendo un 12 %: sólo al salir de
        // una mazmorra.
        if (enMazmorra && destino is { } campo && !Mazmorra(campo.Mapa) && sumaComun is not null
            && sumaComun(campo.Mapa, (campo.X, campo.Y)) < sumaComun(mapa, desde))
            destino = null;
        return destino is { } coto ? (coto.Mapa, coto.X, coto.Y, coto.Saltos) : null;
    }

    /// <summary>
    /// EL COTO AL QUE SÓLO SE LLEGA CRUZANDO PELIGRO, si suma el doble de lo mejor que tiene sin cruzarlo (acá o a
    /// <see cref="SaltosHastaElCotoQueSuma"/> mapas o menos por donde <paramref name="cruzaSinPeligro"/>); null si no hay. El coto en sí
    /// tiene que servir (<paramref name="seCazaAhi"/>: sin nada peligroso que nazca ahí y con cómo volver a comprar); lo que cruza es
    /// el camino, por donde va el rescate del varado (<paramref name="pisable"/>, ver <see cref="PisableDelRescate"/>). Sin nada que
    /// cazar sin peligro, null: eso lo resuelve <see cref="SiEstaEncerradoAsync"/>.
    ///
    /// <para>Decisión del autor (04/10): <i>"si rinde sí, de última si se muere que se joda"</i>. Medido en las 32 corridas de 30
    /// minutos desde `armar2.estado` (`fase5/campo`, de `tardeD` a `tardeN26`; experiencia con `experiencia_ganada.py`): Gonzo,
    /// Cazador republicano de nivel 22, ganó de 2,5 a 3,7 mil de experiencia por minuto en 19 y de 5,9 a 7,4 en 13, y quedó entre
    /// el 7.º y el 12.º de los 12 bots de nivel 17 o más; la mediana de los otros once va de 4,6 a 9,1 según la corrida. En las
    /// dos modas pasó casi todo el tiempo en los Bosques de Illiandor (195 y 196: trece Lobos, suman 1495): 24 minutos en
    /// `tardeN23` y 23 en `tardeN1`, de las altas, y 24 en `tardeN25`, de las bajas. Ese bolsón está cerrado por el Oso Pardo
    /// (193 y 203), el Basilisco (202) y la Araña Gigante (273): sin cruzarlos no hay otro coto ni a nueve mapas, y cruzándolos,
    /// a cuatro, el 191 suma 3415.</para>
    ///
    /// <para>Con el cruce, en `tardeN22`, `tardeN24` y `tardeN26` Gonzo ganó 203,8, 199,4 y 222,4 mil en los 30 minutos; sin él,
    /// en `tardeN23` y `tardeN25`, 204,5 y 102,3: tres corridas contra dos no se separan de la moda alta que ya tenía. Por el
    /// camino frena a cazar lo que rinda parecido (<see cref="ValeFrenarElViaje"/>): 33, 33 y 34 veces, y pasó entre 7 y 14
    /// minutos en cada uno de los mapas 193 y 192, y 9, 2 y 7 en el 191.</para>
    /// </summary>
    public static (int Mapa, byte X, byte Y, int Saltos)? CotoCruzandoPeligro(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                                                             Func<int, int> rinde, Func<int, bool> cruzaSinPeligro,
                                                                             Func<int, bool> pisable, Func<int, bool> seCazaAhi,
                                                                             Func<int, int>? desempate = null)
    {
        int aca = seCazaAhi(mapa) ? mapas.LoQueSuma(mapa, desde, rinde)?.Suma ?? 0 : 0;
        int sinPeligro = Math.Max(aca, mapas.CotoQueMasSuma(mapa, desde, rinde, SaltosHastaElCotoQueSuma, cruzaSinPeligro, seCazaAhi)?.Suma ?? 0);
        if (sinPeligro <= 0) return null;
        return mapas.CotoQueMasSuma(mapa, desde, rinde, SaltosHastaElCotoQueSuma, pisable, seCazaAhi, desempate,
                                    LoMinimoParaMudarse(sinPeligro)) is { } alla && alla.Mapa != mapa
            ? (alla.Mapa, alla.X, alla.Y, alla.Saltos)
            : null;
    }

    /// <summary>
    /// Cuando hace rato que no aparece una presa, viajar a un mapa donde haya. Devuelve si se ocupó de esto.
    ///
    /// <para>La PACIENCIA es lo que hace que esto no sea un bot que vive viajando: recién se mueve después de
    /// varios minutos sin ver nada a lo que animarse, que es más o menos lo que aguanta una persona dando
    /// vueltas al pedo. Y el destino sale del navegante con el MISMO criterio con el que elige presa, así que
    /// no viaja a un mapa lleno de cosas que le quedan grandes.</para>
    /// </summary>
    private async Task<bool> BuscarDondeCazarAsync(TransporteDeBot transporte, SentidosDelBot sentidos,
                                                   int vidaMaxima, int nivel, bool veAlgunaPresa,
                                                   Task cerrada, CancellationToken ct, bool soloEntrenamiento = false)
    {
        // SIN ENERGÍA PARA PELEAR TAMPOCO SE SALE A BUSCAR DÓNDE CAZAR: se llega y no se puede pegar. Medido: con
        // GolpeTolerable en 3, las diez muertes de una corrida de quince minutos fueron de los dos bots con la energía en
        // cero (ocho y dos), y la sonda ya los había visto así saliendo a buscar coto. Para ellos, con el valor 3 el lobo
        // pasa a ser presa, y el lobo paga cincuenta: los cotos que se elegían eran de lobos.
        if (!TieneFuelleParaPelear(sentidos)) return false;
        // Y LA PACIENCIA NO CORRE DONDE NO NACE NADA: ver <see cref="AcaPuedeAparecerAlgo"/>.
        long ahora = Environment.TickCount64;
        if (soloEntrenamiento)
            _proximoEntrenamiento = ahora + _rng.Next(120_000, 180_000);
        else
        {
            if (AcaPuedeAparecerAlgo(sentidos.Mapa) && EsperaParaBuscarCoto(veAlgunaPresa, ahora - _ultimaPresaQuePaga)) return false;
            _ultimaPresaQuePaga = ahora;   // se haya podido o no: no se reintenta en el paso siguiente
        }

        // PRIMERO UN COTO QUE PAGUE, y recién si no hay ninguno al alcance, cualquiera. El coto se elegía por
        // "hay al menos una presa", sin mirar si soltaba oro — y así la única serpiente del mapa 1 alcanzaba para
        // mandar ahí a cinco bots, que se la repartieron durante media hora sin ganar una moneda. Pero no a cualquier
        // precio: ver `ElegirCoto`.
        bool conPociones = SeAnimaComoConPociones(sentidos);
        bool conPocionesDeVerdad = PocionesDeVida(sentidos) >= PocionesParaPelear;   // la huida con la vida en rojo y el entrenamiento: ver `SeAnimaComoConPociones`
        if (soloEntrenamiento && !conPocionesDeVerdad) return false;
        bool curaVeneno = AntidotosDe(sentidos) > 0;
        Func<int, bool> esPresa = f => EsPresa((short)f, vidaMaxima, nivel, conPociones, curaVeneno);
        Func<int, bool> esPeligroso = f => EsPeligroso((short)f, vidaMaxima, nivel, conPociones, curaVeneno);
        Func<int, IEnumerable<int>> loQueNace = m => _entorno.Datos.MapSpawns.TryGetValue(m, out var nacen)
            ? nacen.Select(sp => sp.NpcIndex) : Enumerable.Empty<int>();
        // EN EL MAPA DE LOS GUARDIAS QUE VAN POR ÉL NO SE CAZA, tampoco en una ciudad del otro bando que no sea pk: ver `ElegirCoto`.
        // NI EN EL DUNGEON DE NOVATOS EN EL ÚLTIMO NIVEL, ni entre los guardias que van a ir por él al dejar de ser novato: ver
        // `NoSeGraduaAhi` y `NoSeGraduaEntreGuardias`.
        // NI DONDE NO TIENE CÓMO VOLVER A COMPRAR, y en el último nivel de novato como graduado: ver `TieneComoVolver` y
        // `NivelParaLaVuelta`.
        // NI DE DONDE YA SE FUE HUYENDO DOS VECES EN ESTE NIVEL: ver `HuidasDelNivel`.
        Func<int, bool> nunca = m => HayGuardiaQueLoAtaca(m) || NoSeGraduaAhi(nivel, _entorno.Datos.MapZone(m))
                                     || NoSeGraduaEntreGuardias(m, _miBando, nivel, _entorno.Datos, _entorno.Ini)
                                     || !TieneComoVolverDesde(m, sentidos) || _huidasDelNivel.NoVuelve(m, nivel)
                                     || NoCazaDondeLoMataron(m, ahora);
        Func<int, bool> seCazaAhi = m => SeCazaAhi(_entorno.Datos.IsPkMap(m), loQueNace(m), esPeligroso) && !nunca(m);
        // Y LLENO TAMBIÉN EL QUE YA TIENE TODOS LOS BOTS QUE LE CABEN: ver `CupoDeCazadores` y `SobranCazadores`.
        var otrosBots = new Dictionary<int, List<(int Nivel, string Nombre)>?>();
        List<(int Nivel, string Nombre)>? otrosEn(int m)
        {
            if (!otrosBots.TryGetValue(m, out var otros)) otrosBots[m] = otros = _entorno.PorMapa.Otros(m, this);
            return otros;
        }
        int miMapa = sentidos.Mapa;
        // EL QUE NO TIENE PARA COMER NO MIRA EL CUPO si no encuentra otro coto: ver `CazaSinMirarElCupo`.
        bool sinCupo = false;
        bool lleno(int m) => SigueLleno(_llenoHasta, m, ahora)
            || (!sinCupo && otrosEn(m) is { } ahi
                && SobranCazadores(m == miMapa, CupoDeCazadores(loQueNace(m).Count(f => esPresa(f))), ahi, nivel, Nombre));
        if (otrosEn(miMapa) is { } conmigo && _avisoDelCupo != miMapa
            && SobranCazadores(true, CupoDeCazadores(loQueNace(miMapa).Count(f => esPresa(f))), conmigo, nivel, Nombre))
        {
            _avisoDelCupo = miMapa;
            Console.WriteLine($"[bot {Nombre}] sobran cazadores en m{miMapa}: {conmigo.Count} bots más, cupo {CupoDeCazadores(loQueNace(miMapa).Count(f => esPresa(f)))}");
        }
        // EL LUGAR LLENO SE DEJA POR UN RATO: ver `EstaLleno`.
        if (!veAlgunaPresa && EstaLleno(sentidos.PersonasALaVista())) _llenoHasta[sentidos.Mapa] = LoDejaHasta(ahora, false);
        // Y EL QUE NO LE DA NADA, POR MÁS RATO: ver `OtraBusquedaSinGanar` y `LoDejaHasta`.
        if (!soloEntrenamiento)
        {
            _busquedasSinGanar = OtraBusquedaSinGanar(_busquedasSinGanar, sentidos.Mapa, AvanceDeCaza(sentidos), sentidos.Nivel);
            if (_busquedasSinGanar.Seguidas >= BusquedasSinGanar)
            {
                _llenoHasta[sentidos.Mapa] = _noDaNadaHasta[sentidos.Mapa] = LoDejaHasta(ahora, true);
                _busquedasSinGanar = default;
            }
        }
        // EL SASTRE VA A DONDE ESTÁN LOS LOBOS cuando le faltan pieles: ver `LoQueSaleACazarParaSuOficio`.
        var paraSuOficio = LoQueSaleACazarParaSuOficio(sentidos);
        if (soloEntrenamiento && paraSuOficio.Count > 0) return false;
        // Y SIN CONTAR COMO CAMINO LO QUE EL VIAJE NO VA A CRUZAR: ver `CruzaSinHuidas`.
        var cruza = CruzaSinHuidas(CruzaSinPeligro(sentidos), _huyoDe, ahora);
        Func<int, bool> esPresaDelOficio = f => esPresa(f) && SueltaAlgoDe(_entorno.Datos.Npc(f), paraSuOficio);
        var hallado = paraSuOficio.Count > 0
            ? CotoParaSuOficio(_entorno.Mapas, sentidos.Mapa, sentidos.Posicion, esPresaDelOficio, cruza, seCazaAhi)
            : null;
        bool porElOro = false;
        int porLoQueRinde = 0;
        Func<int, bool> sirve = esPresaDelOficio;
        Func<int, int> rinde = f => esPresa(f) ? RecompensaDePresa(_entorno.Datos.Npc(f), nivel) : 0;
        int Entrenamiento(int f) => esPresa(f) ? RindeParaEntrenar(_entorno.Datos.Npc(f), nivel) : 0;
        bool entrenar = false;
        IReadOnlySet<(byte X, byte Y)>? evitarEnLaMeta = null;
        if (hallado is null && SaleAEntrenar(nivel) && conPocionesDeVerdad && paraSuOficio.Count == 0)
        {
            var destinoDeEntrenamiento = CotoDeEntrenamiento(_entorno.Datos, _entorno.Mapas, sentidos.Mapa, sentidos.Posicion, Entrenamiento, cruza,
                m => cruza(m) && !lleno(m) && seCazaAhi(m), soloEntrenamiento, nivel,
                m => CuantoLeGusta(_propio, m),
                (m, p) => seCazaAhi(m) && !lleno(m) ? _entorno.Mapas.LoQueSuma(m, p, rinde)?.Suma ?? 0 : 0);
            if ((destinoDeEntrenamiento is null || !EsMazmorra(_entorno.Datos, destinoDeEntrenamiento.Value.Mapa))
                && EntradaParaEntrenar(_entorno.Datos, _entorno.Mapas, _entorno.Ini, sentidos.Mapa, sentidos.Posicion, nivel, vidaMaxima,
                    f => esPresa(f) && !NoLaLastima((short)f), f => esPeligroso(f) || NoLaLastima((short)f), cruza,
                    m => nunca(m) || lleno(m), soloEntrenamiento) is { } entrada)
            {
                destinoDeEntrenamiento = (entrada.Mapa, entrada.X, entrada.Y, entrada.Saltos);
                evitarEnLaMeta = entrada.Evitar;
            }
            if (destinoDeEntrenamiento is { } expedicion)
            {
                // Si ya está en una mazmorra adecuada y ve presa, el ciclo de pelea la atiende.
                if (soloEntrenamiento && expedicion.Mapa == sentidos.Mapa && (evitarEnLaMeta is null || veAlgunaPresa)) return false;
                hallado = expedicion;
                sirve = f => Entrenamiento(f) > 0;
                entrenar = true;
            }
        }
        // Y EL ENCERRADO QUE CAZA A MANO TAMBIÉN MIRA LA RUNA: ver `SaltaSiRindeMasDesdeLaCasaAsync`. Con presa que entrena a la vista
        // el ciclo no busca coto, y esta llamada era la única que le llegaba: en la ronda 104 Bruma pasó las siete corridas en el 824.
        if (soloEntrenamiento && !entrenar)
            return EligePorLoQueSuma(nivel) && ahora >= _proximoSaltoConLaRuna
                   && await SaltaSiRindeMasDesdeLaCasaAsync(LoQueSumaAPie(), soloEncerrado: true);
        (int Mapa, byte X, byte Y, int Saltos)? CotoComoSiempre(Func<int, bool> noVa, out bool oro, out int porLoQueRindeMas) =>
            CotoSinVolverAlLleno(_entorno.Mapas, sentidos.Mapa, sentidos.Posicion, esPresa, f => PagaOro((short)f), rinde,
                                 cruza, m => seCazaAhi(m) && !noVa(m), m => lleno(m),
                                 m => SirveParaIrseDelLleno(lleno(m), loQueNace(m), esPeligroso)
                                      && !nunca(m) && !noVa(m),
                                 m => CuantoLeGusta(_propio, m), out oro, out porLoQueRindeMas, m => nunca(m) || noVa(m),
                                 EligePorLoQueSuma(nivel));
        if (hallado is null)
        {
            // EL DESNUDO SIN ORO, PRIMERO DONDE NO SE PELEA ENTRE GENTE (decisión del autor del 18/12): en el día del tester con la 1.2.0,
            // Cora y otros nueve, sin equipo ni plata, cazaban en el corredor entre pueblos (98, 19, 13, 27), donde los renegados los
            // mataban una y otra vez. Si no llega a ningún coto así, sigue como siempre.
            if (DesnudoSinOro(sentidos))
            {
                hallado = CotoComoSiempre(m => _entorno.Datos.IsPkMap(m), out porElOro, out porLoQueRinde);
                if (hallado is { } seguro) Console.WriteLine($"[bot {Nombre}] desnudo y sin oro: caza en m{seguro.Mapa}, donde no se pelea entre gente");
            }
            hallado ??= CotoComoSiempre(_ => false, out porElOro, out porLoQueRinde);
            if (hallado is null && !entrenar && paraSuOficio.Count == 0
                && CazaSinMirarElCupo(PlataDe(sentidos), FaltaComida(sentidos), FaltaBebida(sentidos)))
            {
                sinCupo = true;
                hallado = CotoComoSiempre(_ => false, out porElOro, out porLoQueRinde);
                if (hallado is { } enElLleno)
                    Console.WriteLine($"[bot {Nombre}] sin plata para comer: caza en m{enElLleno.Mapa} aunque esté lleno, desde m{sentidos.Mapa}");
                // Y SI NI ASÍ HAY COTO, CAZA COMO EL ARRUINADO SIN NADA FLOJO: ver `ArruinadoSinCotoMs`.
                else if (SinPlataNiPociones(PocionesDeVida(sentidos), PlataDe(sentidos)) && ahora >= _arruinadoSinCotoHasta)
                {
                    _arruinadoSinCotoHasta = ahora + ArruinadoSinCotoMs;
                    Console.WriteLine($"[bot {Nombre}] sin plata para comer ni coto en m{sentidos.Mapa}: caza como si tuviera pociones");
                }
            }
            sirve = porElOro ? (f => esPresa(f) && PagaOro((short)f)) : esPresa;
        }
        // Y SI CRUZANDO PELIGRO HAY UNO QUE SUMA EL DOBLE, VA: ver `CotoCruzandoPeligro`.
        bool cruzandoPeligro = false;
        if (!entrenar && paraSuOficio.Count == 0 && EligePorLoQueSuma(nivel)
            && CotoCruzandoPeligro(_entorno.Mapas, sentidos.Mapa, sentidos.Posicion, rinde, cruza,
                                   PisableDelRescate(_entorno.Datos, _entorno.Ini, _miBando, nivel),
                                   m => seCazaAhi(m) && !lleno(m), m => CuantoLeGusta(_propio, m)) is { } lejos)
        {
            hallado = lejos;
            sirve = esPresa;
            porElOro = false;
            porLoQueRinde = _entorno.Mapas.LoQueSuma(lejos.Mapa, (lejos.X, lejos.Y), rinde)?.Rinde ?? 0;
            cruzandoPeligro = true;
        }
        // Y SI DESDE DONDE LO DEJA LA RUNA HAY UNO QUE SUMA UNA VEZ Y MEDIA, A CASA CON LA RUNA: ver `ValeSaltarConLaRuna`.
        if (!entrenar && hallado is not null && paraSuOficio.Count == 0 && EligePorLoQueSuma(nivel) && ahora >= _proximoSaltoConLaRuna)
        {
            _proximoSaltoConLaRuna = ahora + EntreSaltosConLaRunaMs;
            int aPie = cruzandoPeligro
                ? _entorno.Mapas.LoQueSuma(hallado.Value.Mapa, (hallado.Value.X, hallado.Value.Y), rinde)?.Suma ?? 0
                : LoQueSumaAPie();
            if (await SaltaSiRindeMasDesdeLaCasaAsync(aPie, soloEncerrado: false)) return true;
        }
        int LoQueSumaAPie() =>
            Math.Max(seCazaAhi(sentidos.Mapa) ? _entorno.Mapas.LoQueSuma(sentidos.Mapa, sentidos.Posicion, rinde)?.Suma ?? 0 : 0,
                     _entorno.Mapas.CotoQueMasSuma(sentidos.Mapa, sentidos.Posicion, rinde, SaltosHastaElCotoQueSuma, cruza,
                                                   seCazaAhi)?.Suma ?? 0);
        async Task<bool> SaltaSiRindeMasDesdeLaCasaAsync(int aPie, bool soloEncerrado)
        {
            if (DondeLoDejaLaRuna(sentidos, nivel) is not { } casa || casa.Map == sentidos.Mapa) return false;
            bool encerrado = !_entorno.Mapas.SeLlegaA(sentidos.Mapa, sentidos.Posicion, casa.Map, cruza);
            if (soloEncerrado)
            {
                if (!encerrado) return false;
                _proximoSaltoConLaRuna = ahora + EntreSaltosConLaRunaMs;
                if (aPie == 0) return false;
            }
            int desdeLaCasa = Math.Max(
                seCazaAhi(casa.Map) ? _entorno.Mapas.LoQueSuma(casa.Map, (casa.X, casa.Y), rinde)?.Suma ?? 0 : 0,
                _entorno.Mapas.CotoQueMasSuma(casa.Map, (casa.X, casa.Y), rinde, SaltosHastaElCotoQueSuma, cruza, seCazaAhi)?.Suma ?? 0);
            if (encerrado
                && CotoCruzandoPeligro(_entorno.Mapas, casa.Map, (casa.X, casa.Y), rinde, cruza,
                                       PisableDelRescate(_entorno.Datos, _entorno.Ini, _miBando, nivel),
                                       m => seCazaAhi(m) && !lleno(m)) is { } cruzando)
                desdeLaCasa = Math.Max(desdeLaCasa, _entorno.Mapas.LoQueSuma(cruzando.Mapa, (cruzando.X, cruzando.Y), rinde)?.Suma ?? 0);
            return ValeSaltarConLaRuna(aPie, desdeLaCasa, encerrado) && await SaltarConLaRunaAsync(transporte, sentidos, cerrada, ct);
        }
        // Y DE UN POZO, CON LA RUNA RECIÉN COMPRADO O EN CUANTO NO LE DA NADA: ver `SaleDelPozo`.
        _ganancia = LaUltimaGanancia(_ganancia, sentidos.Mapa, AvanceDeCaza(sentidos), sentidos.Nivel, ahora);
        // Menos donde la runa lo deja: ahí usarla no lo saca.
        if (!entrenar && hallado?.Mapa == sentidos.Mapa && !_entorno.Datos.IsPkMap(sentidos.Mapa) && sentidos.Mapa != _runaDejoEn
            && SaleDelPozo(_comproEn.Mapa == sentidos.Mapa && ahora - _comproEn.Cuando < RecienCompradoMs, ahora - _ganancia.Desde)
            && CotoComoSiempre(m => m == sentidos.Mapa, out _, out _) is null)
        {
            _noDaNadaHasta[sentidos.Mapa] = _llenoHasta[sentidos.Mapa] = LoDejaHasta(ahora, true);
            _comproEn = default;
            _cotosFallidos = CotosFallidosAntesDeLaRuna - 1;
            hallado = null;
        }
        // SIN NINGÚN COTO, COMO EL VIAJE QUE NO LLEGA: al segundo, a casa con la runa (ver `SiEstaEncerrado`). Que no haya ninguno
        // quiere decir que acá no hay nada que pueda cazar y que no hay otro lugar al que llegue sin peligro; sin esto no se viajaba
        // nunca y la runa, que sale de los viajes fallidos, tampoco. Medido en `cadena1` (30/09): Hilda, Druida de nivel 3, fue a
        // Lindos por el oro de sus Águilas y se quedó ahí cuarenta minutos sin subir; y Juana, de nivel 10, diez minutos más
        // después de ir a comprar.
        // Y SI LO ÚNICO QUE QUEDA ES QUEDARSE DONDE NO LE DA NADA, ESTÁ ENCERRADO: ver `LoUnicoEsQuedarseSinGanar`.
        if (LoUnicoEsQuedarseSinGanar(hallado?.Mapa, sentidos.Mapa, SigueLleno(_noDaNadaHasta, sentidos.Mapa, ahora))) hallado = null;
        if (hallado is not { } coto)
        {
            return await SiEstaEncerradoAsync(transporte, sentidos, cerrada, ct);
        }

        // REPARTIRSE. El navegante devuelve siempre el MISMO spawn —el más cercano— así que todos los bots
        // que salían a buscar coto iban al mismo punto. Medido: desde la cuna y desde el mapa 1 elegía (67,25)
        // para cualquiera, y cuatro bots quedaron amontonados a dos baldosas uno del otro, lejos de los
        // escorpiones — que no caminan (`Movement=0`) y están repartidos en tres lugares del mapa. Adentro del
        // mapa donde está, el bot elige al azar entre los spawns que le sirven y a los que se llega; cada bot
        // tiene su propio azar, así que se reparten solos. Para otro mapa vale el que eligió el navegante, que
        // ya verificó que se llega: al entrar, la próxima búsqueda reparte.
        var destino = (X: coto.X, Y: coto.Y);
        if (evitarEnLaMeta is null && _entorno.Datos.MapSpawns.TryGetValue(coto.Mapa, out var spawns))
        {
            // NI A LA VISTA DE DONDE NACE ALGO PELIGROSO, que ahí vuelve a aparecer y camina hacia el que ve. Medido en `normal3`: de
            // las siete muertes de bots de nivel 1, dos fueron a la vista de donde nace el Lobo del medio de la cuna.
            // Y DE DONDE NACE LO QUE NO PUEDE LASTIMAR (ver `NoLaLastima`), que también lo corre.
            var peligros = spawns.Where(sp => EsPeligroso((short)sp.NpcIndex, vidaMaxima, nivel, conPociones, curaVeneno)
                                              || NoLaLastima((short)sp.NpcIndex))
                                 .Select(sp => ((byte)sp.X, (byte)sp.Y)).ToList();
            var presas = spawns.Where(sp => sirve(sp.NpcIndex)).Select(sp => ((byte)sp.X, (byte)sp.Y)).Distinct().ToList();
            if (coto.Mapa == sentidos.Mapa)
            {
                var opciones = LejosDelPeligro(presas, peligros)
                                     .Where(t => _entorno.Mapas.HayComoLlegar(coto.Mapa, sentidos.Posicion, (t.X, t.Y),
                                                                              ToleranciaDelCoto) is not null)
                                     .ToList();
                if (opciones.Count > 0) destino = opciones[_rng.Next(opciones.Count)];
            }
            else
                // Y EN OTRO MAPA TAMBIÉN: ver `DestinoLejosDelPeligro`.
                destino = DestinoLejosDelPeligro(_entorno.Mapas, coto.Mapa, destino, presas, peligros);
        }

        // "HAY PRESAS EN ESTE MAPA" NO ES "HAY PRESAS DONDE ESTOY PARADO". Acá se devolvía false cuando el
        // coto caía en el mapa propio, dando por hecho que entonces ya estaba bien ubicado — y no: el paseo
        // no se aleja más de `RadioDeCasa` de donde entró, así que un bot que aparece en una punta de un mapa
        // de cien por cien se queda en su burbuja de veinte baldosas para siempre. Medido con el perfilador:
        // cuatro bots con `pasear` al 100% del tiempo y "sin presa a la vista" en TODAS las vueltas, en mapas
        // que sí tienen criaturas. Se camina hasta donde aparecen, esté en este mapa o en otro.
        // NO SE PASA DE LARGO UNA PRESA POR LLEGAR AL COTO. El viaje al coto cruza medio mapa y el bot lo caminaba entero mirando
        // el piso: lo único que lo cortaba era la vida. Con las criaturas reapareciendo desparramadas —que es lo que hace el
        // original— lo que hay en el camino vale tanto como lo que hay en el destino, y nadie pasa al lado de un bicho que salió a
        // matar. Medido en `verdad2`: ocho bots caminando entre veinte y treinta y cuatro baldosas por minuto y setenta y dos
        // criaturas entre todos en quince minutos, con dos bots que no mataron ninguna.
        // Y DEL LUGAR LLENO SE SALE SIN FRENAR, ni se frena donde no se cazaría: ver `FrenaEnElCamino`. Va antes de mirar lo que hay a
        // mano, que deja anotado en `_cortoElViaje` si vio algo.
        // Y SÓLO FRENA EL QUE TIENE GANAS DE PELEAR: ver `FrenaConGanas`.
        _cortoElViaje = false;
        _cortoPorElHueco = false;
        bool conGanas = LeDanGanas();
        bool cortoPorRival = false;
        if (!await IrHastaAsync(transporte, sentidos, coto.Mapa, destino.X, destino.Y, cerrada, ct, ToleranciaDelCoto,
                                cortaSi: entrenar ? null : () => FrenaConGanas(conGanas, FrenaEnElCamino(_llenoHasta, sentidos.Mapa, coto.Mapa,
                                                                                      Environment.TickCount64, nunca))
                                               && HayAlgoQueCazarCerca(sentidos, vidaMaxima, nivel, conPociones, curaVeneno, porLoQueRinde),
                                topeDeMapas: cruzandoPeligro || entrenar ? Math.Max(Navegante.TopeDeMapas, coto.Saltos) : Navegante.TopeDeMapas,
                                porCualquierCamino: cruzandoPeligro, soloALaMeta: entrenar, evitaLoDelHueco: entrenar,
                                evitarEnLaMeta: evitarEnLaMeta,
                                cortaAntesDePaso: () => (cortoPorRival = RivalQueInterrumpeCaza(sentidos) is not null)
                                    || (soloEntrenamiento && (_acompana is not null || PocionesDeVida(sentidos) < PocionesParaPelear))))
        {
            // El que frenó porque vio algo no está encerrado: se ocupó de esto, y la vuelta siguiente elige presa.
            if (_cortoElViaje) { _cortoElViaje = false; _frenoParaCazar = true; return true; }
            // Ni el que cortó porque lo del hueco le pega: la vuelta siguiente huye (ver `LoDelHuecoCortaElViaje`).
            if (_cortoPorElHueco) { _cortoPorElHueco = false; return true; }
            // Una interrupción puede cambiar las prioridades aunque no haya llegado a dar un paso.
            if (soloEntrenamiento || cortoPorRival) return true;
            return await SiEstaEncerradoAsync(transporte, sentidos, cerrada, ct);
        }
        _cotosFallidos = 0;
        if (entrenar) _ultimaPresaQuePaga = Environment.TickCount64;

        // Y EL COTO PASA A SER SU ZONA. Sin esto el arreglo se anula solo cuando el viaje es adentro del mismo
        // mapa: `PasearAsync` sólo re-elige la zona al CAMBIAR de mapa, así que el bot llegaba hasta las
        // criaturas y el paseo siguiente lo devolvía a la burbuja de donde había salido.
        _casa = sentidos.Posicion;
        return true;
    }

    /// <summary>
    /// EL SPAWN QUE SIGUE, BUSCANDO PRESA EN EL MAPA: el más cercano de los de <paramref name="presas"/> que no se ve desde
    /// <paramref name="aca"/> y que no se vio vacío hace poco (<paramref name="vistoVacio"/>); null si no queda ninguno.
    ///
    /// <para>Medido en las rondas 68 y 69 (14/10): sin presa a la vista, el bot paseaba al azar alrededor de donde había peleado y
    /// recién a los treinta segundos (<see cref="PacienciaSinNingunaMs"/>) elegía al azar otro spawn del mapa. Las presas que pagan no
    /// caminan y reaparecen en su spawn: Quim pasaba un 57 % del tiempo en esa espera, y los que más rinden (Gonzo, Ivo, Fabia) eran
    /// los que más esperaban. Una persona que caza va a donde sabe que nacen.</para>
    /// </summary>
    public static (byte X, byte Y)? ElSpawnQueSigue((byte X, byte Y) aca, IEnumerable<(byte X, byte Y)> presas,
                                                    Func<(byte X, byte Y), bool> vistoVacio) =>
        presas.Where(t => !AlAlcanceDeSuVista(aca, t) && !vistoVacio(t))
              .OrderBy(t => Math.Abs(t.X - aca.X) + Math.Abs(t.Y - aca.Y))
              .Select(t => ((byte X, byte Y)?)t)
              .FirstOrDefault();

    /// <summary>
    /// AL SPAWN QUE SIGUE (<see cref="ElSpawnQueSigue"/>), pasados <see cref="PacienciaEnElMapaMs"/> sin presa a la vista. Los spawns de
    /// presa que ve desde donde está y no tienen nada quedan vistos vacíos por <see cref="SpawnVacioMs"/>, lo que tarda en reaparecer
    /// una criatura. Sin los que nacen a la vista de algo peligroso (<see cref="LejosDelPeligro"/>), y cortando el camino por lo que
    /// aparezca, como el viaje al coto. Devuelve si caminó.
    /// </summary>
    private async Task<bool> AlSpawnQueSigueAsync(TransporteDeBot transporte, SentidosDelBot sentidos, int vidaMaxima, int nivel,
                                                  bool conPociones, bool curaVeneno, Task cerrada, CancellationToken ct)
    {
        long ahora = Environment.TickCount64;
        if (ahora - _ultimaPresaQuePaga < PacienciaEnElMapaMs || !_entorno.Datos.MapSpawns.TryGetValue(sentidos.Mapa, out var spawns))
            return false;
        int mapa = sentidos.Mapa;
        var aca = sentidos.Posicion;
        var peligros = spawns.Where(sp => EsPeligroso((short)sp.NpcIndex, vidaMaxima, nivel, conPociones, curaVeneno)
                                          || NoLaLastima((short)sp.NpcIndex))
                             .Select(sp => ((byte)sp.X, (byte)sp.Y)).ToList();
        var presas = LejosDelPeligro(spawns.Where(sp => EsPresa((short)sp.NpcIndex, vidaMaxima, nivel, conPociones, curaVeneno))
                                           .Select(sp => ((byte)sp.X, (byte)sp.Y)).Distinct().ToList(), peligros);
        if (_spawnVacio.Count > 2_000) _spawnVacio.Clear();
        foreach (var t in presas.Where(t => AlAlcanceDeSuVista(aca, t))) _spawnVacio[(mapa, t.X, t.Y)] = ahora;
        bool VistoVacio((byte X, byte Y) t) => _spawnVacio.TryGetValue((mapa, t.X, t.Y), out long cuando) && ahora - cuando < SpawnVacioMs;
        // El que no tiene camino también queda como visto: el que sigue es otro.
        (byte X, byte Y)? destino;
        while ((destino = ElSpawnQueSigue(aca, presas, VistoVacio)) is { } t
               && _entorno.Mapas.HayComoLlegar(mapa, aca, (t.X, t.Y), ToleranciaDelCoto) is null)
            _spawnVacio[(mapa, t.X, t.Y)] = ahora;
        if (destino is not { } adonde) return false;
        _spawnVacio[(mapa, adonde.X, adonde.Y)] = ahora;
        _cortoElViaje = false;
        await IrHastaAsync(transporte, sentidos, mapa, adonde.X, adonde.Y, cerrada, ct, ToleranciaDelCoto,
                           cortaSi: () => HayAlgoQueCazarCerca(sentidos, vidaMaxima, nivel, conPociones, curaVeneno));
        if (_cortoElViaje) { _cortoElViaje = false; _frenoParaCazar = true; }
        _casa = sentidos.Posicion;
        return true;
    }

    /// <summary>Los spawns de presa vistos vacíos (o sin camino), por mapa y baldosa, con cuándo: ver <see cref="AlSpawnQueSigueAsync"/>.</summary>
    private readonly Dictionary<(int Mapa, byte X, byte Y), long> _spawnVacio = new();

    /// <summary>Sin presa a la vista, cuánto pasea antes de ir al spawn que sigue: ver <see cref="AlSpawnQueSigueAsync"/>.</summary>
    private const int PacienciaEnElMapaMs = 8_000;

    /// <summary>Lo que tarda en reaparecer una criatura: un spawn visto vacío no se vuelve a buscar antes.</summary>
    private const int SpawnVacioMs = 30_000;

    /// <summary>Cuándo cazó por última vez algo que SUELTA ORO. Es contra esto que se mide la paciencia para
    /// mudarse: cazar criaturas que no pagan no cuenta, porque con eso un bot se queda para siempre donde sólo
    /// hay experiencia y ni una moneda. Arranca en cero a propósito: un bot que aparece en un pueblo no tiene
    /// por qué esperar los primeros minutos para salir de ahí.</summary>
    private long _ultimaPresaQuePaga;

    /// <summary>
    /// ¿VALE FRENAR EL VIAJE POR ESTO? Si el viaje es porque el destino RINDE MÁS, sólo por algo que rinda parecido:
    /// el que se muda porque acá el bicho más gordo da 115 y allá 270 no puede pararse a matar los de 115, porque
    /// entonces no llega nunca. Medido en `seguir3`: Ciro eligió `m195 -> m202` cuatro veces —niveles 13, 14 y 15— y
    /// se quedó veinte minutos en m195, que siempre tiene un lobo a la vista.
    ///
    /// <para>Con <paramref name="rindeElDestino"/> en cero —el viaje no es por lo que rinde— vale cualquier presa,
    /// que es la conducta de siempre: nadie pasa al lado de un bicho que salió a matar.</para>
    /// </summary>
    public static bool ValeFrenarElViaje(int rindeLoDelCamino, int rindeElDestino) =>
        rindeElDestino <= 0 || rindeLoDelCamino * VecesQueTieneQueRendir >= rindeElDestino;

    /// <summary>
    /// ¿HAY ALGO QUE CAZAR ACÁ MISMO, como para dejar un viaje por la mitad? Mira lo que tiene a la vista con el radio de su
    /// temperamento —el paseante no frena por cualquier cosa—, pide vida y energía para pelear, y se sigue de largo si lo que hay
    /// cerca es peligroso: frenar al lado de un Lobo para pegarle a un Murciélago es la forma más rápida de morirse.
    /// </summary>
    public static bool HayAlgoQueCazarCerca(SentidosDelBot sentidos, GameData datos, int vidaMaxima, int nivel,
                                            bool conPociones, bool curaVeneno, int radioSuyo, int rindeElDestino = 0,
                                            Func<short, bool>? tambienPeligroso = null,
                                            Func<short, bool>? noLaLastima = null, IReadOnlySet<short>? sinCamino = null)
    {
        // LO QUE EL CICLO NO VA A CAZAR TAMPOCO CORTA EL VIAJE: lo que no puede lastimar (`EsPresa`) y lo que tiene anotado que
        // no se alcanza (`NoSeLlegaA`), las dos listas con las que el ciclo elige presa. Medido en `early3` (29/09): Ciro, un
        // Guerrero de nivel 1, pasó doce minutos en el mismo rincón del 5 cortando en el primer paso cada viaje a la cuna, y no
        // subió de nivel.
        var presa = sentidos.MasCercano(ficha => EsPresaPara(datos.Npc(ficha), vidaMaxima, nivel, conPociones, curaVeneno)
                                                 && ValeFrenarElViaje(RecompensaDePresa(datos.Npc(ficha), nivel), rindeElDestino)
                                                 && noLaLastima?.Invoke(ficha) != true,
                                        sinCamino);
        var peligro = sentidos.MasCercano(ficha => EsPeligrosoPara(datos.Npc(ficha), vidaMaxima, nivel, conPociones, curaVeneno)
                                                   || tambienPeligroso?.Invoke(ficha) == true);
        // Lo que paga se persigue desde más lejos, igual que al elegir presa.
        int alcance = presa is { } p && datos.Npc(p.Quien.FichaNpc) is { GiveGld: > 0 } ? RadioDeCaza : radioSuyo;
        bool peligroALaVista = peligro is { } temible && AlAlcanceDeSuVista(sentidos.Posicion, (temible.Quien.X, temible.Quien.Y));
        return CortaElViajePorLaPresa(presa?.Pasos ?? -1, alcance, sentidos.Salud, TieneFuelleParaPelear(sentidos), peligroALaVista);
    }

    /// <summary>La misma pregunta con lo que ya sabe este bot, y avisando por <see cref="_cortoElViaje"/> que la parada fue por
    /// esto y no por una traba.</summary>
    private bool HayAlgoQueCazarCerca(SentidosDelBot sentidos, int vidaMaxima, int nivel, bool conPociones, bool curaVeneno,
                                      int rindeElDestino = 0)
    {
        _cortoElViaje = HayAlgoQueCazarCerca(sentidos, _entorno.Datos, vidaMaxima, nivel, conPociones, curaVeneno,
                                             RadioDeCazaSuyo, rindeElDestino, f => EsGuardiaQueVaPorEl(f, nivel),
                                             NoLaLastima, SiguenSinCamino(_sinCamino, Environment.TickCount64));
        return _cortoElViaje;
    }

    /// <summary>Cuándo vale más lo que hay a la vista que seguir hasta el destino: una presa al alcance, con vida y energía para
    /// pelear y sin nada peligroso a la vista. <paramref name="pasosDeLaPresa"/> negativo = no hay ninguna.</summary>
    public static bool CortaElViajePorLaPresa(int pasosDeLaPresa, int alcance, double salud, bool conFuelle,
                                              bool peligroALaVista) =>
        pasosDeLaPresa >= 0 && pasosDeLaPresa <= alcance && salud >= VuelveAPelear && conFuelle && !peligroALaVista;

    /// <summary>
    /// ¿FRENA EN EL CAMINO AL COTO POR LO QUE HAYA A MANO? No mientras sigue adentro del lugar lleno del que se está yendo
    /// (<see cref="EstaLleno"/>): ahí lo que aparece se lo llevan los otros, y frenar es quedarse. Ya afuera, o con el coto en el
    /// mismo mapa, como siempre.
    ///
    /// <para>Medido en `early1` (29/09, 18 bots desde nivel 1): Petra eligió irse de la cuna al 35 nueve veces en seis minutos,
    /// con nivel 1, sin salir nunca de la cuna ni subir de nivel; Quim, trece veces en once minutos con nivel 8, y un rato antes,
    /// en el 35, había subido del 5 al 8 en medio minuto.</para>
    ///
    /// <para>NI DONDE NO SE CAZARÍA (<paramref name="noCazaAhi"/>, lo que la búsqueda de coto descarta): con algo a mano a la vista
    /// no se vuelve a buscar coto, así que frenar ahí también es quedarse. Medido en `alto1` (01/10): Elmo, ciudadano de nivel 15,
    /// dejó el 822 rumbo al 746, el viaje se cortó en el 814 —donde nacen un Paladín, dos Magos y un Bardo republicanos— y cazó ahí
    /// hasta el 16, cuando los guardias fueron por él (ver <see cref="NoSeGraduaEntreGuardias"/>).</para>
    /// </summary>
    public static bool FrenaEnElCamino(IReadOnlyDictionary<int, long> llenoHasta, int mapaAhora, int mapaDelCoto, long ahora,
                                       Func<int, bool> noCazaAhi) =>
        (mapaAhora == mapaDelCoto || !SigueLleno(llenoHasta, mapaAhora, ahora)) && !noCazaAhi(mapaAhora);

    private bool _cortoElViaje;

    /// <summary>
    /// ¿FRENA EL VIAJE AL COTO POR LO QUE HAYA A MANO? Sólo si le dieron ganas de pelear, sorteadas una vez por viaje con su
    /// temperamento: el ciclo no pelea sin ganas, así que el que frenaba sin ellas no cazaba nada y el paseo lo devolvía a su zona,
    /// y a los treinta segundos salía el mismo viaje y frenaba en el mismo lugar. Sorteadas en cada paso, alguna salía siempre. Y el
    /// que frenó con ganas caza lo que lo hizo frenar sin volver a sortearlas (<see cref="_frenoParaCazar"/>).
    ///
    /// <para>Medido en las rondas 34 y 35 y en el historial (05/10): de los viajes cortados por lo que aparece que vuelven a salir
    /// desde atrás, 127 de 616 del Paseante —15 % de ganas—, 16 de 203 del Tranquilo y 26 de 619 del Cazador. Kael, Paseante de
    /// nivel 25, hizo diez viajes del 12 al 13 en `tardeR5`, nueve cortados en el primer tramo por Goblins, y llegó a los ocho
    /// minutos y medio; Gonzo, también Paseante, frenaba en el 193 por Lobos camino al 191: diecinueve rachas y 217 minutos de bot
    /// en dieciséis corridas tarde. Ivo, Tranquilo de nivel 4, cortó cinco veces en la misma baldosa del 5 el viaje a la cuna
    /// (`early134`).</para>
    /// </summary>
    public static bool FrenaConGanas(bool leDieronGanas, bool frenaEnElCamino) => leDieronGanas && frenaEnElCamino;

    /// <summary>Si la última búsqueda de coto cortó el viaje por una presa con ganas de pelear: la vuelta siguiente del ciclo la caza
    /// sin volver a sortear las ganas (<see cref="FrenaConGanas"/>).</summary>
    private bool _frenoParaCazar;

    /// <summary>Cuánto aguanta sin ver nada que cazar antes de mudarse.</summary>
    /// <summary>El nivel con el que eligió el coto donde está; cuando cambia, vuelve a mirar.</summary>
    private int _nivelDelCoto;

    /// <summary>
    /// ¿HAY QUE VOLVER A MIRAR DÓNDE ESTÁ CAZANDO? Cuando subió de nivel desde que eligió este coto. La paciencia de
    /// <see cref="BuscarDondeCazarAsync"/> es para "no veo nada" y en la cuna siempre hay algo, así que no se agotaba
    /// nunca: el bot no se preguntaba jamás si eso todavía le rendía. Un cero de entrada también cuenta como cambio,
    /// que es el bot recién entrado al mundo.
    /// </summary>
    public static bool HayQueRevisarElCoto(int nivelDelCoto, int nivelAhora) => nivelDelCoto != nivelAhora;

    /// <summary>
    /// ¿VE UNA PRESA A LA QUE IRÍA? Para la paciencia de mudarse de coto, lo que cuenta no es ver algo cazable sino ver algo
    /// que vaya a cazar. La vista alcanza un área de bloques enteros alrededor, y el temperamento decide cuántas baldosas
    /// camina por una pelea (<see cref="RadioDeCazaSuyo"/>: 12 el cazador, 6 el tranquilo, 4 el quieto). Una presa más lejos
    /// que eso no se pelea NUNCA.
    ///
    /// <para>Contándola igual, el bot tomaba la paciencia larga —tres minutos— y se quedaba paseando alrededor de algo que no
    /// iba a atacar. Medido con la sonda del ciclo: `pasear` con una presa lejos a la vista fue el 49,4 % del tiempo de ocho
    /// bots en veinticinco minutos, la rama más grande de lejos, contra un 3,6 % de pelear. Sin presa que valga, la paciencia
    /// corta de treinta segundos lo manda al coto, y el viaje al coto es el que lo deja parado donde las criaturas nacen.</para>
    /// </summary>
    public static bool VeUnaPresaQueIriaABuscar(int? pasosHastaLaPresa, int alcance) =>
        pasosHastaLaPresa is { } pasos && pasos <= alcance;

    /// <summary>¿Puede aparecer algo para cazar en el mapa donde está parado?</summary>
    private bool AcaPuedeAparecerAlgo(int mapa) =>
        _entorno.Datos.MapSpawns.TryGetValue(mapa, out var nacen)
        && AlgunoEsHostil(nacen, f => _entorno.Datos.Npc((short)f) is { Hostile: true });

    /// <summary>
    /// ¿NACE ALGO HOSTIL EN ESE MAPA? Si no nace una sola criatura, esperar no sirve: por mucho tiempo que se le dé no va a
    /// aparecer nada. Es el caso del pueblo, donde el bot cae cada vez que va de compras — y donde la paciencia de treinta
    /// segundos lo dejaba paseando entre mercaderes.
    ///
    /// <para>Medido con la sonda del ciclo, abriendo el «no veo presa» por lo que el bot tiene a la vista: el 13,9 % del
    /// tiempo de ocho bots se iba en vueltas donde lo único visible eran NPCs no hostiles. La mudanza ya existía —es la
    /// rama de abajo del ciclo—; lo que sobraba era la espera antes de decidirla.</para>
    /// </summary>
    public static bool AlgunoEsHostil(IEnumerable<MapNpcSpawn> nacen, Func<int, bool> esHostil) =>
        nacen.Any(s => esHostil(s.NpcIndex));

    /// <summary>
    /// ¿ESPERA ANTES DE VOLVER A BUSCAR COTO? Depende de si VE alguna presa, que son dos situaciones distintas
    /// y estaban con la misma paciencia.
    ///
    /// <para>"Veo presas pero ninguna me rinde" puede esperar: el bot igual está cazando y juntando algo. "No
    /// veo NINGUNA" no, porque lo único que hace mientras tanto es pasear al azar. Medido con una sonda que
    /// cuenta el primer motivo por el que no pelea, en 1355 vueltas de ocho bots: <b>63 % de las vueltas sin una
    /// sola presa a la vista</b> —y la cuna tiene 53 hostiles—, contra 9 % peleando. Con tres minutos de espera,
    /// el que se alejó del coto tarda eso en enterarse.</para>
    /// </summary>
    public static bool EsperaParaBuscarCoto(bool veAlgunaPresa, long desdeLaUltimaQuePaga) =>
        desdeLaUltimaQuePaga < (veAlgunaPresa ? PacienciaSinPresaMs : PacienciaSinNingunaMs);

    private const int PacienciaSinPresaMs = 3 * 60_000;

    /// <summary>Lo que espera para volver a mirar dónde cazar cuando NO ve una sola presa. Corto, pero no cero:
    /// buscar coto recorre varios mapas y el bot no tiene por qué hacerlo en cada vuelta del ciclo.</summary>
    private const int PacienciaSinNingunaMs = 30_000;

    /// <summary>A cuántas baldosas del spawn se para al llegar al coto. Chico a propósito: la presa que paga no
    /// camina, y con la tolerancia de antes —el radio de caza, doce— el bot podía frenar fuera de la ventana de
    /// visión (ocho por seis, por eje) y no verla nunca.</summary>
    private const int ToleranciaDelCoto = 3;

    /// <summary>
    /// AL CADÁVER QUE NO PUEDE LLEGAR A NINGÚN TEMPLO LE QUEDA VOLVER A CASA, y el original le da justo eso:
    /// <c>RegresarHogar</c> (id 99), que sólo atiende estando muerto y deja al jugador en la baldosa de
    /// resurrección de su ciudad — que está a dos pasos del sacerdote de esa ciudad, porque para eso existe.
    ///
    /// <para>Hace falta porque un fantasma choca con las paredes igual que un vivo (<c>PosLegal</c> no
    /// exceptúa al muerto), así que "hay un templo a un salto de mapa" no quiere decir que se pueda llegar:
    /// medido, un bot murió en una punta del mapa 814 y la puerta hacia el 815 no tenía camino desde ahí. Sin
    /// esta salida se quedaba tirado hasta que alguien apagara el servidor.</para>
    ///
    /// <para>Se espera a fallar unas cuantas veces antes de usarlo: caminar hasta el templo es lo que hace
    /// alguien que puede, y volver a casa deja el cuerpo del otro lado del mundo.</para>
    /// </summary>
    private void SiNoSePuedeLlegar(TransporteDeBot transporte)
    {
        if (++_viajesAlTemploFallidos < ViajesAntesDeVolverAlHogar) return;
        _viajesAlTemploFallidos = 0;
        transporte.Mandar(Paquete(ClientPacketId.RegresarHogar, _ => { }));
    }

    private int _viajesAlTemploFallidos;

    /// <summary>
    /// ¿DESDE ESE MAPA HAY UN PUEBLO QUE LE VENDA, por donde no hay guardias que vayan por él? El navegante, a
    /// <see cref="SaltosDelRescate"/> mapas.
    /// </summary>
    public static bool HayPuebloQueLeVendaDesde(Navegante mapas, GameData datos, ServerIni? ini, byte bando, int nivel, int mapa, (byte X, byte Y) desde) =>
        mapas.PuebloMasCercano(mapa, desde, m => ElMercaderLeVende(ini, datos.MapBattleMode(m), bando) && !HayGuardiaQueVaPor(m, bando, nivel, datos, ini),
                               f => datos.Npc(f) is { StockItems.Count: > 0 }, PisableDelRescate(datos, ini, bando, nivel), SaltosDelRescate) is not null;

    private readonly Dictionary<int, bool> _hayPuebloDesde = new();
    private long _proximoRegresoAlHogar;
    private bool _volvioAlHogarDeMuerto;

    /// <summary>
    /// EL MUERTO QUE REVIVIRÍA DONDE NADIE LE VENDE VUELVE A CASA (<c>RegresarHogar</c>, que el original le da al muerto). El tester
    /// (27/11, sobre la 1.1.1): Amparo, renegada de nivel 20, desnuda y con 600 mil encima en las Ruinas del Destino (839), sin saber qué
    /// hacer. Contra la data, con el Server.ini que se distribuye: para un ciudadano o un renegado pasado el novato, el 839, el 770 y el
    /// 746 no tienen salida a pie a un pueblo que le venda (el único, la Avanzada republicana, tiene guardias que van por él, y el resto del
    /// mundo queda detrás de la cuna). El que moría ahí revivía con el sacerdote del 839 sin la runa, que se le había caído, y no salía
    /// más. Medido en la ronda 195 (27/11): Quim, ciudadano, desnudo y con 600 mil, veinte minutos en el 770 "sin tienda".
    /// </summary>
    /// <para>Una vez por muerte, y sólo sin la runa: con ella revive acá y la usa.</para>
    private bool VuelveAlHogarDeMuerto(TransporteDeBot transporte, SentidosDelBot sentidos)
    {
        if (sentidos.Vivo) { _volvioAlHogarDeMuerto = false; return false; }
        // CON EL HOGAR ENTRE GUARDIAS Y LA VUELTA A LA NEUTRAL, ENSEGUIDA: es donde revive sin que lo maten, y ahí se cambia el
        // hogar. Ver `HogarEntreGuardias` y `PacketDispatcher.CiudadDeLaVuelta`.
        if (!_volvioAlHogarDeMuerto && Environment.TickCount64 >= _proximoRegresoAlHogar && HogarPuestoEntreGuardias()
            && !HogarEntreGuardias())
        {
            _volvioAlHogarDeMuerto = true;
            _proximoRegresoAlHogar = Environment.TickCount64 + EsperaDeLaBovedaMs;
            Console.WriteLine($"[bot {Nombre}] muerto en el {sentidos.Mapa} con el hogar entre guardias: vuelve a revivir a una neutral");
            return transporte.Mandar(Paquete(ClientPacketId.RegresarHogar, _ => { }));
        }
        // Sin el bando todavía (el `MiniStats` no llegó), nada: sin bando ningún mercader le vende.
        if (_volvioAlHogarDeMuerto || _miBando == 0 || Environment.TickCount64 < _proximoRegresoAlHogar
            || sentidos.Ranura(obj => _entorno.Datos.Obj(obj) is { ObjType: ObjTypeRuna }) != 0) return false;
        _volvioAlHogarDeMuerto = true;
        if (!_hayPuebloDesde.TryGetValue(sentidos.Mapa, out bool hay))
            _hayPuebloDesde[sentidos.Mapa] = hay = HayPuebloQueLeVendaDesde(_entorno.Mapas, _entorno.Datos, _entorno.Ini, _miBando,
                                                                            sentidos.Nivel, sentidos.Mapa, sentidos.Posicion);
        if (hay) return false;
        _proximoRegresoAlHogar = Environment.TickCount64 + EsperaDeLaBovedaMs;
        Console.WriteLine($"[bot {Nombre}] muerto en el {sentidos.Mapa}, donde nadie le vende: vuelve al hogar");
        return transporte.Mandar(Paquete(ClientPacketId.RegresarHogar, _ => { }));
    }

    /// <summary>Cuántos viajes fallidos al templo antes de tirar la toalla y volver a casa.</summary>
    private const int ViajesAntesDeVolverAlHogar = 6;

    /// <summary>
    /// EL QUE QUEDÓ ENCERRADO VUELVE A CASA CON LA RUNA. Un paseo o una puerta de un solo sentido pueden dejar
    /// a un bot en un rincón sin camino a ninguna salida y sin nada que cazar. Medido: un Mago de nivel uno en un
    /// bolsillo del mapa 20 —cero presas para él, y ninguna de las seis salidas del mapa alcanzable desde ahí—
    /// paseando más de una hora con la experiencia congelada.
    ///
    /// <para>El juego ya trae la salida: todo kit de novato lleva una Runa de teletransportación, que devuelve a
    /// la baldosa de nacimiento de la ciudad-hogar y NO se gasta al usarla. Estando vivo sólo viaja si el mapa
    /// no es PK (o si se está parado en una arena); si no, el servidor contesta el 468 y no mueve a nadie
    /// (VB6 InvUsuario.bas:1356-1372). Por eso se mira el mapa antes de pedirla, y se espera a haber fallado el
    /// viaje al coto un par de veces: a un rincón al que no se llega se le da una oportunidad antes de irse.</para>
    ///
    /// <para>EN UN MAPA INSEGURO, DONDE LA RUNA NO ANDA, SE CAMINA AL MAPA SEGURO MÁS CERCANO (decisión del autor, 01/10), como el
    /// que se vuelve a la ciudad a reponer (<see cref="IrAlMapaSeguroAsync"/>); desde ahí la búsqueda siguiente encuentra otro coto o
    /// usa la runa. Medido en `early11` (01/10): Petra, de nivel 8, pasó veinte minutos entre el 392 —pk y sin
    /// una sola criatura— y el 275, del que se iba por las Águilas que no lastima. Devuelve si caminó.</para>
    /// </summary>
    private async Task<bool> SiEstaEncerradoAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        if (++_cotosFallidos < CotosFallidosAntesDeLaRuna) return false;
        _cotosFallidos = 0;
        if (!_entorno.Datos.IsPkMap(sentidos.Mapa))
        {
            // SALVO EN EL MAPA DONDE LO DEJA LA RUNA, donde no lo saca de ningún lado. En la base del tester del 05/12 (1.1.18) tres
            // Ladrones de Tiama sin plata ni arma, sin coto, la usaban cada pocos segundos: en una corrida de 15 minutos con ellos
            // (`tiama1`, sobre la 1.1.18), Lira (Tadeo) la usó 43 veces y Petra (Tania) 31, siempre desde el 218 y para caer en el 218.
            if (CiudadDeLaRuna() is not { } ciudad || Cities.SpawnTile(ciudad).Map != sentidos.Mapa)
                UsarLaRuna(transporte, sentidos);
            return false;
        }
        return await IrAlMapaSeguroAsync(transporte, sentidos, cerrada, ct);
    }

    private int _cotosFallidos;

    /// <summary>
    /// ¿SALTA CON LA RUNA PARA CAZAR? Si el mejor coto desde donde lo deja la runa (<paramref name="desdeLaCasa"/>, a
    /// <see cref="SaltosHastaElCotoQueSuma"/> mapas o menos sin peligro) suma una vez y media lo mejor que tiene a pie
    /// (<paramref name="aPie"/>), como cualquier mudanza (<see cref="LoMinimoParaMudarsePorLaSuma"/>): la runa no cruza peligro.
    /// Sin nada a pie, eso lo resuelve <see cref="SiEstaEncerradoAsync"/>.
    ///
    /// <para>Medido en la ronda 68 (14/10, `ctrl2` a `ctrl6`, mid y late): del lado de Orac (el 746 y del 760 al 850, entrando por el
    /// teleporte de Rinkel al 457, de una sola mano) no se sale a pie, y la elección del coto sólo miraba los mapas a los que se llega
    /// caminando. Bruma, Milo, Hilda e Ivo, republicanos que llegan ahí a comprar a la Avanzada (815), cazaban en el 823 y el 824
    /// (suman 2604 y 2376; lo mejor de la región, el 746, 2708) el 21 a 24 % del tiempo de los bots, a 7 u 8 mil de experiencia por
    /// minuto contra 15 a 20 mil del 13, el 18 o el 24. Desde Rinkel, el hogar de Milo y de Bruma en `mid131`, el 18 suma 4920 a tres
    /// mapas; desde Suramei, el 262 suma 6460. Desde Illiandor, el de Hilda, lo mejor es el 195 (1495): se queda.</para>
    /// </summary>
    ///
    /// <para>EL ENCERRADO SALTA CON MENOS (decisión del autor, 12/11): si de donde está no vuelve caminando a su casa sin cruzar
    /// peligro, basta una vez y un quinto, y desde la casa cuenta también el coto que vale cruzando peligro (<see cref="CotoCruzandoPeligro"/>).
    /// Medido en la ronda 100 (`late1`-`late7`): Lira, Hilda y Bruma, con hogar en Illiandor, pasaban las siete corridas en el 823 y
    /// el 824 a 9,5 y 12,7 mil de experiencia por minuto; desde la casa, cruzando, el 191 suma 3415 contra los 2708 del 746.</para>
    public static bool ValeSaltarConLaRuna(int aPie, int desdeLaCasa, bool encerrado = false) =>
        aPie > 0 && desdeLaCasa >= (encerrado ? aPie * 6 / 5 : LoMinimoParaMudarsePorLaSuma(aPie));

    /// <summary>
    /// DÓNDE LO DEJA LA RUNA: la baldosa de su hogar, que sabe porque lo eligió él (el sacerdote, ver <see cref="PonerElHogarAsync"/>)
    /// o se lo puso el juego al dejar de ser novato. Null si no tiene runa o si ahí no le conviene caer: en la zona de novatos ya
    /// graduado (de la cuna no se sale graduado, ver <see cref="NoSeGraduaAhi"/>), o donde hay guardias que van por él.
    /// </summary>
    private WorldPos? DondeLoDejaLaRuna(SentidosDelBot sentidos, int nivel)
    {
        if (sentidos.Ranura(obj => _entorno.Datos.Obj(obj) is { ObjType: ObjTypeRuna }) == 0) return null;
        if (CiudadDeLaRuna() is not { } hogar) return null;
        var casa = Cities.SpawnTile(hogar);
        if (nivel >= GameLimits.NewbieMaxLevel
            && string.Equals(_entorno.Datos.MapZone(casa.Map)?.Trim(), "NEWBIE", StringComparison.OrdinalIgnoreCase)) return null;
        return HayGuardiaQueLoAtaca(casa.Map) ? null : casa;
    }

    /// <summary>
    /// A CASA CON LA RUNA, PARA CAZAR DESDE AHÍ (<see cref="ValeSaltarConLaRuna"/>): en un mapa inseguro, donde la runa no anda, primero
    /// camina al mapa seguro más cercano, como el que vuelve a comprar (<see cref="VolverACasaAsync"/>). Si no llegó, se vuelve a probar
    /// en <see cref="ReintentoDelSaltoMs"/>. Devuelve si hizo algo.
    /// </summary>
    private async Task<bool> SaltarConLaRunaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        if (_entorno.Datos.IsPkMap(sentidos.Mapa))
        {
            if (!await IrAlMapaSeguroAsync(transporte, sentidos, cerrada, ct)) return false;
            if (_entorno.Datos.IsPkMap(sentidos.Mapa))
            {
                _proximoSaltoConLaRuna = Environment.TickCount64 + ReintentoDelSaltoMs;
                return true;
            }
        }
        int antes = sentidos.Mapa;
        var dondeEstaba = sentidos.Posicion;
        if (!UsarLaRuna(transporte, sentidos)) return false;
        for (int i = 0; i < 12 && sentidos.Mapa == antes && sentidos.Posicion == dondeEstaba; i++) await Task.Delay(250, ct);
        _salto = (antes, Environment.TickCount64);
        return true;
    }

    /// <summary>De qué mapa saltó con la runa para cazar y cuándo: la compra que sigue mira dónde cayó (<see cref="ComprarAlCaerConLaRuna"/>).
    /// No se mira al terminar el salto: peleando en una puerta, la runa tarda más que la espera (Milo en `runa1`, 17/10).</summary>
    private (int Desde, long Cuando) _salto;

    /// <summary>Hasta cuánto después del salto cuenta como recién caído.</summary>
    private const int RecienCaidoMs = 30_000;

    /// <summary>
    /// ¿COMPRA APENAS LA RUNA LO DEJA EN UN PUEBLO? Sí, si el descanso que corre es el de un viaje que no consiguió nada (la tienda que
    /// no había donde cazaba) y donde cae le venden. El de una compra hecha se respeta, salvo que después probara
    /// de nuevo y no encontrara tienda: entonces mira una vez al caer, y si no le falta nada no viaja.
    ///
    /// <para>Medido en `confm1`, `confm3` y `confm5` (16/10): Bruma, con hogar Rinkel, probaba comprar en el 824, "sin tienda", y tomaba
    /// el descanso largo de los gustos; un minuto después la runa la dejaba en Rinkel con la tienda a la vista, caminaba al coto y doce
    /// minutos más tarde volvía a pie a Rinkel a comprar, de 485 a 554 segundos de viaje. En doce saltos, ninguno compró al caer.</para>
    /// </summary>
    public static bool ComprarAlCaerConLaRuna(bool descansoPorFracaso, bool cayoDondeLeVenden) => descansoPorFracaso && cayoDondeLeVenden;

    private long _proximoSaltoConLaRuna;

    /// <summary>Cada cuánto, como mucho, mira si le conviene saltar con la runa (<see cref="ValeSaltarConLaRuna"/>): es un viaje, y la
    /// cuenta mira los cotos a cuatro mapas de dos lugares.</summary>
    private const int EntreSaltosConLaRunaMs = 5 * 60_000;

    /// <summary>Si no llegó al mapa seguro para usar la runa, cuándo lo vuelve a probar.</summary>
    private const int ReintentoDelSaltoMs = 30_000;

    /// <summary>Si el último viaje al coto lo cortó lo del hueco que le pegaba (ver <see cref="LoDelHuecoCortaElViaje"/>) o lo que lo
    /// mata, a tiro (<see cref="LoPeligrosoEstaATiro"/>).</summary>
    private bool _cortoPorElHueco;

    /// <summary>Si el último viaje (<see cref="IrHastaAsync"/>) lo cortó lo que lo mata, a tiro (<see cref="LoPeligrosoEstaATiro"/>).</summary>
    private bool _cortoPorLoQueLoMata;

    /// <summary>Cuántos viajes fallidos al coto antes de volver a casa con la Runa.</summary>
    private const int CotosFallidosAntesDeLaRuna = 2;

    /// <summary>
    /// CUÁNTAS COMPRAS SIN TIENDA ANTES DE LA RUNA: dos, porque el primer destino puede estar mal elegido; pero si le falta lo
    /// esencial y no hay NINGÚN pueblo por donde ir ("pueblo=ninguno"), no hay destino que corregir, y la segunda vuelta la pasaba
    /// cazando sin pociones. Medido en `tardeN9` y `tardeN10` (03/10): Aldo revivía en el 839 sin pociones ni ropa, "sin tienda,
    /// pueblo=ninguno", y salía a cazar; en `tardeN10` se quedó sin energía por el frío y lo mató una Rata Gigante en el 772.
    /// </summary>
    public static int FracasosAntesDeLaRuna(bool leFaltaLoEsencial, bool hayPueblo) =>
        leFaltaLoEsencial && !hayPueblo ? 1 : CotosFallidosAntesDeLaRuna;

    /// <summary>VB6 <c>otRuna</c> (Declares.bas:615).</summary>
    private const int ObjTypeRuna = 38;

    /// <summary>
    /// A CASA CON LA RUNA, PARA COMPRAR, AUNQUE ESTÉ EN UN MAPA INSEGURO: ahí la runa no anda (el 468), así que primero se camina
    /// hasta el mapa seguro más cercano, como el que se vuelve a la ciudad a reponer. Devuelve si hizo algo.
    ///
    /// <para>Medido en `tardeM1` (29/09): de los dieciocho bots de nivel 16 a 28, doce decían "sin tienda, ningún pueblo" una y otra
    /// vez, con cero pociones y de 80 a 230 mil monedas encima, cazando del lado de Nix y de Ullathorpe, donde nadie le vende a un
    /// ciudadano. La runa sólo se usaba en un mapa seguro al segundo intento fallido, y los que pasaban por Ullathorpe se iban
    /// antes: el segundo intento los encontraba siempre en un mapa pk.</para>
    /// </summary>
    private async Task<bool> VolverACasaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Func<int, bool> sirve, Task cerrada,
                                             CancellationToken ct)
    {
        if (_runaNoSirveParaComprar || !TieneRunaQueSirve(sentidos)) return false;
        if (_entorno.Datos.IsPkMap(sentidos.Mapa))
        {
            if (!await IrAlMapaSeguroAsync(transporte, sentidos, cerrada, ct, sirve)) return false;
            if (_entorno.Datos.IsPkMap(sentidos.Mapa)) return true;   // no llegó: se vuelve a probar en la compra que viene
            // Y SI LO TRAJO EL RESCATE (`RescatarseAsync`) A UN PUEBLO DONDE LE VENDEN LO QUE VINO A COMPRAR (`sirve`), AHÍ COMPRA: la
            // runa lo sacaría de ahí, y si su hogar es Nix, de vuelta a donde no le venden. El que llegó en el viaje común al mapa seguro
            // usa la runa como antes.
            if (_loTrajoElRescate && LeVendenAca(sentidos.Mapa)
                && _entorno.Mapas.SeLlegaAbriendoUnaPuerta(sentidos.Mapa, sentidos.Posicion, sirve))
                return true;
        }
        int antes = sentidos.Mapa;
        var dondeEstaba = sentidos.Posicion;
        if (!UsarLaRuna(transporte, sentidos)) return false;
        for (int i = 0; i < 12 && sentidos.Mapa == antes && sentidos.Posicion == dondeEstaba; i++) await Task.Delay(250, ct);
        _runaDejoEn = sentidos.Mapa;
        // Y SI DONDE LO DEJA NO LE VENDEN, la runa no le sirve para comprar hasta que cambie de hogar. Medido en `tardeM2`
        // (29/09): Milo volvía con la runa a Illiandor, su hogar, se iba escapando de los guardias que van por él, cazaba sin
        // pociones y volvía, ocho veces en la hora; y Nadia caminaba hasta Nix, la runa la dejaba en Nix —su hogar, donde nadie
        // le vende a un ciudadano— y volvía a cazar, diecisiete veces. Se mira por la baldosa: la runa puede dejarlo en el mismo
        // mapa.
        bool loLlevo = sentidos.Mapa != antes || sentidos.Posicion != dondeEstaba;
        if (loLlevo && !LeVendenAca(sentidos.Mapa)) _runaNoSirveParaComprar = true;
        // Y SI NO LO MOVIÓ, ESTA VEZ NO SIRVIÓ (preso, en un mapa inseguro o el servidor tardó): sigue como sin runa, y la compra que
        // viene la vuelve a probar. No se la da por inútil: el hogar en la cuna, que era el caso de Aldo (ronda 154, 23/11), ya lo muda
        // el servidor (`HogarAlDejarLaCuna`).
        if (!loLlevo) return false;
        return true;
    }

    /// <summary>
    /// A PIE HASTA EL MAPA SEGURO MÁS CERCANO, donde la runa anda: el que vuelve a comprar (<see cref="VolverACasaAsync"/>) y el que
    /// se quedó sin coto en un mapa inseguro (<see cref="SiEstaEncerradoAsync"/>). Devuelve si hay alguno, llegue o no: el viaje que
    /// no llega se vuelve a probar la vez siguiente.
    ///
    /// <para>Y SI A CINCO MAPAS NO HAY NINGUNO, MÁS LEJOS, como el pueblo de <see cref="PuebloConMercader"/>. Medido en `tardeL1`
    /// (30/09): para Milo, republicano de nivel 23, desde el 19 el mapa seguro más cercano es Rinkel, a seis —Ullathorpe, Nix y
    /// Banderbill tienen guardias imperiales que van por él—, y pasó la hora sin comida y con tres pociones. Y en `tardeE` (01/10),
    /// sin coto en el 19 y sin esto, buscaba sólo a cinco y no salía nunca.</para>
    ///
    /// <para>Si sale el rescate, va al pueblo que le vende lo que <paramref name="sirve"/>: lo esencial que vino a comprar el que
    /// vuelve a casa (el que iba por comida no camina hasta un pueblo que vende sólo pociones); sin compra, el que vende
    /// pociones.</para>
    /// </summary>
    private async Task<bool> IrAlMapaSeguroAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct,
                                                Func<int, bool>? sirve = null)
    {
        _loTrajoElRescate = false;
        var pisable = Pisable(sentidos);
        if ((_entorno.Mapas.MapaMasCercano(sentidos.Mapa, sentidos.Posicion, MapaSeguro, pisable)
             ?? _entorno.Mapas.MapaMasCercano(sentidos.Mapa, sentidos.Posicion, MapaSeguro, pisable, SaltosHastaElPuebloLejano))
            is not { } seguro) return false;
        int antes = sentidos.Mapa;
        if (!await IrHastaAsync(transporte, sentidos, seguro.Mapa, seguro.X, seguro.Y, cerrada, ct, ToleranciaDelCoto,
                                topeDeMapas: Math.Max(Navegante.TopeDeMapas, seguro.Saltos))
            && (_desdeAcaNoSeLlega || _agotadoPorPeligro) && sentidos.Mapa == antes && sentidos.Vivo)
            // Y SI POR DONDE NO HAY PELIGRO NO SE LLEGA, ESTÁ VARADO: ver `RescatarseAsync`. Sólo si el viaje volvió por eso o se agotó
            // esquivando peligros (`AgotadoPorPeligro`), no si lo cortó lo del hueco, la vida o las trabas, y desde donde arrancó: si se
            // quedó sin camino a mitad del viaje, se mira de nuevo la vez siguiente, desde ahí.
            _loTrajoElRescate = await RescatarseAsync(transporte, sentidos, sirve ?? VendePociones, cerrada, ct);
        return true;
    }

    /// <summary>
    /// ¿SIN FUELLE SE VA AL MAPA SEGURO? En un mapa inseguro, sí: el que no tiene energía para pelear no pega (ver <see cref="SeGanaConEnergia"/>),
    /// y salir al mapa vecino lo deja igual de indefenso en otro mapa inseguro. Va como el rescate (<see cref="SinFuelleAlSeguroAsync"/>).
    ///
    /// <para>DECIDIDO POR EL AUTOR (09/10), con la ronda 54 medida (`fuelle1` a `fuelle7`, seis bots de nivel 16 a 20 desnudos, sin
    /// pociones y con la energía en 0 en el 27): saliendo al vecino (`2f595f47`), 12 de 24 se fueron del 27 por esa salida (los otros 12,
    /// en el viaje de compras) y murieron 7 de 24, los siete en el 19 por Lobos; sin la regla, 8 de 18, siete en el 27.</para>
    ///
    /// <para>EN LA RONDA 57 NO SE DISTINGUE DE LA SALIDA AL VECINO (`seguro8` a `seguro14`, el mismo estado). El brazo de esta regla
    /// trae también la serie de la amenaza de enfrente (`2456e374`, `ContadoresDeHuida.SerieDe`), y el de la salida al vecino
    /// (`621a37e6`) no trae ninguna de las dos. Llegaron vivos a un mapa seguro 20 de 24 contra 15 de 18, la misma tasa (5 de cada 6),
    /// y ninguno se quedó sin llegar ni morir (en el otro brazo, uno). Murieron 4 de 24 contra 2 de 18 (1 de cada 6 contra 1 de cada
    /// 9), los cuatro en el 19 por Lobos, como los siete de la ronda 54, y con un rescate de esta regla en curso que no los había sacado
    /// del 19: en ese viaje, Fabia en (84,51) de `seguro8`, que bajó de 84 % a 50 % de vida, y Aldo en (71,46) de `seguro12` y en
    /// (89,66) de `seguro14` no se movieron de la baldosa. Con el mismo estado, la salida al vecino dio 7 muertes de 24 en la ronda 54
    /// y 2 de 18 en la 56.</para>
    /// </summary>
    public static bool SinFuelleVaAlSeguro(bool tieneFuelle, bool mapaInseguro) => !tieneFuelle && mapaInseguro;

    /// <summary>
    /// EL QUE NO TIENE FUELLE, AL MAPA SEGURO: sigue el rescate que tenga en curso o sale uno (<see cref="RescatarseAsync"/>, que cruza
    /// peligro). Devuelve si salió a caminar; si no (el rescate espera entre uno y otro), la salida al vecino de siempre.
    /// </summary>
    private async Task<bool> SinFuelleAlSeguroAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        if (_rescateHacia is { } adonde && sentidos.Mapa != adonde.Mapa && Environment.TickCount64 < _rescateHasta)
        {
            await ViajeDelRescateAsync(transporte, sentidos, adonde, cerrada, ct);
            return true;
        }
        return await RescatarseAsync(transporte, sentidos, VendePociones, cerrada, ct);
    }

    /// <summary>Si el último viaje al mapa seguro (<see cref="IrAlMapaSeguroAsync"/>) terminó en el rescate (<see cref="RescatarseAsync"/>):
    /// ver <see cref="VolverACasaAsync"/>.</summary>
    private bool _loTrajoElRescate;

    /// <summary>Si el último viaje (<see cref="IrHastaAsync"/>) volvió porque desde donde estaba no había camino por ningún escalón
    /// ("desde acá no se llega"), y no por otra cosa: lo del hueco o lo peligroso a tiro, la vida, las trabas, una pelea.</summary>
    private bool _desdeAcaNoSeLlega;

    /// <summary>
    /// EL RESCATE DEL VARADO (DECIDIDO POR EL AUTOR, 02/10): sin tienda ni mapa seguro al alcance por donde no hay peligro, camina
    /// hasta el pueblo más cercano que le venda lo que <paramref name="sirve"/> aunque el camino sea largo y cruce algo de peligro,
    /// sólo para salir de ahí; si no hay pueblo, hasta el mapa seguro más cercano, donde la runa anda. Primero por el camino de
    /// siempre (<see cref="PorDondeSeRescata"/>), que esquiva lo que lo mata de dos golpes, y si por ahí no hay, por donde se pueda:
    /// el autor eligió rescatarlo aunque pueda morir en el camino, y el fantasma va al sacerdote, que también lo saca de ahí. Por
    /// ninguno de los dos cruza los mapas de guardias que van por él (<see cref="PisableDelRescate"/>). "Que no se meta ahí" (30/09,
    /// <see cref="TieneComoVolverDesde"/>) sigue valiendo para elegir coto: esto es para el que ya quedó adentro. Una vez cada
    /// <see cref="EsperaEntreRescatesMs"/>. Devuelve si salió a caminar.
    ///
    /// <para>Medido en `mid34`-`mid37` (02/10): Rufo, ciudadano de nivel 18 con el hogar en Nix —donde no le venden— y 8 pociones,
    /// ganó de 1.600 a 3.200 de experiencia por media hora, "sin tienda" y "sin coto" cada minuto, y Aldo, ciudadano de nivel 19 en
    /// el 195, del lado republicano, de 40 a 58 mil, yendo una y otra vez al mapa seguro y "desde acá no se llega"; los demás, de 52
    /// mil (Juana, en `mid34`) para arriba. Los dos vienen de estados guardados con versiones viejas. Desde el 195 un ciudadano no
    /// tiene pueblo: los que le venden pociones (Illiandor, Suramei, la Avanzada republicana) tienen guardias que van por él, y el
    /// mapa seguro más cercano, las Costas de Suramei (544), queda a trece mapas sin pisar ninguno de ésos, cruzando alguno donde
    /// nace lo que lo mata de dos golpes.</para>
    /// </summary>
    private async Task<bool> RescatarseAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Func<int, bool> sirve, Task cerrada,
                                             CancellationToken ct)
    {
        long ahora = Environment.TickCount64;
        if (ahora < _proximoRescate) return false;
        _proximoRescate = ahora + EsperaEntreRescatesMs;
        var pisable = PisableDelRescate(_entorno.Datos, _entorno.Ini, _miBando, sentidos.Nivel);
        var porElDeSiempre = PorDondeSeRescata(_entorno.Datos, pisable, _huyoDe, ahora, sentidos.VidaMaxima);
        var porDondeSea = CruzaSinHuidas(pisable, _huyoDe, ahora);
        if (DestinoDelRescate(_entorno.Mapas, sentidos.Mapa, sentidos.Posicion, LeVendenAca, sirve, MapaSeguro, porElDeSiempre,
                              porDondeSea) is { } adonde)
            _rescateCruzaGuardias = false;
        // Y SI SIN CRUZAR GUARDIAS NO HAY SALIDA, CRUZÁNDOLOS (DECIDIDO POR EL AUTOR, 23/11): ver `PisableDelRescateSinSalida`.
        else if (DestinoDelRescate(_entorno.Mapas, sentidos.Mapa, sentidos.Posicion, LeVendenAca, sirve, MapaSeguro, porElDeSiempre,
                                   CruzaSinHuidas(PisableDelRescateSinSalida(_entorno.Datos, _entorno.Ini, sentidos.Nivel), _huyoDe, ahora))
                 is { } cruzando)
        {
            adonde = cruzando;
            _rescateCruzaGuardias = true;
            Console.WriteLine($"[bot {Nombre}] sin otra salida, el rescate cruza guardias que van por él hasta el {adonde.Mapa}");
        }
        else return false;
        _rescateHacia = adonde;
        _rescateHasta = ahora + RescateDuraMs;
        await ViajeDelRescateAsync(transporte, sentidos, adonde, cerrada, ct);
        return true;
    }

    private async Task ViajeDelRescateAsync(TransporteDeBot transporte, SentidosDelBot sentidos, (int Mapa, byte X, byte Y, int Saltos) adonde,
                                            Task cerrada, CancellationToken ct)
    {
        await IrHastaAsync(transporte, sentidos, adonde.Mapa, adonde.X, adonde.Y, cerrada, ct, ToleranciaDelCoto,
                           topeDeMapas: Math.Max(Navegante.TopeDeMapas, adonde.Saltos), porCualquierCamino: true);
        // Y SI DESDE DONDE QUEDÓ NO SE LLEGA, SE SUELTA: retomarlo volvía en el acto, en cada vuelta. Medido en `tardeN16` (03/10):
        // Dalia, a la que una huida le había vedado el 202, desde (10,8) del 275 lo retomó 2.917 veces en cuatro minutos y medio, unas
        // once por segundo, sin cazar ni comprar.
        if (sentidos.Mapa == adonde.Mapa || _desdeAcaNoSeLlega) _rescateHacia = null;
    }

    /// <summary>
    /// EL RESCATE SE RETOMA (DECIDIDO POR EL AUTOR, 03/10): si el viaje de <see cref="RescatarseAsync"/> se cortó —un golpe que lo
    /// bajó, los tramos— y quedó en un mapa inseguro, en la vuelta siguiente sigue hacia el mismo destino, después de curarse o
    /// escapar, en vez de volver al ciclo común; hasta llegar, hasta estar en un mapa seguro (donde la runa anda) o hasta
    /// <see cref="RescateDuraMs"/>. Devuelve si salió a caminar.
    ///
    /// <para>Medido en `tardeN9` y `tardeN10` (03/10): el rescate de Aldo del 195 al 544 se cortaba en el Bosque de Suramei (283) y
    /// nada lo retomaba —el rescate sólo sale con "desde acá no se llega", y desde ahí el 544 es vecino—; el coto de repuesto era el
    /// mismo 283, y murió las dos veces peleando con un Ent.</para>
    /// </summary>
    private async Task<bool> RetomarElRescateAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        if (_rescateHacia is not { } adonde) return false;
        if (sentidos.Mapa == adonde.Mapa || !_entorno.Datos.IsPkMap(sentidos.Mapa) || Environment.TickCount64 >= _rescateHasta)
        {
            _rescateHacia = null;
            return false;
        }
        await ViajeDelRescateAsync(transporte, sentidos, adonde, cerrada, ct);
        return true;
    }

    /// <summary>Adónde va el rescate que está en curso (<see cref="RetomarElRescateAsync"/>), y hasta cuándo se lo retoma.</summary>
    private (int Mapa, byte X, byte Y, int Saltos)? _rescateHacia;

    /// <summary>Si el rescate en curso sólo tiene salida cruzando mapas de guardias que van por él (<see cref="PisableDelRescateSinSalida"/>).</summary>
    private bool _rescateCruzaGuardias;
    private long _rescateHasta;

    /// <summary>Cuánto se retoma, como mucho, un rescate que no llega: lo que tardó el más largo medido (unos diez minutos), y algo más.</summary>
    private const int RescateDuraMs = 15 * 60_000;

    /// <summary>
    /// ADÓNDE VA EL RESCATE: el pueblo más cercano donde le venden (<paramref name="leVenden"/>) y se llega a alguien que
    /// <paramref name="sirve"/>, y si no hay, el mapa seguro más cercano, salvo que ya esté en uno; primero buscando por
    /// <paramref name="porElDeSiempre"/> y si por ahí no hay nada, por <paramref name="porDondeSea"/>. Hasta
    /// <see cref="SaltosDelRescate"/> mapas.
    /// </summary>
    public static (int Mapa, byte X, byte Y, int Saltos)? DestinoDelRescate(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                                                          Func<int, bool> leVenden, Func<int, bool> sirve,
                                                                          Func<int, bool> mapaSeguro, Func<int, bool> porElDeSiempre,
                                                                          Func<int, bool> porDondeSea)
    {
        bool yaEnUnoSeguro = mapaSeguro(mapa);
        (int Mapa, byte X, byte Y, int Saltos)? Destino(Func<int, bool> porDonde) =>
            mapas.PuebloMasCercano(mapa, desde, leVenden, sirve, porDonde, SaltosDelRescate)
            ?? (yaEnUnoSeguro ? null : mapas.MapaMasCercano(mapa, desde, mapaSeguro, porDonde, SaltosDelRescate));
        return Destino(porElDeSiempre) ?? Destino(porDondeSea);
    }

    /// <summary>
    /// LO QUE PISA EL RESCATE, al buscar adónde ir y en el viaje (<see cref="IrHastaAsync"/> con <c>porCualquierCamino</c>): lo que
    /// lo deja entrar, sin los mapas donde nacen guardias que van por él (<see cref="HayGuardiaQueVaPor"/>). El destino nunca es uno
    /// de ésos: ni el pueblo donde le venden ni el mapa seguro.
    ///
    /// <para>Visto contra la data con el rescate de `6f45cb3e`: Aldo, ciudadano de nivel 19 en el 195, salía al 544 cruzando
    /// Illiandor (194) de la baldosa (10,8) a la (10,94), donde nacen siete guardias que van por él, entre ellos un Asesino en (18,49)
    /// que pega de 90 a 350 contra sus 199 de vida; y durante el viaje nada lo corta, porque los guardias no son hostiles (ver
    /// <see cref="LoQueLoMataALaVista"/>). Sin Illiandor, el mismo 544 queda a trece mapas en vez de once.</para>
    /// </summary>
    public static Func<int, bool> PisableDelRescate(GameData datos, ServerIni? ini, byte bando, int nivel) =>
        m => PuedeEntrar(nivel, m, datos, ini) && !HayGuardiaQueVaPor(m, bando, nivel, datos, ini);

    /// <summary>
    /// EL RESCATE SIN OTRA SALIDA CRUZA LOS MAPAS DE GUARDIAS QUE VAN POR ÉL (DECIDIDO POR EL AUTOR, 23/11): sólo cuando por
    /// <see cref="PisableDelRescate"/> no hay adónde ir. El destino sigue sin ser uno de ésos. Medido en las rondas 153 a 156 (23/11):
    /// Aldo, ciudadano de nivel 17 con el hogar en el Dungeon Newbie (la runa se la niega el servidor pasado el 15), quedaba varado en
    /// el 746 y el 839, al lado de la Avanzada (815), sin pueblo que le venda a veinte mapas sin cruzarla.
    /// </summary>
    public static Func<int, bool> PisableDelRescateSinSalida(GameData datos, ServerIni? ini, int nivel) =>
        m => PuedeEntrar(nivel, m, datos, ini);

    /// <summary>Por dónde se busca el pueblo del rescate: lo mismo por donde va el viaje (<see cref="PorElCaminoDeSiempre"/>,
    /// sin los mapas de los que recién se fue huyendo), así no se elige un pueblo al que el viaje no llega.</summary>
    public static Func<int, bool> PorDondeSeRescata(GameData datos, Func<int, bool> pisable, IReadOnlyDictionary<int, long> huyoDe,
                                                    long ahora, int vidaMaxima) =>
        CruzaSinHuidas(m => pisable(m) && !NaceLoQueLoMataDeDos(datos, m, vidaMaxima), huyoDe, ahora);

    /// <summary>Si el mercader <paramref name="ficha"/> vende pociones de vida.</summary>
    private bool VendePociones(int ficha) =>
        _entorno.Datos.Npc(ficha) is { StockItems: { Count: > 0 } stock } && stock.Any(s => EsPocionDeVida((short)s.ObjIndex));

    private long _proximoRescate;

    /// <summary>Cada cuánto, como mucho, sale a rescatarse (<see cref="RescatarseAsync"/>): el camino puede cruzar peligro.</summary>
    private const int EsperaEntreRescatesMs = 3 * 60_000;

    /// <summary>Hasta cuántos mapas se busca el pueblo del rescate.</summary>
    public const int SaltosDelRescate = 20;

    /// <summary>Dónde lo dejó la runa la última vez que la usó para ir a comprar, y si ahí tampoco había tienda.</summary>
    private int _runaDejoEn = -1;
    private bool _runaNoSirveParaComprar;

    /// <summary>
    /// EL HOGAR, DONDE LE VENDEN. El ciudadano nace con el hogar en Nix o en el dungeon de novatos, y al pasar del 15 adentro del
    /// dungeon el servidor lo manda a Nix y le pone el hogar ahí (VB6 Modulo_UsUaRiOs.bas:580-595); pero en Nix nadie le vende
    /// (la regla del comercio del original: el comercio vive en Rinkel), así que la runa lo dejaba donde no podía comprar. Cuando
    /// pasa por una ciudad que puede ser su hogar y donde le venden, le pide al sacerdote que lo sea, como cualquiera: el clic,
    /// el /HOGAR y el sí. Una vez, y otra al dejar de ser novato, que puede habérselo cambiado. Devuelve si hizo algo.
    /// </summary>
    private async Task<bool> PonerElHogarAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        int mapa = sentidos.Mapa, nivel = sentidos.Nivel;
        // Mientras es novato el hogar no le hace falta: caza y compra alrededor de la cuna.
        // Y CON EL HOGAR ENTRE GUARDIAS, OTRA VEZ: ver `HogarEntreGuardias`.
        if (!PorDejarDeSerNovato(nivel) || !(VuelveAPonerElHogar(_nivelDelHogar, nivel) || HogarPuestoEntreGuardias())
            || Environment.TickCount64 < _proximoHogar) return false;
        if (!PacketDispatcher.PuedeSerHogarDe(mapa, _miBando) || !LeVendenAca(mapa)) return false;
        // EL QUE YA TIENE EL HOGAR DONDE LE VENDEN NO LO CAMBIA: si se mudó (ver `MudarseDeHogarAsync`), pasar por Rinkel no lo devuelve.
        if (_nivelDelHogar == 0 && YaTieneElHogarDondeLeVenden()) { _nivelDelHogar = nivel; return false; }
        return await PedirElHogarAsync(transporte, sentidos, cerrada, ct);
    }

    /// <summary>Pedirle al sacerdote del mapa donde está que sea su hogar: el clic, el /HOGAR y el sí. Devuelve si hizo algo.</summary>
    private async Task<bool> PedirElHogarAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        int mapa = sentidos.Mapa, nivel = sentidos.Nivel;
        if (!_entorno.Datos.MapSpawns.TryGetValue(mapa, out var nacen)
            || nacen.FirstOrDefault(s => EsSacerdote((short)s.NpcIndex)) is not { NpcIndex: > 0 } templo) return false;
        _proximoHogar = Environment.TickCount64 + EsperaDelHogarMs;
        // EL SACERDOTE SUELE ESTAR ADENTRO DEL TEMPLO: se abre la puerta, como para llegar a un mercader (ver `AbrirUnaPuertaAsync`).
        // El de Rinkel, en (52,47), no se alcanza a cinco baldosas sin abrir una de las dos puertas del templo.
        if (!await IrHastaAsync(transporte, sentidos, mapa, (byte)templo.X, (byte)templo.Y, cerrada, ct, RadioDelHogar)
            && !(await AbrirUnaPuertaAsync(transporte, sentidos, f => EsSacerdote((short)f), cerrada, ct)
                 && await IrHastaAsync(transporte, sentidos, mapa, (byte)templo.X, (byte)templo.Y, cerrada, ct, RadioDelHogar)))
            return true;
        if (sentidos.MasCercano(EsSacerdote) is not { } cura
            || Math.Abs(cura.Quien.X - sentidos.Posicion.X) + Math.Abs(cura.Quien.Y - sentidos.Posicion.Y) > RadioDelHogar) return true;
        // NO JUSTO DEBAJO: el clic mira primero la baldosa de abajo, y ahí estaría él (ver `PedirResurreccion`).
        if (sentidos.Posicion == (cura.Quien.X, (byte)(cura.Quien.Y + 1))
            && await UnPasoHaciaAsync(transporte, sentidos, 1, 0, ct) != Paso.Dado) return true;
        if (!transporte.Mandar(Paquete(ClientPacketId.LeftClick, w => w.WriteByte(cura.Quien.X).WriteByte(cura.Quien.Y)))) return false;
        await Task.Delay(_rng.Next(500, 1_200), ct);
        if (!transporte.Mandar(Paquete(ClientPacketId.SeleccionarHogar, w => w.WriteByte(0)))) return false;
        await Task.Delay(_rng.Next(1_000, 2_500), ct);   // lee la pregunta
        if (!transporte.Mandar(Paquete(ClientPacketId.SeleccionarHogar, w => w.WriteByte(1)))) return false;
        await Task.Delay(_rng.Next(500, 1_200), ct);
        _nivelDelHogar = nivel;
        _runaNoSirveParaComprar = false;
        _runaDejoEn = -1;
        return true;
    }

    /// <summary>
    /// ¿EN EL ÚLTIMO NIVEL DE NOVATO, AHÍ NO SE CAZA? No en el dungeon de novatos: el que pasa del 15 parado ahí sale mandado a Nix
    /// con el hogar en Nix (ver <see cref="PonerElHogarAsync"/>), y desde Nix el primer pueblo que le vende a un ciudadano sin pasar
    /// por el dungeon queda a trece mapas. Medido en `tarde_b`: cuatro de los dieciocho bots tenían el hogar en Nix, y Nadia, Rufo
    /// y Juana pasaron la hora en el 87 y en Nix sin una poción, cazando Gallos y sin poder comprar.
    /// </summary>
    public static bool NoSeGraduaAhi(int nivel, string? zona) =>
        nivel == GameLimits.NewbieMaxLevel && string.Equals(zona?.Trim(), "NEWBIE", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// ¿EN EL ÚLTIMO NIVEL DE NOVATO, AHÍ NO SE CAZA PORQUE AL DEJAR DE SERLO LOS GUARDIAS VAN A IR POR ÉL? Como el dungeon de
    /// <see cref="NoSeGraduaAhi"/>: al novato los guardias del otro bando no lo atacan (regla de la casa `GuardiasAtacan`, con
    /// `GuardiasAtacanNewbies` apagado en el ini que se distribuye), y el que pasa del 15 cazando entre ellos queda rodeado. Hay
    /// dieciséis campos con criaturas y guardias adentro: ocho imperiales entre el 761 y el 779 y ocho republicanos entre el 806 y
    /// el 824.
    ///
    /// <para>Medido en `alto1` (01/10): Elmo, ciudadano, compraba en la Avanzada republicana y cazaba en el 822 y el 814. Al subir al
    /// 16 en el 814, salir del mapa falló dos veces y lo mató el Paladín, que pega hasta 240 contra sus 125 de vida.</para>
    /// </summary>
    public static bool NoSeGraduaEntreGuardias(int mapa, byte bando, int nivel, GameData datos, ServerIni? ini) =>
        nivel == GameLimits.NewbieMaxLevel && HayGuardiaQueVaPor(mapa, bando, nivel + 1, datos, ini);

    /// <summary>
    /// ¿CON QUÉ NIVEL SE MIRA SI TIENE CÓMO VOLVER A COMPRAR (<see cref="TieneComoVolver"/>)? En el último nivel de novato, con el
    /// siguiente: el que se gradúa cazando ahí pierde el dungeon de novatos, los guardias del otro bando empiezan a ir por él y el
    /// servidor le saca las pociones, la comida y la bebida de novato. Como <see cref="NoSeGraduaAhi"/> y
    /// <see cref="NoSeGraduaEntreGuardias"/>.
    ///
    /// <para>Medido en `alto5` (01/10): Gonzo, republicano de nivel 15, salió de la cuna a cazar al 18 y subió al 16 en el 19, del
    /// lado de Nix, sin pociones, comida ni bebida propias. Desde ahí el mapa seguro para su runa es Rinkel, a seis mapas: pasó ocho
    /// minutos queriendo caminar hasta ahí sin llegar, y lo mató un Lobo.</para>
    /// </summary>
    public static int NivelParaLaVuelta(int nivel) => nivel == GameLimits.NewbieMaxLevel ? nivel + 1 : nivel;

    /// <summary>¿Le pide (otra vez) el hogar al sacerdote? Si nunca lo hizo, o si lo hizo siendo novato y ya no lo es.</summary>
    public static bool VuelveAPonerElHogar(int nivelDelHogar, int nivel) =>
        nivelDelHogar == 0 || (nivelDelHogar <= GameLimits.NewbieMaxLevel && nivel > GameLimits.NewbieMaxLevel);

    /// <summary>¿Le venden en ese mapa? La regla del comercio de <see cref="IrDeComprasAsync"/>, y sin guardias que vayan por él.</summary>
    private bool LeVendenAca(int mapa) =>
        ElMercaderLeVende(_entorno.Ini, _entorno.Datos.MapBattleMode(mapa), _miBando) && !HayGuardiaQueLoAtaca(mapa);

    /// <summary>El nivel con el que puso el hogar (0: nunca), y cuándo puede volver a intentarlo si no llegó al sacerdote.</summary>
    private int _nivelDelHogar;
    private long _proximoHogar;

    /// <summary>A cuántas baldosas del sacerdote se para para el /HOGAR (el servidor pide cinco o menos) y cuánto espera para volver
    /// a intentarlo si no llegó.</summary>
    private const int RadioDelHogar = 4, EsperaDelHogarMs = 10 * 60_000;

    /// <summary>El sacerdote que resucita: <c>NpcType 1</c> (VB6 <c>eNPCType.Revividor</c>).</summary>
    private bool EsSacerdote(short ficha) => _entorno.Datos.Npc(ficha)?.NpcType == 1;

    /// <summary>Quedarse quieto un rato, pero MIRANDO. La espera se parte en rebanadas y se corta si la vida
    /// bajó o si algo se le puso al lado: un bot que descansa cuarenta segundos con los ojos cerrados se
    /// muere, y eso no es una figura — pasó, con la mochila llena de pociones.
    ///
    /// <para>Y SE CORTA CON LO PELIGROSO A TIRO (<see cref="LoPeligrosoEstaATiro"/>), que es cuando el ciclo huye: esperar a tenerlo al
    /// lado es esperar su golpe. Medido en `early45` (02/10): Osmar, nivel 1, recién escapado de un Lobo que le quedó a seis baldosas,
    /// se quedó quieto con la vida llena, y el Lobo lo mató sin que se moviera de la baldosa.</para></summary>
    private async Task QuedarseAsync(SentidosDelBot sentidos, int ms, CancellationToken ct)
    {
        for (int pasado = 0; pasado < ms; pasado += RebanadaDePausaMs)
        {
            await Task.Delay(Math.Min(RebanadaDePausaMs, ms - pasado), ct);
            if (_transporte is { } t) Charlar(t, sentidos);
            if (!sentidos.Vivo || sentidos.Salud < TomaPocion || sentidos.AlgoPegado()
                || LoPeligrosoEstaATiro(sentidos.Posicion, PeligrosALaVista(sentidos))) return;
        }
    }

    /// <summary>¿Vuelve a probar los hechizos que le rechazaron? Sí cuando lo que subió es Magia, que es
    /// justamente el requisito que se lo estaba impidiendo: <c>RepartirPuntos</c> le mete ahí la mitad de los
    /// puntos libres si el personaje castea, así que el rechazo de ayer deja de valer.</summary>
    public static bool VuelveAProbarLosHechizos(byte skillQueSubio) => skillQueSubio == GameLimits.SkillMagia;

    /// <summary>¿Le falta Magia para castear el hechizo con el que nació? Una skill que todavía no sabe (-1) cuenta como
    /// que falta: es el personaje recién creado, que tiene todo en cero.</summary>
    public static bool LeFaltaMagiaParaCastear(int magia, int minima) => magia < minima;

    /// <summary>El hechizo con el que nace todo el que castea (VB6 <c>UserHechizos(1) = 2</c>, TCP.bas:541).</summary>
    private const short HechizoDeNacimiento = 2;

    /// <summary>La Magia que pide ese hechizo, de la data.</summary>
    private int MagiaDelHechizoDeNacimiento => _entorno.Datos.Spell(HechizoDeNacimiento)?.MinSkill ?? 0;

    /// <summary>La cura más fuerte entre las opciones válidas que puede pagar con su maná.</summary>
    public static (byte Ranura, int Cura)? MejorCuraQuePuedePagar(IReadOnlyList<(byte Ranura, int Cura, int Mana)> curas, int mana)
    {
        (byte Ranura, int Cura)? mejor = null;
        foreach (var c in curas)
            if (c.Mana <= mana && (mejor is null || c.Cura > mejor.Value.Cura)) mejor = (c.Ranura, c.Cura);
        return mejor;
    }

    /// <summary>
    /// CURARSE CON MAGIA. Devuelve si mandó el casteo.
    ///
    /// <para>Va ANTES de la poción: el maná vuelve solo y las pociones se compran, así que el que sabe curarse guarda
    /// las pociones para cuando se queda seco. Es lo primero que hace cualquiera que juega un caster, y el bot no lo
    /// hacía: <see cref="LanzarAlgo"/> filtra los hechizos de daño y para curarse sólo tenía la poción y el sacerdote.</para>
    ///
    /// <para>Se clickea SU PROPIA CABEZA, la baldosa de arriba de sus pies, como un jugador que se hace clic encima:
    /// el servidor elige el blanco como el original, mirando PRIMERO la baldosa de abajo del clic (LookatTile,
    /// GameLogic.bas:733), y así lo encuentra a él. Clickear los pies elegiría al que esté parado justo al sur. Son
    /// los mismos dos paquetes que manda el cliente. En la primera fila, donde la cabeza queda afuera, se usan
    /// sus pies sólo si la baldosa de abajo está vacía (<see cref="ElegirClicDeHechizo"/>).</para>
    /// </summary>
    /// <summary>La baldosa de la CABEZA de un personaje parado en <paramref name="y"/>: la de arriba de sus pies. Es la
    /// que se clickea para elegirlo, porque el servidor mira primero la baldosa de abajo del clic (ver
    /// <see cref="CurarseConMagia"/>).</summary>
    public static byte ClicEnLaCabeza(byte y) => (byte)Math.Max(1, y - 1);

    /// <summary>
    /// ¿EL CLIC EN LA CABEZA LO ELIGE? Sólo si cae adentro del área jugable: el servidor elige blanco desde la fila
    /// <see cref="GameLimits.MinYBorder"/> (<c>InMapBounds</c>, GameLogic.bas:225) y un clic más arriba DESELECCIONA. Al que está
    /// parado en esa primera fila no se lo elige clickeando su cabeza, y el hechizo que va sin blanco se corta sin cobrar.
    /// </summary>
    public static bool ElClicLoElige(byte y) => ClicEnLaCabeza(y) >= GameLimits.MinYBorder;

    /// <summary>La cabeza habitual, o los pies en la primera fila si el tile de abajo no elegiría a otro.
    /// Se valida antes de pedir el casteo, con la misma área y el mismo rango de LookatTile.</summary>
    private static byte? ElegirClicDeHechizo(SentidosDelBot sentidos, byte x, byte y)
    {
        if (x < GameLimits.MinXBorder || x > GameLimits.MaxXBorder || y < GameLimits.MinYBorder || y > GameLimits.MaxYBorder)
            return null;
        var propia = sentidos.Posicion;
        byte clic = ClicEnLaCabeza(y);
        if (!ElClicLoElige(y))
        {
            var abajo = (X: x, Y: (byte)(y + 1));
            // Con otro parado abajo, LookatTile elige a ése. Con el propio bot abajo no: el servidor elige al de la baldosa
            // clickeada (la diferencia con el original de LookatTile).
            if (propia != abajo && sentidos.BaldosasOcupadas().Contains(abajo)) return null;
            clic = y;
        }
        else if (propia == (x, y) && sentidos.BaldosasOcupadas().Contains((x, clic)))
        {
            // Con alguien parado en la baldosa de su cabeza, LookatTile elige a ése: se clickean los pies, que lo
            // eligen a él sólo si al sur no hay nadie.
            if (sentidos.BaldosasOcupadas().Contains((x, (byte)(y + 1)))) return null;
            clic = y;
        }
        return Math.Abs(x - propia.X) <= NpcSystem.RangoVisionX && Math.Abs(clic - propia.Y) <= NpcSystem.RangoVisionY
            ? clic : null;
    }

    private bool CurarseConMagia(TransporteDeBot transporte, SentidosDelBot sentidos)
    {
        var (x, y) = sentidos.Posicion;
        if (!sentidos.UsaMana || ElegirClicDeHechizo(sentidos, x, y) is not { } clic) return false;
        RevisarElUltimoCasteo(sentidos);
        var curas = new List<(byte Ranura, int Cura, int Mana)>();
        foreach (var (ranura, numero) in sentidos.Hechizos())
            if (!_noLoPuedeLanzar.Contains(numero)
                && _entorno.Datos.Spell(numero) is { IsHeal: true, MaxHp: > 0 } h
                && AfectaAlBlanco(h, esNpc: false) && LoPuedeLanzarAhora(h, sentidos.ManaEnPuntos, sentidos.EnergiaEnPuntos))
                curas.Add((ranura, h.MaxHp, h.ManaCost));
        if (MejorCuraQuePuedePagar(curas, sentidos.ManaEnPuntos) is not { } cura) return false;

        // EL MANÁ SE LEE ANTES DE PEDIR, y lo pedido se recuerda DESPUÉS de que los dos paquetes salieron: si el
        // envío falla no hubo casteo, y anotarlo igual marcaría como rechazado un hechizo que el servidor ni vio.
        short hechizo = sentidos.HechizoEn(cura.Ranura);
        int manaAntes = sentidos.ManaEnPuntos;
        if (!transporte.Mandar(Paquete(ClientPacketId.CastSpell, w => w.WriteByte(cura.Ranura)))
            || !transporte.Mandar(Paquete(ClientPacketId.WorkLeftClick,
                   w => w.WriteByte(x).WriteByte(clic).WriteByte((byte)GameLimits.SkillMagia)))) return false;
        _manaAntesDeLaCura = manaAntes;
        _ultimoCasteo = (hechizo, Environment.TickCount64);
        return true;
    }

    private async Task<bool> CuidarseAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        int pociones = PocionesDeVida(sentidos);
        bool probarPocion = _probarPocionDeVida && pociones > 0;
        _probarPocionDeVida = false;
        if (HoraDeTomarPocion(sentidos.Salud, pociones)
            && ((!probarPocion && CurarseConMagia(transporte, sentidos))
                || Usar(transporte, sentidos, o => o is { IsPotion: true, SubType: 3 })))
        {
            await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);

            // Sólo el rechazo explícito por Magia veta el hechizo: una cura puede entrar y recibir un golpe
            // después. Sin gasto de maná observado se permite UNA próxima poción, sin condenar la cura.
            RevisarElUltimoCasteo(sentidos, preservarPedidoSinRechazo: true);
            if (_manaAntesDeLaCura is { } mana)
            {
                _probarPocionDeVida = sentidos.ManaEnPuntos >= mana;
                _manaAntesDeLaCura = null;
            }
            return true;
        }
        if (TieneQueComer(sentidos) && Usar(transporte, sentidos, o => o.IsFood))
        {
            await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
            return true;
        }
        if (TieneQueTomar(sentidos) && Usar(transporte, sentidos, o => o.IsDrink))
        {
            await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
            return true;
        }
        return false;
    }

    /// <summary>
    /// PONERSE EL EQUIPO: el arma, la armadura, el escudo y el casco, lo mejor que tenga de cada cosa. Devuelve si
    /// mandó a equipar algo.
    ///
    /// <para>El servidor le saca TODO lo puesto al que muere (VB6 UserDie, `UnequipAll`), y acá sólo se equipaba la
    /// herramienta del oficio: después de la primera muerte el bot peleaba a mano limpia y sin ropa para siempre.
    /// Medido en los `.chr`: una Guerrera que murió ocho veces en quince minutos tenía el martillo y la ropa en la
    /// mochila sin poner, igual que un Minero que murió tres; la Pescadora que no había muerto los tenía puestos. Las
    /// armas arrojadizas quedan afuera, porque cambian la forma de pelear.</para>
    /// </summary>
    private bool Equiparse(TransporteDeBot transporte, SentidosDelBot sentidos)
    {
        RevisarElEquipoPedido(sentidos);
        if (Environment.TickCount64 < _proximoEquipo) return false;

        // EL QUE TIRA CON ARCO SE PONE EL ARCO Y LAS FLECHAS, y no un arma de mano, que le sacaría el arco: ver `TiraConArco`.
        // Sin flechas, lo de siempre.
        var arqueria = SuArcoYSusFlechas(sentidos);
        // EL ARCO DE DOS MANOS NO VA CON ESCUDO: el servidor lo rechaza con el 263 y el bot lo anotaba como que no se lo puede poner.
        // Medido en la ronda 134 (22/11): Gonzo compró el Arco Compuesto, tenía 54 flechas y terminó peleando con la Spatha.
        bool arcoDeDosManos = arqueria is { } a && _entorno.Datos.Obj(sentidos.QueHayEn(a.Arco)) is { TwoHanded: 1 };
        if (arqueria is { } conArco)
        {
            if (!conArco.ArcoPuesto && arcoDeDosManos
                && sentidos.RanurasOcupadas().FirstOrDefault(r => sentidos.EstaPuesto(r) && _entorno.Datos.Obj(sentidos.QueHayEn(r)) is { IsShield: true })
                   is var escudo and > 0)
                return PedirQueSeSaque(transporte, escudo);
            if (!conArco.ArcoPuesto) return PedirQueSePonga(transporte, sentidos, conArco.Arco);
            if (!conArco.FlechasPuestas) return PedirQueSePonga(transporte, sentidos, conArco.Flechas);
        }
        // PRIMERO, SACARSE EL ARMA CON LA QUE NO SE PEGA: con el arco puesto el servidor contesta 127 a cada golpe.
        else if (ArmaQueNoPegaPuesta(sentidos, _entorno.Datos) is { } arco) return PedirQueSeSaque(transporte, arco);
        foreach (var esDeEso in arqueria is null ? QueSePone : QueSePoneConElArco)
        {
            if (arcoDeDosManos && esDeEso == QueSePone[2]) continue;   // el escudo, con el arco de dos manos, no
            if (MejorParaPoner(sentidos, esDeEso) is { } ranura) return PedirQueSePonga(transporte, sentidos, ranura);
        }

        // LOS NUDILLOS, SÓLO PARA EL QUE NO TIENE ARMA. El servidor saca uno al ponerse el otro (VB6
        // InvUsuario.bas:991-997 y :1051-1058), así que con los dos en la mochila el bot se pasaría la vida cambiando.
        // Medido con la sonda: un Gladiador sin arma, con los Nudillos de Hierro en la mochila sin poner.
        if (arqueria is null
            && !sentidos.LlevaPuesto(obj => _entorno.Datos.Obj(obj) is { } puesto && EsArma(puesto))
            && MejorParaPoner(sentidos, EsArma) is null
            && MejorParaPoner(sentidos, o => o.IsKnuckles) is { } nudillos)
            return PedirQueSePonga(transporte, sentidos, nudillos);
        if (MagicoParaPoner(sentidos) is { } magia)
            return PedirQueSePonga(transporte, sentidos, magia);
        return false;
    }

    private bool VestirseSiEstaDesnudo(TransporteDeBot t, SentidosDelBot s)
    {
        RevisarElEquipoPedido(s);
        return Environment.TickCount64 >= _proximoEquipo
            && !s.LlevaPuesto(obj => _entorno.Datos.Obj(obj)?.IsArmor == true)
            && MejorParaPoner(s, o => o.IsArmor) is { } ropa && PedirQueSePonga(t, s, ropa);
    }

    /// <summary>
    /// ¿ES UN ARMA QUE EL BOT SE PONE PARA PELEAR CUERPO A CUERPO? Ni el arco ni las arrojadizas.
    ///
    /// <para>Con un arma de PROYECTIL puesta el servidor no deja pegar: contesta el 127 a cada golpe, igual que el
    /// original (Protocol.bas:1700-1706). El que no tira con arco (<see cref="TiraConArco"/>) se la saca (ver
    /// <see cref="ArmaQueNoPegaPuesta"/>) y pelea a mano hasta conseguir una de verdad; el que tira, dispara.</para>
    /// </summary>
    public static bool EsArma(ObjInfo o) => o.IsWeapon && o.Proyectil == 0;

    /// <summary>
    /// ¿TIRA CON ARCO? El Cazador, que es la clase del arco: nace con él —el Arco Simple y 1500 flechas, y ninguna arma de mano— y
    /// el Balance lo hace mejor tirando que pegando (acierto por daño, 1 × 1,1 con el arco contra 0,8 × 0,9 con el arma).
    ///
    /// <para>El bot no disparaba: se sacaba el arco y peleaba a mano limpia hasta comprarse un arma en el 13. Medido en
    /// `early5`, `early7` y `cadena1` (30/09): Gonzo, el único Cazador, llegó al 13 entre los últimos en las tres —49, 37 y 104
    /// minutos— y en `early6` y `cadena1` murió en el nivel 6, en el 12, sin poder sacarse de encima un Goblin y un
    /// Esqueleto.</para>
    /// </summary>
    public static bool TiraConArco(byte clase) => clase == GameLimits.ClaseCazador;

    /// <summary>
    /// CON QUÉ TIRA: de lo que tiene —objeto, si está puesto, si se lo puede poner—, el arco que más pega y las flechas que más pegan;
    /// entre iguales, lo puesto. null si le falta alguno de los dos.
    ///
    /// <para>Antes se quedaba con lo puesto aunque tuviera algo mejor. El tester (27/11): que el Cazador use el mejor arco (el Compuesto,
    /// el Reforzado y los que hace el Carpintero) y las mejores flechas (+1, +2, +3 y las del Carpintero).</para>
    /// </summary>
    public static (byte Arco, bool ArcoPuesto, byte Flechas, bool FlechasPuestas)? ArcoYFlechas(
        IEnumerable<(byte Ranura, ObjInfo Obj, bool Puesto, bool SeLoPuedePoner)> mochila)
    {
        (byte Ranura, bool Puesto, int Golpe)? arco = null;
        (byte Ranura, bool Puesto, int Golpe)? flechas = null;
        static bool Mejor((byte Ranura, bool Puesto, int Golpe)? antes, bool puesto, int golpe) =>
            antes is not { } a || golpe > a.Golpe || (golpe == a.Golpe && puesto && !a.Puesto);
        foreach (var (ranura, o, puesto, sePuede) in mochila)
        {
            if (!puesto && !sePuede) continue;
            int golpe = o.MinHit + o.MaxHit;
            if (o.IsBow && Mejor(arco, puesto, golpe)) arco = (ranura, puesto, golpe);
            else if (o.IsAmmo && Mejor(flechas, puesto, golpe)) flechas = (ranura, puesto, golpe);
        }
        return arco is { } conArco && flechas is { } conFlechas
            ? (conArco.Ranura, conArco.Puesto, conFlechas.Ranura, conFlechas.Puesto) : null;
    }

    /// <summary><see cref="ArcoYFlechas"/> de este bot, si tira con arco; null si no tira o le falta algo.</summary>
    private (byte Arco, bool ArcoPuesto, byte Flechas, bool FlechasPuestas)? SuArcoYSusFlechas(SentidosDelBot sentidos)
    {
        if (!TiraConArco(_clase)) return null;
        var mochila = new List<(byte, ObjInfo, bool, bool)>();
        foreach (byte ranura in sentidos.RanurasOcupadas())
        {
            short obj = sentidos.QueHayEn(ranura);
            if (_entorno.Datos.Obj(obj) is { } o && (o.IsBow || o.IsAmmo))
                mochila.Add((ranura, o, sentidos.EstaPuesto(ranura), !_noSeLoPone.Contains(obj) && LoPuedeUsar(o, sentidos.Nivel)));
        }
        return ArcoYFlechas(mochila);
    }

    /// <summary>
    /// ¿PUEDE TIRAR YA? El arco y las flechas puestos (<see cref="SuArcoYSusFlechas"/>) y la energía que pide el tiro: el
    /// servidor no dispara con menos de <see cref="EnergiaParaTirar"/> (Protocol.bas:2813).
    /// </summary>
    private bool ConElArcoListo(SentidosDelBot sentidos) =>
        SuArcoYSusFlechas(sentidos) is { ArcoPuesto: true, FlechasPuestas: true } && sentidos.EnergiaEnPuntos >= EnergiaParaTirar;

    /// <summary>
    /// EL TIRO: el clic sobre la baldosa de la criatura con la skill de Proyectiles, como el cliente después de elegir el arco
    /// (VB6 HandleWorkLeftClick, <c>Case eSkill.Proyectiles</c>). El servidor busca el blanco en esa misma baldosa.
    /// </summary>
    private bool Disparar(TransporteDeBot transporte, byte x, byte y) =>
        transporte.Mandar(Paquete(ClientPacketId.WorkLeftClick,
            w => w.WriteByte(x).WriteByte(y).WriteByte((byte)GameLimits.SkillProyectiles)));

    /// <summary>Desde dónde tira con el arco, por eje: la misma ventana del servidor que el hechizo, con el mismo margen
    /// (ver <see cref="AlcanceHechizoX"/>).</summary>
    private const int AlcanceArcoX = AlcanceHechizoX, AlcanceArcoY = AlcanceHechizoY;

    /// <summary>La cadencia del tiro: el servidor deja uno cada <c>IntervaloFlechasCazadores</c> (1100 ms en el install).</summary>
    private const int TiroMinMs = 1_200, TiroMaxMs = 1_700;

    private const int EnergiaParaTirar = 10;

    /// <summary>La ranura de un arma de PROYECTIL que lleve puesta —con la que el servidor no lo deja pegar—, o
    /// null. Es lo primero que se saca al equiparse.</summary>
    public static byte? ArmaQueNoPegaPuesta(SentidosDelBot sentidos, GameData datos)
    {
        foreach (byte ranura in sentidos.RanurasOcupadas())
            if (sentidos.EstaPuesto(ranura) && datos.Obj(sentidos.QueHayEn(ranura)) is { IsWeapon: true, Proyectil: > 0 })
                return ranura;
        return null;
    }

    /// <summary>La ranura con lo mejor de eso que tiene sin poner y que puede usar, o null.</summary>
    /// <summary>
    /// ¿CUÁL DE ESAS SE PONE? La mejor de la mochila, y SÓLO si supera a la que ya lleva puesta.
    ///
    /// <para>Antes alcanzaba con llevar algo de esa clase para no volver a mirar la mochila, así que el bot se ponía lo
    /// primero que conseguía y no se lo cambiaba nunca. Medido en `seguir1`: Ciro, de nivel 13, con el Escudo de Hierro
    /// +2 —defensa 8, comprado por 3774 monedas— guardado, y el Escudo de Tortuga —defensa 2, del botín— puesto. Toda la
    /// cadena de juntar plata para comprarse equipo mejor terminaba en la mochila.</para>
    ///
    /// <para>Empatada NO se cambia: el servidor saca la vieja al poner la nueva, así que con dos iguales el bot se
    /// pasaría la vida cambiándoselas.</para>
    /// </summary>
    public static byte? QueSePoneDeEso(IReadOnlyList<(byte Ranura, int Valor, bool Puesto)> deEsas)
    {
        if (deEsas.Count == 0) return null;
        int puesto = deEsas.Where(x => x.Puesto).Select(x => x.Valor).DefaultIfEmpty(0).Max();
        var mejor = deEsas.Where(x => !x.Puesto).OrderByDescending(x => x.Valor).ToList();
        if (mejor.Count == 0) return null;
        // CON NADA PUESTO SE PONE LO QUE HAYA, aunque no defienda nada. Exigir que sea MEJOR que lo puesto deja
        // desnudo al que sólo tiene ropa de defensa cero: `0 > 0` es falso. Y desde que el desnudo no recupera
        // energía (<see cref="Survival.RecuperaEnergia"/>) eso no es cosmético, es un bloqueo — sin energía no
        // trabaja ni pelea, y la energía sólo se repone al subir de nivel.
        //
        // Medido en `tala1`: de los ocho bots, el ÚNICO desnudo era el único con la energía en cero (0 de 572),
        // con las Vestimentas Tribales de defensa 0 en la mochila; los otros siete, con una prenda puesta, la
        // tenían llena. La sonda de la faena lo dijo así: "sin energia: 0 % < 20 %".
        bool nadaPuesto = !deEsas.Any(x => x.Puesto);
        return nadaPuesto || mejor[0].Valor > puesto ? mejor[0].Ranura : null;
    }

    /// <summary>Las de esa clase que tiene, con lo que valen y si las lleva puestas; las que el servidor no le deja
    /// poner quedan afuera, salvo que ya las tenga encima.</summary>
    private byte? MejorParaPoner(SentidosDelBot sentidos, Func<ObjInfo, bool> esDeEso)
    {
        var deEsas = new List<(byte Ranura, int Valor, bool Puesto)>();
        foreach (byte ranura in sentidos.RanurasOcupadas())
        {
            short obj = sentidos.QueHayEn(ranura);
            if (_entorno.Datos.Obj(obj) is not { } o || !esDeEso(o)) continue;
            bool puesto = sentidos.EstaPuesto(ranura);
            if (!puesto && (_noSeLoPone.Contains(obj) || !LoPuedeUsar(o, sentidos.Nivel))) continue;
            int valor = o.IsMagicItem ? PuntajeMagico(o, _clase) : ValorDeCombate(o);
            if (o.IsMagicItem && valor == 0 && !puesto) continue;
            if (o.IsMagicItem && puesto && valor == 0) return null;
            deEsas.Add((ranura, valor, puesto));
        }
        return QueSePoneDeEso(deEsas);
    }

    /// <summary>Sacarse lo de esa ranura: equipar lo que ya está puesto lo saca. No se anota como pedido, porque
    /// el control de "no se lo pudo poner" lo marcaría como imposible de ponerse.</summary>
    private bool PedirQueSeSaque(TransporteDeBot transporte, byte ranura)
    {
        _proximoEquipo = Environment.TickCount64 + EsperaEquipoMs;
        return transporte.Mandar(Paquete(ClientPacketId.EquipItem, w => w.WriteByte(ranura)));
    }

    private bool PedirQueSePonga(TransporteDeBot transporte, SentidosDelBot sentidos, byte ranura)
    {
        short obj = sentidos.QueHayEn(ranura);
        long confirmaciones = sentidos.ObservarConfirmacionDeEquipo(ranura, obj);
        if (!transporte.Mandar(Paquete(ClientPacketId.EquipItem, w => w.WriteByte(ranura)))) return false;
        _equipoPedido = (ranura, obj, confirmaciones);
        _proximoEquipo = Environment.TickCount64 + EsperaEquipoMs;
        return true;
    }

    private void RevisarElEquipoPedido(SentidosDelBot sentidos)
    {
        if (_equipoPedido is not { } pedido) return;
        if (sentidos.QueHayEn(pedido.Ranura) != pedido.Obj || sentidos.EstaPuesto(pedido.Ranura)
            || sentidos.ConfirmacionesDeEquipo(pedido.Ranura, pedido.Obj) > pedido.Confirmaciones)
        {
            _equipoPedido = null; // Se aceptó, aunque después lo hayan desarmado, o el objeto ya no está ahí.
            return;
        }
        if (Environment.TickCount64 < _proximoEquipo) return;
        _noSeLoPone.Add(pedido.Obj);
        _equipoPedido = null;
    }

    /// <summary>
    /// Lo que vale en combate: el golpe si pega, la defensa si se viste. CON EL MÍNIMO Y EL MÁXIMO, como el arnés de combate del
    /// juego (<c>PlantillaDeCombate</c>): el golpe sale de una tirada entre los dos (<c>Combat</c>). Con el máximo solo, Ivo cambiaba el
    /// Martillo de Guerra (22-22) por la Hacha Orca (18-23), que en promedio pega menos, y viajaba a Rinkel a pagarla 13139 en 11 de
    /// las 12 corridas mid de las rondas 42 y 43 (investigación del 06/10); en las vitrinas hay 17 pares de armas así.
    /// </summary>
    public static int ValorDeCombate(ObjInfo o) => o.IsWeapon || o.IsKnuckles ? o.MinHit + o.MaxHit : o.MinDef + o.MaxDef;

    /// <summary>
    /// ¿EL SALTO VALE EL VIAJE? Una pieza que no tiene, sí; si ya tiene una, sólo si la nueva vale por lo menos un
    /// <see cref="MejoraQueValeElViaje"/> % más. Comprar se compra igual estando en el mostrador (<see cref="MejorarElEquipoAsync"/>):
    /// lo que no se hace es viajar por un escalón. Medido (investigación del 06/10, mid105-116): 35 viajes en 12 corridas por
    /// escalones de menos del 20 % (Bruma por la Túnica Arcana, +4 % de defensa, en las 12; Hilda por la de Druida, 8 de 12).
    /// </summary>
    public static bool ElSaltoValeElViaje(int nuevo, int tengo) => tengo <= 0 || nuevo * 100L >= tengo * (100L + MejoraQueValeElViaje);

    /// <summary>Cuánto mejor (en %) tiene que ser una pieza para viajar a comprarla: ver <see cref="ElSaltoValeElViaje"/>.</summary>
    public const int MejoraQueValeElViaje = 20;

    /// <summary>
    /// ¿LO PUEDE USAR? La clase, LA RAZA, EL GÉNERO y el nivel: todo lo que el servidor va a mirar cuando se lo
    /// quiera poner. Llama a las MISMAS funciones del handler (<see cref="Equipment.MiraElGenero"/> y
    /// <see cref="Equipment.PuedeUsarloSuGenero"/>) y no a una copia, porque dos copias de la misma regla se
    /// desincronizan solas — y entonces el bot paga algo que después no se puede poner.
    ///
    /// <para>La raza faltaba, y es media biblioteca: <c>RazasProhibidas</c> del obj.dat viene de Imperium, que ordena
    /// las razas distinto, y <see cref="ObjInfo.RaceForbidden"/> ya hace la traducción. Sin eso el bot compraba ropa
    /// que no se puede poner y se quedaba con la que tenía. Medido en `seguir3`: Ciro, enano, con la Armadura de
    /// Cazador (defensa 24) guardada —lleva <c>RazasProhibidas=2,5</c>, enano y gnomo— y defensa 3 encima.</para>
    /// </summary>
    public static bool PuedeUsarlo(ObjInfo? o, byte clase, byte raza, byte genero, short nivel) =>
        o is not null && Equipment.QueLeFaltaParaUsarlo(o, nivel, clase, raza) == 0
        && Equipment.PuedeUsarloSuGenero(Equipment.GeneroDeLaPrenda(o), genero);

    /// <inheritdoc cref="PuedeUsarlo"/>
    private bool LoPuedeUsar(ObjInfo o, short nivel) => PuedeUsarlo(o, _clase, _raza, _genero, nivel);

    /// <summary>Lo mejor de eso que YA tiene, puesto o guardado: contra esto se compara la vitrina.</summary>
    /// <summary>
    /// ¿ES LO MEJOR QUE TIENE DE ESA CLASE DE EQUIPO? Lo que lo es NO se vende: el bot lo ofrece en el mostrador
    /// y un segundo después lo vuelve a comprar, porque sigue siendo lo mejor de la vitrina.
    ///
    /// <para>Medido en el log de economía del juego, cuatro pares del mismo objeto con cero o un segundo de
    /// diferencia: una armadura vendida a 6.000 y recomprada a 16.072, otra a 6.000 y 15.930, y un casco dos veces
    /// a 1.666 y 4.202. <b>25.074 monedas</b> quemadas en una corrida. El mercader paga <c>Valor/3</c> y cobra el
    /// valor entero, así que cada vuelta se come dos tercios de la pieza.</para>
    ///
    /// <para>Pasa sobre todo después de morir, porque <c>UserDie</c> desequipa todo: la pieza queda en la mochila
    /// sin poner y el bucle de venta la toma por botín. Lo PEOR sí se vende —eso es botín de verdad, lo que sueltan
    /// las criaturas— así que la mochila se sigue vaciando.</para>
    /// </summary>
    public static bool EsLoMejorQueTieneDeEsaClase(int valorDeCombate, int mejorDeEsaClase) =>
        valorDeCombate > 0 && valorDeCombate >= mejorDeEsaClase;

    private int LoMejorQueTiene(SentidosDelBot sentidos, Func<ObjInfo, bool> esDeEso)
    {
        int mejor = 0;
        foreach (byte ranura in sentidos.RanurasOcupadas())
            if (_entorno.Datos.Obj(sentidos.QueHayEn(ranura)) is { } o && esDeEso(o) && LoPuedeUsar(o, sentidos.Nivel)
                && CuentaComoPropio(sentidos.QueHayEn(ranura)))
                mejor = Math.Max(mejor, ValorDeCombate(o));
        return mejor;
    }

    /// <summary>¿Eso de la vitrina lo mejora en algo? Es lo que decide si vale la pena el viaje al mercader.</summary>
    /// <summary>
    /// ¿LE ALCANZA LA PLATA? El precio de lista es el TECHO de lo que le van a cobrar: el mercader cobra
    /// <c>Valor / (1 + Comerciar/100)</c> (ver <see cref="Comercio.PrecioDeVitrina"/>), o sea el valor o menos. Desde
    /// lejos el bot no conoce su propio regateo, así que mira el techo: como mucho deja pasar algo que con el descuento
    /// habría podido pagar, y eso es preferible al viaje al pedo.
    ///
    /// <para>Lo que no cuesta nada SÍ se puede pagar: hay objetos de valor cero en las vitrinas.</para>
    /// </summary>
    public static bool LoPuedePagar(int precioDeLista, double plata) => precioDeLista <= plata;

    /// <summary>¿Eso de la vitrina lo mejora Y lo puede pagar? Las dos cosas, porque es lo que decide el VIAJE: sin el
    /// precio, el bot viajaba a ver algo que no le alcanzaba, volvía con las manos vacías y salía de nuevo — y como
    /// mientras viaja no caza, la plata no le crecía nunca. Medido en `seguir1`: Ciro, nivel 13 con 2445 monedas, doce
    /// minutos entre la cuna y el Herrero Rinkel —Armadura de Cuero a 3000— sin matar una criatura.</summary>
    private bool ValeElViajePorEso(SentidosDelBot sentidos, short obj, double plata) =>
        (PiezaDeLaMeta is null || PiezaDeLaMeta == obj) && MejoraLoQueTiene(sentidos, obj)
        && _entorno.Datos.Obj(obj) is { } o && LoPuedePagar(o.Value, plata)
        && (PiezaDeLaMeta == obj || CuestaComoParaElViaje(o.Value, EsArma(o)));

    /// <summary>
    /// ¿CUESTA COMO PARA VIAJAR A COMPRARLO? Desde <see cref="PrecioQueValeElViaje"/>. Lo más barato se compra si pasa por el mercader
    /// (<see cref="MejorarElEquipoAsync"/> no lo mira), pero no se sale a buscarlo.
    ///
    /// <para>DECIDIDO POR EL AUTOR (07/10). Medido en early145-168: 184 episodios de compras (ida, pueblo y vuelta: 400 minutos de bot en
    /// 24 corridas) antes del nivel 13 con una compra en un Herrero de Armaduras. Entre lo más barato del de Rinkel están el Escudo de
    /// Tortuga (300) y el de Madera (500): el primer escudo, al que la regla del 20 % (<see cref="ElSaltoValeElViaje"/>) deja pasar
    /// siempre porque no tenía ninguno.</para>
    ///
    /// <para>LAS ARMAS NO (<paramref name="esArma"/>): un arma mejor sube lo que pega, y vale el viaje aunque sea barata. DECIDIDO POR EL
    /// AUTOR (08/10): la primera versión del filtro también las cortaba (la Espada Larga a 350 y la Daga +2 a 800 del Herrero de Armas
    /// de Rinkel), y las compras en un Herrero de Armas antes del nivel 13 bajaron de 25 a 7 en la ronda 51.</para>
    /// </summary>
    public static bool CuestaComoParaElViaje(int precio, bool esArma = false) => esArma || precio >= PrecioQueValeElViaje;

    /// <summary>Desde cuánto una pieza de equipo vale un viaje: ver <see cref="CuestaComoParaElViaje"/>.</summary>
    public const int PrecioQueValeElViaje = 1_000;

    /// <summary>¿Es un arma que se puede poner, que puede pagar y que el servidor no le rechazó? La del camino: ver
    /// <see cref="LeFaltaElArmaDelCamino"/>.</summary>
    private bool ArmaQueLeSirve(SentidosDelBot sentidos, short obj, double plata) =>
        !TiraConArco(_clase) && _entorno.Datos.Obj(obj) is { } o && EsArma(o) && LoPuedeUsar(o, sentidos.Nivel) && !_noSeLoPone.Contains(obj)
        && LoPuedePagar(o.Value, plata);

    /// <summary>
    /// ¿EL ARMA ES ESENCIAL? Para el que pelea con lo que tiene en la mano: no tira con arco ni pelea con hechizos
    /// (<see cref="PeleaConHechizos"/>; el Clérigo, el Bardo, el Paladín y el Asesino, que usan maná y pegan con el arma, sí), ya no es novato (como <see cref="LaRopaEsEsencial"/>: el novato pelea con la suya), no tiene
    /// ningún arma ni nudillos propios y hay a la venta alguna que le sirve. Entonces el arma más barata va como la ropa del desnudo:
    /// el banco no la guarda para vestirse (<see cref="LoQueSePuedeRetirar"/>), las pociones, los antídotos y la comida le dejan su
    /// precio (<see cref="LoQueSeGuardaParaElArma"/>) y en el mostrador, si con lo que sobra para el equipo no le alcanza para ninguna,
    /// se paga la más barata sin apartar lo de las pociones (<see cref="ComprarElArmaDelCaminoAsync"/>).
    ///
    /// <para>Medido con la base del tester (1.1.18) en `sinarma1` (06/12): Lira, con el personaje de Tadeo (Ladrón de nivel 20, Armas 50 y
    /// Wrestling 3, sin arma), 0 monedas encima y 65 en la bóveda, contaba 0 para comprar: las 65 eran la reserva para volver a
    /// vestirse, y lo del arma salía de lo que sobraba después de las pociones. El Herrero de Tiama vende la Daga a 20. A mano limpia
    /// apenas lastimaba a los Lobos Invernales de la isla: en 15 minutos ganó 497 de experiencia y no compró nada. Con esto, en
    /// `sinarma4`, compró la Daga y ganó 24.393.</para>
    /// </summary>
    public static bool ElArmaEsEsencial(bool tiraConArco, bool peleaConHechizos, bool tieneConQuePegar, int nivel, int armaMasBarata) =>
        !tiraConArco && !peleaConHechizos && !tieneConQuePegar && nivel > GameLimits.NewbieMaxLevel && armaMasBarata < int.MaxValue;

    /// <summary>¿Pelea con hechizos y no con el arma? El Mago, el Druida y el Nigromante.</summary>
    public static bool PeleaConHechizos(byte clase) =>
        clase is GameLimits.ClaseMago or GameLimits.ClaseDruida or GameLimits.ClaseNigromante;

    private bool ArmaEsEsencial(SentidosDelBot sentidos) =>
        ElArmaEsEsencial(TiraConArco(_clase), PeleaConHechizos(_clase),
                         LoMejorQueTiene(sentidos, EsArma) > 0 || LoMejorQueTiene(sentidos, o => o.IsKnuckles) > 0,
                         sentidos.Nivel, ElArmaMasBarata(sentidos));

    /// <summary>
    /// LO QUE LA COMIDA, LA BEBIDA, LAS POCIONES Y LOS ANTÍDOTOS LE DEJAN AL ARMA ESENCIAL (<see cref="ElArmaEsEsencial"/>): el precio
    /// de la más barata más lo que su compra no toca (<paramref name="colchon"/>: las monedas de apuro y la herramienta, como en
    /// <see cref="PlataParaLaRopa"/>), si con eso todavía le alcanza para lo mínimo de comer y tomar (<paramref name="reservaDeLaPanza"/>).
    /// Si no le alcanza para las dos cosas, primero come: sin comer ni tomar no recupera energía, y sin energía tampoco pega.
    ///
    /// <para>Medido en `sinarma3` (06/12): con sólo las pociones guardando el precio, Lira retiró las 65 y el Alquimista se llevó 41 en
    /// pociones y antídotos; con las 24 que quedaron, después de apartar el colchón no le alcanzaba para la Daga de 20.</para>
    /// </summary>
    public static int LoQueSeGuardaParaElArma(bool esencial, int armaMasBarata, int plata, int reservaDeLaPanza, int colchon) =>
        esencial && armaMasBarata < int.MaxValue && plata - armaMasBarata - colchon >= reservaDeLaPanza ? armaMasBarata + colchon : 0;

    private int LoQueSeGuardaParaElArma(SentidosDelBot sentidos) =>
        ArmaEsEsencial(sentidos)
            ? LoQueSeGuardaParaElArma(true, ElArmaMasBarata(sentidos), PlataDe(sentidos), ReservaPara(sentidos, comida: true, bebida: true),
                                      MonedasDeApuro + CuestaLaHerramienta(sentidos))
            : 0;

    /// <summary>
    /// LAS POCIONES ROJAS QUE VENDE PARA EL ARMA ESENCIAL (<see cref="ElArmaEsEsencial"/>): si con su plata no llega a
    /// <paramref name="haceFalta"/> (el arma más barata, el colchón y lo mínimo de comer y tomar), las justas para llegar, y nunca más
    /// de las que tiene. Sin plata y sin arma, sus pociones son lo único que puede vender: el Alquimista las compra. Lo que pagan
    /// <paramref name="n"/> rojas lo dice <paramref name="precioDe"/> (<see cref="Comercio.PrecioDeVenta"/>, que no redondea por
    /// unidad: seis pagan 40 y no 36); si no pagan nada (las de novato, las de alquimia), ninguna.
    ///
    /// <para>Medido en `sinarma4` y `sinarma5` (06/12): Osmar, con el personaje de Mirta (Ladrón de nivel 20, Wrestling 5, sin arma, 1
    /// moneda, nada en el banco y 66 Pociones Rojas), seguía trabado en Tiama con el arma esencial: no tenía con qué pagar la Daga de 20,
    /// y en la isla nadie compra las pieles ni las runas que llevaba.</para>
    /// </summary>
    public static int PocionesParaElArma(bool esencial, int plata, int haceFalta, Func<int, long> precioDe, int tiene)
    {
        if (!esencial || plata >= haceFalta || tiene <= 0 || precioDe(1) <= 0) return 0;
        int n = 1;
        while (n < tiene && plata + precioDe(n) < haceFalta) n++;
        return n;
    }

    /// <summary>
    /// LAS ROJAS QUE VENDE PARA LO ESENCIAL: para el arma (<see cref="PocionesParaElArma"/>) y, si no, sin plata para comer
    /// (<see cref="SinPlataParaComer"/>) o desnudo (<see cref="LaRopaEsEsencial"/>), las justas para la comida y la bebida mínimas y la
    /// ropa más barata. En la base del tester de la 1.1.21 (07/12) Oria, desnuda, sin energía y con 17 monedas, llevaba 22 rojas; Enzo y
    /// Duna, sin comida, 23 y 41.
    /// </summary>
    private int PocionesParaLoEsencial(SentidosDelBot sentidos, short obj)
    {
        if (PocionesParaElArma(sentidos, obj) is > 0 and var paraElArma) return paraElArma;
        if (!EsPocionDeVida(obj)) return 0;
        bool desnudo = LaRopaEsEsencial(sentidos.Nivel, TieneRopaPropia(sentidos));
        bool sinComer = SinPlataParaComer(PlataDe(sentidos), FaltaComida(sentidos), FaltaBebida(sentidos));
        if (!desnudo && !sinComer) return 0;
        int ropa = desnudo ? LaRopaMasBarata(sentidos) : 0;
        if (ropa == int.MaxValue) ropa = 0;
        return PocionesParaElArma(true, PlataDe(sentidos), ropa + MonedasDeApuro + ReservaPara(sentidos, comida: true, bebida: true),
                                  n => Comercio.PrecioDeVenta(_entorno.Datos.Obj(obj), n), sentidos.CuantoTiene(o => o == obj));
    }

    private int PocionesParaElArma(SentidosDelBot sentidos, short obj) =>
        EsPocionDeVida(obj) && ArmaEsEsencial(sentidos)
            ? PocionesParaElArma(true, PlataDe(sentidos),
                                 ElArmaMasBarata(sentidos) + MonedasDeApuro + CuestaLaHerramienta(sentidos)
                                 + ReservaPara(sentidos, comida: true, bebida: true),
                                 n => Comercio.PrecioDeVenta(_entorno.Datos.Obj(obj), n), sentidos.CuantoTiene(o => o == obj))
            : 0;

    /// <summary>Lo que cuesta el arma más barata que puede usar entre las que vende algún mercader del mundo (int.MaxValue si ninguna),
    /// como <see cref="LaRopaMasBarata"/>. Las de valor 0 no cuentan: son las del Vendedor Battle, que no se pagan con oro. Se vuelve a
    /// calcular al subir de nivel y cuando el servidor le rechaza una (<c>_noSeLoPone</c>).</summary>
    private int ElArmaMasBarata(SentidosDelBot sentidos)
    {
        if (_armaMasBarata is { } ya && ya.Nivel == sentidos.Nivel && ya.Rechazadas == _noSeLoPone.Count) return ya.Precio;
        int precio = int.MaxValue;
        foreach (var npc in _entorno.Datos.Npcs.Values)
            if (npc.StockItems is { Count: > 0 } stock)
                foreach (var s in stock)
                    if (ArmaQueLeSirve(sentidos, (short)s.ObjIndex, double.MaxValue) && _entorno.Datos.Obj((short)s.ObjIndex) is { Value: > 0 } o)
                        precio = Math.Min(precio, o.Value);
        _armaMasBarata = (sentidos.Nivel, _noSeLoPone.Count, precio);
        return precio;
    }

    private (int Nivel, int Rechazadas, int Precio)? _armaMasBarata;

    /// <summary>Con cuánto sale a buscar el arma del camino: lo que sobra para el equipo, y si el arma es esencial (<see cref="ElArmaEsEsencial"/>)
    /// y con eso no le alcanza para la más barata, lo que sobra después de comer y tomar, como la ropa (<see cref="PlataParaLaRopa"/>).
    /// Con esa plata sólo se compra la más barata: ver <see cref="ComprarElArmaDelCaminoAsync"/>.</summary>
    private int PlataParaElArma(SentidosDelBot sentidos)
    {
        int equipo = PlataParaElEquipo(sentidos);
        return ArmaEsEsencial(sentidos) && equipo < ElArmaMasBarata(sentidos) ? Math.Max(equipo, PlataParaLaRopa(sentidos)) : equipo;
    }

    /// <summary>COMPRARSE LA ROPA DEL CAMINO: de las de la vitrina que le sirven y puede pagar, la que más defiende, y si ninguna
    /// defiende, cualquiera. Ponérsela es cosa de <see cref="Equiparse"/>, que al desnudo le pone lo que haya.</summary>
    private async Task<bool> ComprarLaRopaDelCaminoAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        if (!sentidos.Comerciando) return false;
        double plata = PlataParaElEquipo(sentidos);
        int Abriga(short obj) => RopaQueLeSirve(sentidos, obj, plata) && _entorno.Datos.Obj(obj) is { } o ? Math.Max(1, ValorDeCombate(o)) : 0;
        // Y SI CON LO QUE SOBRA NO ALCANZA, LA MÁS BARATA CON LA PLATA DE LAS POCIONES: ver `PlataParaLaRopa`.
        double justa = PlataParaLaRopa(sentidos);
        int Barata(short obj) => RopaQueLeSirve(sentidos, obj, justa) && _entorno.Datos.Obj(obj) is { } o ? int.MaxValue - Math.Max(0, o.Value) : 0;
        var oferta = (plata > 0 ? sentidos.LoMejorDeLaVitrina(Abriga, plata) : null)
                     ?? (justa > 0 ? sentidos.LoMejorDeLaVitrina(Barata, justa) : null);
        if (oferta is not { } laQueCompra) return false;
        int teniaAntes = sentidos.CuantoTiene(obj => obj == laQueCompra.Obj);
        transporte.Mandar(Paquete(ClientPacketId.CommerceBuy, w => w.WriteByte(laQueCompra.Ranura).WriteInteger(1)));
        await Task.Delay(_rng.Next(600, 1_400), ct);
        return sentidos.CuantoTiene(obj => obj == laQueCompra.Obj) > teniaAntes;
    }

    /// <summary>¿Es ropa de cuerpo que no es de novato, se la puede poner, el servidor no se la rechazó y la puede pagar? La del
    /// camino: ver <see cref="LeFaltaLaRopaDelCamino"/>. Defienda o no: la que defiende cero también lo viste.</summary>
    private bool RopaQueLeSirve(SentidosDelBot sentidos, short obj, double plata) =>
        _entorno.Datos.Obj(obj) is { IsArmor: true, IsNewbie: false } o && LoPuedeUsar(o, sentidos.Nivel)
        && !_noSeLoPone.Contains(obj) && LoPuedePagar(o.Value, plata);

    /// <summary>COMPRARSE EL ARMA DEL CAMINO: de las de la vitrina que le sirven y puede pagar con lo que sobra para el equipo, la que más
    /// pega; y si el arma es esencial (<see cref="ElArmaEsEsencial"/>) y con eso no alcanza para ninguna, la más barata con la plata de
    /// las pociones, como la ropa (<see cref="ComprarLaRopaDelCaminoAsync"/>). Ponérsela es cosa de <see cref="Equiparse"/>.</summary>
    private async Task<bool> ComprarElArmaDelCaminoAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        if (!sentidos.Comerciando) return false;
        double plata = PlataParaElEquipo(sentidos);
        double justa = ArmaEsEsencial(sentidos) ? PlataParaLaRopa(sentidos) : 0;
        int Pega(short obj) => ArmaQueLeSirve(sentidos, obj, plata) && _entorno.Datos.Obj(obj) is { } o ? Math.Max(1, ValorDeCombate(o)) : 0;
        int Barata(short obj) => ArmaQueLeSirve(sentidos, obj, justa) && _entorno.Datos.Obj(obj) is { Value: > 0 } o ? int.MaxValue - o.Value : 0;
        if (((plata > 0 ? sentidos.LoMejorDeLaVitrina(Pega, plata) : null)
             ?? (justa > 0 ? sentidos.LoMejorDeLaVitrina(Barata, justa) : null)) is not { } oferta) return false;
        int teniaAntes = sentidos.CuantoTiene(obj => obj == oferta.Obj);
        transporte.Mandar(Paquete(ClientPacketId.CommerceBuy, w => w.WriteByte(oferta.Ranura).WriteInteger(1)));
        await Task.Delay(_rng.Next(600, 1_400), ct);
        return sentidos.CuantoTiene(obj => obj == oferta.Obj) > teniaAntes;
    }

    /// <summary>¿Eso de la vitrina lo mejora en algo? Es lo que decide si vale la pena el viaje al mercader.</summary>
    private bool MejoraLoQueTiene(SentidosDelBot sentidos, short obj)
    {
        if (_entorno.Datos.Obj(obj) is not { } o || !LoPuedeUsar(o, sentidos.Nivel)) return false;
        if (o.IsKnuckles && !TiraConArco(_clase) && LoMejorQueTiene(sentidos, EsArma) == 0)
            return ElSaltoValeElViaje(ValorDeCombate(o), LoMejorQueTiene(sentidos, n => n.IsKnuckles));
        // EL QUE TIRA CON ARCO MEJORA EL ARCO, NO EL ARMA DE MANO (`SuEquipo`). El tester (27/11): Gonzo, el Cazador, se compraba
        // espadas, y en la bóveda tenía Spathas, Cimitarras y Mandobles; del arco sólo compraba uno si no tenía ninguno.
        foreach (var esDeEso in SuEquipo)
            if (esDeEso(o) && ValorDeCombate(o) > LoMejorQueTiene(sentidos, esDeEso)
                && ElSaltoValeElViaje(ValorDeCombate(o), LoMejorQueTiene(sentidos, esDeEso))) return true;
        return false;
    }

    /// <summary>
    /// COMPRARSE ALGO MEJOR. El que junta plata jugando no la deja quieta: se compra el arma o la armadura que lo
    /// hace más fuerte, y por eso a la hora de juego no está igual que cuando empezó.
    ///
    /// <para>Va DESPUÉS de lo esencial y con lo que sobra —la comida, la bebida y las pociones se reservan aparte—,
    /// y se lleva UNA pieza por visita. Ponérsela es cosa de <see cref="Equiparse"/>, en la vuelta siguiente.</para>
    /// </summary>
    private async Task<bool> MejorarElEquipoAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        if (_acompana is not null) return false;
        double plata = PlataParaGustos(sentidos);
        if (plata <= 0 || !sentidos.Comerciando) return false;
        foreach (var esDeEso in SuEquipo)
        {
            Charlar(transporte, sentidos);
            if (_acompana is not null) return false;
            int tengo = LoMejorQueTiene(sentidos, esDeEso);
            int Vale(short obj) =>
                (PiezaDeLaMeta is null || PiezaDeLaMeta == obj) && _entorno.Datos.Obj(obj) is { } o
                    && esDeEso(o) && LoPuedeUsar(o, sentidos.Nivel) && ValorDeCombate(o) > tengo
                    ? ValorDeCombate(o) : 0;
            if (sentidos.LoMejorDeLaVitrina(Vale, plata) is not { } oferta) continue;
            int teniaAntes = sentidos.CuantoTiene(obj => obj == oferta.Obj);
            transporte.Mandar(Paquete(ClientPacketId.CommerceBuy, w => w.WriteByte(oferta.Ranura).WriteInteger(1)));
            await Task.Delay(_rng.Next(600, 1_400), ct);
            if (sentidos.CuantoTiene(obj => obj == oferta.Obj) > teniaAntes) return true;
        }
        return false;
    }

    /// <summary>
    /// ¿GASTA PRIMERO EN EL PERGAMINO Y DESPUÉS EN EL EQUIPO? El que castea, sí. Para él el hechizo ES el arma, y las
    /// dos compras salen de la MISMA bolsa (<see cref="PlataParaElEquipo"/>), así que el que va primero es el que se la
    /// gasta.
    ///
    /// <para>El VIAJE al vendedor de pergaminos ya estaba priorizado, pero al llegar al mercader la compra del
    /// pergamino corría última: el caster llegaba con plata, la dejaba en un arma que casi no usa y se volvía sin
    /// hechizo. Medido con una sonda sobre la compuerta del viaje: un Clérigo con 3.550 monedas decidió viajar por el
    /// pergamino ONCE veces en media hora y terminó con el hechizo con el que nació; y en una corrida de cincuenta
    /// minutos un Mago llegó a nivel 16 con Magia 42 y 7.115 monedas sin aprender ninguno, cuando le entraban cuatro.</para>
    ///
    /// <para>Al que no castea no le cambia nada: no compra pergaminos.</para>
    /// </summary>
    public static bool ElHechizoAntesQueElArma(bool castea) => castea;

    /// <summary>
    /// COMPRARSE UN HECHIZO: de los pergaminos de la vitrina que le sirven y puede pagar, el del hechizo que más pega.
    /// </summary>
    private async Task<bool> ComprarPergaminoAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        if (_acompana is not null || PiezaDeLaMeta is not null) return false;
        double plata = PlataParaGustos(sentidos);
        if (plata <= 0 || !sentidos.UsaMana || !sentidos.Comerciando) return false;
        int Pega(short obj) => LeFaltaElPergamino(sentidos, obj) && QueEnsena(obj) is { } h ? ValorDelPergamino(h) : 0;
        if (sentidos.LoMejorDeLaVitrina(Pega, plata) is not { } oferta) return false;
        int teniaAntes = sentidos.CuantoTiene(obj => obj == oferta.Obj);
        transporte.Mandar(Paquete(ClientPacketId.CommerceBuy, w => w.WriteByte(oferta.Ranura).WriteInteger(1)));
        await Task.Delay(_rng.Next(600, 1_400), ct);
        return sentidos.CuantoTiene(obj => obj == oferta.Obj) > teniaAntes;
    }

    /// <summary>
    /// Lo que puede gastar en lo que no es de supervivencia: lo que sobra después de asegurarse la comida, la bebida,
    /// LAS POCIONES PROPIAS, LA HERRAMIENTA DEL OFICIO y un colchón.
    ///
    /// <para>La herramienta se reserva aparte porque es lo único que le da un ingreso propio, y se compra en la
    /// tienda que la venda: sin esta reserva, un Minero con lo justo se gastaba las monedas en un arma en el
    /// herrero y se quedaba sin piquete, que cuesta doscientas y tarda una hora de caza en juntarse.</para>
    ///
    /// <para>Y LAS POCIONES PROPIAS, que en el 16 son las únicas que le quedan: al prepararse para dejar de ser novato
    /// (<see cref="PorDejarDeSerNovato"/>) la ropa y el arma salían de TODA la plata, y el viaje por las pociones no llegaba.
    /// Medido en `early2`: siete de los ocho bots que llegaron al 16 lo hicieron con cero pociones propias; Ciro, en el 13, pagó
    /// 19 mil de sus 20 mil monedas por una armadura.</para>
    /// </summary>
    private int PlataParaElEquipo(SentidosDelBot sentidos) =>
        PlataQueSobra(PlataDe(sentidos),
                      ReservaPara(sentidos, comida: true, bebida: true) + ReservaParaLasPociones(sentidos.Suma(PocionPropia), CuestaLaPocion),
                      CuestaLaHerramienta(sentidos), MonedasDeApuro);

    /// <summary>
    /// Lo que puede gastar en la ROPA DEL CAMINO cuando con <see cref="PlataParaElEquipo"/> no le alcanza: lo mismo pero sin apartar lo
    /// de las pociones, y sólo para la más barata que le sirve (<see cref="ComprarLaRopaDelCaminoAsync"/>). Una ropa de 50 no le saca
    /// las pociones del 16, y desnudo no pelea: las pociones no le sirven. Medido en `tardeN15`, `N20` y `N25`: Dalia llegó viva a
    /// Rinkel con 222 monedas y las gastó en pociones (quedó con 2), con las Vestimentas de Hombre a 50 en el sastre.
    /// </summary>
    /// <summary>Lo que no se toca al comprar pociones: la comida y la bebida, y la ropa más barata si le falta (ver
    /// <see cref="ConLaRopaGuardada"/>).</summary>
    private int ReservaDeLasPociones(SentidosDelBot sentidos) =>
        ConLaRopaGuardada(ReservaPara(sentidos, comida: true, bebida: true),
                          LeFaltaLaRopaDelCamino(sentidos.Nivel, TieneRopaPropia(sentidos)), LaRopaMasBarata(sentidos))
        + LoQueSeGuardaParaElArma(sentidos);

    /// <summary>
    /// LAS POCIONES GUARDAN LO DE LA ROPA MÁS BARATA cuando le falta la ropa del camino. Comprar la ropa antes que las pociones
    /// (<see cref="PlataParaLaRopa"/>) sólo ordena las compras en un mismo mostrador; entre mostradores gana el más cercano, y si el
    /// sastre de ahí no le vende nada que pueda usar, el Alquimista se llevaba todo. Medido al rearmar el late (04/10, x200,
    /// `rearmarB_t2`): Milo, Paladín de raza baja, llegó al 16 a Illiandor desnuda con 1802 monedas; el sastre de Illiandor no le vende
    /// nada que se pueda poner (lo más barato, las Vestimentas de Baja a 25, está en Rinkel y en la Avanzada), gastó 1700 en 85
    /// pociones y 99 en pollos, y se quedó con 3: desnuda no recupera energía, no caza y no junta para la ropa. Sin ninguna ropa a la
    /// venta (<paramref name="ropaMasBarata"/> en int.MaxValue), no se guarda nada.
    /// </summary>
    public static int ConLaRopaGuardada(int reservaDeLaPanza, bool leFaltaLaRopa, int ropaMasBarata) =>
        reservaDeLaPanza + (leFaltaLaRopa && ropaMasBarata < int.MaxValue ? ropaMasBarata : 0);

    /// <summary>Lo que le queda para la ropa después de la comida, la bebida y la herramienta del oficio. DESNUDO, SIN LA HERRAMIENTA: sin
    /// ropa la energía no vuelve y no puede trabajar ni cazar. En la base del tester de la 1.1.21 (07/12) Oria, Druida desnuda con 167
    /// monedas, guardaba los 200 de la herramienta y no le quedaba nada para las Vestimentas de Baja de 25.</summary>
    private int PlataParaLaRopa(SentidosDelBot sentidos) =>
        PlataQueSobra(PlataDe(sentidos), ReservaPara(sentidos, comida: true, bebida: true),
                      LaRopaEsEsencial(sentidos.Nivel, TieneRopaPropia(sentidos)) ? 0 : CuestaLaHerramienta(sentidos), MonedasDeApuro);

    /// <summary>
    /// Lo que cuesta la ropa más barata que se puede poner entre las que vende algún mercader del mundo (int.MaxValue si ninguna). Sin
    /// esto el desnudo sin plata salía de compras igual: medido en la ronda 30 (04/10), Juana, de nivel 16 y con 7 monedas en Rinkel,
    /// fue 17 a 20 veces por corrida a la runa o al rescate por una ropa que no podía pagar.
    /// </summary>
    private int LaRopaMasBarata(SentidosDelBot sentidos)
    {
        if (_ropaMasBarata is { } ya && ya.Nivel == sentidos.Nivel) return ya.Precio;
        int precio = int.MaxValue;
        foreach (var npc in _entorno.Datos.Npcs.Values)
            if (npc.StockItems is { Count: > 0 } stock)
                foreach (var s in stock)
                    if (RopaQueLeSirve(sentidos, (short)s.ObjIndex, double.MaxValue) && _entorno.Datos.Obj((short)s.ObjIndex) is { } o)
                        precio = Math.Min(precio, o.Value);
        _ropaMasBarata = (sentidos.Nivel, precio);
        return precio;
    }

    private (int Nivel, int Precio)? _ropaMasBarata;

    /// <summary>
    /// ¿VALE EL VIAJE SÓLO PARA VENDER? Si lo que sacaría es al menos la vigésima parte del oro que lleva: el que no tiene nada vende
    /// cualquier cosa, y el rico no camina cinco minutos por unas monedas; lo vende cuando pasa por el pueblo a otra cosa. Medido
    /// en la ronda 39 (05/10): Quim, Leñador de nivel 22 con 195 mil monedas, caminaba de cuatro a seis minutos para vender leña
    /// por 1.450 y 1.223, y dos veces por corrida iba al Vendedor General sin comprar nada; Aldo, con unas cien mil, cinco minutos
    /// por cada tanda de leña.
    /// </summary>
    /// <summary>
    /// ¿EL PESCADOR VA A VENDER EL PESCADO, aunque sea rico? Con <see cref="PescadoParaVender"/> o más de lo que guarda para comer: es su
    /// oficio (el tester, 25/11: "venderle comida al vendedor de comida"). Medido en la ronda 177 (27/11): Dalia, con 477.000 monedas,
    /// pasó de 693 a 1.352 pargos sin vender uno, porque para el rico el viaje sólo para vender no vale (<see cref="ValeElViajeParaVender"/>).
    /// </summary>
    private bool PescadorVaAVender(SentidosDelBot s) => _clase == ClasePescador
        && s.Suma(obj => EsPescado(obj) && EsBotin(s, obj) ? 1 : 0) - ComidaQueSeLleva(s.Nivel) / Math.Max(1, PuntosDeComida(Pargo)) >= PescadoParaVender;

    public const int PescadoParaVender = 500;

    private static bool EsPescado(short obj) => obj is Pargo or 544 or 545 or 546;

    /// <summary>
    /// ¿LA MOCHILA ESTÁ LLENA? Entonces el viaje para vender vale aunque sea rico: en el pueblo vende el botín y guarda en la bóveda lo
    /// que no usa. El tester (27/11): "hay otros que salen con todo el inventario lleno, no guardan nada". En su base, Ciro, Guerrero de
    /// nivel 22 con 1,58 millones encima, tenía las 25 ranuras ocupadas (45 Cimitarras, 6343 pieles de lobo); para el rico el viaje sólo
    /// para vender no valía (<see cref="ValeElViajeParaVender"/>) y con la mochila llena no compraba nada, así que no pasaba por el pueblo.
    /// </summary>
    public static bool ConLaMochilaLlena(int ranurasOcupadas) => ranurasOcupadas >= GameLimits.MaxInventorySlots;

    /// <summary>¿Está sin ropa propia (pasado el novato) y sin plata para vestirse? Ver la elección del coto en <see cref="BuscarDondeCazarAsync"/>.</summary>
    private bool DesnudoSinOro(SentidosDelBot s) =>
        LaRopaEsEsencial(s.Nivel, TieneRopaPropia(s)) && PlataDe(s) < MandadoParaVestirse.OroParaVestirse;

    public static bool ValeElViajeParaVender(long loQueSacaria, int oro) => loQueSacaria > 0 && loQueSacaria * VecesElOroParaVender >= oro;

    private const int VecesElOroParaVender = 20;

    /// <summary>Lo que cuesta llevar las pociones propias hasta las que quiere (<see cref="PocionesQueQuiere"/>) a
    /// <paramref name="precio"/> cada una.</summary>
    public static int ReservaParaLasPociones(int propias, int precio) => ReservaParaLoQueFalta(precio, propias, PocionesQueQuiere);

    /// <summary>Lo que queda para gustos después de lo que no se puede dejar de comprar.</summary>
    public static int PlataQueSobra(int oro, int reservaDeLaPanza, int cuestaLaHerramienta, int colchon) =>
        Math.Max(0, oro - reservaDeLaPanza - cuestaLaHerramienta - colchon);

    /// <summary>Lo que cuesta la herramienta de su oficio si todavía le falta; cero si ya la tiene o no tiene oficio.</summary>
    private int CuestaLaHerramienta(SentidosDelBot sentidos) =>
        HerramientaQueLeFalta(sentidos) is var falta && falta > 0 ? _entorno.Datos.Obj(falta)?.Value ?? 0 : 0;

    /// <summary>
    /// ¿LO ÚNICO QUE LE FALTA SON GUSTOS? O sea: nada de comer, nada de tomar, nada con qué curarse y la herramienta
    /// en la mochila. Cuando es así, el viaje al mercader se hace por el equipo o por un pergamino, y entonces sirve
    /// SÓLO quien venda eso: si no, gana siempre el mercader más cercano —el de comida— y al herrero no se llega nunca.
    /// </summary>
    public static bool SoloLeFaltanGustos(bool faltaComida, bool faltaBebida, bool faltanPociones, bool faltaHerramienta,
                                          bool faltaRopa = false) =>
        !faltaComida && !faltaBebida && !faltanPociones && !faltaHerramienta && !faltaRopa;

    /// <summary>
    /// ¿ES UNA PUERTA QUE EL BOT PUEDE ABRIR? Cerrada, sin llave, y con una versión abierta a la que cambiar.
    ///
    /// <para>Las tres condiciones salen del handler del servidor (<c>AccionParaPuerta</c>, portado de VB6): una
    /// puerta CON llave sólo se abre con el ítem <c>otLlaves</c> de su misma clave —que este slice no modela— y sin
    /// <c>IndexAbierta</c> no hay a qué objeto cambiarla. <c>Closed</c> vale 1 cuando está cerrada (sale de la clave
    /// <c>abierta</c> del .dat, invertida).</para>
    ///
    /// <para>En el mundo hay 494 puertas y 381 no tienen llave. El bot no abría ninguna, así que TODO lo que vive
    /// adentro de un edificio le era inalcanzable: medido, los ocho vendedores de pergaminos del mapa 20 y varios
    /// de los que venden las herramientas de oficio.</para>
    /// </summary>
    public static bool PuertaQueSeAbre(ObjInfo? o) => o is { IsDoor: true, Closed: 1, Llave: 0, IndexAbierta: > 0 };

    /// <summary>
    /// ¿ESTÁ LO BASTANTE CERCA PARA ABRIRLA? La distancia EUCLÍDEA del original: <c>If Not (Distance(...) > 2)</c>
    /// (Matematicas.bas:55), o sea <c>dx² + dy² &lt;= 4</c>. No es el Chebyshev de los gates de NPC: con la euclídea
    /// la diagonal de dos —distancia 2,83— NO alcanza, y el servidor contesta "Estás muy lejos".
    /// </summary>
    public static bool AlAlcanceDeLaPuerta(int dx, int dy) => dx * dx + dy * dy <= 4;

    /// <summary>
    /// ¿YA ESTÁ ABIERTA? El servidor cambia el objeto del piso por su versión abierta, así que la baldosa deja de
    /// tener el que el mapa trae puesto.
    ///
    /// <para>Hace falta porque el doble clic es un INTERRUPTOR: <c>AccionParaPuerta</c> abre la cerrada y cierra
    /// la abierta, y las candidatas salen de <c>MapObjects</c>, que es el mapa antes de que nadie tocara nada —
    /// una puerta ya abierta sigue figurando cerrada ahí. Medido en campo en el mapa 184: uno abrió la de (24,45)
    /// y el que venía atrás por lo mismo la cerró.</para>
    ///
    /// <para>El cero es "no sé": el suelo sólo le llega cuando entra en el área, y no saberlo no es motivo para
    /// no probar — la verificación de después dice si pasó algo.</para>
    /// </summary>
    public static bool YaEstaAbierta(short enElPiso, short laQueTraeElMapa) =>
        enElPiso != 0 && enElPiso != laQueTraeElMapa;

    /// <summary>
    /// LAS PUERTAS QUE EL MAPA TIENE, de la más cercana a la más lejana. NO las que están a la vista.
    ///
    /// <para><b>Por qué no alcanza con mirar.</b> El servidor sólo manda los objetos del suelo que caen en el
    /// área vecina (<see cref="World.InView"/>: bloques de nueve baldosas, ±1), y la puerta del edificio del
    /// mercader casi nunca cae ahí. Mientras las candidatas salían de <c>TodoLoDelPiso</c>, abrir la correcta era
    /// una lotería que dependía de hacia qué mostrador lo hubiera llevado la rama de acercarse: medido sobre el
    /// mapa 20, parado junto a la ficha 63 la puerta que sirve —la de (50,86)— le queda a 18 pasos y FUERA de la
    /// vista, y parado junto a la 47 le queda a 5 y la abre. En campo salió 2 de 4: dos veces
    /// "destraba=NINGUNA" en un mapa donde sí había con qué.</para>
    ///
    /// <para>Una puerta es DATA, igual que la posición del mercader: está en <c>MapObjects</c>, y el navegante ya
    /// razona sobre ese mapa estático para saber cuál destraba (<see cref="Navegante.AbrirlaDaCamino"/>). O sea que
    /// el bot puede IR A BUSCARLA en vez de esperar a verla, que es lo que hace cualquiera que sabe dónde queda el
    /// negocio.</para>
    ///
    /// <para>Y sin tope de distancia: <see cref="RadioDeCompras"/> sobre lo que estaba a la vista casi no
    /// filtraba —el área vecina ya está cerca—, y sobre las puertas del mapa filtraría justo las que sirven: las
    /// dos del mapa 20 están a 54 y 56 pasos de la baldosa por la que se entra. Cruzar el pueblo hasta la puerta
    /// correcta es barato al lado de los mapas que ya cruzó para llegar.</para>
    /// </summary>
    public static IReadOnlyList<((byte X, byte Y) Donde, short Obj, int Pasos)> PuertasQueElMapaTiene(
        IReadOnlyList<MapObjectPlacement>? objetos, (byte X, byte Y) desde, Func<int, bool> esPuerta)
    {
        if (objetos is null) return Array.Empty<((byte X, byte Y), short, int)>();
        var todas = new List<((byte X, byte Y) Donde, short Obj, int Pasos)>();
        foreach (var o in objetos)
            if (esPuerta(o.ObjIndex))
                todas.Add((((byte)o.X, (byte)o.Y), (short)o.ObjIndex,
                           Math.Abs(o.X - desde.X) + Math.Abs(o.Y - desde.Y)));
        // De la más cercana a la más lejana: `LaPuertaQueConviene` se queda con la primera que destraba, y
        // preguntar por la de al lado antes que por la del otro extremo del mapa ahorra la búsqueda en anchura.
        todas.Sort((a, b) => a.Pasos.CompareTo(b.Pasos));
        return todas;
    }

    /// <summary>
    /// IR, Y SI YA EN ESE MAPA NO HAY CAMINO, ABRIR LA PUERTA QUE LO DESTRABA (<see cref="AbrirUnaPuertaAsync"/>) y volver a probar. Lo que
    /// <paramref name="sirve"/> es a quién se va. El que sólo buscaba la puerta cuando no encontraba a nadie no la probaba nunca si el
    /// lugar aparecía igual: medido en `early176` (08/10), Hilda en la entrada de Rinkel (74,54), "sin camino" al SastreRinkel (77,14),
    /// detrás de la puerta (76,24), y a descansar 719 s. En las corridas guardadas hasta el 09/10, 360 viajes terminaron "sin camino" al
    /// Sastre y 474 al Sacerdote (52,47), los dos con una puerta que los destraba.
    /// </summary>
    private async Task<bool> IrAbriendoAsync(TransporteDeBot transporte, SentidosDelBot sentidos, int mapa, byte x, byte y,
                                             Task cerrada, CancellationToken ct, int tolerancia, Func<int, bool> sirve,
                                             Func<bool>? cortaAntesDePaso = null, bool porCualquierCamino = false)
    {
        if (await IrHastaAsync(transporte, sentidos, mapa, x, y, cerrada, ct, tolerancia, cortaAntesDePaso: cortaAntesDePaso,
                               porCualquierCamino: porCualquierCamino)) return true;
        return sentidos.Mapa == mapa && await AbrirUnaPuertaAsync(transporte, sentidos, sirve, cerrada, ct, cortaAntesDePaso)
               && await IrHastaAsync(transporte, sentidos, mapa, x, y, cerrada, ct, tolerancia, cortaAntesDePaso: cortaAntesDePaso,
                                     porCualquierCamino: porCualquierCamino);
    }

    /// <summary>
    /// ABRIR LA PUERTA QUE DA CAMINO a un mercader de este mapa. Devuelve si la abrió.
    ///
    /// <para>Se acerca por el navegante —una puerta suele estar en una pared, y el paso codicioso se traba— y manda
    /// el mismo doble clic que el cliente. Que se haya abierto se verifica mirando el piso: el servidor cambia el
    /// objeto por su versión abierta, así que si la baldosa sigue con el mismo objeto no pasó nada.</para>
    /// </summary>
    private Task<bool> AbrirUnaPuertaAsync(TransporteDeBot transporte, SentidosDelBot sentidos,
                                           Func<int, bool> sirve, Task cerrada, CancellationToken ct,
                                           Func<bool>? cortaAntesDePaso = null) =>
        AbrirLaPuertaQueAsync(transporte, sentidos,
            donde => _entorno.Mapas.AbrirlaDaCamino(sentidos.Mapa, sentidos.Posicion, donde, sirve), cerrada, ct, cortaAntesDePaso);

    /// <summary>Abre la puerta más cercana de este mapa para la que <paramref name="daCamino"/> (dónde está) dice que sí. Devuelve si
    /// la abrió (o ya estaba abierta).</summary>
    private async Task<bool> AbrirLaPuertaQueAsync(TransporteDeBot transporte, SentidosDelBot sentidos,
                                                   Func<(byte X, byte Y), bool> daCamino, Task cerrada, CancellationToken ct,
                                                   Func<bool>? cortaAntesDePaso = null)
    {
        if (cortaAntesDePaso?.Invoke() == true) return false;
        var candidatas = PuertasQueElMapaTiene(_entorno.Datos.MapObjects.GetValueOrDefault(sentidos.Mapa),
                                               sentidos.Posicion,
                                               obj => PuertaQueSeAbre(_entorno.Datos.Obj(obj)));
        if (LaPuertaQueConviene(candidatas, daCamino) is not { } puerta) return false;

        var (x, y) = sentidos.Posicion;
        if (!AlAlcanceDeLaPuerta(x - puerta.Donde.X, y - puerta.Donde.Y)
            && !await IrHastaAsync(transporte, sentidos, sentidos.Mapa, puerta.Donde.X, puerta.Donde.Y, cerrada, ct, 1,
                                   cortaAntesDePaso: cortaAntesDePaso))
            return false;
        if (cortaAntesDePaso is not null)
        {
            Charlar(transporte, sentidos);
            if (cortaAntesDePaso()) return false;
        }

        // Y SI OTRO YA LA ABRIÓ, no se toca: ver `YaEstaAbierta`. Devuelve que sí porque para el que llama lo que
        // importa es que el camino quedó abierto, y con eso vuelve a buscar al mercader.
        if (YaEstaAbierta(sentidos.EnElPiso(puerta.Donde), puerta.Obj)) return true;

        transporte.Mandar(Paquete(ClientPacketId.DoubleClick, w => w.WriteByte(puerta.Donde.X).WriteByte(puerta.Donde.Y)));
        await Task.Delay(_rng.Next(400, 900), ct);
        return sentidos.EnElPiso(puerta.Donde) != puerta.Obj;
    }

    /// <summary>
    /// ¿VALE VIAJAR AL PUEBLO IGUAL? Cuando no hay ningún mercader al que se LLEGUE caminando pero sí existe el
    /// MAPA que lo tiene, y ese mapa no es en el que ya está.
    ///
    /// <para>Los mercaderes de ciudad viven adentro de edificios, así que desde afuera "no se llega a ninguno" es
    /// lo normal, no la excepción: medido con el navegante, los ocho vendedores de pergaminos del mapa 20 dan
    /// "sin camino" desde la puerta del mapa. El bot se quedaba en el bosque buscando una puerta que ahí no existe
    /// —`puertas1`, once veces "NINGUNA a la vista"— porque nunca viajaba. Una vez adentro del pueblo la puerta sí
    /// está a la vista y <see cref="AbrirUnaPuertaAsync"/> la abre.</para>
    ///
    /// <para>La segunda condición evita el viaje a ninguna parte: si el mapa que tiene al mercader es el propio, ya
    /// está ahí y lo que falta es la puerta, no el viaje.</para>
    /// </summary>
    public static bool ValeViajarAlPueblo(bool hayDondeLlegar, bool estaEnOtroMapa) => !hayDondeLlegar && estaEnOtroMapa;

    /// <summary>
    /// EL PUEBLO CON MERCADER: el más cercano de los que <paramref name="tieneMercader"/>, y si a cinco mapas no hay ninguno, el
    /// más cercano hasta <see cref="SaltosHastaElPuebloLejano"/> al que se llega sólo por mapas que <paramref name="cruzaSinPeligro"/>
    /// (donde no nace nada que lo mate). Uno de nivel alto cruza medio mundo para ir a comprar, pero no por donde lo matan: el viaje
    /// largo no tiene la ruta de repuesto del corto (<see cref="IrHastaAsync"/>).
    ///
    /// <para>Medido en `oficios14`: la Sastre de nivel 18 cazaba en los Campos Abiertos del 25 con 89 mil monedas, sin comida,
    /// bebida ni pociones propias y sin el Costurero, y cada intento de compra terminaba en "ningún pueblo" (`tienda1`). Pasado
    /// el nivel 15 la cuna no deja entrar, y era el atajo: desde el 22, el 24 y el 25 el primer mapa que atiende con comida queda
    /// a 10 a 12 saltos, y Rinkel (el Costurero) a 8 a 10. La runa no lo arregla: al dejar de ser novato el hogar pasa a Nix,
    /// donde los mercaderes no le venden a un ciudadano.</para>
    ///
    /// <para>Y medido en `tienda2`, con el viaje largo por cualquier camino: tres bots de nivel 16 a 19 muertos en el Desierto de
    /// Rinkel (el 15 y el 16, Arañas gigantes que pegan hasta 115), que queda de camino a Rinkel; desde el mismo arranque y con el
    /// código anterior, `tienda1` no tuvo ninguna.</para>
    ///
    /// <para>El pueblo es uno que <paramref name="mapaAtiende"/> y la entrada, una desde la que se llega a quien
    /// <paramref name="sirve"/> (<see cref="Navegante.PuebloMasCercano"/>): con sólo el mapa, desde el 97 Rinkel quedaba entrando
    /// por la franja de afuera de la muralla oeste.</para>
    /// </summary>
    public static (int Mapa, byte X, byte Y, int Saltos)? PuebloConMercader(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                                                           Func<int, bool> mapaAtiende, Func<int, bool> sirve,
                                                                           Func<int, bool>? pisable, Func<int, bool> cruzaSinPeligro) =>
        mapas.PuebloMasCercano(mapa, desde, mapaAtiende, sirve, pisable)
        ?? mapas.PuebloMasCercano(mapa, desde, mapaAtiende, sirve, cruzaSinPeligro, SaltosHastaElPuebloLejano);

    /// <summary>
    /// ¿HAY DÓNDE COMPRAR EL ARMA DEL CAMINO? Un herrero que le venda una que pueda usar y pagar, al que se llegue caminando, o un
    /// pueblo que atienda con uno —alcanza con el MAPA: los herreros están adentro de edificios—, buscado como la compra de todo
    /// lo demás (<see cref="PuebloConMercader"/>): a cinco mapas, y si ahí no hay, hasta <see cref="SaltosHastaElPuebloLejano"/>
    /// por mapas donde no nace nada que lo mate.
    ///
    /// <para>Medido en `oficios23`: Ciro llegó a nivel 20 con 52 mil monedas y el martillo de novato, cazando en el 29 (al lado de
    /// Nix), y no salió nunca a comprar. Las ciudades viejas no le venden a un ciudadano, y desde el 29 el herrero más cercano que
    /// sí —Rinkel— queda a cuatro mapas PASANDO POR EL DUNGEON NEWBIE, donde pasado el nivel 15 no se entra; caminando por fuera,
    /// a ONCE, y el camino cruza el Desierto de Rinkel. El arma se buscaba sólo a cinco mapas, así que no salía nunca. Ahora va
    /// cuando puede cruzar el desierto: con 260 de vida las Arañas Gigantes lo matan y espera; con 400, va.</para>
    /// </summary>
    public static bool HayArmaAlAlcance(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                        Func<int, bool> vendeElArma, Func<int, bool> mapaAtiende,
                                        Func<int, bool> pisable, Func<int, bool> cruzaSinPeligro) =>
        mapas.DondeHay(mapa, desde, vendeElArma, mapaAtiende, pisable) is not null
        || PuebloConMercader(mapas, mapa, desde, mapaAtiende, vendeElArma, pisable, cruzaSinPeligro) is not null;

    /// <summary>Un número de mapa que no existe: con <see cref="PasaSinPeligro"/>, ningún mapa es "el destino" y todos tienen
    /// que cruzarse sin peligro.</summary>
    private const int NingunMapa = -1;

    /// <summary>Hasta cuántos mapas se va a buscar un pueblo con mercader cuando a cinco no hay ninguno.</summary>
    public const int SaltosHastaElPuebloLejano = 12;

    /// <summary>
    /// ¿HAY ALGO QUE COMPRAR? Es lo que habilita volver a casa con la runa cuando no hay ninguna tienda al alcance.
    ///
    /// <para>El EQUIPO y los PERGAMINOS cuentan, y antes no: con eso un bot que ya tenía lo esencial cubierto y salía
    /// a cazar lejos se quedaba en el bosque para siempre —no encontraba mercader, no volvía— y la plata se le
    /// acumulaba sin gastar. Medido en `puertas3`: tres bots en m202 y m807 con "mapa con mercader=NINGUNO" una y
    /// otra vez; y en `seguir7`, Fabia con 19.839 monedas sin comprar un solo pergamino.</para>
    ///
    /// <para>Lo que sigue sin contar es VENDER: nadie usa una runa para volver a casa a descargar el botín.</para>
    /// </summary>
    public static bool HayAlgoQueComprar(bool herramienta, bool comida, bool bebida, bool pociones,
                                         bool equipo, bool hechizo, bool antidoto) =>
        herramienta || comida || bebida || pociones || equipo || hechizo || antidoto;

    /// <summary>
    /// ¿ALCANZA CON QUE EL MERCADER LE COMPRE para que el viaje termine en él? No mientras le falte comida o
    /// bebida y tenga con qué pagarlas: ahí el viaje es a quien se las VENDA.
    ///
    /// <para>Botín para vender hay casi siempre, así que esa última condición de <c>Sirve</c> acepta al mercader
    /// más cercano SEA CUAL SEA lo que venda — y como ahí se compra lo que ese tenga y la necesidad sigue abierta,
    /// el viaje siguiente termina en el mismo mostrador. Medido con los bots pasando el nivel 15, cuando el kit de
    /// novato deja de contarles: cuatro visitas seguidas con <c>comida=0 bebida=420</c> y veinte mil monedas
    /// encima, mientras el vendedor de comida estaba a los mismos saltos que el tabernero al que sí llegó. Es el
    /// mismo defecto que este archivo ya documenta para el antídoto, del otro lado de la misma función.</para>
    ///
    /// <para><b>Y el guardia del espiral:</b> sin plata para pagarlo, vender SIGUE alcanzando. Si no, el que se
    /// quedó sin nada viajaría a un mostrador que no le compra el botín, volvería con las manos vacías y no
    /// podría comprar nunca — el mismo lazo cerrado que el archivo documenta para la herramienta.</para>
    /// </summary>
    public static bool VenderAlcanzaParaElegirlo(bool faltaComidaOBebida, double oro, int cuestaLoQueFalta) =>
        !faltaComidaOBebida || oro < cuestaLoQueFalta;

    /// <summary>
    /// ¿VALE CAMINAR HACIA EL MERCADER AUNQUE NO SE LLEGUE A ÉL? Cuando ya está en su mapa y no lo alcanza.
    ///
    /// <para>Es el último eslabón de las puertas. El servidor sólo manda los objetos del suelo que ENTRAN EN LA
    /// VISTA del jugador (<c>EnviarSueloQueEntraEnVista</c> → <c>GroundInView</c>), o sea unas ocho baldosas; la
    /// puerta del edificio del mercader está a veinte. El bot la estaba ESPERANDO en vez de ir a buscarla, y por eso
    /// la sonda decía "NINGUNA a la vista" incluso ya dentro del pueblo.</para>
    ///
    /// <para>Acercarse ya NO es lo que mete la puerta en la lista —eso lo resuelve
    /// <see cref="PuertasQueElMapaTiene"/>, que la saca de la data—, pero sigue haciendo falta: al mostrador hay
    /// que llegar igual, y desde más cerca el camino que el navegante calcula es más corto.</para>
    ///
    /// <para>La posición del mercader no hace falta verla: sale de <c>MapSpawns</c>, que es data. Se camina hasta lo
    /// más cerca que el navegante consiga, la puerta entra en vista y <see cref="AbrirUnaPuertaAsync"/> la abre.</para>
    /// </summary>
    public static bool ValeAcercarseAunqueNoLlegue(bool enElMapaDelMercader, bool loAlcanza) => enElMapaDelMercader && !loAlcanza;

    /// <summary>
    /// ¿VALE BUSCAR LA PUERTA ACÁ? Sólo donde el mapa ATIENDE y hay alguien que le venda: una puerta es un camino
    /// hacia un mercader de ESE mapa, y sin mercader que atienda no hay nada detrás de ninguna puerta.
    ///
    /// <para>Sin esto el bot abría la puerta más cercana en cualquier mapa. Medido contra la data con el navegante
    /// replicado: de los ocho mapas donde entró a este camino en `puertas7`, ATIENDEN CERO — cinco no tienen un solo
    /// mercader, y el m34 tiene once con <c>battleMode=1</c>, que no le venden a un ciudadano (VB6 Protocol.bas:5205).
    /// En ese m34 la puerta que abrió sumó treinta baldosas y NINGÚN mercader: de los once ya alcanzaba nueve, y las
    /// dos que lo habrían destrabado estaban a unas cincuenta y cinco baldosas, fuera de
    /// <see cref="RadioDeCompras"/>.</para>
    ///
    /// <para>Es el mismo defecto que ya apareció tres veces: el filtro de la acción de acá mira menos cosas que la
    /// decisión de a dónde ir, así que el bot se ocupa y no progresa.</para>
    /// </summary>
    public static bool ValeBuscarLaPuertaAca(bool elMapaAtiende, bool hayQuienLeVendaAca) => elMapaAtiende && hayQuienLeVendaAca;

    /// <summary>
    /// CUÁL DE LAS PUERTAS A LA VISTA CONVIENE ABRIR: la más cercana ENTRE LAS QUE DESTRABAN el camino a un
    /// mercader. Ninguna si ninguna destraba: abrir por abrir gasta el viaje y la puerta no se vuelve a cerrar.
    ///
    /// <para>Las candidatas vienen ya ordenadas por cercanía, así que la primera que sirve es la más barata.
    /// Medido contra la data: de los 84 mercaderes encerrados de los mapas que atienden, abrir UNA puerta libera
    /// 36. En el mapa 20 la puerta correcta libera SEIS vendedores de pergaminos; la que abría en campo, en el
    /// mapa 34, no liberaba a ninguno.</para>
    /// </summary>
    public static ((byte X, byte Y) Donde, short Obj, int Pasos)? LaPuertaQueConviene(
        IReadOnlyList<((byte X, byte Y) Donde, short Obj, int Pasos)> candidatas,
        Func<(byte X, byte Y), bool> destraba)
    {
        var elegida = candidatas.FirstOrDefault(p => destraba(p.Donde));
        return elegida.Obj == 0 ? null : elegida;
    }

    /// <summary>Lo lejos que el bot se conforma con quedar del mostrador cuando NO llega: lo que el navegante
    /// consiga. Es generoso a propósito — con esto sólo se busca que la puerta entre en vista.</summary>
    private const int ParaQueLaPuertaEntreEnVista = 12;

    /// <summary>
    /// ¿TOCA PROBAR LOS CAMINOS CAROS? —abrir una puerta, caminar hasta el mercader, viajar al pueblo—. En el primer
    /// intento, en el siguiente a HABER ABIERTO UNA PUERTA y en el siguiente a HABER LLEGADO AL PUEBLO.
    ///
    /// <para>Abrir una puerta cambia el mundo: el servidor desbloquea sus dos baldosas (<c>SetTileBlocked</c>) y el
    /// navegante las lee en vivo, así que un camino que no existía ahora sí. Sin esto el bot abría la puerta y en la
    /// misma vuelta se daba por vencido sin volver a mirar — medido en `puertas7`, dos líneas seguidas:
    /// <c>abierta=True</c> y acto seguido <c>viaje al pueblo: intento=1 | mapa con mercader=NINGUNO</c>.</para>
    ///
    /// <para>LLEGAR AL PUEBLO ES LO MISMO: la puerta y el mercader se buscan desde donde está parado, y ahora está en
    /// otro mapa. El viaje se comía el primer intento, así que el bot que venía de afuera llegaba a la entrada del
    /// pueblo y ya no tenía permitido buscar la puerta: se volvía sin entrar a ninguna tienda. Medido en `tarde2`: un
    /// Clérigo con diez mil monedas yendo por el pergamino de la cuna a la entrada de Rinkel —(74,54), desde donde
    /// sólo se llega a pie a dos vendedores con pergaminos de un millón— y de vuelta a la cuna, una y otra vez. Lo
    /// que se medía el 14/09 no lo mostraba porque el escenario ponía a los bots ADENTRO del pueblo.</para>
    /// </summary>
    public static bool TocaProbarLosCaminosCaros(int intento, bool abrioUnaPuerta, bool llegoAlPueblo) =>
        intento == 0 || abrioUnaPuerta || llegoAlPueblo;

    /// <summary>Desde acá vale la pena pasar por el mercader a mirar equipo.</summary>
    private const int OroParaMirarEquipo = 100;

    private static readonly Func<ObjInfo, bool>[] QueSePone =
    {
        EsArma, o => o.IsArmor, o => o.IsShield, o => o.IsHelmet,
    };

    /// <summary><see cref="QueSePone"/> sin el arma de mano, para el que tira con arco.</summary>
    private static readonly Func<ObjInfo, bool>[] QueSePoneConElArco = QueSePone[1..];

    private const int EsperaEquipoMs = 1_500;
    private long _proximoEquipo;
    private (byte Ranura, short Obj, long Confirmaciones)? _equipoPedido;
    private readonly HashSet<short> _noSeLoPone = new();

    /// <summary>
    /// CURARSE EL VENENO. Devuelve si se ocupó de esto.
    ///
    /// <para>El veneno del original no se pasa solo: saca de uno a cinco de vida cada veinte segundos hasta que
    /// alguien lo cura, y puede matar. En la cuna lo meten las serpientes y los escorpiones, que es justo lo que
    /// caza un recién nacido, y nada en el bot lo miraba. Medido: seis de ocho bots con el veneno encima en el
    /// `.chr`, tomando poción tras poción. Lo que hace una persona es tomar la poción violeta si tiene, o ir al
    /// sacerdote, que al que llega vivo y herido lo cura (VB6 Acciones.bas:316).</para>
    /// </summary>
    /// <summary>
    /// LAS VECES SEGUIDAS QUE NO LLEGÓ A UN SACERDOTE PARA CURARSE EL VENENO, haya templo para el navegante o no: a las
    /// <see cref="CotosFallidosAntesDeLaRuna"/>, la runa. El navegante encuentra el templo con un filtro y el viaje camina con otro,
    /// más estricto; contar sólo "no hay templo" dejaba al que lo encontraba y no llegaba reintentando cada uno o dos minutos con el
    /// veneno encima. Medido en las rondas 34 y 35 (05/10) y en el historial: 248 viajes al templo con "desde acá no se llega", y
    /// Elmo, del 382 a la cuna, nueve rachas en las early.
    /// </summary>
    public static int OtraCuraSinCamino(int antes, bool llego) => llego ? 0 : antes + 1;

    /// <summary>
    /// ¿VA AL TEMPLO POR EL VENENO? Sí si el templo está en este mapa, o si no tiene <see cref="PocionesParaPelear"/> pociones de vida:
    /// con ellas, el veneno (de uno a cinco cada veinte segundos) cuesta una poción cada tres o cuatro minutos, y se lo saca el antídoto
    /// o el sacerdote si lo tiene a mano (los dos de antes, en <see cref="CurarVenenoAsync"/>). Al que no viaja se le pone la espera de
    /// <see cref="EsperaCuraMinMs"/> a <see cref="EsperaCuraMaxMs"/>, y hasta que pasa no prueba ni el antídoto ni el sacerdote.
    ///
    /// <para>DECIDIDO POR EL AUTOR (07/10). Medido en early145-168: 248 viajes al templo por el veneno, 205 de nivel 4 a 10, 142 desde los
    /// mapas 11, 35 y 12 y 237 al templo del mapa 37: 453 minutos de bot en 24 corridas (3,5 % del early), y en 106 la vuelta a cazar
    /// terminaba en otro mapa que el de salida. Ninguna de las 5 muertes de esas corridas fue por veneno.</para>
    /// </summary>
    public static bool VaAlTemploPorElVeneno(int pocionesDeVida, bool temploEnEsteMapa) =>
        temploEnEsteMapa || pocionesDeVida < PocionesParaPelear;

    private async Task<bool> CurarVenenoAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                              CancellationToken ct)
    {
        if (!sentidos.Envenenado || Environment.TickCount64 < _proximaCura) return false;

        if (Usar(transporte, sentidos, o => CuraElVeneno(o, _entorno.Datos.Spell((short)o.LanzaHechizo))))
        {
            await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
            sentidos.OlvidarVeneno();
            return true;
        }

        if (sentidos.MasCercano(EsSacerdote) is { } cura && AlAlcanceDelAltar(sentidos, cura.Quien))
        {
            // A VIDA LLENA NO CURA: el original calla y el veneno queda. Se espera al próximo mordisco, que baja la
            // vida, y ahí se le pide.
            if (sentidos.Salud < 1.0)
            {
                PedirResurreccion(transporte, sentidos);
                await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
                if (sentidos.Salud >= 1.0) sentidos.OlvidarVeneno();
            }
            else await Task.Delay(RebanadaDePausaMs, ct);
            return true;
        }

        var templo = _entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, f => EsSacerdote((short)f), pisable: SinHuidas(Pisable(sentidos), sentidos.Mapa));
        // CON POCIONES PARA PELEAR, EL VENENO NO VALE UN VIAJE: ver `VaAlTemploPorElVeneno`.
        if (templo is { } lejos && !VaAlTemploPorElVeneno(PocionesDeVida(sentidos), lejos.Mapa == sentidos.Mapa))
        {
            _proximaCura = Environment.TickCount64 + _rng.Next(EsperaCuraMinMs, EsperaCuraMaxMs);
            return false;
        }
        bool llego = templo is { } t
                     && await IrAbriendoAsync(transporte, sentidos, t.Mapa, t.X, t.Y, cerrada, ct, RadioDelAltar, f => EsSacerdote((short)f));
        // Y EL TEMPLO AL QUE EL VIAJE NO LLEGA CUENTA COMO SIN CAMINO: ver `OtraCuraSinCamino`.
        _curasSinCamino = OtraCuraSinCamino(_curasSinCamino, llego);
        if (llego) return true;

        // SIN SACERDOTE AL QUE SE LLEGUE CAMINANDO, LA RUNA A CASA, que en la cuna hay uno. Medido sin servidor: desde
        // el mapa 62 no se llega a pie a ningún sacerdote —la única salida hacia la cuna está en un cuarto cerrado—,
        // y una Pescadora envenenada ahí siguió cazando con el veneno encima. Después de un par de intentos, igual que
        // con el coto y con las tiendas; el contador es otro porque cada cosa se destraba por su lado.
        if (_curasSinCamino >= CotosFallidosAntesDeLaRuna && !_entorno.Datos.IsPkMap(sentidos.Mapa))
        {
            _curasSinCamino = 0;
            if (UsarLaRuna(transporte, sentidos))
            {
                await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
                return true;
            }
        }

        // NO HAY A QUIÉN IR: se sigue con lo demás y se vuelve a probar más tarde. Sin la espera, un bot envenenado
        // lejos de todo templo reintentaría el viaje en cada vuelta del ciclo.
        _proximaCura = Environment.TickCount64 + _rng.Next(EsperaCuraMinMs, EsperaCuraMaxMs);
        return false;
    }

    /// <summary>
    /// SIN POCIONES Y CON LA VIDA BAJA, AL SACERDOTE. Al vivo herido lo cura del todo con el doble clic (VB6 Acciones.bas:316),
    /// que es lo que hace cualquiera que empieza y se quedó sin pociones. Sin esto un bot sin pociones sólo podía esperar a que
    /// la vida volviera sola, y con el hambre o la sed en cero no vuelve: medido en `largo2`, una Guerrera con 5 de 58 de vida
    /// trabada en el pozo, y un Mago sin pociones muerto por una Gallina Salvaje. Sólo si hay uno a
    /// <see cref="SaltosHastaElSacerdote"/> mapas o menos; si no, se vuelve a probar más tarde. Devuelve si se ocupó de esto.
    /// </summary>
    private async Task<bool> SanarseAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        if (!sentidos.Vivo || !TocaSanarse(sentidos.Salud, PocionesDeVida(sentidos))) return false;

        // EL SACERDOTE A MANO, ANTES QUE LA ESPERA DEL VIAJE: pedirle es un doble clic, y `_proximaSanacion` es la espera de caminar
        // hasta uno o de usar la runa. El pedido tiene la suya, que sólo se pone si no curó.
        if (Environment.TickCount64 >= _proximoPedidoAlSacerdote
            && sentidos.MasCercano(EsSacerdote) is { } cura && AlAlcanceDelAltar(sentidos, cura.Quien))
        {
            PedirResurreccion(transporte, sentidos);   // el mismo doble clic: al vivo herido lo cura
            await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
            // SI NO LO CURÓ, SE ESPERA ANTES DE INSISTIR: sin la espera el ciclo volvería acá en el acto y giraría sin ceder.
            if (sentidos.Salud < TomaPocion)
                _proximoPedidoAlSacerdote = Environment.TickCount64 + _rng.Next(EsperaSanarFallidoMinMs, EsperaSanarFallidoMaxMs);
            return true;
        }
        if (Environment.TickCount64 < _proximaSanacion) return false;

        if (_entorno.Mapas.DondeHay(sentidos.Mapa, sentidos.Posicion, f => EsSacerdote((short)f), pisable: Pisable(sentidos)) is { Saltos: <= SaltosHastaElSacerdote } templo
            && await IrAbriendoAsync(transporte, sentidos, templo.Mapa, templo.X, templo.Y, cerrada, ct, RadioDelAltar,
                                     f => EsSacerdote((short)f)))
        {
            // LLEGÓ PERO NO LO TIENE AL ALCANCE (el sacerdote no está en su lugar): la misma espera, por lo mismo.
            if (sentidos.MasCercano(EsSacerdote) is not { } visto || !AlAlcanceDelAltar(sentidos, visto.Quien))
                _proximaSanacion = Environment.TickCount64 + _rng.Next(EsperaSanarFallidoMinMs, EsperaSanarFallidoMaxMs);
            return true;
        }

        // SIN SACERDOTE AL QUE SE LLEGUE, LA RUNA A CASA, que en la cuna hay uno: lo mismo que para el veneno. Medido en `sano2`: bots
        // sin pociones con la vida entre 7 y 30 % en el mapa 62, desde donde no se llega a pie a ningún sacerdote, esperando ahí hasta
        // que un Águila los terminaba. Sólo fuera de un mapa pk, donde la runa no lleva.
        if (++_sanacionesSinCamino >= CotosFallidosAntesDeLaRuna && !_entorno.Datos.IsPkMap(sentidos.Mapa)
            && UsarLaRuna(transporte, sentidos))
        {
            _sanacionesSinCamino = 0;
            await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
            return true;
        }
        _proximaSanacion = Environment.TickCount64 + _rng.Next(EsperaCuraMinMs, EsperaCuraMaxMs);
        return false;
    }

    /// <summary>¿Toca ir al sacerdote? Con la vida bajo el umbral de la poción y sin ninguna poción que tomar.</summary>
    public static bool TocaSanarse(double salud, int pocionesDeVida) => salud < TomaPocion && pocionesDeVida == 0;

    /// <summary>
    /// A cuántos mapas de distancia se va a buscar un sacerdote cuando no queda ninguna poción: hasta donde llega
    /// el navegante, que es el mismo alcance que ya usan <c>CurarVenenoAsync</c> y <c>BuscarSacerdoteAsync</c>.
    ///
    /// <para>Estaba en 2 y eso dejaba al bot sin salida en medio mundo. Medido sobre los 282 mapas con criaturas
    /// hostiles: con dos saltos el sacerdote se alcanza desde 142 (50,4%) y con cinco desde 275 (97,5%). Y la otra
    /// salida —la runa a casa— no sirve en mapa pk, que es lo que casi todo mapa de caza es: <b>139 mapas (49,3%)
    /// quedaban sin NINGUNA vía</b>, con el bot esperando ahí hasta que algo lo terminara. Con el alcance del
    /// navegante eso baja a 6 mapas (2,1%).</para>
    /// </summary>
    private const int SaltosHastaElSacerdote = Navegante.TopeDeMapas;

    /// <summary>¿El bot busca al sacerdote tan lejos como su navegante sabe viajar? Si se queda corto, hay mapas
    /// donde no tiene cómo curarse y tampoco puede usar la runa.</summary>
    public static bool BuscaAlSacerdoteHastaDondeLlega => SaltosHastaElSacerdote >= Navegante.TopeDeMapas;
    private const int EsperaSanarFallidoMinMs = 20_000, EsperaSanarFallidoMaxMs = 40_000;
    private long _proximaSanacion;
    private int _sanacionesSinCamino;
    private long _proximaRunaDeHuida;
    private long _proximoPedidoAlSacerdote;

    /// <summary>
    /// ¿NO SE LA PUEDE SACAR DE ENCIMA? Tres huidas de LA MISMA criatura adentro de la misma ventana de tiempo
    /// (<see cref="VentanaDeHuidasMs"/>) y correr deja de ser una estrategia: hay que pelear o irse con la runa.
    ///
    /// <para>Es la tercera forma de estar acorralado. Las otras dos miran UNA huida —no se pudo mover, o quedó pegada— y esta
    /// mira la SERIE. Medido en `verdad5`: al huir, el Lobo queda a cuatro, cinco, seis o siete baldosas, o sea que huir SÍ lo
    /// despega; el problema es que vuelve a alcanzarlo a los pocos segundos. Con los contadores por distancia el bot encadenó
    /// treinta y siete huidas seguidas y la rama de pelear no entró ni una vez.</para>
    /// </summary>
    public static bool NoSeLoSacaDeEncima(int huidasDeLaMismaCriatura) =>
        huidasDeLaMismaCriatura >= HuidasParaAcorralado;

    /// <summary>
    /// ¿LA PELEA SE GANA CON LA ENERGÍA QUE TIENE? Sólo si tiene fuelle para pelear (<see cref="TieneFuelleParaPelear"/>, la misma regla
    /// con la que entra a pelear): sin él no pelea, así que la pelea no se gana aunque la cuenta diga que sí. Con poca energía tampoco
    /// pega: el golpe pide la del arma (<c>StaRequerido</c>, 10 si la data no la trae) o de 1 a 10 sin arma (VB6 SistemaCombate.bas:995-1002).
    ///
    /// <para>Visto en `early181` (09/10): Fabia, nivel 16, sin ropa, comida ni bebida en la mochila (`[SONDA-NIVEL]` de las 14:50:16),
    /// murió en el 27 con la energía en 0 contra una Serpiente (`[evento] ... murio`, 14:54:36) después de dos minutos y medio de huidas
    /// de la misma criatura (`[SONDA-CARRERA]`, de 14:52:08 a 14:54:33) sin salir del mapa. Que no salió porque la pelea "se ganaba" sale
    /// de leer el código: `gana=False` aparece recién a las 14:54:36, con 2 de vida, y ninguna sonda imprimió la energía antes.</para>
    /// </summary>
    public static bool SeGanaConEnergia(bool tieneFuelle, bool laPeleaSeGana) => tieneFuelle && laPeleaSeGana;

    /// <summary>
    /// ¿SE VA DEL MAPA POR ESTA AMENAZA? Cuando no se la saca de encima (<see cref="NoSeLoSacaDeEncima"/>) y es algo que no puede
    /// lastimar —en cualquier mapa— o algo del hueco (<see cref="EsDelHuecoPara"/>) en un mapa inseguro. En uno seguro lo del hueco
    /// es la amenaza sólo con la vida en rojo (<see cref="LoDelHuecoEsLaAmenaza"/>, 02/10), y aunque huya de él no se va del mapa:
    /// el mapa es seguro. Y lo peligroso que no le gana (<see cref="LaPeleaSeGana"/>, 03/10), también sólo en un mapa inseguro.
    ///
    /// <para>Medido en `hueco1` (29/09), cuando lo del hueco también lo sacaba de un mapa seguro: de 53 salidas que llegaron a otro
    /// mapa, 23 volvieron al mismo antes de cinco minutos —a comprar, a curarse el veneno— y casi todas eran de la cuna, por el Lobo
    /// (del hueco para 55 a 89 de vida). Y hubo salidas trabadas: un bot intentó irse seis veces seguidas desde la misma baldosa.
    /// En la cuna los Lobos del hueco no habían matado a nadie (`ropa1`); los que matan son los Zombies del 13, que es inseguro.
    /// DECIDIDO POR EL AUTOR (29/09).</para>
    /// </summary>
    public static bool SeVaDelMapaPor(bool noLaLastima, bool esDelHueco, bool mapaInseguro, int huidasDeLaMismaCriatura,
                                      bool laPeleaSeGana = true) =>
        (noLaLastima || ((esDelHueco || !laPeleaSeGana) && mapaInseguro)) && NoSeLoSacaDeEncima(huidasDeLaMismaCriatura);

    /// <summary>
    /// ¿LA PELEA SE GANA? (DECIDIDO POR EL AUTOR, 03/10) Con lo medido de su golpe (<see cref="GolpeMedido.GolpesParaMatar"/>), si la
    /// mata antes de que ella le saque la vida que tiene ahora: sus golpes a su ritmo (<see cref="GolpeMinMs"/>-<see cref="GolpeMaxMs"/>)
    /// contra los de la criatura cada <see cref="NpcSystem.IntervaloAtaqueMs"/> con su golpe medio, sin contar pociones ni los que
    /// erra ella. Sin medida (otra arma, pocos golpes, el que pelea con hechizos), lo que eligió el autor: si no lo mata de dos golpes
    /// con la vida de ahora (<see cref="LoMataDeDosGolpesAhora"/>). Sólo cuenta el golpe cuerpo a cuerpo de la criatura: lo que pega
    /// con hechizos no entra en la cuenta. Lo usan el acorralado, que pelea sólo si gana, y la salida del mapa
    /// (<see cref="SeVaDelMapaPor"/>), que en un mapa inseguro lo saca de lo que no le gana.
    ///
    /// <para>La cuenta con lo medido es más estricta que "no lo mata de dos golpes" a propósito. Medido en `tardeN9` y `tardeN10`
    /// (03/10): Aldo, Leñador de 219 de vida, peleó parado con un Ent en el Bosque de Suramei (283) —golpe 40-90, 650 de vida,
    /// veneno— tomando una poción de 30 cada 2,5 s, y murió las dos veces con más de 160 pociones encima; el Ent no lo mata de dos
    /// golpes (180), pero tarda mucho más en matarlo él.</para>
    /// </summary>
    public static bool LaPeleaSeGana(int? golpesParaMatarla, int vidaAhora, NpcInfo ella)
    {
        if (golpesParaMatarla is not { } golpes) return !LoMataDeDosGolpesAhora(ella, vidaAhora);
        if (golpes == int.MaxValue) return false;
        long msParaMatarla = (long)golpes * (GolpeMinMs + GolpeMaxMs) / 2;
        long golpesQueRecibe = (msParaMatarla + NpcSystem.IntervaloAtaqueMs - 1) / NpcSystem.IntervaloAtaqueMs;
        return golpesQueRecibe * (ella.MinHit + ella.MaxHit) / 2 < vidaAhora;
    }

    /// <summary>
    /// ¿LA PELEA SE GANA CONTRA TODAS LAS QUE LE PEGAN? La misma cuenta que <see cref="LaPeleaSeGana"/> (DECIDIDO POR EL AUTOR, 03/10:
    /// acorralado pelea sólo si gana), pero con TODAS las criaturas pegadas que lo están atacando y no con la más cercana sola (el
    /// autor, 06/10). Las mata de a una, primero la que menos golpes pide, y mientras tanto le pegan todas las que siguen vivas. Sin
    /// medida de alguna, que entre todas no lo maten de dos golpes. Medido en la ronda 46 (06/10): Gonzo, nivel 7, rodeado por cuatro
    /// Lobos en el 195, dio "gana" dos veces contra UN Lobo, peleó y murió.
    /// </summary>
    public static bool LaPeleaSeGanaContraTodas(IReadOnlyList<(int? Golpes, NpcInfo Ella)> todas, int vidaAhora)
    {
        if (todas.Count == 0) return true;
        if (todas.Count == 1) return LaPeleaSeGana(todas[0].Golpes, vidaAhora, todas[0].Ella);
        if (todas.Any(t => t.Golpes is null)) return 2L * todas.Sum(t => (long)t.Ella.MaxHit) < vidaAhora;
        if (todas.Any(t => t.Golpes == int.MaxValue)) return false;
        var enOrden = todas.OrderBy(t => t.Golpes!.Value).ToList();
        long recibe = 0;
        for (int i = 0; i < enOrden.Count; i++)
        {
            long ms = (long)enOrden[i].Golpes!.Value * (GolpeMinMs + GolpeMaxMs) / 2;
            long golpesQueRecibe = (ms + NpcSystem.IntervaloAtaqueMs - 1) / NpcSystem.IntervaloAtaqueMs;
            long porGolpe = 0;
            for (int j = i; j < enOrden.Count; j++) porGolpe += (enOrden[j].Ella.MinHit + enOrden[j].Ella.MaxHit) / 2;
            recibe += golpesQueRecibe * porGolpe;
            if (recibe >= vidaAhora) return false;
        }
        return true;
    }

    /// <summary>
    /// ¿EL ACORRALADO PELEA CON LO QUE TIENE PEGADO? Si la pelea se gana (<paramref name="seGana"/>) y lo que lo mata de dos golpes lo deja
    /// (<paramref name="laAmenazaDeja"/>, <see cref="LaAmenazaDejaPelearParado"/>). SALVO QUE NO PUEDA MOVERSE: con
    /// <see cref="HuidasParaAcorralado"/> huidas sin dar un paso pelea igual, aunque pierda o tenga al Señor de las sombras a tres
    /// baldosas: quieto sin pegar es peor. DECIDIDO POR EL AUTOR (09/10). Medido en `early177` (08/10): Ivo, por esta rama (`gana=False`, el
    /// Señor a un paso), bajó de 86 a unos 20 de 131 de vida y salió vivo del 208.
    /// </summary>
    public static bool PeleaAcorralado(int huidasSinMoverse, Func<bool> seGana, Func<bool> laAmenazaDeja) =>
        huidasSinMoverse >= HuidasParaAcorralado || (seGana() && laAmenazaDeja());

    /// <summary>
    /// ¿LO QUE LO MATA DE DOS GOLPES LO DEJA PELEAR PARADO CON LO QUE TIENE PEGADO? No si hay algo a <see cref="RadioDeSusto"/> pasos o
    /// menos que lo mata de dos golpes con la vida que tiene (<paramref name="loQueLoMata"/>, <see cref="LoQueLoMataALaVista"/>) y que no
    /// es lo pegado: la pelea contra lo pegado se gana, pero mientras tanto llega el otro. Y OTRA CRIATURA PEGADA que también lo mata de
    /// dos golpes la veta igual: está a un paso, adentro del radio. Medido en `early159`: Elmo, Clérigo de nivel 13
    /// con 77 de vida, huía del Señor de las sombras en el 208 (pega de 60 a 75) y a la cuarta huida se quedó peleando con el Escorpión que
    /// lo picaba (`gana=True`, una sola pegada); el Señor, a tres baldosas, lo mató dos segundos después. Desde el 02/10 hasta el 08/10 a
    /// las 12:21 hubo 158 encuentros en el 208 con algo peligroso a tres baldosas o menos: 146 con la línea de carrera del Señor (npc534)
    /// y 12 sólo con una línea de lo peligroso a tiro, que no nombra la criatura. De esos 158, 55 tuvieron alguna pelea acorralada, con
    /// cualquier criatura (`fase5/herramientas/bots/senor208_encuentros.py`, sin los encuentros posteriores a ese corte: el script no
    /// filtra por fecha).
    /// </summary>
    public static bool LaAmenazaDejaPelearParado((byte X, byte Y) yo, IReadOnlyCollection<(byte X, byte Y)> loQueLoMata,
                                                 (byte X, byte Y) pegado) =>
        !LoPeligrosoEstaATiro(yo, loQueLoMata.Where(p => p != pegado).ToList());

    /// <summary>Las criaturas pegadas que lo están atacando (siempre con <paramref name="pegado"/>), con lo medido de su golpe contra
    /// cada una: para <see cref="LaPeleaSeGanaContraTodas"/>.</summary>
    private List<(int? Golpes, NpcInfo Ella)> LasQueLePegan(SentidosDelBot sentidos, SentidosDelBot.Visible pegado)
    {
        var lista = new List<(int? Golpes, NpcInfo Ella)>();
        foreach (var v in sentidos.CriaturasPegadas(f => LoEstaAtacando(_entorno.Datos.Npc(f), 1) && !NoLaLastima(f)))
            if (_entorno.Datos.Npc(v.FichaNpc) is { } n) lista.Add((_golpe.GolpesParaMatar(_conQuePelea.Arma, n.Def, n.MaxHp), n));
        if (lista.Count == 0 && _entorno.Datos.Npc(pegado.FichaNpc) is { } sola)
            lista.Add((_golpe.GolpesParaMatar(_conQuePelea.Arma, sola.Def, sola.MaxHp), sola));
        return lista;
    }

    /// <summary>
    /// ¿RODEADO, PRIMERO SE CURA? Si está rodeado (<see cref="EstaRodeado"/>), tiene pociones y la vida está por debajo de
    /// <see cref="TomaPocion"/>, toma una en vez de pegar (el autor, 06/10). Rodeado no hay adónde ir, y peleando se tomaba una poción
    /// por vuelta del acorralado, cada unos 2,4 s (30 de vida contra unos 20 por segundo de cuatro Lobos); sin pegar las toma a su
    /// ritmo (<see cref="PocionMinMs"/>-<see cref="PocionMaxMs"/>) y vuelve a pegar arriba de esa vida.
    /// </summary>
    public static bool RodeadoSeCuraPrimero(bool rodeado, double salud, int pociones) => rodeado && pociones > 0 && salud < TomaPocion;

    /// <summary><see cref="LaPeleaSeGana"/> para este bot, con lo medido de su golpe de arma, también si sabe magia. Medido en
    /// `tardeN16` (03/10): Milo, Paladín de nivel 23 que caza con hechizos, no tenía medida (ningún golpe de arma) y, cuando la falta
    /// de medida era "no gana", se iba del 19 por un Lobo.</summary>
    private bool LaPeleaSeGanaAca(short ficha, int vidaAhora) =>
        _entorno.Datos.Npc(ficha) is { } n
        && LaPeleaSeGana(_golpe.GolpesParaMatar(_conQuePelea.Arma, n.Def, n.MaxHp), vidaAhora, n);

    /// <summary>
    /// DE QUÉ MAPAS SE FUE HUYENDO EN ESTE NIVEL, Y CUÁNTAS VECES. A las <see cref="HuidasQueLoDejanAfuera"/> ese mapa no se elige de
    /// coto hasta subir de nivel, que es cuando cambia lo que puede pelear; la marca de cada huida (<see cref="SigueLleno"/>) dura
    /// cinco minutos y después el mapa vuelve a contar. No es esquivar de antemano: es lo que ya le pasó ahí, sea por lo que no
    /// lastima o por lo del hueco. DECIDIDO POR EL AUTOR (01/10).
    ///
    /// <para>Medido en `early11` (01/10): Petra, de nivel 8, eligió cazar en el 275 cinco veces en veinte minutos; cada vez se fue
    /// por las Águilas que no lastima al 392, que no tiene criaturas, y volvía cuando vencían los cinco minutos.</para>
    /// </summary>
    public sealed class HuidasDelNivel
    {
        private readonly Dictionary<int, int> _veces = new();
        private int _nivel = -1;

        /// <summary>Se fue huyendo de ese mapa.</summary>
        public void Anotar(int mapa, int nivel)
        {
            OlvidarSiCambio(nivel);
            _veces[mapa] = _veces.GetValueOrDefault(mapa) + 1;
        }

        /// <summary>¿Ese mapa quedó afuera del coto en este nivel?</summary>
        public bool NoVuelve(int mapa, int nivel)
        {
            OlvidarSiCambio(nivel);
            return _veces.GetValueOrDefault(mapa) >= HuidasQueLoDejanAfuera;
        }

        private void OlvidarSiCambio(int nivel)
        {
            if (nivel == _nivel) return;
            _veces.Clear();
            _nivel = nivel;
        }
    }

    /// <summary>Cuántas huidas del mismo mapa, en el mismo nivel, lo dejan afuera del coto: ver <see cref="HuidasDelNivel"/>.</summary>
    public const int HuidasQueLoDejanAfuera = 2;

    private readonly HuidasDelNivel _huidasDelNivel = new();

    /// <summary>
    /// DONDE LO MATARON NO VUELVE A CAZAR ENSEGUIDA. Después de una muerte el mapa queda afuera del coto <see cref="DespuesDeMorirMs"/>;
    /// con <see cref="MuertesQueLoDejanAfuera"/> en el mismo mapa dentro de <see cref="VentanaDeMuertesMs"/>, por
    /// <see cref="DespuesDeVariasMuertesMs"/>. Sólo el coto: cruzarlo de camino, sí.
    ///
    /// <para>Medido en los 74 logs de campo desde el 26/11: de 1.052 muertes, 962 en el corredor de la salida de Rinkel (98, 13, 18 y
    /// 19) y 986 a manos de otro bot; de las 221 que llegaron a menos de diez minutos de la anterior del mismo bot, el 42 % fue en el
    /// mismo mapa y el 82 % volvió a pasar por él. En la ronda 216 Hilda (nivel 22) murió en el 13 a manos de Aldo, revivió, compró y
    /// volvió al 13, donde la mató Osmar unos siete minutos después. Antes, al revivir, el coto se elegía como si nada.</para>
    /// </summary>
    public sealed class MuertesPorMapa
    {
        private readonly Dictionary<int, List<long>> _cuando = new();

        /// <summary>Murió en ese mapa.</summary>
        public void Anotar(int mapa, long ahora)
        {
            if (!_cuando.TryGetValue(mapa, out var veces)) _cuando[mapa] = veces = new List<long>();
            veces.RemoveAll(t => ahora - t > VentanaDeMuertesMs);
            veces.Add(ahora);
        }

        /// <summary>¿Ese mapa sigue afuera del coto?</summary>
        public bool NoVuelve(int mapa, long ahora)
        {
            if (!_cuando.TryGetValue(mapa, out var veces) || veces.Count == 0) return false;
            long ultima = veces[^1];
            int recientes = veces.Count(t => ultima - t <= VentanaDeMuertesMs);
            return ahora - ultima < (recientes >= MuertesQueLoDejanAfuera ? DespuesDeVariasMuertesMs : DespuesDeMorirMs);
        }
    }

    /// <summary>Ver <see cref="MuertesPorMapa"/>.</summary>
    public const int DespuesDeMorirMs = 10 * 60_000, DespuesDeVariasMuertesMs = 30 * 60_000, VentanaDeMuertesMs = 30 * 60_000,
                     MuertesQueLoDejanAfuera = 2;

    private readonly MuertesPorMapa _muertesPorMapa = new();
    private bool _muerteAnotada;

    /// <summary>¿Una muerte en ese mapa lo saca del coto? Sólo en un mapa inseguro fuera de la cuna: ahí es donde lo matan otros (el 94 %
    /// de las muertes medidas), y en la cuna el coto de su nivel es uno solo.</summary>
    public static bool LaMuerteCuentaAhi(bool mapaInseguro, string? zona) =>
        mapaInseguro && !string.Equals(zona?.Trim(), "NEWBIE", StringComparison.OrdinalIgnoreCase);

    /// <summary>Muerto, anota una vez el mapa donde cayó (ver <see cref="MuertesPorMapa"/>); vivo, se rearma para la próxima.</summary>
    private void AnotarLaMuerte(SentidosDelBot s)
    {
        if (s.Vivo) { _muerteAnotada = false; return; }
        if (_muerteAnotada) return;
        _muerteAnotada = true;
        if (!LaMuerteCuentaAhi(_entorno.Datos.IsPkMap(s.Mapa), _entorno.Datos.MapZone(s.Mapa))) return;
        _muertesPorMapa.Anotar(s.Mapa, Environment.TickCount64);
        Console.WriteLine($"[bot {Nombre}] murió en m{s.Mapa}: no caza ahí por un rato");
    }

    /// <summary>¿Ese mapa sigue afuera del coto por las muertes? Ver <see cref="MuertesPorMapa"/>.</summary>
    private bool NoCazaDondeLoMataron(int mapa, long ahora) => _muertesPorMapa.NoVuelve(mapa, ahora);

    /// <summary>
    /// ¿LA HUIDA NO SIRVIÓ? Si después de alejarse la amenaza sigue adentro del radio de susto, sí: es la misma distancia que
    /// vuelve a disparar la huida en la vuelta siguiente, así que el bot ya está condenado a repetirla.
    ///
    /// <para>Acá decía "a una baldosa" y por eso el contador nunca llegaba a tres: <see cref="AlejarseAsync"/> camina de tres a
    /// seis pasos y la criatura se mueve una vez por segundo, así que casi siempre queda a dos o tres —lejos para este contador,
    /// cerca para volver a huir—. Medido en `verdad4`, con la regla ya puesta: 44 huidas, 37 de un mismo bot con el Lobo encima,
    /// racha de 28 seguidas, y la rama de pelear no se activó NI UNA VEZ.</para>
    ///
    /// <para><paramref name="pasosDeLaAmenazaDespues"/> negativo = ya no se la ve, que es la única huida que sirvió.</para>
    /// </summary>
    public static bool LaHuidaNoSirvio(int pasosDeLaAmenazaDespues) =>
        pasosDeLaAmenazaDespues >= 0 && pasosDeLaAmenazaDespues <= RadioDeSusto;

    /// <summary>
    /// ¿ESTÁ ACORRALADO? Son DOS formas de estarlo, y las dos terminan igual: huir no lo saca del problema.
    ///
    /// <para>La primera son <see cref="HuidasParaAcorralado"/> huidas seguidas SIN MOVERSE de la baldosa: un rincón, o alguien
    /// tapando la única salida.</para>
    ///
    /// <para>La segunda son huidas en las que SÍ se movió y la criatura le quedó pegada igual: el camino no le da para escaparse.
    /// Hasta que huyendo corrió (<see cref="UnPasoCorriendo"/>) era casi siempre el paso, que para muchos era el de la criatura. Medido en
    /// `verdad3`: de 120 huidas de la corrida, 91 fueron de un mismo bot con un Lobo encima —84 veces a una
    /// baldosa— y la racha más larga fue de TREINTA Y SEIS huidas seguidas, con mil cuatrocientas pociones en la mochila. El
    /// contador viejo no lo veía nunca: se resetea apenas el bot da un paso, y el bot daba un paso siempre.</para>
    /// </summary>
    public static bool EstaAcorralado(int huidasSinMoverse, int huidasQueNoLoSacaron = 0) =>
        huidasSinMoverse >= HuidasParaAcorralado || huidasQueNoLoSacaron >= HuidasParaAcorralado;

    /// <summary>¿Lo está atacando? Una criatura hostil que pega, pegada en cruz, que es desde donde se pega en el juego.</summary>
    public static bool LoEstaAtacando(NpcInfo? n, int pasos) => pasos <= 1 && n is { Hostile: true, MaxHit: > 0 };

    public const int HuidasParaAcorralado = 3;
    private readonly ContadoresDeHuida _huidas = new();

    /// <summary>
    /// LOS CONTADORES DE HUIDA, juntos porque se olvidan de maneras DISTINTAS, y esa diferencia es justo lo que hace falta.
    ///
    /// <para><see cref="SinMoverse"/> y <see cref="QueNoLoSacaron"/> miran UNA huida —no se pudo mover, o la criatura le quedó
    /// adentro del radio de susto— y dejan de valer apenas se termina el peligro. <see cref="DeLaMismaCriatura"/> mira la SERIE,
    /// y a esa la corta el TIEMPO: al que te vuelve a alcanzar no se le gana la carrera.</para>
    ///
    /// <para>Los cinco campos estaban sueltos en el bot y se olvidaban todos juntos. Como huir SÍ despega a la criatura —queda a
    /// cuatro, cinco, seis baldosas—, entre alcance y alcance el bot sale del peligro y ahí se borraba también la serie: medido
    /// en `verdad6`, 53 huidas, la rama de pelear sin entrar NI UNA VEZ y el contador sin pasar de uno.</para>
    /// </summary>
    public sealed class ContadoresDeHuida
    {
        /// <summary>Huidas seguidas en las que no se movió de la baldosa: el rincón.</summary>
        public int SinMoverse;

        /// <summary>Huidas seguidas que lo dejaron con la amenaza adentro del radio de susto.</summary>
        public int QueNoLoSacaron;

        /// <summary>Huidas de LA MISMA criatura adentro de la ventana: la serie.</summary>
        public int DeLaMismaCriatura;

        /// <summary>Hechizos seguidos que no le cobraron el maná devolviendo el golpe acorralado (ver <see cref="DejaDeLanzarle"/>).</summary>
        public int HechizosEnVano;

        private short _deQuien;
        private long _hastaCuando;

        /// <summary>
        /// LA SERIE DE ESA CRIATURA: las huidas seguidas de ella, o 0 si la serie es de otra. Lo que decide irse del mapa tiene que mirar
        /// la serie de la amenaza que tiene enfrente, no la última que hubo. Medido en `fuelle7` (ronda 54, 09/10): Gonzo, nivel 17 y sin
        /// energía, huyó tres veces de una Serpiente en el 27 (las tres `[SONDA-CARRERA]` de su corrida, de 20:49:22 a 20:49:25) y se fue
        /// del mapa. Desde ahí se fue de cada mapa sin huir: del 24, del 96 y del 95 por un Lobo, del 94 por un Esqueleto, y entre el 95 y
        /// el 94 hubo 1582 salidas de las 20:52:05 a las 21:03:22 (`[SONDA-HUECO-SALE]`: 792 desde el 95 y 790 desde el 94, todas de la
        /// fila 8 a la 10 y casi todas desde la columna 10 del 95 y la 91 del 94). La serie seguía en tres y era la de la Serpiente del 27:
        /// no había huido de ningún Lobo ni Esqueleto.
        /// </summary>
        public int SerieDe(short quien) => quien == _deQuien ? DeLaMismaCriatura : 0;

        /// <summary>Se fue del mapa: la criatura de la serie quedó del otro lado.</summary>
        public void OlvidarLaSerie()
        {
            DeLaMismaCriatura = 0;
            _deQuien = 0;
            _hastaCuando = 0;
        }

        /// <summary>Una huida más: sigue la serie si es la misma criatura y todavía está adentro de la ventana.</summary>
        public void Huyo(short deQuien, long ahora, int ventanaMs)
        {
            DeLaMismaCriatura = deQuien == _deQuien && ahora < _hastaCuando ? DeLaMismaCriatura + 1 : 1;
            _deQuien = deQuien;
            _hastaCuando = ahora + ventanaMs;
        }

        /// <summary>
        /// SE TERMINÓ EL PELIGRO: se olvidan los contadores del rincón, que son de esa huida y de ninguna otra, y los hechizos que
        /// no salieron ahí. La serie no se toca acá — el respiro entre alcance y alcance es parte de la persecución, no el final.
        /// </summary>
        public void SalioDelPeligro()
        {
            SinMoverse = 0;
            QueNoLoSacaron = 0;
            HechizosEnVano = 0;
        }
    }

    /// <summary>Cuánto dura la serie: dos huidas separadas por más de esto son dos sustos distintos, no una persecución.</summary>
    private const int VentanaDeHuidasMs = 60_000;
    private const int EsperaEntreRunasDeHuidaMs = 30_000;

    /// <summary>El SubTipo de poción que LANZA UN HECHIZO sobre quien la toma (VB6 InvUsuario.bas:1636).
    /// No es "la que cura el veneno": de las ocho que hay, sólo las dos Violetas lanzan `Curar Veneno`.</summary>
    private const int PocionQueLanzaUnHechizo = 5;
    private const int EsperaCuraMinMs = 60_000, EsperaCuraMaxMs = 120_000;
    private long _proximaCura;

    /// <summary>Búsquedas de sacerdote seguidas sin ninguno al que se llegue caminando.</summary>
    private int _curasSinCamino;

    /// <summary>
    /// ¿ESTA PELEA NO SE GANA? Con <see cref="GolpesParaJuzgar"/> golpes resueltos, si lo que le sacó no alcanza para matarla en
    /// <see cref="GolpesQueSeBanca"/> contando la vida de su ficha. En cero o negativo no la mata nunca. El tope es para lo que en
    /// la práctica no se mata, no para lo lento: lo que se deja se anota, se esquiva y puede sacarlo del mapa, y en `pelea_b3` un
    /// Leñador que con cincuenta dejó a un Esqueleto guerrero al que mataba en unos cincuenta y dos golpes salió del mapa donde tala.
    ///
    /// <para>El original le resta la defensa de la criatura al golpe SIN PISO (SistemaCombate.bas:465): el golpe que no la pasa la
    /// CURA. Medido: un Ladrón de nivel 9 con la Daga de novato (golpe de 10 a 13) contra los Goblins del mapa 12 (defensa 15) se
    /// pasó 40 de 45 minutos peleando en `oficios11`, una sola pelea de 19; y una Ladrona de nivel 12 (golpe hasta 17), 6 minutos
    /// contra un Esqueleto guerrero (defensa 19) en `oficios14`. A lo que ya le pegaba se lo "sacaba de encima" mientras le
    /// duraran las pociones.</para>
    ///
    /// <para>SIN UN GOLPE QUE ENTRE NO SE JUZGA: los que erró no dicen cuánto le saca el que entra, y el acierto nunca baja del
    /// 10 % (<see cref="Combat.HitChance"/>). Contando los errados como golpes que no sacan nada, diez seguidos alcanzaban para
    /// dar por imposible cualquier criatura. Medido en `alto31` y `alto32` (02/10): Osmar, de nivel 12, dejó un Lobo con diez
    /// golpes errados, y con lo medido de su arma —36 golpes, 10 adentro— lo mataba en unos once; y Rufo, de nivel 15, erró los
    /// diez primeros golpes de su arma contra un Gallo Salvaje, y como lo medido de su golpe (<see cref="GolpeMedido"/>) decía que
    /// no lastimaba a nada, se fue del mapa huyendo del Gallo.</para>
    /// </summary>
    public static bool NoLaVaAMatar(int golpes, int entraron, int dano, int vidaDeLaCriatura) =>
        golpes >= GolpesParaJuzgar && entraron > 0
        && (dano <= 0 || (long)vidaDeLaCriatura * golpes > (long)dano * GolpesQueSeBanca);

    private const int GolpesParaJuzgar = 10, GolpesQueSeBanca = 100;

    /// <summary>
    /// ¿DEJA LA PELEA POR IMPOSIBLE? Si ésta no se gana (<see cref="NoLaVaAMatar"/>) y lo medido de su golpe con esa arma
    /// (<see cref="GolpeMedido.GolpesParaMatar"/>, de los últimos <see cref="GolpesQueRecuerda"/>) tampoco dice que la mata en
    /// <see cref="GolpesQueSeBanca"/> o menos. Los diez golpes de una pelea pueden ser una racha: medido en `alto32` (02/10), Quim, de
    /// nivel 16, dejó un Esqueleto guerrero con doce golpes y 22 de daño, y con lo medido de su arma —40 golpes, 16 adentro— lo
    /// mataba en unos 21.
    /// </summary>
    public static bool LaDejaPorImposible(int golpes, int entraron, int sacado, int vidaDeLaCriatura, int? golpesParaMatarConLoMedido) =>
        NoLaVaAMatar(golpes, entraron, sacado, vidaDeLaCriatura) && golpesParaMatarConLoMedido is not <= GolpesQueSeBanca;

    /// <summary>
    /// ¿DEJA DE LANZARLE? Después de <see cref="LanzadosEnVanoParaPegar"/> hechizos seguidos que no le cobraron el maná. El
    /// servidor corta sin cobrar todo lo que no sale —sin blanco, fuera de rango, la cadencia—, así que el maná que no baja es
    /// el hechizo que no salió. <c>LanzarAlgo</c> devuelve true por haber MANDADO los paquetes y arriba hay un <c>continue</c>:
    /// sin esto el bot no llegaba nunca a pegar con el arma. Visto en `pelea_a`: un Nigromante con 79 de maná en (13,8) del
    /// mapa 19, la fila de al lado del borde, siete minutos con el maná clavado y tomando pociones mientras lo mordía un Lobo.
    /// </summary>
    public static bool DejaDeLanzarle(int lanzadosEnVano) => lanzadosEnVano >= LanzadosEnVanoParaPegar;

    private const int LanzadosEnVanoParaPegar = 3;

    /// <summary>
    /// LAS CRIATURAS QUE NO PUEDE LASTIMAR (<see cref="NoLaVaAMatar"/>), con el arma y el nivel con que lo intentó: con otra arma o
    /// en otro nivel el golpe cambia y se vuelve a probar. Lo anotado no es presa (<see cref="EsPresa"/>) y se esquiva.
    /// </summary>
    private readonly Dictionary<short, (short Arma, int Nivel)> _noLaLastima = new();

    /// <summary>Con qué pelea ahora: el arma en la mano y el nivel. Se toma en cada vuelta del ciclo.</summary>
    private (short Arma, int Nivel) _conQuePelea;

    /// <summary>¿Pelea sin magia? Se toma en cada vuelta del ciclo, con <see cref="_conQuePelea"/>. Ver <see cref="NoLaLastima"/>.</summary>
    private bool _sinMagia;

    /// <summary>Lo que sabe de su golpe: ver <see cref="GolpeMedido"/>.</summary>
    private readonly GolpeMedido _golpe = new();

    /// <summary>
    /// ¿NO LA PUEDE LASTIMAR? Lo anotado peleando con ella (<see cref="_noLaLastima"/>), o LO QUE YA SE VE CON SUS GOLPES
    /// (<see cref="GolpeMedido"/>) contra la defensa y la vida de su ficha. Lo segundo, sólo con lo hostil que pega —un guardia o un
    /// mercader de defensa alta no se esquivan— y sin magia: el que la tiene mata con hechizos lo que con el arma no lastima.
    ///
    /// <para>Lo anotado se olvida al subir de nivel, y así murió Lira, Ladrona de nivel 12 con la Daga +1, en `early24` y en `early31`
    /// (01/10): fue al 24 por la experiencia del Esqueleto Guerrero (defensa 19, 200 de vida), lo dejó a los diez golpes, subió de
    /// nivel ahí mismo, lo volvió a pelear y murió rodeada. Con esa daga su golpe va de 18 a 24 antes de la defensa: le saca un
    /// promedio de 2 por golpe que entra.</para>
    /// </summary>
    private bool NoLaLastima(short ficha) =>
        (_noLaLastima.TryGetValue(ficha, out var con) && con == _conQuePelea)
        || (_sinMagia && _entorno.Datos.Npc(ficha) is { Hostile: true, Attackable: true, MaxHit: > 0 } n
            && _golpe.NoLaVaALastimar(_conQuePelea.Arma, n.Def, n.MaxHp));

    /// <summary>
    /// LO QUE SABE DE SU GOLPE: de los últimos <see cref="GolpesQueRecuerda"/> golpes que dio con el arma que tiene en la mano, cuántos
    /// entraron y lo que sacó cada uno MÁS la defensa de lo que le pegaba, que es su golpe antes de la defensa: el original se la
    /// resta sin piso (SistemaCombate.bas:465). Con eso juzga una pelea antes de empezarla, con la cuenta de la pelea
    /// (<see cref="NoLaVaAMatar"/>) sobre lo que esos golpes le habrían sacado a otra defensa. Con otra arma empieza de cero; al subir
    /// de nivel el golpe crece de a poco, y la ventana lo sigue.
    /// </summary>
    public sealed class GolpeMedido
    {
        private readonly Queue<(int Golpes, int Entraron, int Crudo)> _ultimos = new();
        private int _golpes, _entraron, _crudo;
        private short _arma = -1;

        /// <summary>Lo que resolvió el servidor de los golpes que dio con <paramref name="arma"/> a algo de esa defensa.</summary>
        public void Anotar(short arma, int golpes, int entraron, int dano, int defensa)
        {
            if (arma != _arma)
            {
                _ultimos.Clear();
                _golpes = _entraron = _crudo = 0;
                _arma = arma;
            }
            if (golpes <= 0) return;
            int crudo = dano + entraron * defensa;
            _ultimos.Enqueue((golpes, entraron, crudo));
            _golpes += golpes;
            _entraron += entraron;
            _crudo += crudo;
            while (_golpes - _ultimos.Peek().Golpes >= GolpesQueRecuerda)
            {
                var (g, e, c) = _ultimos.Dequeue();
                _golpes -= g;
                _entraron -= e;
                _crudo -= c;
            }
        }

        /// <summary>¿Con esa arma, a algo de esa defensa y esa vida no la mata? Con otra arma, con menos de
        /// <see cref="GolpesParaJuzgar"/> golpes o sin ninguno que entró (ver <see cref="NoLaVaAMatar"/>), no se juzga.</summary>
        public bool NoLaVaALastimar(short arma, int defensa, int vida) =>
            arma == _arma && NoLaVaAMatar(_golpes, _entraron, _crudo - _entraron * defensa, vida);

        /// <summary>En cuántos golpes, contando los que erra, mata con esa arma a algo de esa defensa y esa vida; <see cref="int.MaxValue"/>
        /// si no le saca nada, y null si no se sabe (otra arma, menos de <see cref="GolpesParaJuzgar"/> golpes o ninguno que entró).</summary>
        public int? GolpesParaMatar(short arma, int defensa, int vida)
        {
            if (arma != _arma || _golpes < GolpesParaJuzgar || _entraron == 0) return null;
            long dano = _crudo - (long)_entraron * defensa;
            return dano <= 0 ? int.MaxValue : (int)Math.Min(int.MaxValue, ((long)vida * _golpes + dano - 1) / dano);
        }

        /// <summary>Lo que saca un golpe con esa arma a algo de esa defensa, en promedio y contando los que erra; null si no se sabe
        /// (otra arma o menos de <see cref="GolpesParaJuzgar"/> golpes).</summary>
        public double? DanoPorGolpe(short arma, int defensa) =>
            arma != _arma || _golpes < GolpesParaJuzgar ? null : (_crudo - (double)_entraron * defensa) / _golpes;
    }

    /// <summary>
    /// LO QUE SABE DE SUS HECHIZOS DE DAÑO: de los últimos <see cref="LanzamientosQueRecuerda"/> lanzamientos de cada uno que le costaron
    /// maná, lo que sacaron. Es el mismo número sobre la cabeza que el del golpe (el modo 2 de <c>ChatOverHeadLocale</c>), así que se
    /// toma apenas se lanza: si no, se sumaba al golpe siguiente.
    /// </summary>
    public sealed class HechizoMedido
    {
        private readonly Dictionary<short, Queue<int>> _ultimos = new();

        public void Anotar(short hechizo, int dano)
        {
            if (!_ultimos.TryGetValue(hechizo, out var cola)) _ultimos[hechizo] = cola = new Queue<int>();
            cola.Enqueue(dano);
            while (cola.Count > LanzamientosQueRecuerda) cola.Dequeue();
        }

        /// <summary>Lo que saca un lanzamiento de ese hechizo, en promedio; null con menos de <see cref="LanzamientosParaJuzgar"/>.</summary>
        public double? DanoPorLanzamiento(short hechizo) =>
            _ultimos.TryGetValue(hechizo, out var cola) && cola.Count >= LanzamientosParaJuzgar ? cola.Average() : null;
    }

    private const int LanzamientosQueRecuerda = 20, LanzamientosParaJuzgar = 3;

    /// <summary>Lo que sabe de sus hechizos: ver <see cref="HechizoMedido"/>.</summary>
    private readonly HechizoMedido _hechizosMedidos = new();

    /// <summary>
    /// ¿PEGA CON EL ARMA EN VEZ DE LANZAR? Si su golpe (<paramref name="golpe"/>, ver <see cref="GolpeMedido.DanoPorGolpe"/>) saca al
    /// menos <see cref="ProporcionDelArma"/> de lo que saca el hechizo que lanzaría (<paramref name="hechizo"/>, lo medido, o
    /// <paramref name="hechizoSegunLaFicha"/>, el promedio de su ficha, mientras no se sabe): el golpe no gasta maná, y el hechizo
    /// se paga sentándose a meditar. Sin saber su golpe con el arma que tiene, la prueba: así se sabe.
    ///
    /// <para>Medido en las rondas 68 y 69 (14/10): el que sabía magia peleaba siempre con magia, y los que pegan fuerte se vaciaban
    /// y meditaban. Milo, Paladín de nivel 24 con el Martillo de Guerra, saca unos 97 por golpe contra un Zombi (114 al 85 %) y lanzaba
    /// el Misil Mágico, que le saca 40 por 40 de maná: 1,2 muertes por minuto contra 2,2 de Osmar y 1,8 de Quim, de vida y nivel
    /// parecidos, en el mismo 13. Lo mismo Elmo, Kael y Juana. A los magos (Bruma, Rufo), Hilda y Nadia el arma les saca menos que el
    /// hechizo: siguen lanzando.</para>
    /// </summary>
    public static bool PegaConElArma(double? golpe, double? hechizo, int hechizoSegunLaFicha) =>
        golpe is not { } g || g >= (hechizo ?? hechizoSegunLaFicha) * ProporcionDelArma;

    /// <summary>Cuánto de lo que saca el hechizo le alcanza al golpe para preferir el arma: ver <see cref="PegaConElArma"/>.</summary>
    public const double ProporcionDelArma = 0.8;

    /// <summary>
    /// ¿SE LA SACA DE ENCIMA AUNQUE NO SEA PRESA? Si con sus golpes la mata en <see cref="GolpesParaSacarselaDeEncima"/> o menos
    /// (<see cref="GolpeMedido.GolpesParaMatar"/>), tiene pociones y no es de las que lo matan de pocos golpes (<see cref="EsPeligroso"/>).
    /// Es lo del hueco que se mata rápido: lo que le pega se lo saca de encima en vez de dejarse morder o de irse del mapa.
    ///
    /// <para>EL AUTOR (01/10): "a un lobo de mierda debería matarlo un bot ya con cierto nivel". Para un bot de 55 a 89 de vida el
    /// Lobo (golpe 18, 75 de vida) era del hueco: no lo cazaba, y en la cuna lo dejaba morder sin devolverle el golpe —un Paladín
    /// de nivel 9 con 82 de vida—; en un mapa inseguro se iba. Eso es de nivel 5 a 8 para los que pelean y hasta el 12 para los
    /// que no. Lo que quedaba del hueco por los Zombies del 13 (golpe 25-30, 320 de vida), que los bots de 107 y 122 de vida no
    /// mataban, sigue igual: con esos golpes no los matan en veinte.</para>
    /// </summary>
    public static bool SeLaSacaDeEncima(int? golpesParaMatarla, bool conPociones, bool esPeligrosa) =>
        conPociones && !esPeligrosa && golpesParaMatarla is <= GolpesParaSacarselaDeEncima;

    /// <summary>Hasta cuántos golpes, contando los que erra, se pelea con lo que le pega sin ser presa: ver <see cref="SeLaSacaDeEncima"/>.</summary>
    public const int GolpesParaSacarselaDeEncima = 20;

    /// <summary><see cref="SeLaSacaDeEncima"/> para este bot: sólo sin magia, que es lo que mide <see cref="GolpeMedido"/>, y con lo hostil
    /// que pega.</summary>
    private bool LaMataRapido(short ficha, int vida, int nivel, bool conPociones, bool curaVeneno) =>
        _sinMagia && _entorno.Datos.Npc(ficha) is { Hostile: true, Attackable: true, MaxHit: > 0 } n
        && SeLaSacaDeEncima(_golpe.GolpesParaMatar(_conQuePelea.Arma, n.Def, n.MaxHp), conPociones,
                            EsPeligroso(ficha, vida, nivel, conPociones, curaVeneno));

    /// <summary>
    /// LO QUE RINDE UNA PRESA POR EL TIEMPO QUE CUESTA: su experiencia (<paramref name="experiencia"/>) sobre los pasos hasta ella más
    /// los golpes para matarla (<paramref name="golpes"/>, contando los que erra), cada golpe como <see cref="PasosPorGolpe"/> pasos, y
    /// <see cref="PasosDeMas"/> por levantar el botín y volver a mirar.
    ///
    /// <para>Medido en las rondas 68 y 69 (14/10): el bot elegía lo que paga más cercano, y en el 13 hay doce Zombis (295 de
    /// experiencia, 320 de vida) y doce Esqueletos (66): por la experiencia de cada muerte, Quim mataba un tercio de Esqueletos, y Elmo
    /// casi dos tercios. Un golpe dura lo que cuatro o cinco pasos (de 1,1 a 1,7 s contra unos 0,3).</para>
    /// </summary>
    public static double RindeLaPresa(int experiencia, int pasos, int golpes) =>
        experiencia / (double)(pasos + golpes * PasosPorGolpe + PasosDeMas);

    public static int RecompensaDePresa(NpcInfo? n, int nivel) =>
        n is null ? 0 : (int)(nivel >= Leveling.MaxLevel ? n.GiveGld : n.GiveExp);

    private static int AvanceDeCaza(SentidosDelBot s) => s.Nivel >= Leveling.MaxLevel ? s.CriaturasMatadas : s.Experiencia;

    private const int PasosPorGolpe = 4, PasosDeMas = 6;

    /// <summary><see cref="RindeLaPresa"/> para este bot: los golpes, con lo medido de su arma (<see cref="GolpeMedido.GolpesParaMatar"/>);
    /// mientras no se sabe, como si sacara <see cref="GolpeSinMedir"/> por golpe.</summary>
    private double RindeEstaPresa(SentidosDelBot sentidos, short ficha, int pasos, bool paraEntrenar = false)
    {
        if (_entorno.Datos.Npc(ficha) is not { } n) return 0;
        int golpes = _golpe.GolpesParaMatar(ArmaEnLaMano(sentidos), n.Def, n.MaxHp) ?? Math.Max(1, n.MaxHp / GolpeSinMedir);
        int recompensa = paraEntrenar ? (int)n.GiveExp : RecompensaDePresa(n, sentidos.Nivel);
        return RindeLaPresa(recompensa, pasos, Math.Min(golpes, 100));
    }

    private const int GolpeSinMedir = 30;

    /// <summary>Cuántos golpes recuerda <see cref="GolpeMedido"/>: los de unas pocas peleas.</summary>
    public const int GolpesQueRecuerda = 40;

    /// <summary>El arma o los nudillos que tiene puestos, o 0.</summary>
    private short ArmaEnLaMano(SentidosDelBot s)
    {
        foreach (byte ranura in s.RanurasOcupadas())
            if (s.EstaPuesto(ranura) && _entorno.Datos.Obj(s.QueHayEn(ranura)) is { } o && (o.IsWeapon || o.IsKnuckles)) return o.Index;
        return 0;
    }

    /// <summary>
    /// EL ARMA EN LA MANO PARA PELEAR: sin arma ni nudillos puestos y con una que puede usar en la mochila, se la pone antes del
    /// primer golpe. Ponerse el equipo (<see cref="Equiparse"/>) va en el ciclo DESPUÉS de pelear con lo que le pega, así que la
    /// pelea que empieza apenas se queda sin nada que pegue en la mano —al graduarse el servidor se lleva el arma de novato, y el
    /// que trabaja tiene puesta la herramienta (el Hacha, el Piquete, las Tijeras, el Costurero, la Olla), que no es un arma—
    /// arranca sin el arma. Medido en `alto40` y `alto42` (02/10), los dos recién graduados: Gonzo, ya sin el arco de novato, empezó
    /// una pelea con un Esqueleto guerrero con la Spatha en la mochila, y Rufo una con un Gallo Salvaje con la Daga +1 guardada. El
    /// que tira con arco se arregla con lo suyo. Devuelve si lo pidió.
    /// </summary>
    private bool PonerseElArmaParaPelear(TransporteDeBot transporte, SentidosDelBot sentidos)
    {
        RevisarElEquipoPedido(sentidos);
        return Environment.TickCount64 >= _proximoEquipo && SuArcoYSusFlechas(sentidos) is null && ArmaEnLaMano(sentidos) == 0
               && (MejorParaPoner(sentidos, EsArma) ?? MejorParaPoner(sentidos, o => o.IsKnuckles)) is { } ranura
               && PedirQueSePonga(transporte, sentidos, ranura);
    }

    /// <summary>Ir hasta la presa y pegarle hasta que muera, se pierda de vista, o convenga irse. Devuelve
    /// false sólo si se cayó la conexión. Con <paramref name="aGente"/> la presa es una persona (ver <c>Bots.Armadas.cs</c>): no se
    /// aprende nada de su ficha, y la pelea tiene un tope de tiempo y de golpes sin respuesta.</summary>
    private Task<bool> CazarAsync(TransporteDeBot transporte, SentidosDelBot sentidos, short presa,
                                  Task cerrada, CancellationToken ct, bool aGente = false) =>
        PelearAsync(transporte, sentidos, presa, cerrada, ct, aGente);

    private async Task<bool> PelearAsync(TransporteDeBot transporte, SentidosDelBot sentidos, short presa,
                                         Task cerrada, CancellationToken ct, bool aGente, Func<bool>? cortaSi = null)
    {
        if (sentidos.Donde(presa) is not { } original) return true;
        bool SigueSiendoLaPresa(SentidosDelBot.Visible v) => v.EsNpc == original.EsNpc
            && (v.EsNpc ? v.FichaNpc == original.FichaNpc : string.Equals(v.Nombre, original.Nombre, StringComparison.OrdinalIgnoreCase))
            && (!aGente || (!v.EsNpc && !v.Muerto && EsBlanco(sentidos.MiEstado, v.Estado, Agresivo, _entorno.Ini.AtacarAliadoVuelveCriminal)));
        bool InterrumpeLaCazaPorPvp() => !aGente
            && (sentidos.AgresorReciente(LePeganHaceMs) is not null || RivalQueInterrumpeCaza(sentidos) is not null);
        int mapaDeLaPelea = sentidos.Mapa;
        long hasta = aGente ? Environment.TickCount64 + PeleaConGenteMaxMs : long.MaxValue;
        int sinRespuesta = 0;
        int pasosGastados = 0;
        bool rodeando = false;
        // LO QUE LE VA SACANDO, para no quedarse peleando con lo que no puede matar (`NoLaVaAMatar`). Lo de antes no cuenta.
        sentidos.TomarLoQuePego();
        int golpes = 0, entraron = 0, sacado = 0;
        // Y LOS HECHIZOS QUE NO SALEN, para pasar al arma (`DejaDeLanzarle`).
        int lanzadosEnVano = 0;
        _alcancesDelMago = 0;
        _magoSeAlejo = false;
        // EL GOLPE DEL COMBO DEL CLÉRIGO: la vuelta que sigue lanza, y el próximo golpe espera lo de siempre. Ver `SeArrimaConElCombo`.
        long? golpeDelCombo = null;
        // EL MAGO Y EL CLÉRIGO MIRAN CON QUIÉN SE METIERON, si no lo saben: la ficha llega enseguida y la vuelta que sigue decide si
        // siguen (ver `SeAnimaContra`).
        if (aGente && VidaParaSeguirPeleandoDe(_clase) is not null && sentidos.FichaDe(presa, NivelVistoMs) is null)
            MirarA(transporte, sentidos, presa);
        // EL GUERRERO SE TOMA LA VERDE Y LA AMARILLA antes de pelear con gente: ver `TomarLasDeAtributoAsync`.
        if (aGente) await TomarLasDeAtributoAsync(transporte, sentidos, ct);
        while (!ct.IsCancellationRequested && !cerrada.IsCompleted && sentidos.Vivo)
        {
            if (sentidos.Mapa != mapaDeLaPelea) return true;
            // Se murió, se fue de la vista, o alguien más se la llevó: no hay a quién pegarle.
            if (sentidos.Donde(presa) is not { } quien || !SigueSiendoLaPresa(quien))
            {
                if (!aGente && sentidos.Nivel >= Leveling.MaxLevel) PedirLaFicha(transporte, ya: true);
                return true;
            }
            // Y PELEANDO TAMBIÉN CONTESTA: ver `Charlar`.
            Charlar(transporte, sentidos);
            if (cortaSi?.Invoke() == true) return true;
            if (InterrumpeLaCazaPorPvp()) return true;
            // CON GENTE, HASTA UN RATO Y MIENTRAS EL SERVIDOR CONTESTE: ver `PeleaConGenteMaxMs` y `GolpesSinRespuestaConGente`.
            if (aGente && (Environment.TickCount64 > hasta || sinRespuesta >= GolpesSinRespuestaConGente)) return true;
            // Y LA DEJA SI RESULTA QUE NO LE CONVIENE: se repliega en la vuelta del ciclo. Ver `SeAnimaContra`.
            if (aGente && !LeConvienePelearCon(sentidos, presa)) return true;
            if (aGente && DejaLaPelea(sentidos, presa)) return true;
            // SI SE LE ARRIMA LO QUE LO MATA, DEJA LA PELEA: ver `LoPeligrosoEstaATiro`. La vuelta del ciclo se cura y huye. Va antes
            // que curarse peleando, que con eso pegándole se repite sin llegar nunca acá: medido en `alto23` (02/10), Elmo, nivel 14,
            // peleando en el 208 con el Señor de las sombras ya encima, se curó con magia tres veces seguidas, del 29 al 34 %, y murió
            // sin dejar la pelea.
            if (LoPeligrosoEstaATiro(sentidos.Posicion, LoQueLoMataALaVista(sentidos))) return true;
            // LA POCIÓN SE TOMA PELEANDO. Es lo que hace cualquiera —se toma y se sigue— y no salir del ciclo
            // para curarse es la diferencia entre aguantar la pelea y llegar al 35 % con la criatura encima:
            // medido, sacar esto de acá dejaba un muerto cada ocho bots en diez minutos.
            bool seCuido = false;
            if (sentidos.Salud < TomaPocion)
            {
                // Como en el ciclo principal, curarse no consume toda la decisión: si el daño mantiene la vida
                // baja, todavía debe devolver el golpe o retirarse. Todo pudo cambiar durante la espera.
                seCuido = await CuidarseAsync(transporte, sentidos, ct);
                if (ct.IsCancellationRequested || cerrada.IsCompleted || !sentidos.Vivo) break;
                if (sentidos.Mapa != mapaDeLaPelea || sentidos.Donde(presa) is not { } actual || !SigueSiendoLaPresa(actual)) return true;
                quien = actual;
                if (LoPeligrosoEstaATiro(sentidos.Posicion, LoQueLoMataALaVista(sentidos))) return true;
            }
            // Con la vida o la energía abajo igual se corta: si no hay pociones, o no alcanzan, hay que irse.
            // SALVO QUE ESPERAR NO DEVUELVA LA ENERGÍA: con el hambre o la sed en cero el servidor no la recupera, así
            // que alejarse por tenerla baja dejaba al bot sin pelear para siempre, y sin pelear no hay botín con qué
            // pagar el agua. Medido: un bot con 20 de 130 de energía, la sed en cero y dos monedas, veinte minutos
            // sin matar una criatura. Mientras le quede algo, pelea con lo que tiene.
            bool noVaARegenerar = sentidos.ConHambre || sentidos.ConSed;
            if (sentidos.Salud < SeRetira || (sentidos.Fuelle < FuelleMinimo && !noVaARegenerar) || sentidos.Fuelle <= 0)
                return await AlejarseAsync(transporte, sentidos, quien, cerrada, ct);

            // El arma también se repone si lo desarmaron en medio de la pelea. Primero se atendieron la vida
            // y la huida; sin confirmación no se queda equipando sin devolver un golpe.
            if (PonerseElArmaParaPelear(transporte, sentidos))
            {
                await Task.Delay(_rng.Next(400, 900), ct);
                if (ct.IsCancellationRequested || cerrada.IsCompleted || !sentidos.Vivo) break;
                if (sentidos.Mapa != mapaDeLaPelea || sentidos.Donde(presa) is not { } trasElEquipo || !SigueSiendoLaPresa(trasElEquipo)) return true;
                quien = trasElEquipo;
                if (LoPeligrosoEstaATiro(sentidos.Posicion, LoQueLoMataALaVista(sentidos))) return true;
                if (sentidos.Salud < TomaPocion) continue;
                bool noRegeneraTrasEquiparse = sentidos.ConHambre || sentidos.ConSed;
                if ((sentidos.Fuelle < FuelleMinimo && !noRegeneraTrasEquiparse) || sentidos.Fuelle <= 0)
                    return await AlejarseAsync(transporte, sentidos, quien, cerrada, ct);
            }

            int? defensaParaElArma = aGente ? null : _entorno.Datos.Npc(quien.FichaNpc)?.Def ?? 0;
            var antesDeReponer = sentidos.Posicion;
            // UNA azul para volver a castear, sin reemplazar una cura ni la retirada y sin sentarse a meditar.
            // Después sigue decidiendo: si el servidor no la confirmó, todavía puede devolver el golpe.
            if (!seCuido && sentidos.Salud >= TomaPocion
                && Math.Abs(quien.X - antesDeReponer.X) <= AlcanceHechizoX && Math.Abs(quien.Y - antesDeReponer.Y) <= AlcanceHechizoY
                && !DejaDeLanzarle(lanzadosEnVano) && sentidos.CuantoTiene(EsPocionDeMana) > 0
                && LeFaltaManaParaHacerDano(sentidos, quien, defensaParaElArma)
                && Usar(transporte, sentidos, o => o is { IsPotion: true, SubType: 4 }))
            {
                await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
                if (ct.IsCancellationRequested || cerrada.IsCompleted || !sentidos.Vivo) break;
                if (sentidos.Mapa != mapaDeLaPelea || sentidos.Donde(presa) is not { } trasLaAzul || !SigueSiendoLaPresa(trasLaAzul)) return true;
                quien = trasLaAzul;
                if (LoPeligrosoEstaATiro(sentidos.Posicion, LoQueLoMataALaVista(sentidos))) return true;
                if (sentidos.Salud < TomaPocion) continue; // La siguiente decisión atiende la vida antes que el ataque.
                bool noRegeneraAhora = sentidos.ConHambre || sentidos.ConSed;
                if ((sentidos.Fuelle < FuelleMinimo && !noRegeneraAhora) || sentidos.Fuelle <= 0)
                    return await AlejarseAsync(transporte, sentidos, quien, cerrada, ct);
            }

            var (x, y) = sentidos.Posicion;
            if (InterrumpeLaCazaPorPvp()) return true;
            if (cortaSi is not null)
            {
                Charlar(transporte, sentidos);
                if (cortaSi()) return true;
                if (_acompana is { } grupo && sentidos.PersonaLlamada(grupo.Quien) is { } companera
                    && CurarACompanero(transporte, sentidos, companera))
                {
                    await Task.Delay(UnPaso(), ct);
                    continue;
                }
            }
            int dx = quien.X - x, dy = quien.Y - y;
            int pasos = Math.Abs(dx) + Math.Abs(dy);

            // EL QUE SABE MAGIA PELEA CON MAGIA, y de lejos. Es lo que hace distinto a un mago de un guerrero
            // visto desde afuera, y sin esto todas las clases peleaban igual: acercarse y pegar.
            int manaAntes = sentidos.ManaEnPuntos;
            // EL MAGO NO SE DEJA ALCANZAR: se aleja o inmoviliza a la que lo alcanza. Ver `MagoTomaDistanciaAsync`.
            if (await MagoTomaDistanciaAsync(transporte, sentidos, presa, quien, pasos, ct, cortaSi)) continue;
            // CON GENTE, PRIMERO LA DEJA QUIETA si está a más de un paso: ver `QuietarA`. Lo que la cuenta quieta es `SigueQuieta`.
            if (aGente && pasos > 1 && Math.Abs(dx) <= AlcanceHechizoX && Math.Abs(dy) <= AlcanceHechizoY
                && !SigueQuieta(_quieta, presa, quien.X, quien.Y, Environment.TickCount64) && QuietarA(transporte, sentidos, quien))
            {
                // La espera del hechizo se camina (ver `EsperarElHechizoCaminandoAsync`), y para eso la da por quieta desde que lo lanzó:
                // si se movió, `SigueQuieta` ya no la cuenta, y si al final el servidor no cobró, se reintenta como siempre.
                _quieta = (presa, QuietaHasta(Environment.TickCount64, cobro: true), quien.X, quien.Y);
                await EsperarElHechizoCaminandoAsync(transporte, sentidos, presa, aGente, _rng.Next(GolpeMinMs, GolpeMaxMs), ct, cortaSi);
                if (sentidos.ManaEnPuntos >= manaAntes)
                    _quieta = (presa, QuietaHasta(Environment.TickCount64, cobro: false), quien.X, quien.Y);
                continue;
            }
            // EL CLÉRIGO SE ARRIMA A LA QUE QUIETÓ Y PEGA: lanza sólo después de pegar, en el combo. Ver `SeArrimaConElCombo`.
            bool seArrima = aGente && SeArrimaConElCombo(_clase, ConArmaQuePega(sentidos), pasos,
                                                       SigueQuieta(_quieta, presa, quien.X, quien.Y, Environment.TickCount64));
            bool tocaElHechizo = golpeDelCombo is not null;
            // SALVO QUE SU ARMA SAQUE CASI LO MISMO: ver `PegaConElArma`. Con la gente, como siempre.
            if ((!seArrima || tocaElHechizo) && Math.Abs(dx) <= AlcanceHechizoX && Math.Abs(dy) <= AlcanceHechizoY
                && !DejaDeLanzarle(lanzadosEnVano) && LanzarAlgo(transporte, sentidos, quien, defensaParaElArma))
            {
                short? lanzado = _ultimoCasteo?.Hechizo;
                // En el combo, la vuelta entera (golpe y hechizo) dura lo de un golpe: ver `ComboMinMs`.
                int espera = _rng.Next(GolpeMinMs, GolpeMaxMs);
                if (golpeDelCombo is { } golpe) espera = Math.Max(0, espera - (int)(Environment.TickCount64 - golpe));
                golpeDelCombo = null;
                // Y LA ESPERA SE CAMINA: ver `EsperarElHechizoCaminandoAsync`.
                await EsperarElHechizoCaminandoAsync(transporte, sentidos, presa, aGente, espera, ct, cortaSi);
                lanzadosEnVano = sentidos.ManaEnPuntos < manaAntes ? 0 : lanzadosEnVano + 1;
                // LO QUE SACÓ EL HECHIZO, aparte del golpe: ver `HechizoMedido`.
                var (_, _, sacoElHechizo) = sentidos.TomarLoQuePego();
                if (!aGente && lanzado is { } hechizoLanzado && sentidos.ManaEnPuntos < manaAntes)
                    _hechizosMedidos.Anotar(hechizoLanzado, sacoElHechizo);
                continue;
            }

            // EL QUE TIRA CON ARCO, DE LEJOS: ver `TiraConArco`.
            bool tira = Math.Abs(dx) <= AlcanceArcoX && Math.Abs(dy) <= AlcanceArcoY && ConElArcoListo(sentidos);
            if (tira && cortaSi is not null)
            {
                if (await TomarDistanciaConArcoAsync(transporte, sentidos, quien, ct, cortaSi)) continue;
                if (cortaSi()) return true;
            }
            // Y CON EL ARCO PUESTO SIN PODER TIRAR, TAMPOCO PEGA: el servidor no deja pegar con el arco (ver `EsArma`). Se aleja hasta
            // que vuelva la energía del tiro.
            if (!tira && pasos == 1 && ArmaQueNoPegaPuesta(sentidos, _entorno.Datos) is not null)
                return await AlejarseAsync(transporte, sentidos, quien, cerrada, ct);
            if (tira || pasos == 1)
            {
                // SIN HECHIZO PARA EL COMBO, el golpe espera lo de siempre.
                if (golpeDelCombo is { } anterior)
                {
                    golpeDelCombo = null;
                    int falta = GolpeMinMs - (int)(Environment.TickCount64 - anterior);
                    if (falta > 0) { await Task.Delay(falta, ct); continue; }
                }
                if (tira)
                {
                    if (!Disparar(transporte, quien.X, quien.Y)) return false;
                }
                else
                {
                    // Pegado y de frente: mirar y pegar. El golpe resuelve contra la baldosa que el atacante MIRA
                    // (VB6 UsuarioAtaca), así que sin girar primero se le pega al aire.
                    byte rumbo = SentidosDelBot.RumboHacia(dx, dy);
                    if (!transporte.Mandar(Paquete(ClientPacketId.ChangeHeading, w => w.WriteByte(rumbo)))) return false;
                    if (!transporte.Mandar(Paquete(ClientPacketId.attack, _ => { }))) return false;
                }
                bool combo = !tira && seArrima && sentidos.UsaMana;
                long pego = Environment.TickCount64;
                await Task.Delay(tira ? _rng.Next(TiroMinMs, TiroMaxMs) : combo ? _rng.Next(ComboMinMs, ComboMaxMs) : _rng.Next(GolpeMinMs, GolpeMaxMs), ct);
                var (g, e, d) = sentidos.TomarLoQuePego();
                golpes += g;
                entraron += e;
                sacado += d;
                if (combo) golpeDelCombo = pego;
                if (aGente) { sinRespuesta = g > 0 ? 0 : sinRespuesta + 1; continue; }
                // Y LO QUE APRENDE DE SU GOLPE: ver `GolpeMedido`.
                var ficha = _entorno.Datos.Npc(quien.FichaNpc);
                _golpe.Anotar(ArmaEnLaMano(sentidos), g, e, d, ficha?.Def ?? 0);
                // Y SE DEJA SÓLO SI LO MEDIDO TAMPOCO DICE QUE LA MATA: ver `LaDejaPorImposible`.
                if (LaDejaPorImposible(golpes, entraron, sacado, ficha?.MaxHp ?? 0,
                                       _golpe.GolpesParaMatar(ArmaEnLaMano(sentidos), ficha?.Def ?? 0, ficha?.MaxHp ?? 0)))
                {
                    _conQuePelea = (ArmaEnLaMano(sentidos), sentidos.Nivel);
                    _noLaLastima[quien.FichaNpc] = _conQuePelea;
                    return await AlejarseAsync(transporte, sentidos, quien, cerrada, ct);
                }
                continue;
            }

            // PARALIZADO NO LLEGA: se saca la parálisis antes de caminar. Ver `RemoverseLaParalisis`.
            if (RemoverseLaParalisis(transporte, sentidos)) { await Task.Delay(_rng.Next(GolpeMinMs, GolpeMaxMs), ct); continue; }
            // A UNA PERSONA LA PERSIGUE HASTA ALCANZARLA O HASTA QUE SE META EN UNA ZONA SEGURA (pedido del tester, 25/11): "que los bots
            // que quieren pelear persigan a sus enemigos hasta alcanzarlos o lleguen a una zona segura ellos". Sin el radio de caza, y con
            // un tope de pasos mucho más largo que el de una criatura (`PacienciaConGente`), sólo para no empujar una pared para siempre.
            if (aGente && _entorno.Datos.IsSafeZone(sentidos.Mapa, quien.X, quien.Y)) return true;
            if ((!aGente && pasos > RadioDeCaza) || ++pasosGastados > (aGente ? PacienciaConGente : PacienciaPersiguiendo)) return true;

            if (PasoDeCaza(_entorno.Mapas, sentidos.Mapa, (x, y), (quien.X, quien.Y), _pasoTrabado, rodeando,
                           sentidos.BaldosasOcupadas()) is not { } acercarse)
            { NoSeLlegaA(presa); return true; }
            rodeando = acercarse.Rodeando;
            // NI PERSIGUIENDO SE METE A LA VISTA DE LO PELIGROSO: ver `EntraALaVistaDelPeligro`. Esa presa se deja un rato, como la
            // que no se alcanza, para no volver a elegirla en la vuelta siguiente.
            if (EntraALaVistaDelPeligro((x, y), acercarse.Paso, PeligrosALaVista(sentidos))) { NoSeLlegaA(presa); return true; }
            if (await UnPasoHaciaAsync(transporte, sentidos, acercarse.Paso.X - x, acercarse.Paso.Y - y, ct, cortaSi: cortaSi) is var r && r != Paso.Dado)
                return r != Paso.SinConexion || (cortaSi?.Invoke() == true && !cerrada.IsCompleted && !ct.IsCancellationRequested);
        }
        return !cerrada.IsCompleted;
    }

    /// <summary>
    /// CÓMO SE ACERCA A LA PRESA: la baldosa del próximo paso, y si de acá en más va rodeando. Mientras el paso codicioso avance se
    /// usa ése, que es como camina cualquiera; apenas choca contra algo se pasa al camino del navegante y ya no se vuelve, porque lo
    /// que frenó un paso es una pared y va a seguir estando. <c>null</c> = ni rodeando hay camino.
    ///
    /// <para>El paso codicioso solo prueba el otro eje, así que con algo grande en el medio el bot rebota contra la misma pared hasta
    /// gastar la paciencia, y la vuelta siguiente elige LA MISMA presa y empieza de nuevo. Medido en `verdad1`: un bot quince minutos
    /// entre (49,67) y (53,67) de la cuna, eligiendo un Murciélago a once baldosas en línea recta —dieciséis por camino, con el
    /// edificio de la tienda de comidas en el medio— y terminó la corrida en nivel 1 con seis criaturas.</para>
    /// </summary>
    public static ((byte X, byte Y) Paso, bool Rodeando)? PasoDeCaza(Navegante mapas, int mapa, (byte X, byte Y) desde,
                                                                     (byte X, byte Y) presa, bool choco, bool rodeando,
                                                                     IReadOnlySet<(byte X, byte Y)>? ocupadas = null)
    {
        if (!choco && !rodeando)
        {
            var (dx, dy) = SentidosDelBot.Paso(SentidosDelBot.RumboHacia(presa.X - desde.X, presa.Y - desde.Y));
            return (((byte)(desde.X + dx), (byte)(desde.Y + dy)), false);
        }
        return mapas.HayComoLlegar(mapa, desde, presa, 1, ocupadas) is { Count: > 0 } camino ? (camino[0], true) : null;
    }

    /// <summary>
    /// LA PRESA A LA QUE NO HAY CAMINO SE DESCARTA UN RATO: si no, sigue siendo la más cercana —<see cref="SentidosDelBot.MasCercano"/>
    /// mide en Manhattan, que no sabe de paredes— y se vuelve a elegir en la vuelta siguiente.
    ///
    /// <para><b>Y son VARIAS.</b> Guardando una sola, con dos criaturas inalcanzables a la vista el bot hace
    /// ping-pong: elige A, no hay camino, la anota; elige B, no hay camino, la anota —y pisa la de A—, así que
    /// vuelve a elegir A. Medido en campo con una sonda por escalón: un Clérigo empezó <b>508 peleas en cuarenta
    /// minutos y 487 terminaron en "sin camino"</b>, repartidas entre DOS criaturas, 244 y 243 veces. Otro bot,
    /// en el mismo mapa y la misma corrida, tuvo una sola de ésas en 67 peleas.</para>
    /// </summary>
    private void NoSeLlegaA(short presa)
    {
        long ahora = Environment.TickCount64;
        // Lo vencido se saca acá: es el único lugar por donde se agrega, y sin esto la lista junta todas las
        // criaturas de la sesión.
        foreach (var vencida in _sinCamino.Where(p => p.Value <= ahora).Select(p => p.Key).ToList())
            _sinCamino.Remove(vencida);
        _sinCamino[presa] = ahora + SinCaminoMs;
    }

    /// <summary>De lo anotado en <see cref="NoSeLlegaA"/>, lo que TODAVÍA está descartado.</summary>
    public static IReadOnlySet<short> SiguenSinCamino(IReadOnlyDictionary<short, long> anotadas, long ahora)
    {
        var vigentes = new HashSet<short>();
        foreach (var (quien, hasta) in anotadas)
            if (ahora < hasta) vigentes.Add(quien);
        return vigentes;
    }

    private readonly Dictionary<short, long> _sinCamino = new();
    private const int SinCaminoMs = 60_000;

    /// <summary>
    /// Tira el hechizo de daño más fuerte que pueda pagar contra ese objetivo. false = no sabe magia, no le
    /// alcanza el maná, o no tiene ninguno de ataque.
    ///
    /// <para>El casteo son DOS paquetes, igual que en el cliente: <c>CastSpell</c> elige la ranura y el
    /// servidor contesta pidiendo el objetivo, y el <c>WorkLeftClick</c> sobre la baldosa lo marca. Mandar
    /// sólo el primero deja el hechizo elegido y nada más — que es exactamente lo que le pasa a un jugador
    /// que aprieta el hechizo y no clickea.</para>
    /// </summary>
    /// <summary>
    /// ¿VALE LA PENA ESE PERGAMINO? Enseña un hechizo que HACE DAÑO o que CURA, y que todavía no sabe.
    ///
    /// <para>Un caster nace con uno solo —el original le da <c>UserHechizos(1) = 2</c> en el alta— y sin comprar
    /// pergaminos se queda con ése para siempre, pegando con el báculo. En la data hay ochenta y cuatro, de
    /// doscientas a tres mil monedas, y siete mercaderes que los venden.</para>
    ///
    /// <para>LA CURA TAMBIÉN: sólo se miraban los de daño, así que el bot mago no aprendía nunca a curarse —lo
    /// primero que compra cualquiera que juega un caster— y se le iban las pociones. Curar Heridas Leves sale 500.
    /// Ver <see cref="CurarseConMagia"/>, que es lo que las usa.</para>
    ///
    /// <para>Y EL QUE PELEA CON GENTE (<paramref name="peleaConGente"/>, ver <c>Bots.Armadas.cs</c>), los de la pelea entre
    /// personas: Remover parálisis, y uno solo de los que dejan quieto (Paralizar o Inmovilizar, <see cref="EsDeQuietar"/>). Los
    /// venden los Hechiceros, de diez mil a setenta y cinco mil monedas: Paralizar e Inmovilizar en los pueblos 20, 59, 184 y 475, y
    /// Remover parálisis en el 20, el 59 y el 184. Ver
    /// <see cref="QuietarA"/> y <see cref="RemoverseLaParalisis"/>, que es lo que los usa.</para>
    /// </summary>
    public static bool ValeLaPenaElPergamino(SpellInfo? hechizo, IReadOnlyList<(byte Ranura, short Hechizo)> yaSabe,
                                             bool peleaConGente = false, bool yaSabeQuietar = false) =>
        hechizo is not null && !yaSabe.Any(x => x.Hechizo == hechizo.Index)
        && (hechizo.SubeHp is 1 or 2
            || (peleaConGente && (hechizo.IsRemoveParalysis || (EsDeQuietar(hechizo) && !yaSabeQuietar))));

    /// <summary>¿Deja quieto al que lo recibe? Paralizar o Inmovilizar: los dos frenan el paso por el mismo rato.</summary>
    public static bool EsDeQuietar(SpellInfo h) => h.IsParalyze || h.IsImmobilize;

    /// <summary>Lo que vale un pergamino en la vitrina para <see cref="ComprarPergaminoAsync"/>: lo que pega o cura y, para los de
    /// la pelea con gente, que no pegan, primero Remover parálisis y después el de quietar.</summary>
    public static int ValorDelPergamino(SpellInfo h) => h.MaxHp > 0 ? h.MaxHp : h.IsRemoveParalysis ? 2 : 1;

    /// <summary>El hechizo que enseña ese objeto si es un pergamino, o null.</summary>
    private SpellInfo? QueEnsena(short obj) =>
        _entorno.Datos.Obj(obj) is { IsPergamino: true } o ? _entorno.Datos.Spell((short)o.HechizoIndex) : null;

    /// <summary>¿Ese pergamino de la vitrina le sirve a este bot? Y si lo puede lanzar: ver <see cref="LoPuedeLanzar"/>. Con la clase
    /// prohibida no: el servidor no deja aprenderlo (decisión del autor del 11/12/2026, el original sólo pedía maná).</summary>
    private bool LeSirveElPergamino(SentidosDelBot sentidos, short obj) =>
        sentidos.UsaMana && _entorno.Datos.Obj(obj) is { } pergamino && !pergamino.ClassForbidden(_clase) && ValeLaPenaElPergamino(QueEnsena(obj), sentidos.Hechizos(), PeleaConGente(sentidos.Nivel), SabeQuietar(sentidos))
        && LoPuedeLanzar(QueEnsena(obj)!, sentidos.EnergiaMaxima, sentidos.ManaMaximo, sentidos.Skill(GameLimits.SkillMagia));

    /// <summary>Para ir a comprar también hace falta espacio en el libro y no llevar ya un pergamino de ese hechizo.</summary>
    private bool LeFaltaElPergamino(SentidosDelBot sentidos, short obj) =>
        sentidos.Hechizos().Count < GameLimits.MaxUserSpells && LeSirveElPergamino(sentidos, obj)
        && QueEnsena(obj) is { } h && sentidos.CuantoTiene(o => QueEnsena(o)?.Index == h.Index) == 0;

    /// <summary>¿Ya sabe Paralizar o Inmovilizar? Con uno alcanza.</summary>
    private bool SabeQuietar(SentidosDelBot sentidos) =>
        sentidos.Hechizos().Any(x => _entorno.Datos.Spell(x.Hechizo) is { } h && EsDeQuietar(h));

    /// <summary>
    /// ¿ESE HECHIZO LO PUEDE LANZAR ALGUNA VEZ? Con la energía y el maná máximos que tiene, sin un anillo que no lleva y con la magia
    /// que pide (si todavía no sabe su magia, eso no se mira): es lo que mira el servidor al lanzar (VB6 PuedeLanzar,
    /// modHechizos.bas:319-344). Elegía el pergamino por lo que pega, y el que más pega de la data es "Te Violo" (el 30, que enseña
    /// el pergamino "Ceguera", el 541, a doscientas mil): diez mil de daño, pero pide mil de energía y magia 100. En los logs de
    /// economía guardados hay 161 compras del 541 (Elmo 88, Milo 55, Juana 16) y ningún bot llega a lanzarlo; Milo gastaba ahí 177
    /// mil y le quedaba para un Mandoble, y la Spatha llegaba en el viaje siguiente (05/10).
    /// </summary>
    public static bool LoPuedeLanzar(SpellInfo hechizo, int energiaMaxima, int manaMaximo, int magia) =>
        hechizo.StaRequerido <= energiaMaxima && hechizo.ManaCost <= manaMaximo && hechizo.Anillo == 0
        && (magia < 0 || hechizo.MinSkill <= magia);

    /// <inheritdoc cref="ValeElViajePorEso"/>
    private bool ValeElViajePorElPergamino(SentidosDelBot sentidos, short obj, double plata) =>
        LeFaltaElPergamino(sentidos, obj) && LoPuedePagar(_entorno.Datos.Obj(obj)?.Value ?? int.MaxValue, plata);

    /// <summary>
    /// APRENDER LO QUE COMPRÓ: usar el pergamino que tenga en la mochila. Devuelve si mandó algo.
    ///
    /// <para>Un intento sin confirmación espera antes de repetirse. La muerte, un cierre o una respuesta tardía no
    /// significan que el pergamino sea imposible; con el libro lleno espera a que llegue una ranura libre.</para>
    /// </summary>
    private async Task<bool> AprenderHechizosAsync(TransporteDeBot transporte, SentidosDelBot sentidos, CancellationToken ct)
    {
        if (!ReferenceEquals(_transporteDelAprendizaje, transporte))
        {
            _noLoAprende.Clear();
            _transporteDelAprendizaje = transporte;
        }
        if (!sentidos.Vivo || ct.IsCancellationRequested || !sentidos.UsaMana
            || sentidos.Hechizos().Count >= GameLimits.MaxUserSpells) return false;
        foreach (byte ranura in sentidos.RanurasOcupadas())
        {
            short obj = sentidos.QueHayEn(ranura);
            if (!LeSirveElPergamino(sentidos, obj)) continue;
            if (_noLoAprende.TryGetValue(obj, out long hasta) && RelojDelAprendizaje() < hasta) continue;
            _noLoAprende.Remove(obj);
            short hechizo = QueEnsena(obj)!.Index;
            int cerrada = 0;
            void AlCerrar(string _) => Interlocked.Exchange(ref cerrada, 1);
            transporte.Cerrado += AlCerrar;
            try
            {
                if (!transporte.Mandar(Paquete(ClientPacketId.UseItem, w => w.WriteByte(ranura)))) return false;
                await Task.Delay(_rng.Next(PocionMinMs, PocionMaxMs), ct);
                if (sentidos.Hechizos().Any(h => h.Hechizo == hechizo)) _noLoAprende.Remove(obj);
                else if (sentidos.Vivo && Volatile.Read(ref cerrada) == 0 && !ct.IsCancellationRequested)
                    _noLoAprende[obj] = RelojDelAprendizaje() + EsperaDelAprendizajeMs;
                return true;
            }
            finally { transporte.Cerrado -= AlCerrar; }
        }
        return false;
    }

    private const int EsperaDelAprendizajeMs = 30_000;
    private readonly Dictionary<short, long> _noLoAprende = new();
    private TransporteDeBot? _transporteDelAprendizaje;
    internal Func<long> RelojDelAprendizaje { get; set; } = () => Environment.TickCount64;

    /// <summary>Los hechizos rechazados explícitamente por falta de Magia. Se vuelven a probar cuando sube esa skill.</summary>
    private readonly HashSet<short> _noLoPuedeLanzar = new();
    private int? _manaAntesDeLaCura;
    private bool _probarPocionDeVida;

    /// <summary>Desde acá vale la pena pasar por el mercader a mirar pergaminos: el más barato de la data vale 200.</summary>
    /// <summary>
    /// ¿EL VIAJE VA SÓLO POR EL PERGAMINO? Cuando el bot castea, NO LE FALTA NADA ESENCIAL, y hay un vendedor al
    /// alcance que tenga uno que le sirva y pueda pagar.
    ///
    /// <para>Las otras dos condiciones no son adorno. Sin <paramref name="soloLeFaltanGustos"/> un caster con hambre
    /// o sin pociones viajaría igual al de pergaminos, que es la regla de <see cref="SoloLeFaltanGustos"/> al revés.
    /// Y sin <paramref name="hayUnoAlAlcance"/>, un caster lejos de cualquier vendedor de pergaminos dejaría de
    /// comprar comida, bebida y equipo — peor que no aprender un hechizo.</para>
    /// </summary>
    public static bool PrimeroElPergamino(bool vaPorHechizo, bool soloLeFaltanGustos, bool hayUnoAlAlcance) =>
        vaPorHechizo && soloLeFaltanGustos && hayUnoAlAlcance;

    /// <summary>
    /// ¿HAY DÓNDE COMPRAR EL PERGAMINO? Alcanza con que exista el MAPA: los vendedores están adentro de
    /// edificios —los del mapa 20, detrás de sus once puertas— y preguntar sólo por los que se alcanzan
    /// CAMINANDO daba siempre que no, así que el bot nunca priorizaba el viaje y se quedaba con el mercader
    /// más cercano, que no vende pergaminos.
    ///
    /// <para>Es la misma decisión que ya se tomó para el viaje al pueblo: con el mercader adentro de un
    /// edificio <c>DondeHay</c> no devuelve nada, pero el mapa sí se encuentra — y una vez ahí el bot prueba
    /// la puerta.</para>
    ///
    /// <para>Medido en una corrida de 45 minutos: el caster salió de compras 35 veces, 7 de ellas queriendo un
    /// hechizo, llegó a 10 mostradores y en NINGUNO había un pergamino que le sirviera; terminó con 17.775
    /// monedas y el único hechizo con el que nació. Contra la data: de los 22 mercaderes a los que llega
    /// caminando desde la cuna, cero venden pergaminos; mapas que atienden y los venden, dos.</para>
    /// </summary>
    public static bool HayDondeComprarElPergamino(bool seLlegaCaminando, bool hayUnMapaQueLosVende) =>
        seLlegaCaminando || hayUnMapaQueLosVende;

    /// <summary>¿El mercader de un mapa con este <c>battleMode</c> le vende a un bot de esta facción? La regla del server
    /// (<see cref="ServerIni.MercaderLeVende"/>); sin ini, la del original.</summary>
    public static bool ElMercaderLeVende(ServerIni? ini, int battleMode, byte faccion) =>
        (ini ?? ComercioDelOriginal).MercaderLeVende(battleMode, faccion);

    private static readonly ServerIni ComercioDelOriginal = new();

    private const int OroParaMirarHechizos = 250;

    /// <summary>
    /// ¿LO PUEDE LANZAR AHORA? El servidor pide maná Y ENERGÍA (<c>p.Stamina &lt; spell.StaRequerido</c>,
    /// PacketDispatcher.cs:10299). El bot miraba sólo el maná, así que elegía hechizos que le rebotaban — y el
    /// rechazo no gasta maná, con lo cual volvía a elegir el mismo en la vuelta siguiente.
    /// </summary>
    public static bool LoPuedeLanzarAhora(SpellInfo? h, int mana, int energia) =>
        h is not null && mana >= h.ManaCost && energia >= h.StaRequerido;

    /// <summary>El Target del protocolo: 1 jugadores, 2 criaturas, 3 ambos, 4 terreno (admite el clic sobre ambos).</summary>
    private static bool AfectaAlBlanco(SpellInfo h, bool esNpc) => h.Target switch
    {
        1 => !esNpc,
        2 => esNpc,
        3 or 4 => true,
        _ => false,
    };

    /// <summary>
    /// ¿SE LO RECHAZÓ POR FALTA DE MAGIA? El servidor pide la skill de Magia antes que nada
    /// (<c>Skills[SkillMagia] &lt; spell.MinSkill</c> → <c>LocaleMsg 221</c>, PacketDispatcher.cs:10298) y ese
    /// <c>return</c> corta antes de cobrar, así que el casteo rechazado no gasta nada y el bot elegía el mismo
    /// hechizo para siempre. Peor: <c>LanzarAlgo</c> devuelve true por haber MANDADO los paquetes y arriba hay
    /// un <c>continue</c>, con lo cual tampoco llegaba a pegar con el arma. No hacía nada.
    ///
    /// <para>Medido: de los 23 pergaminos de daño que venden los mercaderes, el bot ordena por daño y elige el
    /// Misil Mágico (daño 35, maná 40) apenas lo tiene, y ése pide <b>30 de Magia</b>. El bot junta 5 al nacer
    /// y 2 por nivel, o sea que recién a nivel 16 lo puede lanzar — el pergamino, en cambio, lo compra mucho
    /// antes.</para>
    ///
    /// <para>Se compara CUÁNDO: un rechazo posterior al pedido es de ese pedido. Sin mirar el momento, un
    /// rechazo viejo condenaría al hechizo que se pide después.</para>
    /// </summary>
    public static bool SeLoRechazoPorMagia(long cuandoLoPidio, long ultimoRechazo) => cuandoLoPidio > 0 && ultimoRechazo >= cuandoLoPidio;

    /// <summary>
    /// ¿ALGUNA VEZ VA A PODER LANZARLO? Es lo que decide si vale la pena COMPRAR el pergamino: hay hechizos que
    /// piden más energía que el techo del juego, así que no los puede lanzar nadie, nunca.
    ///
    /// <para>Son dos de los ciento trece, y son justo los dos que encabezan el ranking del bot porque ordena por
    /// daño: el 30 «Te Violo» (energía 1000, daño 10000) y el 31 «Curación» (energía 1000). El techo es
    /// <see cref="Leveling.MaxStaCap"/> = 999.</para>
    /// </summary>
    public static bool AlgunaVezLoVaAPoderLanzar(SpellInfo? h) =>
        h is not null && h.StaRequerido <= Leveling.MaxStaCap;

    /// <summary>
    /// EL HECHIZO DE DAÑO QUE CONVIENE: el de más daño entre los que puede pagar de maná y energía,
    /// salteando los que el servidor ya le rechazó por falta de Magia. Ver <see cref="SeLoRechazoPorMagia"/>.
    /// </summary>
    public static byte? MejorHechizoDeDano(
        IReadOnlyList<(byte Ranura, short Numero, int Dano, int Mana, int Sta)> hechizos,
        int mana, int energia, IReadOnlySet<short> anotados)
    {
        byte? mejor = null;
        int suDano = -1;
        foreach (var h in hechizos)
        {
            if (anotados.Contains(h.Numero)) continue;
            if (mana < h.Mana || energia < h.Sta) continue;
            if (h.Dano > suDano) { suDano = h.Dano; mejor = h.Ranura; }
        }
        return mejor;
    }

    /// <summary>¿El servidor rechazó el último casteo por falta de Magia? Entonces ese hechizo se anota y no se
    /// vuelve a elegir, ni para pegar ni para curarse. Al esperar una cura conserva el pedido hasta recibir
    /// un rechazo tardío o hasta decidir un nuevo casteo. Ver <see cref="SeLoRechazoPorMagia"/>.</summary>
    private void RevisarElUltimoCasteo(SentidosDelBot sentidos, bool preservarPedidoSinRechazo = false)
    {
        if (_ultimoCasteo is not { } pedido) return;
        if (SeLoRechazoPorMagia(pedido.Cuando, sentidos.UltimoRechazoDeMagia)) _noLoPuedeLanzar.Add(pedido.Hechizo);
        else if (preservarPedidoSinRechazo) return;
        _ultimoCasteo = null;
    }

    private (short Hechizo, long Cuando)? _ultimoCasteo;

    private List<(byte Ranura, short Numero, int Dano, int Mana, int Sta)> CandidatosDeDano(SentidosDelBot sentidos, SentidosDelBot.Visible a)
    {
        var candidatos = new List<(byte Ranura, short Numero, int Dano, int Mana, int Sta)>();
        foreach (var (ranura, numero) in sentidos.Hechizos())
        {
            var h = _entorno.Datos.Spell(numero);
            if (h is null || h.SubeHp != 2 || !AfectaAlBlanco(h, a.EsNpc)) continue;
            candidatos.Add((ranura, numero, h.MaxHp, h.ManaCost, h.StaRequerido));
        }
        return candidatos;
    }

    private bool ConvieneElArma(SentidosDelBot sentidos, short hechizo, int? defensaParaElArma) =>
        defensaParaElArma is { } defensa && _entorno.Datos.Spell(hechizo) is { } elegido
        && PegaConElArma(_golpe.DanoPorGolpe(ArmaEnLaMano(sentidos), defensa), _hechizosMedidos.DanoPorLanzamiento(hechizo),
                         (elegido.MinHp + elegido.MaxHp) / 2);

    private bool LeFaltaManaParaHacerDano(SentidosDelBot sentidos, SentidosDelBot.Visible a, int? defensaParaElArma)
    {
        if (!sentidos.UsaMana || ElegirClicDeHechizo(sentidos, a.X, a.Y) is null) return false;
        RevisarElUltimoCasteo(sentidos, preservarPedidoSinRechazo: true);
        var candidatos = CandidatosDeDano(sentidos, a);
        if (MejorHechizoDeDano(candidatos, sentidos.ManaEnPuntos, sentidos.EnergiaEnPuntos, _noLoPuedeLanzar) is not null) return false;
        return MejorHechizoDeDano(candidatos, sentidos.ManaMaximo, sentidos.EnergiaEnPuntos, _noLoPuedeLanzar) is { } ranura
               && !ConvieneElArma(sentidos, sentidos.HechizoEn(ranura), defensaParaElArma);
    }

    /// <param name="defensaParaElArma">La defensa de la criatura a la que le lanza, para ver si le conviene el arma
    /// (<see cref="PegaConElArma"/>); null, como siempre: lanza.</param>
    private bool LanzarAlgo(TransporteDeBot transporte, SentidosDelBot sentidos, SentidosDelBot.Visible a, int? defensaParaElArma = null)
    {
        if (!sentidos.UsaMana || ElegirClicDeHechizo(sentidos, a.X, a.Y) is not { } clic) return false;
        RevisarElUltimoCasteo(sentidos);
        var candidatos = CandidatosDeDano(sentidos, a);
        if (MejorHechizoDeDano(candidatos, sentidos.ManaEnPuntos, sentidos.EnergiaEnPuntos, _noLoPuedeLanzar)
                is not { } ranuraElegida) return false;

        // Lo pedido se recuerda DESPUÉS de que los dos paquetes salieron: ver `CurarseConMagia`.
        short hechizo = sentidos.HechizoEn(ranuraElegida);
        if (ConvieneElArma(sentidos, hechizo, defensaParaElArma)) return false;
        if (!transporte.Mandar(Paquete(ClientPacketId.CastSpell, w => w.WriteByte(ranuraElegida)))
            || !transporte.Mandar(Paquete(ClientPacketId.WorkLeftClick,
                   w => w.WriteByte(a.X).WriteByte(clic).WriteByte((byte)GameLimits.SkillMagia)))) return false;
        _ultimoCasteo = (hechizo, Environment.TickCount64);
        return true;
    }

    /// <summary>
    /// ALEJARSE de lo que lo está lastimando: unos pasos por el camino a la baldosa libre más lejos de la criatura, a
    /// <see cref="PasosDeHuida"/> o menos, sabiendo dónde están las paredes, el agua y quién está parado. No es huir del todo —el
    /// bot no sabe a dónde ir— pero le saca la criatura de encima mientras la vida vuelve.
    ///
    /// <para>Antes se caminaba a ciegas en contra de la criatura y, al chocar, se probaba un costado alternando de lado según la
    /// vuelta. En un rincón eso rebotaba entre las dos paredes sin probar nunca la salida: medido en `rojo1`, los cinco bots sin
    /// pociones murieron alguna vez después de varias vueltas huyendo sin moverse de la baldosa, uno de ellos veinticuatro vueltas
    /// seguidas en (47,48) de la cuna, con pared al norte y al oeste y piso libre al sur y al este.</para>
    /// </summary>
    private async Task<bool> AlejarseAsync(TransporteDeBot transporte, SentidosDelBot sentidos,
                                           SentidosDelBot.Visible de, Task cerrada, CancellationToken ct)
    {
        AvisarACompanero(transporte, "me alejo un toque", ref _proximoAvisoDeRetirada);
        // DE UNA CRIATURA, PRIMERO LA QUIETA, SE PONE INVISIBLE O SE OCULTA: ver `EscaparDeLaCriaturaAsync`. Después se aleja igual.
        await EscaparDeLaCriaturaAsync(transporte, sentidos, de, ct);
        var donde = sentidos.Posicion;
        var camino = _entorno.Mapas.LejosDe(sentidos.Mapa, donde, (de.X, de.Y), PasosDeHuida, sentidos.BaldosasOcupadas());
        // ACORRALADO DE VERDAD: ninguna baldosa a la que se llegue queda más lejos. Se espera un paso y la vuelta que viene lo vuelve
        // a mirar, que la criatura se mueve.
        if (camino is null) { await Task.Delay(UnPaso(), ct); return true; }
        foreach (var baldosa in camino.Take(_rng.Next(3, 7)))
        {
            if (cerrada.IsCompleted) break;
            byte rumbo = SentidosDelBot.RumboHacia(baldosa.X - donde.X, baldosa.Y - donde.Y);
            if (!transporte.Mandar(Paquete(ClientPacketId.Walk, w => w.WriteByte(rumbo)))) return false;
            sentidos.PredecirPaso(rumbo);
            // HUYENDO SE CORRE: ver `UnPasoCorriendo`.
            await Task.Delay(UnPasoCorriendo(), ct);
            // El servidor corrige con un PosUpdate cuando el paso se rechaza: algo se paró adelante, y la vuelta que viene recalcula.
            if (sentidos.Posicion != baldosa) break;
            donde = baldosa;
        }
        return true;
    }

    private const int PasosDeHuida = 8;

    private const int ReintentoDeSalidaDelGuardiaMs = 30_000;
    private long _proximaSalidaDelGuardia;
    /// <summary>Cuándo puede volver a probar irse del mapa por lo que no puede lastimar o por lo del hueco, si la salida anterior
    /// no lo movió: la misma espera que con el guardia.</summary>
    private long _proximaSalidaPorLaAmenaza;

    /// <summary>
    /// SALIR DEL MAPA hacia el más cercano donde no nace ningún guardia que vaya por él: la huida de un guardia del otro bando, y
    /// lo primero que hace el que aparece en su mapa (ver dónde se llama). Devuelve si hizo algo —salió o por lo menos se movió
    /// hacia la salida—; si no se pudo mover, false, y queda la huida de siempre.
    ///
    /// <para>Se probó elegir la salida más lejos de donde nacen los guardias (`tienda6`, 26/09) y no sirve así: en la Cordillera
    /// del Norte elegía siempre la del norte, también desde al lado del Mercenario, que queda al sur, o sea cruzando el mapa entre
    /// los cuatro. Lo que importa es por dónde pasa el CAMINO, no dónde queda la puerta; mientras eso no esté, la más cercana.</para>
    /// </summary>
    private async Task<bool> SalirDelMapaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada, CancellationToken ct)
    {
        int aca = sentidos.Mapa;
        var antes = sentidos.Posicion;
        var pisable = Pisable(sentidos);
        int vida = sentidos.VidaMaxima, nivel = sentidos.Nivel;
        bool conPociones = SeAnimaComoConPociones(sentidos);
        bool curaVeneno = AntidotosDe(sentidos) > 0;
        long ahora = Environment.TickCount64;
        // RODEADO NO RECORRE LAS SALIDAS: ver `EstaRodeado`. Y si queda un hueco, el viaje arranca sabiendo cuáles están tapadas.
        var tapadas = VecinasTapadas(antes, sentidos.BaldosasOcupadas());
        if (EstaRodeado(antes, tapadas, (x, y) => !_entorno.Datos.IsBlockedTile(aca, x, y))) return false;
        var vecinos = VecinosDelMenosPeligroso(_entorno.Datos, aca, m => pisable(m) && !HayGuardiaQueLoAtaca(m),
            m => CuantasLoPuedenMatar(_entorno.Datos, _entorno.Ini, _miBando, m, vida, nivel, conPociones, curaVeneno)).ToList();
        // NI A UN BOLSILLO, salvo que ninguna otra salida lo mueva: ver `LaPuertaDeLaHuidaDaAUnBolsillo`.
        foreach (bool aceptaBolsillos in new[] { false, true })
        foreach (int vecino in vecinos)
        {
            // LA SALIDA QUE RECIÉN NO LO SACÓ SE SALTEA: ver `SePruebaEsaSalida`.
            if (!SePruebaEsaSalida(_salidasQueNoAndan, aca, vecino, ahora)) continue;
            if (!aceptaBolsillos && LaPuertaDeLaHuidaDaAUnBolsillo(_entorno.Mapas, _entorno.Datos, aca, antes, vecino, pisable)) continue;
            if (_entorno.Mapas.MapaMasCercano(aca, antes, m => m == vecino, pisable) is not { } afuera) continue;
            await IrHastaAsync(transporte, sentidos, afuera.Mapa, afuera.X, afuera.Y, cerrada, ct, ToleranciaDelCoto, escapando: true,
                               empiezaTrabado: tapadas);
            if (sentidos.Mapa == aca) _salidasQueNoAndan[(aca, vecino)] = Environment.TickCount64 + SalidaQueNoAndaMs;
            // SI NI SE MOVIÓ, LA SALIDA QUE SIGUE, YA: la puerta de ese vecino le queda del lado de lo que lo persigue (el viaje no
            // se arrima al peligro, ver `LoArrimaAlPeligro`), y la siguiente puede estar a un paso. Medido en `early8` (30/09):
            // Milo, nivel 9 con 1500 pociones, escapando de un Goblin en (47,8) del 12 hacia el 11 —el vecino sin nada que lo
            // mate, con la puerta a treinta y ocho baldosas, pasando por el Goblin— se quedó trece segundos sin dar un paso con
            // la salida al 554 encima, y el Goblin lo mató. Así murió Gonzo dos veces, en `early6` y `cadena1`, también en el 12.
            if (sentidos.Mapa == aca && sentidos.Posicion == antes && sentidos.Vivo) continue;
            return sentidos.Mapa != aca || sentidos.Posicion != antes;
        }
        return false;
    }

    /// <summary>Las cuatro baldosas pegadas (el bot camina en cruz) que tiene ocupadas alguien que ve.</summary>
    public static IReadOnlyCollection<(byte X, byte Y)> VecinasTapadas((byte X, byte Y) aca, IReadOnlySet<(byte X, byte Y)> ocupadas)
    {
        var tapadas = new List<(byte X, byte Y)>(4);
        foreach (var (dx, dy) in new[] { (0, -1), (1, 0), (0, 1), (-1, 0) })
        {
            var b = ((byte)(aca.X + dx), (byte)(aca.Y + dy));
            if (ocupadas.Contains(b)) tapadas.Add(b);
        }
        return tapadas;
    }

    /// <summary>
    /// ¿ESTÁ RODEADO? Cada baldosa pegada es pared o la tiene ocupada alguien (<paramref name="tapadas"/>), y alguna es alguien. Entonces
    /// ninguna salida lo saca: `SalirDelMapaAsync` probaba las cuatro una tras otra y en cada una chocaba con cada criatura pegada antes
    /// de rendirse, de 2 a 14 s quieto recibiendo, y recién después peleaba. Medido (investigación del 06/10, ronda 46): Bruma y Gonzo,
    /// nivel 7-8, rodeados por tres o cuatro Lobos en el 195, murieron así; en todas las corridas guardadas, 110 episodios con el código
    /// de hoy y 5 muertes. Rodeado, la vuelta pasa en el acto a la rama del acorralado.
    /// </summary>
    public static bool EstaRodeado((byte X, byte Y) aca, IReadOnlyCollection<(byte X, byte Y)> tapadas, Func<int, int, bool> libre)
    {
        if (tapadas.Count == 0) return false;
        foreach (var (dx, dy) in new[] { (0, -1), (1, 0), (0, 1), (-1, 0) })
        {
            int x = aca.X + dx, y = aca.Y + dy;
            if (libre(x, y) && !tapadas.Contains(((byte)x, (byte)y))) return false;
        }
        return true;
    }

    /// <summary>
    /// ¿LA PUERTA POR LA QUE ESCAPARÍA HACIA <paramref name="vecino"/> DA A UN BOLSILLO? Escapando se sale por la puerta más cercana
    /// a ese mapa (<see cref="Navegante.CaminoALaPuertaMasCercana"/>), y del otro lado puede haber una zona cuya única salida es
    /// volver (<see cref="Navegante.EsUnBolsillo"/>). En un mapa inseguro, donde la runa no anda, de ahí no se sale hasta poder
    /// volver a cruzar el mapa del que huyó (<see cref="NoVuelveACruzar"/>), y ahí sigue lo que lo hizo huir. Esa salida se deja
    /// para cuando ninguna otra lo mueva.
    ///
    /// <para>Medido en `early99` (02/10): Rufo, Mago de nivel 10, se fue del 19 huyendo de un Lobo por el oeste, al norte del Río
    /// Otoren (98), que sólo sale al 19, y pasó ahí los últimos quince minutos de la corrida, 31 veces "sin ganar". Lira, en
    /// `early70`, cinco minutos en el mismo lugar.</para>
    /// </summary>
    public static bool LaPuertaDeLaHuidaDaAUnBolsillo(Navegante mapas, GameData datos, int aca, (byte X, byte Y) desde, int vecino,
                                                      Func<int, bool>? pisable) =>
        datos.IsPkMap(vecino)
        && mapas.CaminoALaPuertaMasCercana(aca, desde, vecino) is { Count: > 0 } camino
        && datos.MapExits.TryGetValue((aca, camino[^1].X, camino[^1].Y), out var puerta)
        && mapas.EsUnBolsillo(vecino, ((byte)puerta.DestX, (byte)puerta.DestY), aca, pisable);

    /// <summary>
    /// ¿SE PRUEBA SALIR POR AHÍ? No, si hace menos de <see cref="SalidaQueNoAndaMs"/> esa misma salida no lo sacó del mapa: la
    /// próxima vez prueba por el vecino que sigue (<see cref="VecinosDelMenosPeligroso"/>).
    ///
    /// <para>Medido en `hueco2` y `hueco3` (29/09): escapando de lo del hueco, los bots salían siempre por el vecino más cercano sin
    /// peligro, y en el 13 y en el 12 ese es la esquina (9,7), con salidas a los dos costados y un Zombie o un Goblin tapándola. El
    /// viaje no los movía de la baldosa, y el intento siguiente elegía la misma esquina: dos de esas muertes fueron ahí.</para>
    /// </summary>
    public static bool SePruebaEsaSalida(IReadOnlyDictionary<(int Aca, int Vecino), long> queNoAndan, int aca, int vecino, long ahora) =>
        !queNoAndan.TryGetValue((aca, vecino), out long hasta) || ahora >= hasta;

    /// <summary>Las salidas que hace poco no lo sacaron del mapa, hasta cuándo se saltean (ver <see cref="SePruebaEsaSalida"/>).</summary>
    private readonly Dictionary<(int Aca, int Vecino), long> _salidasQueNoAndan = new();
    private const int SalidaQueNoAndaMs = 5 * 60_000;

    /// <summary>
    /// ADÓNDE SE SALE: los mapas de al lado que <paramref name="sirve"/>, del que tiene MENOS de lo que lo puede matar al que más.
    /// El primero que se encontraba podía ser el peor: medido en `tienda7`, un Guerrero de nivel 18 salió de la Cordillera del
    /// Norte (806) al Río Daglor (798), donde nacen cuatro Sanguijuelas gigantes (nivel 31, pegan hasta 180), y una lo mató; por
    /// el Bosque mortecino (805) había un solo Turbador y murciélagos.
    /// </summary>
    public static IEnumerable<int> VecinosDelMenosPeligroso(GameData datos, int mapa, Func<int, bool> sirve, Func<int, int> peligros) =>
        datos.MapExits.Where(e => e.Key.Map == mapa).Select(e => e.Value.DestMap).Distinct()
             .Where(m => m != mapa && sirve(m))
             .OrderBy(peligros);

    /// <summary>
    /// POR QUÉ CAMINO SE VA A OTRO MAPA. Vivo: por donde no lo matan, si hay por donde (<see cref="PasaPorAhi"/>); si no, por donde
    /// cazaría, que es por donde se buscó el coto (<see cref="SeCruzaBuscando"/>); y si no, por el de siempre, salvo en un viaje largo,
    /// que va sólo por esos dos (<see cref="PuebloConMercader"/>). Sin el del medio, un coto que se alcanza cruzando un mapa seguro se
    /// iba a buscar por el de siempre, que puede cruzar uno inseguro que lo mata. De muerto, por el de siempre, que al fantasma no
    /// lo atacan.
    ///
    /// <para>De muerto no se viajaba a ningún lado: escrito como <c>deMuerto ? null : sinPeligro ?? (...)</c>, el <c>??</c> se
    /// agrupa antes que el <c>?:</c>, y el "de muerto, ninguno" se tragaba también el camino de siempre. Un cadáver con el sacerdote
    /// en otro mapa no llegaba nunca (<see cref="BuscarSacerdoteAsync"/>).</para>
    /// </summary>
    public static T? CaminoDelViaje<T>(bool deMuerto, bool viajeLargo, Func<T?> sinPeligro, Func<T?> porDondeCazaria,
                                       Func<T?> deSiempre) where T : struct =>
        deMuerto ? deSiempre() : sinPeligro() ?? porDondeCazaria() ?? (viajeLargo ? null : deSiempre());

    /// <summary>El filtro de mapas que contesta una sola vez por mapa lo que <paramref name="filtro"/> contestaría siempre igual.</summary>
    private static Func<int, bool> RecordarPorMapa(Func<int, bool> filtro)
    {
        var dichos = new Dictionary<int, bool>();
        return m =>
        {
            if (!dichos.TryGetValue(m, out bool r)) dichos[m] = r = filtro(m);
            return r;
        };
    }

    /// <summary>
    /// QUÉ PUERTA TOMA EL VIAJE en <paramref name="mapa"/> para acercarse a <paramref name="mapaDestino"/>: la del camino que elige
    /// <see cref="CaminoDelViaje"/> (por donde <paramref name="pasa"/>, por donde <paramref name="cruza"/> y el de siempre, los tres
    /// sin lo que deja afuera <paramref name="sinHuidas"/>). null si desde acá no se llega.
    ///
    /// <para>EL RESCATE DEL VARADO (<paramref name="porCualquierCamino"/>, ver <see cref="RescatarseAsync"/>) va también por el de
    /// siempre aunque el viaje sea largo, y si por ahí tampoco, por donde se pueda; y ni por uno ni por otro cruza los mapas de
    /// guardias que van por él (<see cref="PisableDelRescate"/>). Los otros dos escalones ya no los cruzan. Fuera del rescate, lo que
    /// se pisa es lo que lo deja entrar (<see cref="Pisable"/>).</para>
    ///
    /// <para>Con <paramref name="soloALaMeta"/>, sólo por donde se cae en la parte del mapa desde la que se llega al destino (ver
    /// <see cref="Navegante.PuertaHacia"/>).</para>
    /// </summary>
    public static ((byte X, byte Y) Puerta, int Saltos)? PuertaDelViaje(Navegante mapas, GameData datos, ServerIni? ini, byte bando,
                                                                      int nivel, int vidaMaxima, int mapa, (byte X, byte Y)? desde,
                                                                      int mapaDestino, (byte X, byte Y) destino, int topeDeMapas,
                                                                      bool deMuerto, bool porCualquierCamino, Func<int, bool> pasa,
                                                                      Func<int, bool> cruza, Func<int, bool> sinHuidas,
                                                                      Func<int, bool>? sinLoDelHueco = null, bool soloALaMeta = false,
                                                                      bool cruzaGuardias = false)
    {
        // CADA FILTRO SE CONTESTA UNA VEZ POR MAPA en toda la búsqueda: los tres escalones, el desempate y el rescate le preguntan lo mismo
        // al mismo mapa, y cada pregunta recorre lo que nace ahí. Son puros mientras dura la llamada.
        pasa = RecordarPorMapa(pasa);
        cruza = RecordarPorMapa(cruza);
        sinHuidas = RecordarPorMapa(sinHuidas);
        if (sinLoDelHueco is not null) sinLoDelHueco = RecordarPorMapa(sinLoDelHueco);
        Func<int, bool> pisable = RecordarPorMapa(porCualquierCamino && !cruzaGuardias ? PisableDelRescate(datos, ini, bando, nivel)
                                                                                       : m => PuedeEntrar(nivel, m, datos, ini));
        // EL DESEMPATE DEL HUECO, en los tres escalones; el rescate no lo usa.
        var desempate = porCualquierCamino ? null : sinLoDelHueco;
        ((byte X, byte Y) Puerta, int Saltos)? Por(Func<int, bool> filtro) =>
            ElDeMenosSustoSiDaIgual(f => mapas.PuertaHacia(mapa, mapaDestino, desde, destino, f, topeDeMapas, soloALaMeta), filtro, desempate);
        return CaminoDelViaje(deMuerto, topeDeMapas > Navegante.TopeDeMapas && !porCualquierCamino,
                   () => Por(m => pasa(m) && sinHuidas(m)),
                   () => Por(m => cruza(m) && sinHuidas(m)),
                   () => Por(PorElCaminoDeSiempre(datos, pisable, sinHuidas, mapaDestino, vidaMaxima, deMuerto)))
               ?? (porCualquierCamino
                   ? mapas.PuertaHacia(mapa, mapaDestino, desde, destino, m => pisable(m) && sinHuidas(m), topeDeMapas, soloALaMeta)
                   : null);
    }

    /// <summary>
    /// A IGUAL CANTIDAD DE MAPAS, EL CAMINO SIN LO DEL HUECO. <paramref name="buscar"/> da la puerta por lo que deja pasar
    /// <paramref name="filtro"/>; si con <paramref name="sinLoDelHueco"/> además se llega en los mismos saltos o menos, va por ahí.
    /// No cierra ningún mapa: si el único camino corto cruza lo del hueco, lo cruza como siempre.
    ///
    /// <para>DECIDIDO POR EL AUTOR (07/10), como desempate de la regla del 29/09 (lo del hueco no se esquiva de antemano). Medido
    /// en las 156 corridas early: de 270 viajes de coto de Illiandor (194) al 275, de nivel 6 a 9, 264 cruzaron los Lobos del 195,
    /// que para los bots, de 55 a 89 de vida máxima, son del hueco; 120 (45 %) se fueron del 195 por lo del hueco (`[SONDA-HUECO-SALE]`) y 3 murieron
    /// ahí. Por el Puerto (179), una ciudad, son los mismos dos saltos, y sólo 6 fueron por ahí.</para>
    /// </summary>
    public static ((byte X, byte Y) Puerta, int Saltos)? ElDeMenosSustoSiDaIgual(
        Func<Func<int, bool>, ((byte X, byte Y) Puerta, int Saltos)?> buscar, Func<int, bool> filtro, Func<int, bool>? sinLoDelHueco)
    {
        var corto = buscar(filtro);
        // A un salto no hay mapa de paso que esquivar.
        if (sinLoDelHueco is null || corto is not { Saltos: > 1 } c) return corto;
        return buscar(m => filtro(m) && sinLoDelHueco(m)) is { } tranquilo && tranquilo.Saltos <= c.Saltos ? tranquilo : corto;
    }

    /// <summary>
    /// ¿SE PASA POR ESE MAPA SIN LO DEL HUECO? Sí, si es el destino, si es seguro (ahí lo del hueco sólo lo hace huir con la
    /// vida en rojo, ver <see cref="LoDelHuecoEsLaAmenaza"/>) o si no nace nada hostil del hueco para él. Es el desempate de <see cref="ElDeMenosSustoSiDaIgual"/>.
    /// </summary>
    public static Func<int, bool> SinLoDelHueco(GameData datos, int mapaDestino, int vidaMaxima, int nivel, bool conPociones,
                                                bool curaVeneno) =>
        m => m == mapaDestino || !datos.IsPkMap(m)
             || !(datos.MapSpawns.TryGetValue(m, out var nacen)
                  && nacen.Any(sp => EsDelHuecoPara(datos.Npc((short)sp.NpcIndex), vidaMaxima, nivel, conPociones, curaVeneno)));

    /// <summary>
    /// EL DESEMPATE DE UN VIAJE: <paramref name="armar"/> (<see cref="SinLoDelHueco"/>), salvo escapando o de muerto, que no lo tienen.
    /// </summary>
    public static Func<int, bool>? DesempateDelViaje(bool escapando, bool deMuerto, Func<Func<int, bool>> armar) =>
        escapando || deMuerto ? null : armar();

    /// <summary>
    /// IR HASTA UN LUGAR, cruzando mapas si hace falta. Devuelve si llegó.
    ///
    /// <para>Dos capas: el <see cref="Navegante"/> dice por dónde —las baldosas adentro del mapa, y qué
    /// puerta tomar para acercarse a otro— y esto las camina revisando la vida en cada paso. Si el camino se
    /// corta a mitad (alguien parado en el medio, una puerta cerrada) se recalcula: pedir el camino de nuevo
    /// cuesta menos que quedarse empujando una pared.</para>
    ///
    /// <para>Es lo que separa a un bot que da vueltas de uno que hace cosas: sin esto no puede ir a comprar,
    /// ni volver al pueblo, ni buscar al sacerdote que lo revive.</para>
    /// </summary>
    internal async Task<bool> IrHastaAsync(TransporteDeBot transporte, SentidosDelBot sentidos,
                                          int mapaDestino, byte destinoX, byte destinoY,
                                          Task cerrada, CancellationToken ct, int tolerancia = 1,
                                          bool deMuerto = false, Func<bool>? cortaSi = null,
                                          int topeDeMapas = Navegante.TopeDeMapas, bool escapando = false,
                                          bool porCualquierCamino = false, IReadOnlyCollection<(byte X, byte Y)>? empiezaTrabado = null,
                                          bool soloALaMeta = false, Func<bool>? cortaAntesDePaso = null, bool evitaLoDelHueco = false,
                                          IReadOnlySet<(byte X, byte Y)>? evitarEnLaMeta = null)
    {
        // LO QUE TAPÓ UN PASO SE RODEA. El mapa sólo sabe de paredes y agua: una criatura quieta o un personaje
        // parado en un pasillo no están ahí, así que recalcular devolvía el mismo camino y el bot chocaba contra lo
        // mismo hasta gastar todos los tramos. Medido: tres bots de la cuna sin llegar nunca a la comida, uno
        // doce veces contra la misma baldosa y dos atascados uno detrás del otro en el mismo pasillo.
        var trabas = empiezaTrabado is null ? new HashSet<(byte X, byte Y)>() : new HashSet<(byte X, byte Y)>(empiezaTrabado);
        int mapaDeLasTrabas = sentidos.Mapa;
        // UN TRAMO POR MAPA DE MÁS en un viaje largo (ver `PuebloConMercader`): cada puerta que se cruza gasta uno. Y EL RESCATE
        // (`porCualquierCamino`), OTRO POR MAPA: cruza peligro, y cada rodeo de lo que lo mata gasta uno. Medido en `tardeN10` (03/10):
        // Aldo se quedó sin tramos (16 de 15, ocho peligros) en el Bosque de Suramei, a una puerta del 544.
        int tramosDelViaje = TramosPorViaje + Math.Max(0, topeDeMapas - Navegante.TopeDeMapas) + (porCualquierCamino ? topeDeMapas : 0);
        // LO QUE TAPA EL PASO NO GASTA EL VIAJE: ver `TrabasPorViaje`.
        int trabasDelViaje = 0;
        bool trabadoPorAlguien = false;
        // La izquierda del que tapó el último paso, para el camino que sigue: ver `IzquierdaAEvitar`.
        (byte X, byte Y)? porLaDerecha = null;
        int peleasDelViaje = 0;
        bool abrioUnaPuerta = false;
        int cortesPorPeligro = 0;
        _desdeAcaNoSeLlega = false;
        _agotadoPorPeligro = false;
        _cortoPorLoQueLoMata = false;
        for (int tramos = 0; tramos < tramosDelViaje && !ct.IsCancellationRequested && !cerrada.IsCompleted; tramos++)
        {
            if (CortaElViajePorAgresion(sentidos, escapando, deMuerto)) return false;
            if (cortaAntesDePaso?.Invoke() == true) return false;
            // De muerto se viaja igual: es la única forma de llegar al sacerdote.
            if (!sentidos.Ubicado || (!deMuerto && !sentidos.Vivo)) return false;
            int mapa = sentidos.Mapa;
            var desde = sentidos.Posicion;
            if (mapa != mapaDeLasTrabas) { trabas.Clear(); porLaDerecha = null; mapaDeLasTrabas = mapa; }

            // El destino puede estar en otro mapa: en ese caso el tramo termina en la puerta.
            bool esLaMeta = mapa == mapaDestino;
            (byte X, byte Y) meta;
            // Y NI POR UN MAPA DEL QUE RECIÉN SE FUE HUYENDO, en ninguno de los tres escalones: ver `NoVuelveACruzar`. Escapando o de
            // muerto, sí.
            long ahoraDelTramo = Environment.TickCount64;
            Func<int, bool> sinHuidas = m => escapando || deMuerto || !NoVuelveACruzar(_huyoDe, m, mapaDestino, ahoraDelTramo);
            var pasa = PasaSinPeligro(sentidos, mapaDestino);
            var cruza = CruzaSinPeligroHacia(sentidos, mapaDestino);
            // A IGUAL CANTIDAD DE MAPAS, POR DONDE NO NACE LO DEL HUECO: ver `ElDeMenosSustoSiDaIgual`. Escapando o de muerto, no.
            var sinLoDelHueco = DesempateDelViaje(escapando, deMuerto,
                () => SinLoDelHueco(_entorno.Datos, mapaDestino, sentidos.VidaMaxima, sentidos.Nivel,
                                    SeAnimaComoConPociones(sentidos), AntidotosDe(sentidos) > 0));
            // ESCAPANDO, POR LA PUERTA MÁS CERCANA al mapa vecino: ver `Navegante.CaminoALaPuertaMasCercana`.
            var porLaMasCercana = escapando && !esLaMeta
                ? _entorno.Mapas.CaminoALaPuertaMasCercana(mapa, desde, mapaDestino, trabas) : null;
            // SI DESDE ACÁ NO SE LLEGA, QUEDA ANOTADO: ver `_desdeAcaNoSeLlega`.
            _desdeAcaNoSeLlega = true;
            if (esLaMeta) meta = (destinoX, destinoY);
            else if (porLaMasCercana is { Count: > 0 }) meta = porLaMasCercana[^1];
            // POR DÓNDE, Y EL RESCATE DEL VARADO: ver `PuertaDelViaje`.
            else if (PuertaDelViaje(_entorno.Mapas, _entorno.Datos, _entorno.Ini, _miBando, sentidos.Nivel, sentidos.VidaMaxima, mapa,
                                    desde, mapaDestino, (destinoX, destinoY), topeDeMapas, deMuerto, porCualquierCamino, pasa, cruza,
                                    sinHuidas, sinLoDelHueco, soloALaMeta, porCualquierCamino && _rescateCruzaGuardias && _rescateHacia is not null) is { } salida)
                meta = salida.Puerta;
            // Y SI DESDE ACÁ NO SE LLEGA, LA PUERTA QUE DA LA SALIDA: ver `Navegante.AbrirlaDaSalidaHacia`. Una por viaje, y no de muerto
            // ni escapando. Abierta, el navegante la ve abierta (es la misma data del servidor) y el tramo siguiente sale por ahí.
            else if (!abrioUnaPuerta && !deMuerto && !escapando
                     && await AbrirLaPuertaQueAsync(transporte, sentidos,
                            donde => _entorno.Mapas.AbrirlaDaSalidaHacia(mapa, desde, donde, mapaDestino, (destinoX, destinoY),
                                         m => PuedeEntrar(sentidos.Nivel, m, _entorno.Datos, _entorno.Ini) && sinHuidas(m), topeDeMapas),
                            cerrada, ct, cortaAntesDePaso))
            {
                abrioUnaPuerta = true;
                tramos--;
                continue;
            }
            // La búsqueda terrestre descarta las puertas del otro lado de un río.
            // Repetir los mismos filtros de mapas y verificar la ruta mixta antes de caminar.
            else if (!deMuerto && !escapando && Barco(sentidos) != 0
                     && PuertaDelViaje(_entorno.Mapas, _entorno.Datos, _entorno.Ini, _miBando, sentidos.Nivel,
                            sentidos.VidaMaxima, mapa, null, mapaDestino, (destinoX, destinoY), topeDeMapas,
                            false, porCualquierCamino, pasa, cruza, sinHuidas, sinLoDelHueco, soloALaMeta,
                            porCualquierCamino && _rescateCruzaGuardias && _rescateHacia is not null) is { } porAgua)
                meta = porAgua.Puerta;
            else return false;   // desde acá no se llega
            _desdeAcaNoSeLlega = false;

            // PARADO ENCIMA DE LA PUERTA: ver `RumboParaUsarLaPuerta`.
            if (!esLaMeta && meta == desde)
            {
                byte rumbo = RumboParaUsarLaPuerta(_entorno.Datos.MapExits, mapa, desde, (x, y) => _entorno.Datos.IsBlockedTile(mapa, x, y));
                if (rumbo == 0) return false;
                var (px, py) = SentidosDelBot.Paso(rumbo);
                if (await UnPasoHaciaAsync(transporte, sentidos, px, py, ct, deMuerto, puedeSalir: true, cortaSi: cortaAntesDePaso) != Paso.Dado) return false;
                continue;
            }

            // Ya llegó: al lado alcanza, porque encima del destino no se puede parar si hay alguien ahí —y
            // el destino típico es justamente la baldosa donde está parado un mercader.
            if (esLaMeta && evitarEnLaMeta?.Contains(desde) == true) return false;
            if (esLaMeta && Math.Abs(desde.X - destinoX) + Math.Abs(desde.Y - destinoY) <= tolerancia) return true;

            if (EsFabricanteMetalurgico && !deMuerto && !escapando)
                trabas.UnionWith(ZonasQueEvitaElTransportista(desde, PeligrosDelViaje(sentidos)));
            if (esLaMeta && evitarEnLaMeta is not null) trabas.UnionWith(evitarEnLaMeta);
            IReadOnlyList<(byte X, byte Y)>? CaminoDelTramo()
            {
                var c = esLaMeta ? _entorno.Mapas.HayComoLlegar(mapa, desde, meta, tolerancia, trabas)
                                 : porLaMasCercana is { Count: > 0 } ? porLaMasCercana
                                 : _entorno.Mapas.Camino(mapa, desde, meta, trabas);
                // Y SI LO QUE TAPA ES LA PUERTA, POR LA DE AL LADO: ver `Navegante.CaminoAUnaPuertaHermana`.
                if ((c is null || c.Count == 0) && trabas.Count > 0 && !esLaMeta && porLaMasCercana is null
                    && _entorno.Mapas.CaminoAUnaPuertaHermana(mapa, desde, meta, trabas) is { Count: > 0 } porLaDeAlLado)
                    c = porLaDeAlLado;
                return c;
            }
            // CRUZÁNDOSE CON ALGUIEN, POR LA DERECHA si se puede (ver `IzquierdaAEvitar`); si no, como siempre.
            var camino = ConLaTrabaBlanda(trabas, porLaDerecha, meta, CaminoDelTramo);
            if (!deMuerto && !escapando &&
                (sentidos.Navegando || camino == null || camino.Count > Math.Abs(desde.X - meta.X) + Math.Abs(desde.Y - meta.Y) + 10)
                && Barco(sentidos) != 0)
                camino = RutaPorAgua(_entorno.Datos, mapa, desde, meta, esLaMeta ? tolerancia : 0,
                    trabas, sentidos.BaldosasOcupadas(), sentidos.Navegando || camino == null ? 200 : camino.Count - 1,
                    salida: !esLaMeta, mapas: camino is null || sentidos.Navegando ? _entorno.Mapas : null) ?? camino;
            porLaDerecha = null;
            // Si esquivando no queda camino, lo que tapaba era el único paso: se espera a que se corra y se vuelve a
            // probar por donde se venía.
            // ESCAPANDO NO SE ESPERA: lo que tapa es lo que lo persigue, y esperar es quedarse quieto recibiendo. Se vuelve ya, y
            // `SalirDelMapaAsync` prueba otra salida.
            if ((camino is null || camino.Count == 0) && trabas.Count > 0)
            {
                if (escapando) return false;
                trabas.Clear();
                await Task.Delay(_rng.Next(EsperaTrabaMinMs, EsperaTrabaMaxMs), ct);
                if (trabadoPorAlguien && !LaTrabaGastaElViaje(escapando, trabasDelViaje)) tramos--;
                continue;
            }
            if (camino is null || camino.Count == 0) return false;

            trabadoPorAlguien = false;
            foreach (var baldosa in camino)
            {
                if (cerrada.IsCompleted) return false;
                if (sentidos.Mapa != mapa) break;      // pisó la puerta: el tramo terminó
                var (x, y) = sentidos.Posicion;
                int dx = baldosa.X - x, dy = baldosa.Y - y;
                if (dx == 0 && dy == 0) continue;
                // El camino es de a un paso: cualquier otra cosa quiere decir que nos corrieron de lugar.
                if (Math.Abs(dx) + Math.Abs(dy) != 1) break;
                // NI EL VIAJE SE ARRIMA A LO QUE LO MATA (ver `LoArrimaAlPeligro`): esa baldosa pasa a ser una traba y el camino se
                // recalcula rodeándola. De muerto da igual, que al fantasma no lo atacan.
                var peligrosDelPaso = PeligrosDelViaje(sentidos, evitaLoDelHueco);
                if (!deMuerto && EsFabricanteMetalurgico && !escapando && EntraALaVistaDelPeligro((x, y), baldosa, peligrosDelPaso))
                {
                    trabas.UnionWith(ZonasQueEvitaElTransportista((x, y), peligrosDelPaso));
                    cortesPorPeligro++;
                    break;
                }
                if (!deMuerto && LoArrimaAlPeligro((x, y), baldosa, peligrosDelPaso)) { trabas.Add(baldosa); cortesPorPeligro++; break; }
                bool agua = _entorno.Datos.IsWater(mapa, baldosa.X, baldosa.Y);
                if (agua != sentidos.Navegando && !await PrepararPasoAsync(transporte, sentidos, agua, ct)) return false;
                var como = await UnPasoHaciaAsync(transporte, sentidos, dx, dy, ct, deMuerto, puedeSalir: true, cortaSi: cortaAntesDePaso);
                // CURARSE EN EL CAMINO EN VEZ DE VOLVERSE. Un golpe que bajaba la vida del umbral de la poción
                // abortaba el viaje entero aunque el bot tuviera mil pociones encima, y el intento siguiente
                // arrancaba otra vez desde donde estuviera. Mientras no esté en peligro de verdad se toma la poción y
                // se sigue caminando; con la vida bajo `SeRetira` el viaje se corta igual que antes.
                if (como == Paso.Urgencia && !deMuerto && sentidos.Vivo && (sentidos.Salud >= SeRetira || escapando)
                    && await CuidarseAsync(transporte, sentidos, ct))
                    como = Paso.Dado;
                // ESCAPANDO, EL VIAJE NO SE CORTA POR LA VIDA: se toma lo que haya en el camino y se sigue. Pararse a curarse es
                // quedarse quieto delante de lo que pega (ver `SalirDelMapaAsync`). Medido en `tienda5`: un Guerrero que salía del
                // mapa de cuatro guardias cortaba el viaje en cada paso con la vida baja, y el Clérigo lo mató a seis baldosas.
                if (como == Paso.Urgencia && escapando && !deMuerto && sentidos.Vivo) como = Paso.Dado;
                // SIN POCIONES Y SIN NADA HOSTIL CERCA, EL VIAJE SIGUE. Cortarlo sirve para tomar una poción o para escapar de
                // lo que pega; sin pociones y sin nadie que ataque, pararse no cura nada. Medido en `largo2`: una Guerrera con 5
                // de 58 de vida, sin pociones, sin comida ni bebida y con una moneda cortaba cada minuto, en el primer paso, el
                // viaje a vender la Runa que la sacaba del pozo.
                if (como == Paso.Urgencia && SigueCaminandoConUrgencia(sentidos.Vivo, deMuerto,
                        PocionesDeVida(sentidos), HostilCerca(sentidos)))
                    como = Paso.Dado;
                if (como != Paso.Dado) return false;   // sin conexión, o algo más urgente que el viaje
                // Y LO DEL HUECO QUE YA LE PEGA, EN UN MAPA INSEGURO, CORTA EL VIAJE: ver `LoDelHuecoCortaElViaje`. Con la vida en rojo
                // el viaje casi siempre ya lo cortó la urgencia de arriba, que no toma la poción bajo `SeRetira`; esto lo corta sólo si
                // la vida cayó en rojo mientras la tomaba.
                if (!escapando && !deMuerto && LoDelHuecoLePega(sentidos)) { _cortoPorElHueco = true; return false; }
                // Y LO QUE LO MATA, A TIRO, TAMBIÉN: la vuelta del ciclo huye (ver `LoPeligrosoEstaATiro`).
                if (!escapando && !deMuerto && LoPeligrosoEstaATiro(sentidos.Posicion, LoQueLoMataALaVista(sentidos)))
                { _cortoPorElHueco = _cortoPorLoQueLoMata = true; return false; }
                if (CortaElViajePorAgresion(sentidos, escapando, deMuerto) || cortaSi?.Invoke() == true) return false;
                if (_pasoTrabado)   // algo se paró en el camino: rodearlo
                {
                    // CON LA VIDA ENTRE LA POCIÓN Y LA PELEA, LA POCIÓN: ver `SeCuraParaPelearLoQueTapa`.
                    if (SeCuraParaPelearLoQueTapa(escapando, deMuerto, sentidos.QuienEstaEn(baldosa) is { EsNpc: true },
                                                  sentidos.Salud, PocionesDeVida(sentidos)))
                        await CuidarseAsync(transporte, sentidos, ct);
                    // Y SI LE PEGA Y SE MATA, SE MATA: ver `PeleasPorViaje`.
                    if (_acompana is null && PeleaConLoQueTapa(escapando, deMuerto, peleasDelViaje, sentidos.Nivel)
                        && PresaQueTapa(sentidos, baldosa) is { } tapa)
                    {
                        peleasDelViaje++;
                        if (!await CazarAsync(transporte, sentidos, tapa, cerrada, ct)) return false;
                        tramos--;
                        break;
                    }
                    trabas.Add(baldosa);
                    // Y SI LO TAPA UNA PERSONA, SE PASA POR SU DERECHA: ver `IzquierdaAEvitar`.
                    porLaDerecha = IzquierdaAEvitar((x, y), baldosa, sentidos.QuienEstaEn(baldosa), meta, escapando);
                    trabadoPorAlguien = true;
                    if (!LaTrabaGastaElViaje(escapando, ++trabasDelViaje)) tramos--;
                    break;
                }
            }
        }
        _agotadoPorPeligro = !ct.IsCancellationRequested && !cerrada.IsCompleted && AgotadoPorPeligro(cortesPorPeligro, tramosDelViaje);
        return sentidos.Mapa == mapaDestino
            && Math.Abs(sentidos.Posicion.X - destinoX) + Math.Abs(sentidos.Posicion.Y - destinoY) <= tolerancia;
    }

    /// <summary>Cómo salió un paso. El <see cref="Urgencia"/> es lo importante: quiere decir "soltá lo que
    /// estabas haciendo y volvé a decidir".</summary>
    private enum Paso { Dado, Urgencia, SinConexion }

    /// <summary>
    /// Un paso hacia un objetivo. Va por el eje más largo, y si el paso no ocurrió —una pared, un árbol, otro
    /// personaje— prueba el otro eje en la vuelta siguiente, porque la posición no cambió. Es un rodeo pobre y
    /// a propósito: un bot que resuelve laberintos al primer intento no se mueve como nadie.
    ///
    /// <para><b>Acá se mira la vida, y por eso TODO lo que camina pasa por acá.</b> Cada recorrido largo del
    /// bot —perseguir una presa, ir a levantar el botín, acercarse a un mercader, buscar al sacerdote— es un
    /// bucle de varios segundos, y la primera versión de cada uno miraba la vida sólo al empezar. Medido:
    /// cuatro de ocho bots muertos en diez minutos caminando hacia cosas mientras una criatura los golpeaba.
    /// Poner el chequeo en cada bucle sería ponerlo cuatro veces y olvidarlo en el quinto.</para>
    /// </summary>
    private async Task<Paso> UnPasoHaciaAsync(TransporteDeBot transporte, SentidosDelBot sentidos, int dx, int dy,
                                              CancellationToken ct, bool deMuerto = false, bool puedeSalir = false, Func<bool>? cortaSi = null)
    {
        // Y CAMINANDO TAMBIÉN CONTESTA: ver `Charlar`.
        Charlar(transporte, sentidos);
        if (cortaSi?.Invoke() == true) return Paso.SinConexion;
        byte porElOtroEje = dx != 0 && dy != 0
            ? SentidosDelBot.RumboHacia(Math.Abs(dx) > Math.Abs(dy) ? 0 : dx, Math.Abs(dx) > Math.Abs(dy) ? dy : 0)
            : (byte)0;
        bool personaAdelante = _pasoTrabado && !puedeSalir && sentidos.QuienEstaEn(
            ((byte)(sentidos.Posicion.X + Math.Sign(dx)), (byte)(sentidos.Posicion.Y + Math.Sign(dy)))) is { EsNpc: false };
        byte rumbo = RumboDelPaso(dx, dy, _pasoTrabado, puedeSalir, personaAdelante);
        // UN PASO SUELTO NO SACA DEL MAPA (ver `PasoSaleDelMapa`): si el rumbo pisa una salida se prueba el otro eje, y si
        // tampoco se puede, el paso no se da y cuenta como trabado. Sólo el viaje sale a propósito.
        if (!puedeSalir && PasoSaleDelMapa(_entorno.Datos.MapExits, sentidos.Mapa, sentidos.Posicion, rumbo))
        {
            if (porElOtroEje != 0 && porElOtroEje != rumbo
                && !PasoSaleDelMapa(_entorno.Datos.MapExits, sentidos.Mapa, sentidos.Posicion, porElOtroEje))
                rumbo = porElOtroEje;
            else
            {
                _pasoTrabado = true;
                await Task.Delay(UnPaso(), ct);
                return Urge(sentidos, deMuerto) ? Paso.Urgencia : Paso.Dado;
            }
        }
        var antes = sentidos.Posicion;
        if (!transporte.Mandar(Paquete(ClientPacketId.Walk, w => w.WriteByte(rumbo)))) return Paso.SinConexion;
        sentidos.PredecirPaso(rumbo);
        // CON DESTINO, EL PASO DE LA TECLA APRETADA: ver `UnPasoCorriendo`. El ritmo propio queda para el paseo.
        await Task.Delay(UnPasoCorriendo(), ct);
        // El servidor corrige con un PosUpdate cuando el paso se rechaza, así que quedar donde estábamos
        // significa que hay algo adelante.
        _pasoTrabado = sentidos.Posicion == antes;
        return Urge(sentidos, deMuerto) ? Paso.Urgencia : Paso.Dado;
    }

    /// <summary>
    /// ¿EL PASO EN ESE RUMBO PISA UNA SALIDA DEL MAPA? Pisarla lo saca del mapa, y eso se hace a propósito, viajando
    /// (<see cref="IrHastaAsync"/>): no paseando ni persiguiendo una presa.
    ///
    /// <para>Medido en `oficios6`: un Paladín y una Nigromante de nivel 12 cazaban en el borde oeste del 187 —toda la columna
    /// x = 9 es la salida al 186— y aparecieron en la entrada del 186, al lado del Ent (pega de 40 a 90 y no camina): murieron
    /// los dos, sin haber elegido nunca ir ahí. El camino del navegante ya esquivaba las salidas; el paseo y el paso suelto,
    /// no.</para>
    /// </summary>
    public static bool PasoSaleDelMapa(IReadOnlyDictionary<(int Map, int X, int Y), (int DestMap, int DestX, int DestY)> salidas,
                                       int mapa, (byte X, byte Y) desde, byte rumbo)
    {
        var (dx, dy) = SentidosDelBot.Paso(rumbo);
        return salidas.ContainsKey((mapa, desde.X + dx, desde.Y + dy));
    }

    /// <summary>
    /// PARADO ENCIMA DE LA PUERTA: la salida se dispara al PISARLA, no por estar encima. El rumbo del paso para usarla: a una vecina que
    /// también sale al mismo mapa, y si no hay, a una vecina que se pisa sin salir, desde donde el tramo siguiente vuelve a la puerta.
    /// 0 si no es una puerta o no hay ninguna vecina así.
    ///
    /// <para>Medido en `oficios10`: una Cazadora y el Minero pasaron más de media hora parados en la esquina (9,7) del 11 y del 12, que
    /// es una salida con otra salida a cada costado. El que llega a (10,8) desde el mapa del oeste con esa baldosa ocupada cae en la
    /// legal más cercana, y el anillo del original (ClosestLegalPos) empieza por esa esquina. Desde ahí el camino hasta la puerta daba
    /// cero pasos y el viaje se daba por fallido, una y otra vez.</para>
    /// </summary>
    public static byte RumboParaUsarLaPuerta(IReadOnlyDictionary<(int Map, int X, int Y), (int DestMap, int DestX, int DestY)> salidas,
                                             int mapa, (byte X, byte Y) puerta, Func<int, int, bool> bloqueada)
    {
        if (!salidas.TryGetValue((mapa, puerta.X, puerta.Y), out var aca)) return 0;
        byte sinSalir = 0;
        for (byte rumbo = 1; rumbo <= 4; rumbo++)
        {
            var (dx, dy) = SentidosDelBot.Paso(rumbo);
            int x = puerta.X + dx, y = puerta.Y + dy;
            if (x < GameLimits.MinXBorder || x > GameLimits.MaxXBorder || y < GameLimits.MinYBorder || y > GameLimits.MaxYBorder) continue;
            if (salidas.TryGetValue((mapa, x, y), out var alla))
            {
                // Y QUE SE PUEDA PISAR: medido en `mid56` (03/10), parado en (9,69) de Rinkel daba el norte, (9,68), una salida al
                // mismo 98 pero bloqueada, y el viaje se gastaba sin moverse teniendo (9,70) al sur.
                if (alla.DestMap == aca.DestMap && !bloqueada(x, y)) return rumbo;
            }
            else if (sinSalir == 0 && !bloqueada(x, y)) sinSalir = rumbo;
        }
        return sinSalir;
    }

    /// <summary>
    /// ¿ESE PASO LO ARRIMA A LO QUE LO MATA? Si lo deja a <see cref="RadioDeSusto"/> pasos o menos de algo peligroso que tiene a la
    /// vista —la distancia a la que huye— sin alejarlo del más cercano: nadie camina solo hasta donde después tiene que escaparse.
    /// Alejarse, aunque todavía quede cerca, vale siempre.
    ///
    /// <para>Medido en `oficios8`: un Carpintero de nivel 7 a 10 murió tres veces en el 208, dos del Señor de las sombras (pega de
    /// 60 a 75 y no camina) y una de un Lobo, a menos de siete pasos de donde nace el Señor. Con algo peligroso a la vista el bot
    /// no pelea y pasea (`pasear: peligro cerca`, dieciséis veces), y el paseo daba varios pasos seguidos hacia la presa que veía
    /// sin volver a mirar el peligro.</para>
    /// </summary>
    public static bool LoArrimaAlPeligro((byte X, byte Y) desde, (byte X, byte Y) hasta, IReadOnlyCollection<(byte X, byte Y)> peligros)
    {
        if (peligros.Count == 0) return false;
        int antes = int.MaxValue, despues = int.MaxValue;
        foreach (var (x, y) in peligros)
        {
            antes = Math.Min(antes, Math.Abs(x - desde.X) + Math.Abs(y - desde.Y));
            despues = Math.Min(despues, Math.Abs(x - hasta.X) + Math.Abs(y - hasta.Y));
        }
        return despues <= RadioDeSusto && despues <= antes;
    }

    /// <summary>
    /// ¿EL BOTÍN QUEDA AL LADO DE LO PELIGROSO, así que no se va a buscar? Es <see cref="LoArrimaAlPeligro"/> para la baldosa del botín,
    /// salvo parado encima: no hay paso que dar, se levanta. Lo usan <see cref="LevantarBotinAsync"/> al elegir el botín y al caminar
    /// hacia él, con la misma cuenta.
    ///
    /// <para>Parado encima no se corta: levantarlo no es dar un paso hacia lo peligroso. Petra se cortó parada en la casilla donde Quim
    /// había levantado el botín, con un peligro a dos pasos (`early177.log`, líneas 292, 304 y 305). Ese caso no tenía botín, así que no
    /// mide la excepción.</para>
    /// </summary>
    public static bool ArrimaAlPeligroAlBotin((byte X, byte Y) yo, (byte X, byte Y) botin, IReadOnlyCollection<(byte X, byte Y)> peligros) =>
        yo != botin && LoArrimaAlPeligro(yo, botin, peligros);

    /// <summary>
    /// ¿ESE PASO LO METE A LA VISTA DE ALGO PELIGROSO? Si lo deja adentro de la vista de algo peligroso (<see cref="AlAlcanceDeSuVista"/>)
    /// que desde donde está todavía no lo ve. Lo que ya lo veía no cuenta: moverse adentro de su vista no cambia nada.
    ///
    /// <para>No empezar una pelea con algo peligroso a la vista se miraba sólo al empezar, y la persecución lo llevaba igual: medido en
    /// `cadena2` (30/09), Elmo, nivel 13 con 102 de vida, persiguió en el 208 la misma presa ocho veces en un minuto, la última hacia
    /// donde nace el Señor de las sombras —que lo tenía a catorce baldosas y camina hacia lo que ve—, y en cinco segundos estaba
    /// al 37 %: pega hasta 75.</para>
    /// </summary>
    public static bool EntraALaVistaDelPeligro((byte X, byte Y) desde, (byte X, byte Y) hasta, IReadOnlyCollection<(byte X, byte Y)> peligros) =>
        peligros.Any(o => AlAlcanceDeSuVista(hasta, o) && !AlAlcanceDeSuVista(desde, o));

    /// <summary>
    /// Dónde está, de lo que tiene a la vista, lo que lo hace huir en el ciclo: lo peligroso, con la vida en rojo y sin pociones todo lo
    /// que pega (<see cref="AsustaConLaVidaEnRojo"/>), y lo que no puede lastimar (<see cref="NoLaLastima"/>). Es la cuenta del botín
    /// (<see cref="LevantarBotinAsync"/>): con la de <see cref="PeligrosALaVista"/>, sin las otras dos, podía elegir un botín al lado de algo
    /// que al llegar lo hacía huir, y alejado volver a elegirlo (lo señaló el verificador el 08/10; no medido en campo).
    /// </summary>
    private List<(byte X, byte Y)> LoQueLoHaceHuirALaVista(SentidosDelBot sentidos)
    {
        int vida = sentidos.VidaMaxima, nivel = sentidos.Nivel;
        double salud = sentidos.Salud;
        bool conPociones = SeAnimaComoConPociones(sentidos);
        bool conPocionesDeVerdad = PocionesDeVida(sentidos) >= PocionesParaPelear;   // la huida con la vida en rojo y el entrenamiento: ver `SeAnimaComoConPociones`
        bool curaVeneno = AntidotosDe(sentidos) > 0;
        return sentidos.DondeEstan(f => EsPeligroso(f, vida, nivel, conPociones, curaVeneno)
                                        || AsustaConLaVidaEnRojo(_entorno.Datos.Npc(f), conPocionesDeVerdad, salud) || NoLaLastima(f));
    }

    /// <summary>Dónde está, de lo que tiene a la vista, lo peligroso para él.</summary>
    private List<(byte X, byte Y)> PeligrosALaVista(SentidosDelBot sentidos)
    {
        long version = sentidos.Version;
        if (_peligros is { } ya && ReferenceEquals(_peligrosDe, sentidos) && _peligrosVersion == version
            && _peligrosBando == _miBando && _peligrosDefensa == _defensaMinima)
            return ya;
        var lista = PeligrosALaVistaRecorriendo(sentidos);
        _peligros = lista;
        _peligrosDe = sentidos;
        _peligrosVersion = version;
        _peligrosBando = _miBando;
        _peligrosDefensa = _defensaMinima;
        return lista;
    }

    // Lo último que se calculó en PeligrosALaVista y LoQueLoMataALaVista, con lo que cuenta de afuera de SentidosDelBot (que sólo
    // dice si cambió algo de lo que recibe, ver Version): el bando y la defensa mínima. La lista que devuelven es compartida y
    // sólo se lee.
    private SentidosDelBot? _peligrosDe, _mataDe;
    private long _peligrosVersion, _mataVersion;
    private byte _peligrosBando, _mataBando;
    private int _peligrosDefensa, _mataDefensa;
    private List<(byte X, byte Y)>? _peligros, _loQueMata;

    internal List<(byte X, byte Y)> PeligrosALaVistaRecorriendo(SentidosDelBot sentidos)
    {
        int vida = sentidos.VidaMaxima, nivel = sentidos.Nivel;
        bool conPociones = SeAnimaComoConPociones(sentidos);
        bool curaVeneno = AntidotosDe(sentidos) > 0;
        return sentidos.DondeEstan(f => EsPeligroso(f, vida, nivel, conPociones, curaVeneno));
    }

    /// <summary>
    /// La criatura parada en esa baldosa, si es presa para él y la pelea se empezaría como en el ciclo (ver
    /// <see cref="PeleasPorViaje"/>): con energía, con la vida en <see cref="VuelveAPelear"/> o más y sin nada peligroso que lo tenga
    /// a la vista, que viene. Medido en `early38` (01/10): Aldo, de nivel 1, se puso a pelear un Murciélago que le tapaba el paso en
    /// la cuna y un Lobo lo mató en el medio.
    /// </summary>
    private short? PresaQueTapa(SentidosDelBot sentidos, (byte X, byte Y) baldosa)
    {
        if (sentidos.QuienEstaEn(baldosa) is not { EsNpc: true } quien) return null;
        int vida = sentidos.VidaMaxima, nivel = sentidos.Nivel;
        double salud = sentidos.Salud;
        bool conPociones = SeAnimaComoConPociones(sentidos);
        bool conPocionesDeVerdad = PocionesDeVida(sentidos) >= PocionesParaPelear;   // la huida con la vida en rojo y el entrenamiento: ver `SeAnimaComoConPociones`
        bool curaVeneno = AntidotosDe(sentidos) > 0;
        // Lo que asusta, con la misma cuenta que el ciclo.
        bool peligroALaVista = sentidos.MasCercano(f => EsPeligroso(f, vida, nivel, conPociones, curaVeneno)
                                   || AsustaConLaVidaEnRojo(_entorno.Datos.Npc(f), conPocionesDeVerdad, salud) || NoLaLastima(f)) is { } temible
                               && AlAlcanceDeSuVista(sentidos.Posicion, (temible.Quien.X, temible.Quien.Y));
        return SeEmpiezaUnaPelea(salud, TieneFuelleParaPelear(sentidos), peligroALaVista)
               && (EsPresa(quien.FichaNpc, vida, nivel, conPociones, curaVeneno)
                   || LaMataRapido(quien.FichaNpc, vida, nivel, conPociones, curaVeneno)) ? quien.CharIndex : null;
    }

    /// <summary>
    /// ¿SE EMPIEZA UNA PELEA? Con la vida en <see cref="VuelveAPelear"/> o más, con energía para pegar y sin nada peligroso que lo
    /// tenga a la vista, que camina hacia el que ve: empezar ahí es pelear con los dos. Es la regla del ciclo para salir a cazar, y
    /// la misma para lo que le tapa el paso en un viaje (<see cref="PeleasPorViaje"/>).
    /// </summary>
    public static bool SeEmpiezaUnaPelea(double salud, bool conFuelle, bool peligroALaVista) =>
        salud >= VuelveAPelear && conFuelle && !peligroALaVista;

    /// <summary>Lo que tarda ESTE bot en dar un paso.</summary>
    private int UnPaso() => (int)(_rng.Next(PasoMinMs, PasoMaxMs) * _ritmo);

    /// <summary>
    /// UN PASO CORRIENDO, el que da huyendo (<see cref="AlejarseAsync"/>) y el que da yendo a algún lado (<see cref="UnPasoHaciaAsync"/>: el
    /// viaje, perseguir la presa, el mercader, el botín): el de quien deja apretada la tecla, igual para todos, y no el propio, que queda
    /// para el paseo.
    ///
    /// <para>Decisión del autor (19/10): viajando y persiguiendo, paso de jugador. Medido en la ronda 83 (`medio1` a `medio7`, con la sonda
    /// del tiempo): el bot pasaba el 48 % del tiempo caminando con destino, a 315 ms el paso en promedio (de 240 a 390 según su ritmo),
    /// unos 48 pasos por cada criatura que mataba.</para>
    ///
    /// <para>El paso propio es el de referencia (<see cref="PasoMinMs"/> a <see cref="PasoMaxMs"/>) por el ritmo de cada uno, de 0,8 a
    /// 1,3, y una criatura da un paso cada 400 ms (<see cref="NpcSystem.MoveEveryTicks"/>): Aldo, con 1,3, camina a 2,6 baldosas por
    /// segundo y el Lobo a 2,5, así que huyendo no se lo sacaba de encima. Las muertes de nivel 1 en la cuna son casi todas de Aldo y
    /// de Bruma (1,2), los dos más lentos, y en `early38` (01/10) Aldo tuvo al Lobo a dos o tres baldosas, huyendo, durante doce y
    /// veinticinco segundos. En las 248 corridas guardadas Aldo murió 23 veces, y Quim, de su misma clase y con 1,1, nueve. El que huye
    /// deja apretada la tecla: el cliente original da un paso cada 209 ms (32 píxeles a 8,5 por cuadro de 18 ms, TileEngine.bas:2808 y
    /// :2846), y así le saca al Lobo casi dos baldosas por segundo.</para>
    /// </summary>
    private int UnPasoCorriendo() => _rng.Next(CorriendoMinMs, CorriendoMaxMs);

    /// <summary>Lo que tarda un paso corriendo: el del cliente original con la tecla apretada (209 ms), con algo de holgura.</summary>
    public const int CorriendoMinMs = 210, CorriendoMaxMs = 240;

    /// <summary>
    /// ¿LO PELIGROSO ESTÁ A TIRO? Si algo de <paramref name="peligros"/> está a <see cref="RadioDeSusto"/> pasos o menos, la distancia a
    /// la que el ciclo huye. Peleando se mira en cada golpe (<see cref="CazarAsync"/>) y viajando en cada paso (<see cref="IrHastaAsync"/>,
    /// salvo escapando), con lo que lo mata de dos golpes (<see cref="LoQueLoMataALaVista"/>): la pelea o el viaje se dejan y la vuelta
    /// del ciclo huye. Quieto corta la pausa (<see cref="QuedarseAsync"/>), con todo lo peligroso.
    ///
    /// <para>La pelea sólo se cortaba por la vida o la energía, y la de lo que ya le pega no mira lo peligroso a la vista (eso es para
    /// elegir a quién atacar). Medido en `early45` (02/10): Aldo, nivel 1 con 17 de vida, recién escapado de un Lobo, se puso a pelear
    /// con lo que lo picaba con el Lobo a cuatro baldosas, y el Lobo lo mató en el medio de la pelea.</para>
    ///
    /// <para>Y el viaje, sólo por la vida, que se cura en el camino. Medido en `alto20` (01/10): Milo, Paladín de nivel 16, yendo de
    /// compras por el 746 se trabó en (54,55) al lado del Zombie Lóbrego, que pega de 55 a 80; se curó con magia tres veces sin moverse
    /// de la baldosa, siempre arriba de <see cref="SeRetira"/>, hasta que un golpe lo mató.</para>
    /// </summary>
    public static bool LoPeligrosoEstaATiro((byte X, byte Y) yo, IReadOnlyCollection<(byte X, byte Y)> peligros) =>
        peligros.Any(p => Math.Abs(p.X - yo.X) + Math.Abs(p.Y - yo.Y) <= RadioDeSusto);

    /// <summary>
    /// ¿LO MATA DE DOS GOLPES CON LA VIDA QUE TIENE? Lo hostil cuyo golpe máximo, dos veces, llega a la vida de ahora: la poción cura lo
    /// que ya pegó, y entre dos golpes así no alcanza a tomar las que hacen falta (como <see cref="LoMataDeDosGolpes"/>, con la vida de
    /// ahora). De lo peligroso, es lo que deja la pelea o corta el viaje (<see cref="LoPeligrosoEstaATiro"/>): el Lobo para el de nivel 1
    /// (17 de vida), el Señor de las sombras (hasta 75) para Elmo, de nivel 14. Lo que pide más golpes se sigue peleando con pociones.
    /// </summary>
    public static bool LoMataDeDosGolpesAhora(NpcInfo? n, int vidaAhora) => n is { Hostile: true, MaxHit: > 0 } && n.MaxHit * 2 >= vidaAhora;

    /// <summary>Dónde está, de lo peligroso que tiene a la vista, lo que lo mata de dos golpes con la vida que tiene
    /// (<see cref="LoMataDeDosGolpesAhora"/>).</summary>
    private List<(byte X, byte Y)> LoQueLoMataALaVista(SentidosDelBot sentidos)
    {
        long version = sentidos.Version;
        if (_loQueMata is { } ya && ReferenceEquals(_mataDe, sentidos) && _mataVersion == version
            && _mataBando == _miBando && _mataDefensa == _defensaMinima)
            return ya;
        var lista = LoQueLoMataALaVistaRecorriendo(sentidos);
        _loQueMata = lista;
        _mataDe = sentidos;
        _mataVersion = version;
        _mataBando = _miBando;
        _mataDefensa = _defensaMinima;
        return lista;
    }

    internal List<(byte X, byte Y)> LoQueLoMataALaVistaRecorriendo(SentidosDelBot sentidos)
    {
        int vida = sentidos.VidaMaxima, nivel = sentidos.Nivel;
        int vidaAhora = (int)Math.Round(sentidos.Salud * vida);
        bool conPociones = SeAnimaComoConPociones(sentidos);
        bool curaVeneno = AntidotosDe(sentidos) > 0;
        return sentidos.DondeEstan(f => EsPeligroso(f, vida, nivel, conPociones, curaVeneno)
                                        && LoMataDeDosGolpesAhora(_entorno.Datos.Npc(f), vidaAhora));
    }

    /// <summary>
    /// ¿Hay algo más importante que lo que está haciendo? Muerto o con la vida en rojo.
    ///
    /// <para>LA ENERGÍA NO ENTRA ACÁ, y es deliberado: caminar no la gasta (el servidor sólo la cobra al
    /// pegar, al trabajar y al nadar), así que cortar un viaje por tenerla baja dejaba a un bot que venía de
    /// pelear sin poder llegar NUNCA a la tienda — cada paso devolvía urgencia, el viaje se abortaba, y el
    /// enfriamiento de compras lo mandaba a esperar quince minutos para volver a fallar igual. Donde la
    /// energía sí importa —pelear y faenar— se mira aparte.</para>
    ///
    /// <para><b>Y AL MUERTO NO LE URGE NADA</b>, que era la otra mitad del mismo error. Con la regla de
    /// arriba, un cadáver devolvía urgencia en CADA paso: o sea que no podía caminar a ningún lado, ni
    /// siquiera hasta el sacerdote, que es lo único que le queda por hacer. Medido: tres de siete bots
    /// muertos y clavados en la misma baldosa durante cuarenta y cinco minutos, uno de ellos en un mapa que
    /// tiene sacerdote. Cuando va de muerto, lo único que cambia el cuadro es volver a estar vivo.</para>
    /// </summary>
    private static bool Urge(SentidosDelBot sentidos, bool deMuerto = false) =>
        deMuerto ? sentidos.Vivo
                 : !sentidos.Vivo || sentidos.Salud < TomaPocion;

    private bool _pasoTrabado;

    /// <summary>¿Sigue el viaje aunque la vida pida parar? Sólo si parar no sirve para nada: vivo, sin pociones que tomar y
    /// sin ninguna criatura hostil cerca de la que haya que escaparse. El viaje de muerto tiene su propia regla.</summary>
    public static bool SigueCaminandoConUrgencia(bool vivo, bool deMuerto, int pocionesDeVida, bool hostilCerca) =>
        vivo && !deMuerto && pocionesDeVida == 0 && !hostilCerca;

    /// <summary>¿Hay una criatura hostil a <see cref="RadioDeSusto"/> pasos o menos?</summary>
    private bool HostilCerca(SentidosDelBot sentidos)
    {
        long version = sentidos.Version;
        if (ReferenceEquals(_hostilDe, sentidos) && _hostilVersion == version) return _hostilCerca;
        bool hay = HostilCercaRecorriendo(sentidos);
        _hostilCerca = hay;
        _hostilDe = sentidos;
        _hostilVersion = version;
        return hay;
    }

    private SentidosDelBot? _hostilDe;
    private long _hostilVersion;
    private bool _hostilCerca;

    internal bool HostilCercaRecorriendo(SentidosDelBot sentidos) =>
        sentidos.MasCercano(ficha => _entorno.Datos.Npc(ficha) is { Hostile: true }) is { Pasos: <= RadioDeSusto };

    /// <summary>Un paseo corto, que es lo que hace cuando no hay nada que cazar. Si se alejó de su zona, el
    /// paseo es de vuelta para adentro.</summary>
    private async Task<bool> PasearAsync(TransporteDeBot transporte, SentidosDelBot sentidos, Task cerrada,
                                         CancellationToken ct, SentidosDelBot.Visible? haciaDonde = null)
    {
        // Al cambiar de mapa, este lugar pasa a ser su zona: las coordenadas de la anterior no significan nada.
        var (x, y) = sentidos.Posicion;
        if (sentidos.CambioDeMapa() || _casa is null) _casa = (x, y);

        int dx = _casa.Value.X - x, dy = _casa.Value.Y - y;
        bool lejos = Math.Abs(dx) + Math.Abs(dy) > RadioDeCasa;
        // HACIA LO QUE VE, NO AL AZAR. Ver <see cref="ElPaseoVaHaciaLaPresa"/>. Volver a la zona manda:
        // sin ese freno el bot se iría siguiendo lo que aparezca y dejaría de tener un lugar.
        (int X, int Y) hacia = lejos ? (dx, dy)
                             : ElPaseoVaHaciaLaPresa(lejos, haciaDonde is not null) && haciaDonde is { } presaALaVista
                                 ? (presaALaVista.X - x, presaALaVista.Y - y)
                                 : (0, 0);
        byte rumbo = hacia != (0, 0) ? SentidosDelBot.RumboHacia(hacia.X, hacia.Y) : (byte)_rng.Next(1, 5);   // 1=N, 2=E, 3=S, 4=O
        // NO SE EMPUJA CONTRA LO QUE TAPA EL PASO: ver `RodeoDelPaseo`.
        if (_pasoTapado is { } tapado && tapado.Mapa == sentidos.Mapa && tapado.Desde == (x, y) && tapado.Rumbo == rumbo)
            rumbo = RodeoDelPaseo(rumbo, hacia.X, hacia.Y, _rng.Next(2));

        int pasos = _rng.Next(PasosMin, PasosMax);
        for (int i = 0; i < pasos && !cerrada.IsCompleted; i++)
        {
            if (PasoSaleDelMapa(_entorno.Datos.MapExits, sentidos.Mapa, sentidos.Posicion, rumbo)) break;   // ver `PasoSaleDelMapa`
            var (px, py) = SentidosDelBot.Paso(rumbo);
            var aca = sentidos.Posicion;
            if (LoArrimaAlPeligro(aca, ((byte)(aca.X + px), (byte)(aca.Y + py)), PeligrosALaVista(sentidos))) break;   // ver `LoArrimaAlPeligro`
            if (!transporte.Mandar(Paquete(ClientPacketId.Walk, w => w.WriteByte(rumbo)))) return false;
            sentidos.PredecirPaso(rumbo);
            await Task.Delay(UnPaso(), ct);
            // El servidor corrige con un PosUpdate el paso que no se dio: quedar donde estaba es que algo tapa esa baldosa.
            if (sentidos.Posicion == aca)
            {
                _pasoTapado = (sentidos.Mapa, aca, rumbo);
                rumbo = RodeoDelPaseo(rumbo, hacia.X, hacia.Y, _rng.Next(2));
            }
            if (sentidos.Salud < TomaPocion) return true;   // se corta el paseo: hay algo más urgente
        }
        return true;
    }

    /// <summary>
    /// EL RODEO DEL PASEO: el rumbo que prueba cuando el paso en <paramref name="tapado"/> no se dio. El otro eje hacia donde va
    /// (<paramref name="dx"/>, <paramref name="dy"/>), si lo hay; si no, de costado, para el lado que dice <paramref name="moneda"/>
    /// (0 o 1). Nunca el mismo rumbo.
    ///
    /// <para>Medido en `oficios13`: un Cazador de nivel 8 pasó media hora en la misma baldosa del 12 tomándose 668 pociones, con un
    /// Goblin al lado que le pegaba y que para él no es presa (no se le pelea) ni peligro (no se huye). El paseo iba hacia una presa
    /// lejana siempre por el mismo rumbo, y el paso rebotaba contra lo que tapaba la baldosa. Reproducido desde el estado guardado
    /// (`clavado1`), la sonda mostró el paso que no se da: un Esqueleto parado en la baldosa de enfrente.</para>
    /// </summary>
    public static byte RodeoDelPaseo(byte tapado, int dx, int dy, int moneda)
    {
        var (px, py) = SentidosDelBot.Paso(tapado);
        if (px != 0 && dy != 0) return SentidosDelBot.RumboHacia(0, dy);
        if (py != 0 && dx != 0) return SentidosDelBot.RumboHacia(dx, 0);
        int lado = moneda == 0 ? -1 : 1;
        return px != 0 ? SentidosDelBot.RumboHacia(0, lado) : SentidosDelBot.RumboHacia(lado, 0);
    }

    /// <summary>El último paso del paseo que no se dio: en qué mapa, desde dónde y hacia dónde.</summary>
    private (int Mapa, (byte X, byte Y) Desde, byte Rumbo)? _pasoTapado;

    /// <summary>
    /// ¿EL PASEO VA HACIA LA PRESA? Si hay una a la vista y no está lejos de su zona, sí; si no, al azar, como siempre.
    ///
    /// <para>El radio del temperamento (<see cref="RadioDeCazaSuyo"/>) decide si INTERRUMPE lo que está haciendo por una
    /// pelea, no si alguna vez va a caminar para ese lado. Con el paseo al azar, una presa fuera de ese radio dejaba al bot
    /// dando vueltas en círculos al lado de algo que no iba a atacar: medido con la sonda del ciclo, esa sola situación era
    /// ~20 % del tiempo de ocho bots, la rama más grande, incluso después de arreglar la paciencia del coto.</para>
    ///
    /// <para>No lo vuelve una persecución: sigue siendo el paseo —unos pocos pasos y una pausa— y la vuelta siguiente vuelve
    /// a decidir. Si en el camino la presa entra en su radio, la agarra la compuerta de pelea. Y volver a la zona manda por
    /// encima: sin ese freno el bot se iría detrás de lo que apareciera y dejaría de tener un lugar.</para>
    /// </summary>
    public static bool ElPaseoVaHaciaLaPresa(bool lejosDeSuZona, bool veUnaPresa) => !lejosDeSuZona && veUnaPresa;

    /// <summary>Dónde considera que es su zona. Se fija al entrar y se muda con él si cambia de mapa.</summary>
    private (byte X, byte Y)? _casa;

    /// <summary>¿Le conviene pelearse con esa criatura? Ataca sólo lo que ataca y se puede atacar —así no se
    /// mete con un ciudadano ni con un guardia, que lo dejarían criminal— y sólo si el golpe del bicho es
    /// chico contra su vida.</summary>
    private bool EsPresa(short ficha, int vidaMaxima, int nivel, bool conPociones, bool curaVeneno) =>
        EsPresaPara(_entorno.Datos.Npc(ficha), vidaMaxima, nivel, conPociones, curaVeneno, _defensaMinima) && !NoLaLastima(ficha);

    /// <summary>La regla de <see cref="EsPresa"/> sobre la ficha sola.</summary>
    public static bool EsPresaPara(NpcInfo? n, int vidaMaxima, int nivel, bool conPociones, bool curaVeneno, int defensaMinima = 0)
    {
        if (n is null || !n.Hostile || !n.Attackable) return false;
        // LA EXPERIENCIA QUE DA ES LA MEDIDA DE LO QUE ES, y el golpe a mano solo NO ALCANZA: un Espectro
        // tiene MaxHit 0 porque pelea con hechizos, así que por el golpe parecía inofensivo — y da treinta y
        // dos mil de experiencia, o sea que mata a un personaje de nivel uno sin despeinarse. Con la
        // experiencia de por medio, un bicho así queda afuera aunque no pegue trompadas.
        if (n.GiveExp > ExperienciaQueSeAnima(nivel)) return false;
        // SIN POCIONES, LO QUE ENVENENA QUEDA AFUERA SI NO HAY CON QUÉ CURARLO. El veneno no se pasa solo, y sin la poción
        // violeta sólo lo cura un sacerdote: medido en `largo2` y `sano1`, un Mago sin pociones muerto una y otra vez por
        // escorpiones y por el veneno.
        if (!conPociones && n.Veneno > 0 && !curaVeneno) return false;
        // Y SIN NADA QUE TOMAR, LA PELEA SE GANA CON LA VIDA QUE SE TIENE: el golpe del bicho tiene que entrar el doble de veces.
        int tolerable = conPociones ? GolpeTolerable : GolpeTolerableSinPociones;
        return GolpeQueRecibe(n, conPociones, defensaMinima) * tolerable <= Math.Max(1, vidaMaxima);
    }

    private int _defensaMinima;

    // Un golpe puede caer en cualquier parte del cuerpo. El escudo suma solo cuando hay armadura.
    private int DefensaMinimaEquipada(SentidosDelBot sentidos)
    {
        int? casco = null, armadura = null, escudo = null;
        foreach (byte ranura in sentidos.RanurasOcupadas())
        {
            if (!sentidos.EstaPuesto(ranura) || _entorno.Datos.Obj(sentidos.QueHayEn(ranura)) is not { } objeto) continue;
            if (objeto.IsHelmet) casco ??= objeto.MinDef;
            else if (objeto.IsArmor) armadura ??= objeto.MinDef;
            else if (objeto.IsShield) escudo ??= objeto.MinDef;
        }
        return Math.Max(0, Math.Min(casco ?? 0, armadura is { } cuerpo ? cuerpo + (escudo ?? 0) : 0));
    }

    private static int GolpeQueRecibe(NpcInfo n, bool conPociones, int defensaMinima) =>
        n.MaxHit > 0 && conPociones ? Math.Max(1, n.MaxHit - defensaMinima) : n.MaxHit;

    /// <summary>Cuántos golpes máximos tiene que aguantar con su vida para animarse a una criatura sin pociones que tomar: el
    /// doble que con pociones.</summary>
    private const int GolpeTolerableSinPociones = GolpeTolerable * 2;

    /// <summary>Con menos pociones de vida que éstas pelea como el que no tiene ninguna: dos o tres peleas duras se las comen.</summary>
    public const int PocionesParaPelear = 10;

    /// <summary>
    /// ¿ESTA POCIÓN CURA EL VENENO? No alcanza con el SubTipo: el 5 es "lanza un hechizo sobre quien la
    /// toma", y hay OCHO pociones así. Sólo las dos Violetas lanzan el hechizo <c>Curar Veneno</c>; las otras
    /// seis lanzan Metamorfosis, Remover parálisis, Desencantar —dos—, Invisibilidad y Sanar.
    ///
    /// <para>Con el SubTipo a secas el bot envenenado se tomaba la de invisibilidad y llamaba a
    /// <c>OlvidarVeneno</c>: creía haberse curado mientras el veneno le seguía sacando vida. Y peor, porque
    /// tener antidoto es lo que decide si una criatura venenosa es presa o peligro: salía a cazar serpientes
    /// creyendo que estaba cubierto.</para>
    /// </summary>
    public static bool CuraElVeneno(ObjInfo? o, SpellInfo? loQueLanza) =>
        o is { IsPotion: true, SubType: PocionQueLanzaUnHechizo } && loQueLanza is { IsCurePoison: true };

    private bool EsPocionQueCuraElVeneno(short obj) =>
        _entorno.Datos.Obj(obj) is { } o && CuraElVeneno(o, _entorno.Datos.Spell((short)o.LanzaHechizo));

    /// <summary>La experiencia de la criatura más grande a la que se anima, según su nivel. Es la forma de
    /// medir "qué tan brava es" que el dato del juego da directo.</summary>
    private static int ExperienciaQueSeAnima(int nivel) => 30 + nivel * 40;

    // La experiencia de la ficha sigue midiendo el desafío al nivel máximo, aunque ya no se cobre.
    internal static int RindeParaEntrenar(NpcInfo? n, int nivel) =>
        n is not null && n.GiveExp >= ExperienciaQueSeAnima(nivel) / 5 ? (int)n.GiveExp : 0;

    /// <summary>¿Suelta oro al morir? Es el <c>GiveGLD</c> de su ficha, que el servidor le paga directo al que
    /// la mata (VB6 MODULO_NPCs.bas:910).</summary>
    private bool PagaOro(short ficha) => _entorno.Datos.Npc(ficha)?.GiveGld > 0;

    /// <summary>Usa el primer objeto del inventario que cumpla la condición. false = no tiene ninguno.</summary>
    private bool Usar(TransporteDeBot transporte, SentidosDelBot sentidos, Func<ObjInfo, bool> sirve)
    {
        byte ranura = sentidos.Ranura(obj => _entorno.Datos.Obj(obj) is { } info && sirve(info));
        return ranura != 0 && transporte.Mandar(Paquete(ClientPacketId.UseItem, w => w.WriteByte(ranura)));
    }

    /// <summary>Pide la resurrección: hay que tener CLICKEADO un sacerdote a diez baldosas, así que primero se
    /// lo clickea si hay uno a la vista. Sin sacerdote no pasa nada, que es lo correcto.</summary>
    private void PedirResurreccion(TransporteDeBot transporte, SentidosDelBot sentidos)
    {
        if (sentidos.MasCercano(EsSacerdote) is not { } c || !AlAlcanceDelAltar(sentidos, c.Quien)) return;
        // DOBLE CLIC, no clic + Resucitate. Es la misma trampa que con la tienda: el `LeftClick` del servidor
        // sondea PRIMERO la baldosa de ABAJO del punto clickeado y `PlayerAt` no excluye al que clickea, así
        // que un bot parado justo debajo del sacerdote se targeteaba A SÍ MISMO y `Resucitate` contestaba "no
        // tenés nada clickeado". `HandleDoubleClick` resuelve el NPC de la baldosa y revive él mismo
        // (VB6 Acciones.bas:304), sin pasar por el target.
        transporte.Mandar(Paquete(ClientPacketId.DoubleClick, w => w.WriteByte(c.Quien.X).WriteByte(c.Quien.Y)));
    }

    // ── Los paquetes ──────────────────────────────────────────────────────────────────────────────────

    private byte[] CrearCuenta() => Paquete(ClientPacketId.CreateNewAccount, w => w
        .WriteAsciiString(_cuenta).WriteAsciiString(_clave!).WriteAsciiString(CodigoDeRecuperacion())
        .WriteByte(Version.Mayor).WriteByte(Version.Menor).WriteByte(Version.Revision));

    private byte[] CrearPersonaje()
    {
        var (raza, genero, clase, hogar, cabeza) = Aspecto();
        return Paquete(ClientPacketId.LoginNewChar, w => w
            .WriteAsciiString(_cuenta).WriteAsciiString(_clave!)
            .WriteByte(Version.Mayor).WriteByte(Version.Menor).WriteByte(Version.Revision)
            .WriteAsciiString(Nombre)
            .WriteByte(raza).WriteByte(genero).WriteByte(clase).WriteByte(hogar)
            .WriteInteger(cabeza)
            .WriteAsciiString(Mac).WriteLong(0));
    }

    private byte[] Entrar() => Paquete(ClientPacketId.LoginExistingChar, w => w
        .WriteAsciiString(_cuenta).WriteAsciiString(_clave!)
        .WriteByte(Version.Mayor).WriteByte(Version.Menor).WriteByte(Version.Revision)
        .WriteAsciiString(Nombre).WriteAsciiString(Mac).WriteLong(0));

    private static byte[] Paquete(ClientPacketId id, Action<ByteQueueWriter> campos)
    {
        var w = new ByteQueueWriter().WriteByte((byte)id);
        campos(w);
        return w.ToArray();
    }

    // ── Quién es este bot ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Raza, género, clase, tierra natal y cara. Sale de una semilla derivada del NOMBRE y no del
    /// azar del arranque: así el bot se ve siempre igual, aunque alguna vez haya que recrearle el personaje.</summary>
    /// <summary>
    /// EL REPARTO DE CLASES. Un dado por bot deja clases en cero: sembrando un <c>Random</c> con el hash del
    /// nombre, la lista de cuarenta y ocho nombres —que es el techo, no hay más— da Gladiador seis veces y
    /// LEÑADOR, CARPINTERO y SASTRE NINGUNA. Y el oficio del Leñador está entero en el bot (el hacha, la leña, la
    /// skill de talar, los árboles de <see cref="QueCuentaComoTrabajo"/>) con sus tests en verde: escrito, probado
    /// y sin correr nunca en el juego.
    ///
    /// <para>El orden no es casual: los primeros ocho —que es con cuantos se arranca— cubren los dos oficios de juntar
    /// (el Leñador y el Pescador), el Druida, que junta raíces y prepara pociones, dos clases de maná más y tres de
    /// combate, así que una corrida corta ya ejercita casi todos los caminos que el bot sabe recorrer. El Carpintero y
    /// el Sastre quedaron al final de cuando el bot todavía no fabricaba.</para>
    ///
    /// <para>El Minero y el Herrero completan los oficios. El minero espera a poder viajar sin peligro a los yacimientos;
    /// el herrero consigue los lingotes en subastas. Los personajes existentes conservan su clase.</para>
    ///
    /// <para>Da la vuelta: con dieciocho bots hay uno de cada clase.</para>
    /// </summary>
    public static readonly IReadOnlyList<byte> Reparto = new byte[] { 13, 2, 3, 11, 1, 8, 10, 7, 17, 4, 18, 5, 9, 6, 15, 16, 14, 12 };

    /// <summary>Qué clase le toca al bot número <paramref name="indice"/> del poblado.</summary>
    public static byte ClaseQueLeToca(int indice) => Reparto[indice % Reparto.Count];

    /// <summary>
    /// LA RAZA QUE LE CONVIENE A LA CLASE, entre las dos que recomienda el tester (20/11). Antes salía al azar entre las
    /// seis y había Magos orcos y Guerreros gnomos. Las clases de oficio van con Enano u Orco, salvo el Druida, que pelea con
    /// magia. Los números son los de <c>eRaza</c>: Humano 1, Elfo 2, Drow 3, Gnomo 4, Enano 5, Orco 6.
    /// <para>Sólo decide al CREAR el personaje: el que ya existe conserva la suya, que el bot lee de <c>MiniStats</c> al entrar.</para>
    /// </summary>
    internal static byte RazaParaLaClase(byte clase, int dado)
    {
        const byte Humano = 1, Elfo = 2, Drow = 3, Gnomo = 4, Enano = 5, Orco = 6;
        var (una, otra) = clase switch
        {
            GameLimits.ClaseMago or GameLimits.ClaseDruida => (Gnomo, Elfo),
            GameLimits.ClaseClerigo or GameLimits.ClaseBardo => (Drow, Humano),
            GameLimits.ClaseAsesino or GameLimits.ClasePaladin or GameLimits.ClaseNigromante => (Humano, Drow),
            GameLimits.ClaseGuerrero or GameLimits.ClaseLadron or GameLimits.ClaseGladiador => (Orco, Enano),
            GameLimits.ClaseCazador => (Elfo, Humano),
            ClaseMercenario => (Drow, Enano),
            _ => (Enano, Orco),   // Pescador, Herrero, Leñador, Minero, Carpintero y Sastre
        };
        return dado == 0 ? una : otra;
    }

    private const byte ClaseMercenario = GameLimits.ClaseMercenario;

    private (byte Raza, byte Genero, byte Clase, byte Hogar, short Cabeza) Aspecto()
    {
        int semilla = 17;
        foreach (char c in Nombre) semilla = unchecked(semilla * 31 + c);
        var r = new Random(semilla);
        byte genero = (byte)r.Next(1, 3);
        int dadoDeLaRaza = r.Next(2);
        // LA CLASE SALE DEL REPARTO, no del dado. Un nombre que no está en el poblado —no pasa hoy— sortea entre las del reparto.
        int suLugar = PobladoDeBots.LugarEnElPoblado(Nombre);
        byte clase = suLugar >= 0 ? ClaseQueLeToca(suLugar) : Reparto[r.Next(Reparto.Count)];
        byte raza = RazaParaLaClase(clase, dadoDeLaRaza);
        byte hogar = (byte)r.Next(1, Cities.MaxTierraNatal + 1);
        var rango = Equipment.HeadRange(raza, genero);
        short cabeza = rango is null ? (short)1 : (short)r.Next(rango.Value.Min, rango.Value.Max + 1);
        return (raza, genero, clase, hogar, cabeza);
    }

    /// <summary>Contraseña larga y al azar. NO se deriva del nombre: una clave que se puede calcular sabiendo
    /// de quién es la cuenta es una puerta de atrás a esa cuenta, aunque la cuenta sea de un bot.</summary>
    private static string NuevaClave() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>El PIN de recuperación: cuatro números, como pide el alta de cuentas. Al azar, y no se guarda
    /// en ningún lado — con la contraseña alcanza para volver a entrar, y con el PIN se le cambia la
    /// contraseña a la cuenta.</summary>
    private static string CodigoDeRecuperacion() => RandomNumberGenerator.GetInt32(1000, 10000).ToString();

    /// <summary>La versión que declara el bot es la de ESTE servidor, así entra igual si el host prende el
    /// control de versión del cliente (la clave <c>Version</c> del Server.ini) con la que repartió.</summary>
    private static readonly (byte Mayor, byte Menor, byte Revision) Version = LeerVersion();

    private static (byte, byte, byte) LeerVersion()
    {
        var partes = Build.Version.Split('.');
        byte Parte(int i) => partes.Length > i && byte.TryParse(partes[i], out byte b) ? b : (byte)0;
        return (Parte(0), Parte(1), Parte(2));
    }

    // ── Ayudas ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>El texto de un <c>ConsoleMsg</c>: id, Int16 de largo, y los bytes. Se decodifica a mano
    /// justamente porque es el ÚNICO paquete con contenido que el bot mira, y sólo para poder contar por qué
    /// el servidor lo rechazó. Interpretar el resto del mundo es la etapa siguiente.</summary>
    private static string TextoDeConsola(byte[] p)
    {
        if (p.Length < 3) return "";
        int largo = p[1] | (p[2] << 8);
        if (largo <= 0 || 3 + largo > p.Length) return "";
        return Codec.Ansi.GetString(p, 3, largo);
    }

    /// <summary>Espera un paso del login, con plazo. false = el servidor no contestó, o cerró la sesión.</summary>
    private static async Task<bool> Espera(Task senal, CancellationToken ct)
    {
        using var plazo = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var demora = Task.Delay(PlazoDeRespuestaMs, plazo.Token);
        var cual = await Task.WhenAny(senal, demora);
        plazo.Cancel();   // corta la demora si ganó la señal
        return cual == senal && senal.IsCompletedSuccessfully;   // el cierre de la sesión la completa con excepción
    }
}
