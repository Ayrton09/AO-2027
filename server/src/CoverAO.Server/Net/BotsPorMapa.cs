namespace CoverAO.Server.Net;

/// <summary>
/// Los bots vivos por el mapa de su ficha pública, con su nivel y su nombre: lo que <c>Bot.SobranCazadores</c> necesita de los demás.
/// Se actualiza donde el bot publica la ficha y donde sale del mundo, así que dice lo mismo que recorrer a todos los bots y mirar
/// la ficha de cada uno, sin recorrerlos.
/// </summary>
internal sealed class BotsPorMapa
{
    private readonly object _candado = new();
    private readonly Dictionary<int, List<(object Quien, int Nivel, string Nombre)>> _porMapa = new();

    /// <summary>Cambia lo que se sabe de un bot: <paramref name="antes"/> y <paramref name="ahora"/> son su ficha publicada antes y
    /// ahora (null si no tenía o ya no tiene). Entra si está vivo en un mapa, sale si no.</summary>
    public void Publicar(object quien, string nombre, Bot.FichaPublica? antes, Bot.FichaPublica? ahora)
    {
        var viejo = antes is { Vivo: true, Mapa: > 0 } ? antes : null;
        var nuevo = ahora is { Vivo: true, Mapa: > 0 } ? ahora : null;
        if (viejo is null && nuevo is null) return;
        if (viejo is not null && nuevo is not null && viejo.Mapa == nuevo.Mapa && viejo.Nivel == nuevo.Nivel) return;
        lock (_candado)
        {
            List<(object Quien, int Nivel, string Nombre)>? lista;
            if (viejo is not null && _porMapa.TryGetValue(viejo.Mapa, out lista))
            {
                int i = lista.FindIndex(e => ReferenceEquals(e.Quien, quien));
                if (i >= 0)
                {
                    lista[i] = lista[^1];
                    lista.RemoveAt(lista.Count - 1);
                }
                if (lista.Count == 0) _porMapa.Remove(viejo.Mapa);
            }
            if (nuevo is null) return;
            if (!_porMapa.TryGetValue(nuevo.Mapa, out lista)) _porMapa[nuevo.Mapa] = lista = new();
            lista.Add((quien, nuevo.Nivel, nombre));
        }
    }

    /// <summary>Los bots vivos en ese mapa menos <paramref name="yo"/>; null si no hay ninguno.</summary>
    public List<(int Nivel, string Nombre)>? Otros(int mapa, object yo)
    {
        lock (_candado)
        {
            if (!_porMapa.TryGetValue(mapa, out var lista)) return null;
            List<(int Nivel, string Nombre)>? otros = null;
            foreach (var e in lista)
            {
                if (ReferenceEquals(e.Quien, yo)) continue;
                (otros ??= new(lista.Count)).Add((e.Nivel, e.Nombre));
            }
            return otros;
        }
    }
}
