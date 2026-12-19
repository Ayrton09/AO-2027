using System.Linq;
using CoverAO.Protocol;
using CoverAO.Server.Net;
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
public class EquipoDeFaccionYPergaminosTests : IDisposable
{
    private readonly GameData _datos = GameData.Load();
    private readonly World _world = new();
    private readonly GameLoop _loop = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _corriendo;
    private readonly PacketDispatcher _dispatcher;
    private Transporte _transporte = null!;

    private sealed class Transporte : ITransport
    {
        public string RemoteEndpoint => "test";
        public ValueTask<int> ReceiveAsync(byte[] buffer, CancellationToken ct) => new(0);
        public List<string> Mensajes { get; } = [];
        public void Send(byte[] data)
        {
            if (data[0] != (byte)ServerPacketId.ConsoleMsg) return;
            var r = new ByteQueueReader(data);
            r.ReadByte();
            Mensajes.Add(r.ReadAsciiString());
        }
        public void Close(string reason) { }
    }

    public EquipoDeFaccionYPergaminosTests()
    {
        var leveling = new Leveling(_datos.LevelExp);
        _dispatcher = new PacketDispatcher(_world, _loop, new Persistence(AlmacenSqlite.EnMemoria(), leveling), _datos, leveling);
        _corriendo = _loop.RunAsync(_cts.Token);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _corriendo.Wait(TimeSpan.FromSeconds(5)); } catch { /* cancelado */ }
    }

    /// <summary>Un humano de nivel 50 con el objeto en la ranura 1, sin nada puesto.</summary>
    private (Player Jugador, ClientSession Sesion) Personaje(byte clase, byte status, short obj, byte privilegios = 1,
                                                             short mapa = 1, byte x = 50)
    {
        var p = new Player
        {
            CharIndex = _world.AllocateCharIndex(), Name = "Aldo" + _world.AllocateCharIndex(), Account = "aldo",
            Pos = new WorldPos(mapa, x, 50), Heading = 2, Stamina = 500, MaxStamina = 500, Hp = 100, MaxHp = 100, Mana = 1000, MaxMana = 1000, Level = 50,
            Class = clase, Race = 1, Gender = 1, FactionStatus = status, Privileges = privilegios,
        };
        p.Inventory[1] = new InventorySlot { ObjIndex = obj, Amount = 1 };
        _transporte = new Transporte();
        var sesion = new ClientSession(_transporte, _dispatcher);
        sesion.Player = p;
        p.Connection = sesion;
        _world.Add(p);
        return (p, sesion);
    }

    private async Task Mandar(ClientSession sesion, params byte[] paquete)
    {
        _dispatcher.HandleOne(sesion, new ByteQueueReader(paquete));
        await Task.Delay(300);
    }

    /// <summary>Una armadura de la Armada Real que un guerrero humano de nivel 50 puede ponerse en todo lo demás.</summary>
    private ObjInfo ArmaduraDeLaArmada() => _datos.Objects.Values.First(o => o.Faccion == 1 && o.IsArmor
        && Equipment.QueLeFaltaParaUsarlo(o, 50, GameLimits.ClaseGuerrero, 1) == 0
        && Equipment.PuedeUsarloSuGenero(Equipment.GeneroDeLaPrenda(o), 1));

    [Theory]
    [InlineData(Player.StatusCiudadano, 1, false)]   // ciudadano sin enlistarse: no
    [InlineData(Player.StatusCaos, 1, false)]        // del otro ejército: no
    [InlineData(Player.StatusArmada, 1, true)]       // de la Armada: sí
    [InlineData(Player.StatusCiudadano, 8, true)]    // un Dios pasa
    public async Task El_equipo_de_la_armada_lo_pone_solo_la_armada(byte status, byte privilegios, bool seLoPone)
    {
        var (p, sesion) = Personaje(GameLimits.ClaseGuerrero, status, (short)ArmaduraDeLaArmada().Index, privilegios);
        await Mandar(sesion, (byte)ClientPacketId.EquipItem, 1);
        Assert.Equal(seLoPone, p.Inventory[1].Equipped);
    }

    /// <summary>El de la Armada que se retira pierde la armadura, puesta o no, como en el original.</summary>
    [Fact]
    public async Task Al_retirarse_de_la_armada_se_le_borra_lo_de_la_armada()
    {
        var (p, sesion) = Personaje(GameLimits.ClaseGuerrero, Player.StatusArmada, (short)ArmaduraDeLaArmada().Index);
        await Mandar(sesion, (byte)ClientPacketId.EquipItem, 1);
        Assert.True(p.Inventory[1].Equipped, "premisa: el de la Armada se la puso");

        var repuesto = (short)_datos.Objects.Values.First(o => o.Faccion == 1 && o.Index != p.Inventory[1].ObjIndex).Index;
        p.Inventory[2] = new InventorySlot { ObjIndex = repuesto, Amount = 1 };   // otra de la Armada, guardada
        p.Inventory[3] = new InventorySlot { ObjIndex = 127, Amount = 1 };        // un hacha: no es de ningún ejército

        await Mandar(sesion, (byte)ClientPacketId.RetirarFaccion);
        Assert.Equal(Player.StatusCiudadano, p.FactionStatus);
        Assert.True(p.Inventory[1].IsEmpty, "la armadura puesta sigue en la mochila");
        Assert.True(p.Inventory[2].IsEmpty, "la de la Armada guardada sigue en la mochila");
        Assert.Equal(127, p.Inventory[3].ObjIndex);
    }

    /// <summary>El ciudadano que nunca estuvo en un ejército y renuncia a la ciudadanía no pierde nada: en el original sólo las
    /// ramas `Expulsar*` le sacan el equipo, y el equipo de facción se cae al morir, así que se puede juntar del piso.</summary>
    [Fact]
    public async Task El_civil_que_se_retira_no_pierde_el_equipo_de_faccion()
    {
        var armadura = (short)ArmaduraDeLaArmada().Index;
        var (p, sesion) = Personaje(GameLimits.ClaseGuerrero, Player.StatusCiudadano, armadura);
        await Mandar(sesion, (byte)ClientPacketId.RetirarFaccion);
        Assert.Equal(Player.StatusCriminal, p.FactionStatus);
        Assert.Equal(armadura, p.Inventory[1].ObjIndex);
    }

    /// <summary>El de la Armada que le pega a un ciudadano en un mapa con PvP queda criminal y sin la armadura puesta, y el
    /// cuerpo vuelve al de sin ropa.</summary>
    [Fact]
    public async Task El_de_la_armada_que_ataca_a_un_aliado_pierde_la_armadura()
    {
        const short Desierto = 15;   // mapa con PvP
        var (p, sesion) = Personaje(GameLimits.ClaseGuerrero, Player.StatusArmada, (short)ArmaduraDeLaArmada().Index, mapa: Desierto);
        await Mandar(sesion, (byte)ClientPacketId.EquipItem, 1);
        Assert.True(p.Inventory[1].Equipped, "premisa: el de la Armada se la puso");
        short vestido = p.Body;
        Personaje(GameLimits.ClaseGuerrero, Player.StatusCiudadano, 127, mapa: Desierto, x: 51);
        p.CombatMode = true;

        await Mandar(sesion, (byte)ClientPacketId.attack);
        Assert.Equal(Player.StatusCriminal, p.FactionStatus);
        Assert.True(p.Inventory[1].IsEmpty, "la armadura de la Armada sigue en la mochila");
        Assert.NotEqual(vestido, p.Body);
    }

    /// <summary>Saeta Ígnea: el guerrero no la aprende y el pergamino le queda; el mago sí; el Dios guerrero también.</summary>
    [Theory]
    [InlineData(GameLimits.ClaseGuerrero, 1, false)]
    [InlineData(GameLimits.ClaseMago, 1, true)]
    [InlineData(GameLimits.ClaseGuerrero, 8, true)]
    public async Task El_pergamino_de_clase_prohibida_no_se_aprende(byte clase, byte privilegios, bool loAprende)
    {
        var saeta = _datos.Objects.Values.First(o => o.IsPergamino && o.ClassForbidden(GameLimits.ClaseGuerrero)
                                                     && !o.ClassForbidden(GameLimits.ClaseMago));
        var (p, sesion) = Personaje(clase, Player.StatusCiudadano, (short)saeta.Index, privilegios);
        await Mandar(sesion, (byte)ClientPacketId.UseItem, 1);
        Assert.Equal(loAprende, p.Spells.Contains((short)saeta.HechizoIndex));
        Assert.Equal(loAprende ? 0 : 1, p.Inventory[1].Amount);
    }

    [Fact]
    public void Ningun_mercader_ofrece_tecnicas_retiradas_ni_pergaminos_sin_hechizo()
    {
        Assert.NotNull(_datos.Npc(61));
        foreach (var npc in _datos.Npcs.Values)
        foreach (var venta in npc.StockItems ?? [])
        {
            if (_datos.Obj(venta.ObjIndex) is not { IsPergamino: true } p) continue;
            Assert.False(p.PergaminoRetirado, $"NPC {npc.Index}, objeto {p.Index}");
            Assert.NotNull(_datos.Spell(p.HechizoIndex));
        }
    }

    [Theory]
    [InlineData(879)]
    [InlineData(1024)]
    [InlineData(1102)]
    [InlineData(1106)]
    [InlineData(1119)]
    public async Task Un_pergamino_retirado_avisa_y_se_conserva(short obj)
    {
        var (p, sesion) = Personaje(GameLimits.ClaseGuerrero, Player.StatusCiudadano, obj);
        p.MaxMana = p.Mana = 0;
        await Mandar(sesion, (byte)ClientPacketId.UseItem, 1);
        Assert.Equal(obj, p.Inventory[1].ObjIndex);
        Assert.Equal(1, p.Inventory[1].Amount);
        Assert.DoesNotContain((short)_datos.Obj(obj)!.HechizoIndex, p.Spells);
        Assert.Contains(_transporte.Mensajes, m => m.Contains("conservás"));
    }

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

    /// <summary>Los pergaminos traen la clase: Resucitar sólo para el Clérigo y el Nigromante, y hay pergaminos que el
    /// Guerrero no aprende y el Mago sí.</summary>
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
