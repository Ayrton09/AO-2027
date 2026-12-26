using CoverAO.Server.Game;

namespace CoverAO.Protocol.Tests;

public class ServerContentTests
{
    [Fact]
    public void Las_novedades_cambian_con_la_imagen_y_el_volumen_del_host_tiene_prioridad()
    {
        var raiz = Directory.CreateTempSubdirectory("coverao-novedades-");
        try
        {
            string volumen = raiz.CreateSubdirectory("data").FullName;
            string imagen = raiz.CreateSubdirectory("gamedata").FullName;
            string notas = Path.Combine(imagen, "ACTUALIZACIONES.json");
            string personal = Path.Combine(volumen, "updates.txt");
            string Leer() => Assert.Single(ServerContent.Load(volumen, imagen).Updates);

            File.WriteAllText(notas, """{"meta":{"UPDATE":{"Line1":"Primera versión"}}}""");
            Assert.Equal("Primera versión", Leer());
            Assert.False(File.Exists(personal));
            File.WriteAllText(notas, """{"meta":{"UPDATE":{"Line1":"Nueva versión"}}}""");
            Assert.Equal("Nueva versión", Leer());

            File.WriteAllText(personal, "# comentario\nAviso del host\n");
            Assert.Equal("Aviso del host", Leer());
            File.WriteAllText(notas, """{"meta":{"UPDATE":{"Line1":"Siguiente versión"}}}""");
            Assert.Equal("Aviso del host", Leer());
            File.Delete(personal);
            Assert.Equal("Siguiente versión", Leer());
        }
        finally { raiz.Delete(recursive: true); }
    }
}
