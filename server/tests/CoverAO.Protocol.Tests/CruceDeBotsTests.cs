using System;
using System.Collections.Generic;
using System.Linq;
using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// DOS BOTS QUE SE CRUZAN DE FRENTE SE ESQUIVAN POR LADOS DISTINTOS. Lo reportó el tester (03/12): iban por el mismo camino en
/// sentido contrario, al chocarse los dos se corrían para el mismo lado y se seguían chocando. Con la regla de
/// <see cref="Bot.IzquierdaAEvitar"/> cada uno sale por su derecha, que para el que viene de frente es el otro costado.
/// </summary>
public class CruceDeBotsTests
{
    private static readonly Lazy<GameData> Datos = new(() =>
    {
        var d = GameData.Load();
        Assert.False(d.SourceDir is null, "el test necesita la gamedata en disco");
        return d;
    });

    private static readonly SentidosDelBot.Visible Persona = new(7, 51, 50, 0, Nombre: "Fabia");
    private static readonly SentidosDelBot.Visible Criatura = new(9, 51, 50, 12, Nombre: "Lobo");

    [Theory]
    // paso hacia el que tapa | baldosa de su izquierda
    [InlineData(1, 0, 0, -1)]    // yendo al este, la izquierda es el norte
    [InlineData(-1, 0, 0, 1)]    // al oeste, el sur
    [InlineData(0, 1, 1, 0)]     // al sur, el este
    [InlineData(0, -1, -1, 0)]   // al norte, el oeste
    public void La_izquierda_se_mide_desde_el_paso(int dx, int dy, int ix, int iy)
    {
        var desde = ((byte)50, (byte)50);
        var tapa = ((byte)(50 + dx), (byte)(50 + dy));
        Assert.Equal(((byte)(50 + dx + ix), (byte)(50 + dy + iy)), Bot.IzquierdaDelQueTapa(desde, tapa));
        // Y el paso suelto se corre al lado contrario de esa izquierda: a la derecha.
        Assert.Equal(SentidosDelBot.RumboHacia(-ix, -iy), Bot.DerechaDelPaso(dx, dy));
    }

    [Fact]
    public void Sin_paso_de_una_baldosa_o_fuera_del_mapa_no_hay_lado()
    {
        Assert.Null(Bot.IzquierdaDelQueTapa((50, 50), (52, 50)));
        Assert.Null(Bot.IzquierdaDelQueTapa((50, 50), (50, 50)));
        Assert.Null(Bot.IzquierdaDelQueTapa((5, 1), (6, 1)));   // yendo al este por la fila 1, la izquierda queda afuera
        Assert.Null(Bot.DerechaDelPaso(1, 1));                   // en diagonal ya rodea por el otro eje
        Assert.Null(Bot.DerechaDelPaso(0, 0));
    }

    [Fact]
    public void El_paso_suelto_trabado_de_frente_por_una_persona_se_corre_a_la_derecha()
    {
        byte este = SentidosDelBot.RumboHacia(1, 0), sur = SentidosDelBot.RumboHacia(0, 1), norte = SentidosDelBot.RumboHacia(0, -1);
        Assert.Equal(sur, Bot.RumboDelPaso(3, 0, trabado: true, puedeSalir: false, personaAdelante: true));
        Assert.Equal(este, Bot.RumboDelPaso(3, 0, trabado: true, puedeSalir: false, personaAdelante: false));   // una pared: sigue
        Assert.Equal(este, Bot.RumboDelPaso(3, 0, trabado: false, puedeSalir: false, personaAdelante: true));
        Assert.Equal(este, Bot.RumboDelPaso(3, 0, trabado: true, puedeSalir: true, personaAdelante: true));     // el viaje tiene la suya
        Assert.Equal(norte, Bot.RumboDelPaso(3, -1, trabado: true, puedeSalir: false, personaAdelante: true));  // en diagonal, el otro eje
    }

    [Fact]
    public void Solo_se_pasa_por_la_derecha_de_una_persona_sin_escapar_y_nunca_por_la_meta()
    {
        (byte X, byte Y) desde = (50, 50), tapa = (51, 50), lejos = (60, 50);
        Assert.Equal(((byte)51, (byte)49), Bot.IzquierdaAEvitar(desde, tapa, Persona, lejos, escapando: false));
        Assert.Null(Bot.IzquierdaAEvitar(desde, tapa, Criatura, lejos, escapando: false));   // a la criatura se la pelea o se la rodea
        Assert.Null(Bot.IzquierdaAEvitar(desde, tapa, null, lejos, escapando: false));       // ya no está: la regla de siempre
        Assert.Null(Bot.IzquierdaAEvitar(desde, tapa, Persona, lejos, escapando: true));     // escapando, cualquier salida sirve
        Assert.Null(Bot.IzquierdaAEvitar(desde, tapa, Persona, (51, 49), escapando: false)); // la meta no se traba
    }

    /// <summary>
    /// El caso del tester con el navegante de verdad: en un mapa del juego, dos que vienen de frente por la misma fila se tapan y
    /// cada uno recalcula su camino como el viaje. Sin la regla los dos salen para el mismo lado; con ella, por lados opuestos.
    /// </summary>
    [Fact]
    public void Dos_de_frente_se_corren_para_lados_distintos()
    {
        var mapas = new Navegante(Datos.Value);
        var (mapa, a, b) = UnaFilaAbierta(mapas);
        var metaDeA = ((byte)(a.X + 6), a.Y);   // A va al este, B al oeste: se tapan en la primera baldosa
        var metaDeB = ((byte)(b.X - 6), b.Y);

        int Lado((byte X, byte Y) yo, (byte X, byte Y) otro, (byte X, byte Y) meta, bool conLaRegla)
        {
            var trabas = new HashSet<(byte X, byte Y)> { otro };
            var blanda = conLaRegla ? Bot.IzquierdaAEvitar(yo, otro, Persona, meta, escapando: false) : null;
            var camino = Bot.ConLaTrabaBlanda(trabas, blanda, meta, () => mapas.Camino(mapa, yo, meta, trabas));
            Assert.NotNull(camino);
            Assert.Equal(new HashSet<(byte X, byte Y)> { otro }, trabas);   // la blanda no queda trabada
            return Math.Sign(camino![0].Y - yo.Y);
        }
        // Sin la regla, el desvío de los dos sale para el mismo lado: es lo que vio el tester.
        Assert.Equal(Lado(a, b, metaDeA, false), Lado(b, a, metaDeB, false));
        // Con la regla, A por su derecha (el sur) y B por la suya (el norte).
        Assert.Equal(1, Lado(a, b, metaDeA, true));
        Assert.Equal(-1, Lado(b, a, metaDeB, true));
    }

    /// <summary>
    /// EN UN PASILLO DE DOS DE ANCHO LA REGLA NO CIERRA EL PASO. La izquierda del que tapa es la otra fila del pasillo: con ella
    /// trabada, el único camino es dar la vuelta entera. Ahí se pasa por la otra fila, como antes de la regla.
    /// </summary>
    [Fact]
    public void En_un_pasillo_de_dos_de_ancho_pasa_por_donde_hay_lugar()
    {
        var mapas = new Navegante(Datos.Value);
        var (mapa, a, b) = UnaFilaAbierta(mapas);
        var meta = ((byte)(a.X + 6), a.Y);
        // Las paredes del pasillo: la fila de abajo de A (su derecha) y la de dos arriba, a lo largo de todo el cruce.
        var paredes = new HashSet<(byte X, byte Y)>();
        for (int x = a.X - 7; x <= a.X + 8; x++) { paredes.Add(((byte)x, (byte)(a.Y + 1))); paredes.Add(((byte)x, (byte)(a.Y - 2))); }
        var trabas = new HashSet<(byte X, byte Y)>(paredes) { b };
        var blanda = Bot.IzquierdaAEvitar(a, b, Persona, meta, escapando: false);
        Assert.Equal(((byte)b.X, (byte)(b.Y - 1)), blanda);   // la otra fila del pasillo

        var camino = Bot.ConLaTrabaBlanda(trabas, blanda, meta, () => mapas.Camino(mapa, a, meta, trabas));
        Assert.NotNull(camino);
        Assert.True(camino!.Count <= 8, $"dio la vuelta entera ({camino.Count} pasos) en vez de pasar por la otra fila");
        Assert.Contains(blanda!.Value, camino);
    }

    /// <summary>Una fila con espacio libre arriba y abajo en algún mapa del juego, para que los dos desvíos sean posibles.</summary>
    private static (int Mapa, (byte X, byte Y) A, (byte X, byte Y) B) UnaFilaAbierta(Navegante mapas)
    {
        foreach (int mapa in new[] { 1, 2, 3, 4, 5, 34, 59 })
            for (int y = 10; y <= 90; y++)
                for (int x = 15; x <= 80; x++)
                {
                    bool libre = true;
                    for (int i = -9; i <= 10 && libre; i++)
                        for (int j = -4; j <= 4 && libre; j++)
                            libre = mapas.SePuedePisar(mapa, x + i, y + j);
                    if (libre) return (mapa, ((byte)x, (byte)y), ((byte)(x + 1), (byte)y));
                }
        throw new InvalidOperationException("ningún mapa tiene un campo abierto: el test no prueba nada");
    }
}
