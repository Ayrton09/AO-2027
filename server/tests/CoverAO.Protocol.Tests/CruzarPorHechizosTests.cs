using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>Por los hechizos se cruza como cuando se caza (Bots.CruzarPorHechizos.cs).</summary>
public sealed class CruzarPorHechizosTests
{
    [Theory]
    [InlineData(true, false, Bot.PocionesParaPelear, true)]
    [InlineData(true, false, Bot.PocionesParaPelear - 1, false)]   // sin las pociones para pelear, no
    [InlineData(true, true, 200, false)]                           // si le falta lo esencial, la runa
    [InlineData(false, false, 200, false)]                         // por el equipo u otra cosa, no
    public void Cruza_si_va_por_hechizos_con_las_pociones_para_pelear(bool vaPorHechizo, bool esencial, int pociones, bool cruza) =>
        Assert.Equal(cruza, Bot.CruzaPorLosHechizos(vaPorHechizo, esencial, pociones));
}
