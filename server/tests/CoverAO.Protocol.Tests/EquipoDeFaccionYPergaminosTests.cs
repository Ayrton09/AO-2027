using System.Linq;
using CoverAO.Server.Data;
using CoverAO.Server.Game;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// EL EQUIPO DE FACCIÓN Y LA CLASE DE LOS PERGAMINOS. Reporte del tester del 11/12/2026 y decisión del autor: el equipo
/// que la data marca con <c>Faccion</c> sólo lo usa ese ejército, y el pergamino con <c>ClasesProhibidas</c> no lo aprende
/// esa clase. <b>No es paridad:</b> el original no aplica ninguna de las dos (busca la facción con otras claves y
/// <c>AgregarHechizo</c> sólo pide maná).
/// </summary>
public class EquipoDeFaccionYPergaminosTests
{
    private static GameData Datos()
    {
        var data = GameData.Load();
        Assert.False(data.SourceDir is null, "el test necesita la gamedata en disco");
        return data;
    }

    [Fact]
    public void La_data_marca_el_equipo_de_los_tres_ejercitos()
    {
        var porEjercito = Datos().Objects.Values.Where(o => o.Faccion != 0).GroupBy(o => o.Faccion)
            .ToDictionary(g => g.Key, g => g.Count());
        // 104 objetos: si la clave dejara de leerse, quedaría en cero y la regla no frenaría nada.
        Assert.Equal(104, porEjercito.Values.Sum());
        Assert.Equal(new[] { 1, 2, 3 }, porEjercito.Keys.OrderBy(k => k));
    }

    [Theory]
    [InlineData(1, Player.StatusArmada)]
    [InlineData(2, Player.StatusMilicia)]
    [InlineData(3, Player.StatusCaos)]
    public void Cada_ejercito_usa_solo_lo_suyo(int faccion, byte suStatus)
    {
        var o = Datos().Objects.Values.First(x => x.Faccion == faccion);
        foreach (byte status in new byte[] { Player.StatusCriminal, Player.StatusCiudadano, Player.StatusRepublicano,
                                             Player.StatusCaos, Player.StatusArmada, Player.StatusMilicia })
            Assert.Equal(status == suStatus, Equipment.LeSirveASuFaccion(o, status));
    }

    [Fact]
    public void Lo_que_no_es_de_faccion_lo_usa_cualquiera()
    {
        var o = Datos().Objects.Values.First(x => x.Faccion == 0 && x.IsArmor);
        Assert.True(Equipment.LeSirveASuFaccion(o, Player.StatusCriminal));
        Assert.True(Equipment.LeSirveASuFaccion(o, Player.StatusArmada));
    }

    /// <summary>Los pergaminos traen la clase: Resucitar sólo para el Clérigo, Saeta Ígnea no para el Guerrero.</summary>
    [Fact]
    public void Los_pergaminos_traen_las_clases_que_no_los_aprenden()
    {
        var pergaminos = Datos().Objects.Values.Where(o => o.IsPergamino).ToList();
        Assert.Contains(pergaminos, o => o.ClassForbidden(GameLimits.ClaseGuerrero));
        Assert.Contains(pergaminos, o => !o.ClassForbidden(GameLimits.ClaseMago));
        var resucitar = pergaminos.Single(o => o.Name == "Resucitar");
        Assert.False(resucitar.ClassForbidden(GameLimits.ClaseClerigo));
        Assert.True(resucitar.ClassForbidden(GameLimits.ClaseMago));
    }
}
