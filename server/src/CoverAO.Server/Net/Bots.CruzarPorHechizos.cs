namespace CoverAO.Server.Net;

/// <summary>
/// POR LOS HECHIZOS SE CRUZA COMO CUANDO SE CAZA (pedido del tester, 28/11: "que aprendan a pelear con magia"; decidido por el autor el
/// 29/11). El bot que lleva la runa no va de compras por mapas donde lo pueden matar: lo esencial lo busca con la runa
/// (<see cref="VolverACasaAsync"/>). Pero un hechizo no es esencial, así que el viaje se cortaba ahí. En las corridas de la 1.1.5 el Druida
/// no mató a nadie y murió 6 veces, y el Mago quedó en 15 a 17, contra 74 a 23 del Clérigo. En la ronda 224 (29/11), Bruma, Maga de
/// nivel 26 con 412 mil monedas, sabía sólo Proyectil Mágico: cazaba en el Sendero del Este (191), y el camino a Illiandor, su hogar,
/// pasa por el 192 y el 193. Salió 20 veces a comprar y las 20 dijo "sin mercader al que se llegue".
/// </summary>
public sealed partial class Bot
{
    /// <summary>¿Cruza por donde hay peligro para ir a comprar hechizos? Si va por eso, no le falta nada esencial y lleva las
    /// pociones para pelear.</summary>
    public static bool CruzaPorLosHechizos(bool vaPorHechizo, bool leFaltaLoEsencial, int pocionesDeVida) =>
        vaPorHechizo && !leFaltaLoEsencial && pocionesDeVida >= PocionesParaPelear;
}
