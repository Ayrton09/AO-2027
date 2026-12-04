using System.Text.Json;
using CoverAO.Server.Data;
using CoverAO.Server.Net;
using Xunit;

namespace CoverAO.Protocol.Tests;

/// <summary>
/// LOS DATOS DEL EDITOR DE MAPAS (<c>api/editor/…</c>): lo que el editor necesita y el <c>mapN.json</c> del cliente no tiene.
/// Se miden contra la data real: que vengan las criaturas que la data le sumó a un mapa después del <c>.csm</c> (los dos
/// Hechiceros de Ullathorpe), que el índice tenga todos los mapas y proponga el siguiente número libre, y que un mapa que no
/// existe no devuelva nada.
/// </summary>
public class DatosDelEditorTests
{
    private static readonly GameData Datos = GameData.Load();

    [Fact]
    public void Con_EditorDeMapas_en_0_el_server_no_los_contesta()
    {
        static ServerIni Ini(string texto = "") => ServerIni.Desde(IniFile.Parse("[INIT]\n" + texto), "test.ini");
        Assert.True(Ini().EditorDeMapas);
        Assert.False(Ini("EditorDeMapas=0\n").EditorDeMapas);
        Assert.Contains("EditorDeMapas", ServerIni.ClavesConocidas);
        Assert.NotNull(DatosDelEditor.SiSeContestan(Ini().EditorDeMapas, Datos.SourceDir)!.Indice());
        Assert.Null(DatosDelEditor.SiSeContestan(Ini("EditorDeMapas=0\n").EditorDeMapas, Datos.SourceDir));
    }

    /// <summary>La clave llega a los dos lugares que sirven esos datos: sin esto en <c>Program.cs</c> no apaga nada.</summary>
    [Fact]
    public void El_arranque_le_pasa_la_clave_al_editor_y_a_los_mapas_propios()
    {
        string? programa = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && programa is null; dir = dir.Parent)
        {
            var cand = Path.Combine(dir.FullName, "server", "src", "CoverAO.Server", "Program.cs");
            if (File.Exists(cand)) programa = File.ReadAllText(cand);
        }
        Assert.NotNull(programa);
        Assert.Contains("DatosDelEditor.SiSeContestan(serverIni.EditorDeMapas,", programa);
        Assert.DoesNotContain("new CoverAO.Server.Net.DatosDelEditor(", programa);
        Assert.DoesNotContain("new DatosDelEditor(", programa);
        Assert.Matches(@"MapasPropios\.Preparar\([^;]*conCriaturas: serverIni\.EditorDeMapas\)", programa);
    }

    [Fact]
    public void El_mapa_trae_objetos_triggers_criaturas_y_ficha()
    {
        var editor = new DatosDelEditor(Datos.SourceDir);
        using var doc = JsonDocument.Parse(editor.Mapa(1)!);
        var r = doc.RootElement;
        Assert.Equal(1, r.GetProperty("numero").GetInt32());
        Assert.Equal("Ullathorpe", r.GetProperty("info").GetProperty("name").GetString());
        Assert.True(r.GetProperty("objetos").GetArrayLength() > 100);
        Assert.True(r.GetProperty("triggers").GetArrayLength() > 1000);
        var criaturas = r.GetProperty("criaturas").EnumerateArray().Select((c) => (c[0].GetInt32(), c[1].GetInt32(), c[2].GetInt32())).ToList();
        Assert.Contains((61, 76, 51), criaturas);   // los Hechiceros que se agregaron en la data (en su casa desde el 03/12)
        Assert.Contains((59, 76, 63), criaturas);
        Assert.Equal(Datos.MapSpawns[1].Count, criaturas.Count);
    }

    [Fact]
    public void El_indice_lista_todos_los_mapas_y_el_siguiente_libre()
    {
        var editor = new DatosDelEditor(Datos.SourceDir);
        using var doc = JsonDocument.Parse(editor.Indice()!);
        var mapas = doc.RootElement.GetProperty("mapas").EnumerateArray().Select((x) => x.GetProperty("n").GetInt32()).ToList();
        Assert.Equal(mapas.Order().ToList(), mapas);
        Assert.Contains(1, mapas);
        Assert.Equal(mapas.Max() + 1, doc.RootElement.GetProperty("siguiente").GetInt32());
    }

    [Fact]
    public void Un_mapa_que_no_existe_o_sin_data_no_devuelve_nada()
    {
        Assert.Null(new DatosDelEditor(Datos.SourceDir).Mapa(99_999));
        Assert.Null(new DatosDelEditor(null).Mapa(1));
        Assert.Null(new DatosDelEditor(Path.Combine(Path.GetTempPath(), "no-existe-" + Guid.NewGuid())).Indice());
    }
}
