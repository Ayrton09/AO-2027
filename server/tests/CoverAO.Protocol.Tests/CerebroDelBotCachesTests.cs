using System.Reflection;
using CoverAO.Protocol;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// Lo que el cerebro del bot guarda para no recalcular (pociones, peligros a la vista, lo que lo mata, hostil cerca, bots por mapa)
/// dice lo mismo que recorrer todo de nuevo, sobre las mismas secuencias de paquetes y de estado.
/// </summary>
public sealed class CerebroDelBotCachesTests
{
    private static readonly Lazy<(GameData Datos, Navegante Mapas)> Mundo = new(() =>
    {
        var datos = GameData.Load();
        return (datos, new Navegante(datos));
    });

    private const BindingFlags Privado = BindingFlags.Instance | BindingFlags.NonPublic;

    private static T Llamar<T>(Bot bot, string nombre, params object[] args) =>
        (T)typeof(Bot).GetMethod(nombre, Privado | BindingFlags.Public)!.Invoke(bot, args)!;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Pociones_peligros_lo_que_mata_y_hostil_cerca_dan_lo_mismo_que_recorrer(int semilla)
    {
        var (datos, mapas) = Mundo.Value;
        var rng = new Random(semilla);
        const short mapa = 18;
        var sitio = (from y in Enumerable.Range(20, 60)
                     from x in Enumerable.Range(20, 60)
                     where (from dy in Enumerable.Range(-1, 3)
                            from dx in Enumerable.Range(-1, 3)
                            select datos.IsBlockedTile(mapa, x + dx, y + dy)).All(b => !b)
                     select (X: (byte)x, Y: (byte)y)).First();
        var bot = new Bot("Rufo", null, new EntornoDeBots(null!, new ServerIni(), 0, 0, datos, mapas, null!), 1);
        var s = new SentidosDelBot { MiNombre = "Rufo" };
        var yo = new Player
        {
            CharIndex = 500, Name = "Rufo", Account = "rufo_test", Pos = new WorldPos(mapa, sitio.X, sitio.Y), Level = 24,
            FactionStatus = Player.StatusCiudadano, MaxHp = 200, Hp = 200, MaxStamina = 300, Stamina = 300,
        };
        s.Recibir(ServerMessages.UserIndexInServer(500));
        s.Recibir(ServerMessages.ChangeMap(mapa));
        s.Recibir(ServerMessages.CharacterCreate(yo));
        s.Recibir(ServerMessages.UpdateUserStats(yo));

        var esVida = (Func<short, bool>)Delegate.CreateDelegate(typeof(Func<short, bool>), bot, typeof(Bot).GetMethod("EsPocionDeVida", Privado)!);
        var esAntidoto = (Func<short, bool>)Delegate.CreateDelegate(typeof(Func<short, bool>), bot, typeof(Bot).GetMethod("EsPocionQueCuraElVeneno", Privado)!);
        var objetos = datos.Objects.Keys.Select(k => (short)k).ToList();
        var vidas = objetos.Where(esVida).Take(3).ToList();
        var antidotos = objetos.Where(esAntidoto).Take(2).ToList();
        var otros = objetos.Where(o => !esVida(o) && !esAntidoto(o)).Take(3).ToList();
        Assert.NotEmpty(vidas);
        Assert.NotEmpty(antidotos);
        var fichas = datos.Npcs.Values.Where(n => n.Hostile && n.MaxHit > 0).OrderBy(n => n.MaxHit)
            .Where((_, i) => i % 7 == 0).Take(14).ToList();
        fichas.AddRange(datos.Npcs.Values.Where(n => !n.Hostile).Take(2));
        var campoBando = typeof(Bot).GetField("_miBando", Privado)!;
        var campoDefensa = typeof(Bot).GetField("_defensaMinima", Privado)!;

        int hits = 0, comparaciones = 0;
        for (int paso = 0; paso < 1500; paso++)
        {
            switch (rng.Next(11))
            {
                case 0:
                case 1:
                {
                    var ficha = fichas[rng.Next(fichas.Count)];
                    s.Recibir(ServerMessages.CharacterCreate(new Npc
                    {
                        CharIndex = (short)(600 + rng.Next(12)), Template = ficha, Hp = ficha.MaxHp,
                        Pos = new WorldPos(mapa, (byte)(sitio.X + rng.Next(-6, 7)), (byte)(sitio.Y + rng.Next(-6, 7))),
                    }));
                    break;
                }
                case 2:
                case 3:
                    s.Recibir(ServerMessages.CharacterMove((short)(600 + rng.Next(12)), (byte)(sitio.X + rng.Next(-6, 7)), (byte)(sitio.Y + rng.Next(-6, 7))));
                    break;
                case 4: s.Recibir(ServerMessages.CharacterRemove((short)(600 + rng.Next(12)), false)); break;
                case 5: s.Recibir(ServerMessages.UpdateHP((short)rng.Next(0, 201))); break;
                case 6:
                    yo.Level = (byte)rng.Next(1, 40);
                    yo.MaxHp = rng.Next(30, 400);
                    yo.Hp = rng.Next(0, yo.MaxHp + 1);
                    s.Recibir(ServerMessages.UpdateUserStats(yo));
                    break;
                case 7:
                {
                    var pool = rng.Next(3) switch { 0 => vidas, 1 => antidotos, _ => otros };
                    s.Recibir(ServerMessages.ChangeInventorySlot((byte)rng.Next(1, 6), pool[rng.Next(pool.Count)], (short)rng.Next(0, 30), false, 0, 1));
                    break;
                }
                case 8: s.PredecirPaso((byte)rng.Next(1, 5)); break;
                case 9:
                    campoBando.SetValue(bot, (byte)rng.Next(0, 4));
                    campoDefensa.SetValue(bot, rng.Next(0, 3) * 10);
                    break;
                default: break;   // sin cambios: la consulta repetida tiene que caer en lo guardado
            }
            for (int veces = 0; veces < 2; veces++)
            {
                comparaciones++;
                Assert.Equal(s.CuantoTiene(esVida), bot.PocionesDeVida(s));
                Assert.Equal(s.CuantoTiene(esAntidoto), bot.AntidotosDe(s));
                Assert.Equal(bot.PeligrosALaVistaRecorriendo(s), Llamar<List<(byte X, byte Y)>>(bot, "PeligrosALaVista", s));
                Assert.Equal(bot.LoQueLoMataALaVistaRecorriendo(s), Llamar<List<(byte X, byte Y)>>(bot, "LoQueLoMataALaVista", s));
                Assert.Equal(bot.HostilCercaRecorriendo(s), Llamar<bool>(bot, "HostilCerca", s));
                if (veces == 1) hits++;
            }
        }
        Assert.True(hits > 0 && comparaciones > hits);
    }

    [Fact]
    public void El_indice_de_bots_por_mapa_dice_lo_mismo_que_recorrer_las_fichas_publicadas()
    {
        var (datos, mapas) = Mundo.Value;
        var entorno = new EntornoDeBots(null!, new ServerIni(), 0, 0, datos, mapas, null!);
        var rng = new Random(7);
        var publicar = typeof(Bot).GetMethod("PublicarFicha", Privado)!;
        var retirar = typeof(Bot).GetMethod("RetirarFicha", Privado)!;
        var bots = new List<(Bot Bot, SentidosDelBot S, Player Yo)>();
        for (int i = 0; i < 12; i++)
        {
            var bot = new Bot("Bot" + i, null, entorno, 1);
            var s = new SentidosDelBot { MiNombre = "Bot" + i };
            var yo = new Player
            {
                CharIndex = (short)(500 + i), Name = "Bot" + i, Account = "t" + i, Pos = new WorldPos(18, 40, 40), Level = 10,
                FactionStatus = Player.StatusCiudadano, MaxHp = 100, Hp = 100,
            };
            s.Recibir(ServerMessages.UserIndexInServer(yo.CharIndex));
            s.Recibir(ServerMessages.ChangeMap(18));
            s.Recibir(ServerMessages.CharacterCreate(yo));
            s.Recibir(ServerMessages.UpdateUserStats(yo));
            bots.Add((bot, s, yo));
        }
        var adentro = new HashSet<int>();
        for (int paso = 0; paso < 2000; paso++)
        {
            int i = rng.Next(bots.Count);
            var (bot, s, yo) = bots[i];
            switch (rng.Next(5))
            {
                case 0:
                    if (adentro.Add(i)) entorno.EnElMundo[bot.Nombre] = bot;
                    publicar.Invoke(bot, new object[] { s });
                    break;
                case 1:
                    s.Recibir(ServerMessages.ChangeMap((short)rng.Next(1, 5)));
                    break;
                case 2:
                    yo.Level = (byte)rng.Next(1, 30);
                    yo.Hp = rng.Next(0, 3) == 0 ? 0 : yo.MaxHp;
                    s.Recibir(ServerMessages.UpdateUserStats(yo));
                    break;
                case 3:
                    if (adentro.Remove(i))
                    {
                        entorno.EnElMundo.TryRemove(new KeyValuePair<string, Bot>(bot.Nombre, bot));
                        retirar.Invoke(bot, null);
                    }
                    break;
                default:
                    if (adentro.Contains(i)) publicar.Invoke(bot, new object[] { s });
                    break;
            }
            foreach (var (consultor, _, _) in bots)
            {
                var viejo = consultor.OtrosBotsPorMapaRecorriendo();
                for (int m = 0; m <= 5; m++)
                {
                    var nuevo = entorno.PorMapa.Otros(m, consultor);
                    Assert.Equal(viejo.TryGetValue(m, out var l) ? l.OrderBy(e => e.Nombre).ToList() : null,
                                 nuevo?.OrderBy(e => e.Nombre).ToList());
                }
            }
        }
    }
}
