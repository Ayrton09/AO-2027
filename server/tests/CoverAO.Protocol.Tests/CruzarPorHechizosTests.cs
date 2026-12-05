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

    /// <summary>Cruzando, el mercader que sirve es también el que vende las de atributo (rondas 228-232: Rufo y Kael iban por hechizo y
    /// atributo, cruzaban, y el Alquimista del 20 no contaba); y el viaje sólo por las de atributo también cruza. Las dos cosas viven
    /// adentro del viaje de compras, que no se corre suelto: se fija el texto de los dos sitios.</summary>
    [Fact]
    public void Por_las_de_atributo_tambien_se_cruza()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "docs"))) d = d.Parent;
        Assert.NotNull(d);
        string bots = File.ReadAllText(Path.Combine(d!.FullName, "server", "src", "CoverAO.Server", "Net", "Bots.cs"));
        Assert.Contains("CruzaPorLosHechizos(vaPorHechizo || vaPorAtributo, LeFaltaLoEsencial(), PocionesDeVida(sentidos))", bots);
        Assert.Contains("|| (vaPorAtributo && stock.Any(s => EsDeAtributo((short)s.ObjIndex)));", bots);
    }
}
