using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// EL NAVEGANTE RAPIDO DA LO MISMO QUE EL DE ANTES. <see cref="NaveganteReferencia"/> es una copia del navegante previo a las partes
/// conexas por mapa; acá se comparan las dos sobre la data real, con miles de consultas, y se mide cuánto cuesta cada una.
/// </summary>
public class NaveganteEquivalenciaTests
{
    private readonly ITestOutputHelper _salida;
    public NaveganteEquivalenciaTests(ITestOutputHelper salida) => _salida = salida;

    private static readonly Lazy<GameData> Datos = new(GameData.Load);

    private static int Clave(byte x, byte y) => x | (y << 8);

    private static List<int> MapasDePrueba(GameData d, int cuantos, int semilla)
    {
        var rnd = new Random(semilla);
        var conSalidas = d.MapExits.Keys.Select(k => k.Map).Distinct().OrderBy(m => m).ToList();
        var conCriaturas = conSalidas.Where(m => d.MapSpawns.ContainsKey(m)).ToList();
        var elegidos = new List<int>();
        // La cuna, los pueblos del mapa 1..20, y el resto al azar, con salidas.
        elegidos.AddRange(conSalidas.Where(m => m <= 20).Take(8));
        elegidos.AddRange(conCriaturas.OrderBy(_ => rnd.Next()).Take(cuantos));
        elegidos.AddRange(conSalidas.OrderBy(_ => rnd.Next()).Take(cuantos / 3));
        return elegidos.Distinct().ToList();
    }

    /// <summary>Baldosas de partida de un mapa: pisables al azar, no pisables, salidas, y bordes fuera del recuadro.</summary>
    private static List<(byte X, byte Y)> Partidas(GameData d, int mapa, Random rnd, int pisables)
    {
        var r = new List<(byte X, byte Y)>();
        int hechas = 0;
        for (int i = 0; i < 4000 && hechas < pisables; i++)
        {
            byte x = (byte)rnd.Next(9, 93), y = (byte)rnd.Next(7, 95);
            if (d.IsBlockedTile(mapa, x, y) || d.IsWater(mapa, x, y)) continue;
            r.Add((x, y)); hechas++;
        }
        int imp = 0;
        for (int i = 0; i < 4000 && imp < 4; i++)
        {
            byte x = (byte)rnd.Next(1, 101), y = (byte)rnd.Next(1, 101);
            if (!d.IsBlockedTile(mapa, x, y) && !d.IsWater(mapa, x, y)) continue;
            r.Add((x, y)); imp++;
        }
        foreach (var k in d.MapExits.Keys.Where(k => k.Map == mapa).OrderBy(_ => rnd.Next()).Take(4)) r.Add(((byte)k.X, (byte)k.Y));
        r.Add((1, 1)); r.Add((100, 100)); r.Add((0, 50)); r.Add((50, 0)); r.Add((9, 7)); r.Add((92, 94));
        return r;
    }

    private static string Describir<T>(T t) => t?.ToString() ?? "null";

    [Fact]
    public void Alcanzables_y_MapasPorSuEntrada_dan_lo_mismo_que_el_de_antes()
    {
        var d = Datos.Value;
        var nuevo = new Navegante(d);
        var viejo = new NaveganteReferencia(d);
        var rnd = new Random(7);
        int consultas = 0, mapasN = 0;
        foreach (int mapa in MapasDePrueba(d, 18, 11))
        {
            mapasN++;
            var partidas = Partidas(d, mapa, rnd, 12);
            var puertas = d.MapExits.Keys.Where(k => k.Map == mapa).Take(3).Select(k => ((byte)k.X, (byte)k.Y)).ToList();
            foreach (var p in partidas.Take(6))
            {
                Assert.True(viejo.Alcanzables(mapa, p).SetEquals(nuevo.Alcanzables(mapa, p)), $"Alcanzables mapa {mapa} desde {p}");
                consultas++;
                // Dos veces: la segunda sale del conjunto compartido.
                Assert.True(viejo.Alcanzables(mapa, p).SetEquals(nuevo.Alcanzables(mapa, p)));
                consultas++;
                foreach (var puerta in puertas)
                {
                    var libres = Navegante.BaldosasQueDestraba(puerta);
                    Assert.True(viejo.Alcanzables(mapa, p, libres).SetEquals(nuevo.Alcanzables(mapa, p, libres)), $"Alcanzables con libres {puerta}");
                    consultas++;
                }
            }
            // MapasPorSuEntrada: la lista entera, en orden, con distintos topes, filtros y puertas abiertas.
            foreach (var p in partidas.Take(3))
            {
                foreach (int tope in new[] { 1, 4 })
                foreach (var filtro in new Func<int, bool>?[] { null, m => m % 7 != 0, m => m % 3 != 1 })
                {
                    var a = viejo.MapasPorSuEntrada(mapa, p, filtro, tope).ToList();
                    var b = nuevo.MapasPorSuEntrada(mapa, p, filtro, tope).ToList();
                    Assert.Equal(a, b);
                    consultas++;
                }
                foreach (var puerta in puertas.Take(2))
                {
                    var libres = Navegante.BaldosasQueDestraba(puerta);
                    Assert.Equal(viejo.MapasPorSuEntrada(mapa, p, null, 3, libres).ToList(), nuevo.MapasPorSuEntrada(mapa, p, null, 3, libres).ToList());
                    consultas++;
                }
            }
        }
        _salida.WriteLine($"{consultas} consultas en {mapasN} mapas");
        Assert.True(consultas > 1000);
    }

    [Fact]
    public void PuertaHacia_Camino_y_HayComoLlegar_dan_lo_mismo_que_el_de_antes()
    {
        var d = Datos.Value;
        var nuevo = new Navegante(d);
        var viejo = new NaveganteReferencia(d);
        var rnd = new Random(21);
        int consultas = 0, conRespuesta = 0;
        var mapas = MapasDePrueba(d, 6, 5);
        foreach (int mapa in mapas)
        {
            var partidas = Partidas(d, mapa, rnd, 6);
            var alcanzadosPorVarios = viejo.MapasPorSuEntrada(mapa, partidas[0], null, 5).Select(m => m.Mapa).Distinct().ToList();
            foreach (var p in partidas.Take(6))
            {
                // Destinos: mapas que se alcanzan, uno cualquiera de la data y el propio.
                var destinos = alcanzadosPorVarios.OrderBy(_ => rnd.Next()).Take(3).ToList();
                destinos.Add(mapas[rnd.Next(mapas.Count)]);
                destinos.Add(mapa);
                foreach (int destino in destinos)
                {
                    (byte X, byte Y)? meta = null;
                    // Una meta pisable del destino, o una cualquiera.
                    for (int i = 0; i < 200; i++)
                    {
                        byte x = (byte)rnd.Next(9, 93), y = (byte)rnd.Next(7, 95);
                        if (!d.IsBlockedTile(destino, x, y) && !d.IsWater(destino, x, y)) { meta = (x, y); break; }
                    }
                    foreach (var metaUsada in new (byte X, byte Y)?[] { null, meta })
                    foreach (bool soloALaMeta in new[] { false, true })
                    foreach (var filtro in new Func<int, bool>?[] { null, m => m % 5 != 0 })
                    foreach (int tope in new[] { 5 })
                    foreach (var desde in new (byte X, byte Y)?[] { p, null })
                    {
                        var a = viejo.PuertaHacia(mapa, destino, desde, metaUsada, filtro, tope, soloALaMeta);
                        var b = nuevo.PuertaHacia(mapa, destino, desde, metaUsada, filtro, tope, soloALaMeta);
                        Assert.True(a == b, $"PuertaHacia {mapa}->{destino} desde {Describir(desde)} meta {Describir(metaUsada)}: {Describir(a)} vs {Describir(b)}");
                        consultas++;
                        if (a is not null) conRespuesta++;
                    }
                }
                // Camino / HayComoLlegar entre baldosas del mismo mapa, con y sin lo que se evita.
                for (int k = 0; k < 4; k++)
                {
                    var q = Partidas(d, mapa, rnd, 1)[0];
                    var evitar = new HashSet<(byte X, byte Y)>();
                    var c0 = viejo.Camino(mapa, p, q);
                    if (c0 is { Count: > 2 }) evitar.Add(c0[c0.Count / 2]);
                    foreach (var ev in new IReadOnlySet<(byte X, byte Y)>?[] { null, evitar })
                    {
                        var a = viejo.Camino(mapa, p, q, ev);
                        var b = nuevo.Camino(mapa, p, q, ev);
                        Assert.Equal(a, b);
                        Assert.Equal(viejo.HayComoLlegar(mapa, p, q, 3, ev), nuevo.HayComoLlegar(mapa, p, q, 3, ev));
                        Assert.Equal(viejo.LejosDe(mapa, p, q, 12, ev), nuevo.LejosDe(mapa, p, q, 12, ev));
                        consultas += 3;
                    }
                }
            }
        }
        _salida.WriteLine($"{consultas} consultas ({conRespuesta} con puerta) en {mapas.Count} mapas");
        Assert.True(consultas > 1500);
        Assert.True(conRespuesta > 150);
    }

    [Fact]
    public void El_resto_de_las_busquedas_del_navegante_dan_lo_mismo()
    {
        var d = Datos.Value;
        var nuevo = new Navegante(d);
        var viejo = new NaveganteReferencia(d);
        var rnd = new Random(33);
        int consultas = 0;
        foreach (int mapa in MapasDePrueba(d, 10, 3))
        {
            foreach (var p in Partidas(d, mapa, rnd, 3))
            {
                Func<int, bool> sirve = n => n % 4 == 0;
                Assert.Equal(viejo.DondeHay(mapa, p, sirve), nuevo.DondeHay(mapa, p, sirve));
                Assert.Equal(viejo.MapaMasCercano(mapa, p, m => m % 3 == 0), nuevo.MapaMasCercano(mapa, p, m => m % 3 == 0));
                Assert.Equal(viejo.CuantasSeAlcanzan(mapa, p, sirve), nuevo.CuantasSeAlcanzan(mapa, p, sirve));
                Assert.Equal(viejo.SeLlegaA(mapa, p, 1), nuevo.SeLlegaA(mapa, p, 1));
                Assert.Equal(viejo.CotoMasPoblado(mapa, p, sirve, 3), nuevo.CotoMasPoblado(mapa, p, sirve, 3));
                consultas += 5;
                foreach (var puerta in d.MapExits.Keys.Where(k => k.Map == mapa).Take(2).Select(k => ((byte)k.X, (byte)k.Y)))
                {
                    Assert.Equal(viejo.SeLlegaAbriendoUnaPuerta(mapa, p, sirve), nuevo.SeLlegaAbriendoUnaPuerta(mapa, p, sirve));
                    Assert.Equal(viejo.AbrirlaDaCamino(mapa, p, puerta, sirve), nuevo.AbrirlaDaCamino(mapa, p, puerta, sirve));
                    Assert.Equal(viejo.CaminoAUnaPuertaHermana(mapa, p, puerta, new HashSet<(byte, byte)>()),
                                 nuevo.CaminoAUnaPuertaHermana(mapa, p, puerta, new HashSet<(byte, byte)>()));
                    consultas += 3;
                }
            }
        }
        _salida.WriteLine($"{consultas} consultas");
        Assert.True(consultas > 500);
    }

    /// <summary>Bloquear y desbloquear una baldosa entre consultas: lo calculado por mapa se descarta y vuelve a coincidir.</summary>
    [Fact]
    public void Un_bloqueo_o_una_salida_nueva_invalidan_lo_calculado()
    {
        var d = GameData.Load();   // propio: este test modifica el mundo
        var nuevo = new Navegante(d);
        var viejo = new NaveganteReferencia(d);
        var rnd = new Random(99);
        int cambios = 0;
        foreach (int mapa in MapasDePrueba(d, 8, 2))
        {
            var partidas = Partidas(d, mapa, rnd, 5).Take(5).ToList();
            void Comparar(string cuando)
            {
                foreach (var p in partidas.Take(6))
                {
                    Assert.True(viejo.Alcanzables(mapa, p).SetEquals(nuevo.Alcanzables(mapa, p)), $"{cuando}: mapa {mapa} desde {p}");
                    Assert.Equal(viejo.MapasPorSuEntrada(mapa, p).ToList(), nuevo.MapasPorSuEntrada(mapa, p).ToList());
                }
            }
            Comparar("antes");   // arma lo calculado
            // Bloquea un tramo de baldosas pisables a lo largo del camino: parte la zona.
            var desde = partidas[0];
            var otro = partidas[1];
            var camino = nuevo.Camino(mapa, desde, otro);
            var aBloquear = new List<(int X, int Y)>();
            if (camino is { Count: > 4 }) for (int i = 1; i < camino.Count - 1; i++) aBloquear.Add((camino[i].X, camino[i].Y));
            else aBloquear.Add((desde.X + 1, desde.Y));
            foreach (var (x, y) in aBloquear) d.SetTileBlocked(mapa, x, y, true);
            cambios++;
            Comparar("bloqueado");
            foreach (var (x, y) in aBloquear) d.SetTileBlocked(mapa, x, y, false);
            cambios++;
            Comparar("desbloqueado");
            // Una puerta que se abre (el .csm la trae bloqueada).
            d.AddBlocked(mapa, desde.X, desde.Y);
            Comparar("agregado");
            // Una salida nueva y su borrado.
            d.SetMapExit(mapa, otro.X, otro.Y, mapa == 1 ? 2 : 1, 50, 50);
            Comparar("salida nueva");
            d.RemoveMapExit(mapa, otro.X, otro.Y);
            Comparar("salida borrada");
        }
        Assert.True(cambios >= 20);
    }

    /// <summary>MIDE antes y después: tiempo y bytes asignados de N llamadas típicas a PuertaHacia (el viaje de cada paso del bot).</summary>
    [Fact]
    public void Medicion_de_PuertaHacia()
    {
        var d = Datos.Value;
        var nuevo = new Navegante(d);
        var viejo = new NaveganteReferencia(d);
        var rnd = new Random(5);
        var consultas = new List<(int Mapa, (byte X, byte Y) Desde, int Destino, (byte X, byte Y) Meta)>();
        var mapas = d.MapSpawns.Keys.Where(m => d.MapExits.Keys.Any(k => k.Map == m)).OrderBy(m => m).Take(40).ToList();
        foreach (int mapa in mapas)
        {
            var p = Partidas(d, mapa, rnd, 1)[0];
            var lejanos = viejo.MapasPorSuEntrada(mapa, p, null, 4).Select(m => m.Mapa).ToList();
            if (lejanos.Count == 0) continue;
            int destino = lejanos[rnd.Next(lejanos.Count)];
            var meta = Partidas(d, destino, rnd, 1)[0];
            consultas.Add((mapa, p, destino, meta));
        }
        Assert.True(consultas.Count >= 25);
        const int Vueltas = 1;
        long Medir(Func<(int Mapa, (byte X, byte Y) Desde, int Destino, (byte X, byte Y) Meta), object?> f, out long bytes)
        {
            foreach (var c in consultas) f(c);   // calentamiento (arma lo calculado por mapa)
            GC.Collect(); GC.WaitForPendingFinalizers();
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int v = 0; v < Vueltas; v++) foreach (var c in consultas) f(c);
            sw.Stop();
            bytes = GC.GetAllocatedBytesForCurrentThread() - b0;
            return sw.ElapsedMilliseconds;
        }
        long msV = Medir(c => viejo.PuertaHacia(c.Mapa, c.Destino, c.Desde, c.Meta, m => m % 11 != 0, 5), out long bV);
        long msN = Medir(c => nuevo.PuertaHacia(c.Mapa, c.Destino, c.Desde, c.Meta, m => m % 11 != 0, 5), out long bN);
        int n = consultas.Count * Vueltas;
        _salida.WriteLine($"PuertaHacia x{n}: antes {msV} ms, {bV / 1024 / 1024} MB ({bV / n} B/llamada); despues {msN} ms, {bN / 1024 / 1024} MB ({bN / n} B/llamada)");
        Assert.True(msN <= msV);
        Assert.True(bN < bV);
    }
}
