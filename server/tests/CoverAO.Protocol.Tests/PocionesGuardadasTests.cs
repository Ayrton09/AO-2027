using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>Las pociones de la bóveda, antes que comprarlas (Bots.PocionesGuardadas.cs).</summary>
public sealed class PocionesGuardadasTests
{
    [Theory]
    [InlineData(50, 200, 17_893, 150)]   // Flora en la base del tester: hasta las que quiere
    [InlineData(50, 200, 30, 30)]        // las que haya
    [InlineData(200, 200, 5_000, 0)]
    [InlineData(250, 200, 5_000, 0)]
    [InlineData(0, 200, 0, 0)]
    public void Saca_hasta_las_que_quiere_con_lo_que_haya(int propias, int quiere, int enLaBoveda, int saca) =>
        Assert.Equal(saca, Bot.PocionesParaSacar(propias, quiere, enLaBoveda));
}
