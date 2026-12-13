using System.Collections.Generic;
using UnityEngine;
using Orden = UtilityAIUnidad.OrdenTactica;

// =========================================================================
//  PIZARRA (blackboard) DE LA IA GLOBAL
//
//  Todo lo que el arbol decide y recuerda entre ticks. Las condiciones y acciones del arbol
//  la leen y la escriben, y la IA de cada unidad (UtilityAIUnidad) recibe de aqui su orden,
//  su destino y el dano que las demas unidades ya planean hacer.
// =========================================================================

public class PizarraIA
{
    // ---------------- Contexto del turno ----------------
    public int jugadorId;
    public Dictionary<Vector2Int, HexCelda> mapa = new Dictionary<Vector2Int, HexCelda>();

    // ---------------- Reclutamiento (se rellena en cada tick) ----------------
    public HexCelda cuartelElegido;
    public HexCelda celdaSpawn;
    public List<HexCelda> casillasLibresCuartel = new List<HexCelda>();
    public Unidad unidadAReclutar;
    public float inicioAccion;               // cuando empezo la accion EnCurso actual (para las pausas visuales)
    public bool accionEmpezada;

    // ---------------- Movimiento: la orden que se esta dando en este tick ----------------
    public Unidad unidadElegida;             // la unidad que recibe la orden
    public Orden ordenElegida;
    public HexCelda destinoElegido;
    public HexCelda banderaObjetivo;         // bandera a defender o a capturar
    public Unidad enemigoObjetivo;           // enemigo a atacar
    public Unidad aliadoEnPeligro;           // el que toca la campana
    public List<Unidad> candidatas = new List<Unidad>();   // unidades que cumplen la condicion anterior

    // Ataque en grupo (dura toda la fase: cada tick da la orden de atacar al siguiente del grupo)
    public Unidad objetivoGrupo;                              // enemigo que el grupo va a matar
    public readonly List<Unidad> grupoAtaque = new List<Unidad>();   // atacantes que aun no han recibido la orden
    public readonly Dictionary<Unidad, int> ataqueGrupo = new Dictionary<Unidad, int>(); // fuerza de cada atacante desde su casilla de ataque

    // ---------------- Movimiento: lo que ya se ha decidido este turno ----------------
    public readonly Dictionary<Unidad, Orden> ordenes = new Dictionary<Unidad, Orden>();
    public readonly Dictionary<Unidad, HexCelda> destinos = new Dictionary<Unidad, HexCelda>();
    public readonly HashSet<Unidad> yaTocaronCampana = new HashSet<Unidad>();       // aliados que ya han tocado la campana
    public readonly HashSet<HexCelda> banderasConDefensor = new HashSet<HexCelda>();
    public readonly HashSet<HexCelda> banderasEnCaptura = new HashSet<HexCelda>();

    // ---------------- Compartido con la IA de cada unidad ----------------
    public readonly Dictionary<Unidad, int> danioPlaneado = new Dictionary<Unidad, int>();             // dano que mis unidades ya planean hacer a cada enemigo
    public readonly Dictionary<Unidad, InformeMision> informes = new Dictionary<Unidad, InformeMision>(); // se conserva entre turnos

    // ---------------- Resultados de Dijkstra (cache; se borra cuando cambia el tablero) ----------------
    public Dictionary<HexCelda, int> mapaPeligro;        // enemigos que pueden llegar a cada casilla
    public Dictionary<HexCelda, int> mapaDanioEnemigo;   // dano que los enemigos pueden hacer en cada casilla
    public readonly Dictionary<Unidad, Dictionary<HexCelda, InfoRutaHex>> rutasPorUnidad =
        new Dictionary<Unidad, Dictionary<HexCelda, InfoRutaHex>>();
    public readonly Dictionary<Unidad, List<HexCelda>> alcanzablesPorUnidad = new Dictionary<Unidad, List<HexCelda>>();
    public readonly Dictionary<(Unidad, HexCelda), bool> acercamientoSeguro = new Dictionary<(Unidad, HexCelda), bool>();

    /// <summary>Al empezar una fase: borra lo decidido en la fase anterior (los informes se conservan).</summary>
    public void EmpezarFase(int jugador, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        jugadorId = jugador;
        mapa = mapaCeldas;
        ordenes.Clear();
        destinos.Clear();
        yaTocaronCampana.Clear();
        banderasConDefensor.Clear();
        banderasEnCaptura.Clear();
        danioPlaneado.Clear();
        objetivoGrupo = null;
        grupoAtaque.Clear();
        ataqueGrupo.Clear();
        LimpiarSeleccion();
        TableroCambiado();
    }

    /// <summary>Al empezar un tick nuevo desde la raiz: lo elegido en el tick anterior ya no vale.</summary>
    public void LimpiarSeleccion()
    {
        cuartelElegido = null;
        celdaSpawn = null;
        casillasLibresCuartel = new List<HexCelda>();
        unidadAReclutar = null;
        accionEmpezada = false;

        unidadElegida = null;
        ordenElegida = Orden.Ninguna;
        destinoElegido = null;
        banderaObjetivo = null;
        enemigoObjetivo = null;
        aliadoEnPeligro = null;
        candidatas = new List<Unidad>();
    }

    /// <summary>Una unidad se ha movido o se ha reclutado: los calculos de Dijkstra hay que repetirlos.</summary>
    public void TableroCambiado()
    {
        mapaPeligro = null;
        mapaDanioEnemigo = null;
        rutasPorUnidad.Clear();
        alcanzablesPorUnidad.Clear();
        acercamientoSeguro.Clear();
    }

    /// <summary>Apunta la orden de una unidad: a partir de ahora ya no esta libre.</summary>
    public void Asignar(Unidad u, Orden orden, HexCelda destino)
    {
        ordenes[u] = orden;
        destinos[u] = destino;
    }

    public bool TieneOrden(Unidad u) => ordenes.ContainsKey(u);
}
