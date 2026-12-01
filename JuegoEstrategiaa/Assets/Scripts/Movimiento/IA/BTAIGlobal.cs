using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// =========================================================================
//  NODOS DEL BEHAVIOUR TREE
//  Version minima: cada nodo se evalua al instante y devuelve Exito o Fallo.
// =========================================================================

public enum EstadoNodo { Exito, Fallo }

public abstract class NodoBT
{
    public abstract EstadoNodo Evaluar();
}

/// <summary>Secuencia (->): ejecuta sus hijos en orden y falla en cuanto uno falla.</summary>
public class SecuenciaBT : NodoBT
{
    private readonly NodoBT[] hijos;
    public SecuenciaBT(params NodoBT[] hijos) { this.hijos = hijos; }

    public override EstadoNodo Evaluar()
    {
        foreach (NodoBT hijo in hijos)
        {
            if (hijo.Evaluar() == EstadoNodo.Fallo) return EstadoNodo.Fallo;
        }
        return EstadoNodo.Exito;
    }
}

/// <summary>Selector (?): prueba sus hijos en orden y tiene exito con el primero que lo consigue.</summary>
public class SelectorBT : NodoBT
{
    private readonly NodoBT[] hijos;
    public SelectorBT(params NodoBT[] hijos) { this.hijos = hijos; }

    public override EstadoNodo Evaluar()
    {
        foreach (NodoBT hijo in hijos)
        {
            if (hijo.Evaluar() == EstadoNodo.Exito) return EstadoNodo.Exito;
        }
        return EstadoNodo.Fallo;
    }
}

/// <summary>Decorador "Siempre exito": evalua a su hijo y devuelve Exito pase lo que pase.</summary>
public class SiempreExitoBT : NodoBT
{
    private readonly NodoBT hijo;
    public SiempreExitoBT(NodoBT hijo) { this.hijo = hijo; }

    public override EstadoNodo Evaluar()
    {
        hijo.Evaluar();
        return EstadoNodo.Exito;
    }
}

/// <summary>Hoja: pregunta (condicion) o accion. Exito si la funcion devuelve true.</summary>
public class HojaBT : NodoBT
{
    private readonly Func<bool> funcion;
    public HojaBT(Func<bool> funcion) { this.funcion = funcion; }

    public override EstadoNodo Evaluar()
    {
        return funcion() ? EstadoNodo.Exito : EstadoNodo.Fallo;
    }
}

// =========================================================================
//  BEHAVIOUR TREE GLOBAL DE LA IA  (ver Docs/BehaviorTree_v3.png)
//
//  -> Turno de la IA
//     |-- [Siempre exito] -> Reclutar          (fase Reclutamiento)
//     '-- ? Estrategia                          (fase Movimiento)
//
//  El juego va por fases, asi que la raiz se recorre en dos partes:
//  TurnManager llama a TurnoReclutamiento() y despues a TurnoMovimiento().
//  El arbol solo DECIDE (rellena la "pizarra"); las corrutinas EJECUTAN
//  lo decidido (spawnear, mover) y siempre pasan de fase solas, aunque
//  no se haya podido reclutar nada.
//  Las distancias, casillas alcanzables y caminos salen de DIJKSTRA (DijkstraHex):
//  puntos de movimiento reales (terreno de cada unidad) rodeando agua y unidades,
//  no la distancia en linea recta. A* elige el camino mas seguro con el mapa de influencia.
//  La fase de Ataque sigue usando la logica de TurnManager.
// =========================================================================

public class BTAIGlobal : MonoBehaviour
{
    // Singleton con autocreacion (igual que CombateManager): no hace falta ponerlo en la escena
    private static BTAIGlobal instancia;
    public static BTAIGlobal Instancia
    {
        get
        {
            if (instancia == null)
            {
                instancia = FindFirstObjectByType<BTAIGlobal>();
                if (instancia == null)
                {
                    instancia = new GameObject("BTAIGlobal").AddComponent<BTAIGlobal>();
                }
            }
            return instancia;
        }
    }

    /// <summary>
    /// TurnManager usa siempre este arbol para el turno de la IA. Las IAs temporales antiguas
    /// (ControladorSpawnIA y la IA temporal de SpawnManager) lo consultan para no actuar a la vez.
    /// </summary>
    public static bool Activo => Application.isPlaying;

    [Header("Unidades que puede reclutar la IA")]
    [Tooltip("Si se deja vacio, se usan las de los botones de IA del MenuSpawn.")]
    [SerializeField] private List<Unidad> unidadesDisponibles = new List<Unidad>();

    [Header("Umbrales")]
    [Tooltip("Influencia 'baja' = menos de este porcentaje de la del enemigo.")]
    [Range(0f, 1f)] [SerializeField] private float umbralInfluenciaBaja = 0.8f;
    [Tooltip("Zona de mis banderas = la bandera y las casillas a esta distancia.")]
    [SerializeField] private int radioZonaBanderas = 2;
    [Tooltip("Una bandera esta en peligro si el riesgo del mapa de influencia de tropas (0..1) en su zona supera este valor.")]
    [Range(0f, 1f)] [SerializeField] private float umbralRiesgoBandera = 0.5f;
    [Tooltip("Preferencia por robar banderas del enemigo: cuentan como si estuvieran estas casillas mas cerca (efecto doble: yo gano y el pierde).")]
    [SerializeField] private int preferenciaBanderaEnemiga = 2;

    [Header("Tiempos (segundos)")]
    [SerializeField] private float pausaAccion = 0.5f;

    private enum Orden { Ninguna, DefenderEstructuras, DefenderTropas, Atacar, CapturarBanderas, AvanzarBanderaCentral }

    // ---------------- Pizarra (lo que decide el arbol en cada fase) ----------------
    private int jugadorId;
    private Dictionary<Vector2Int, HexCelda> mapa;
    private HexCelda cuartelElegido;
    private HexCelda celdaSpawn;
    private List<HexCelda> casillasLibresCuartel = new List<HexCelda>();
    private Unidad unidadElegida;
    private Orden orden;
    private Unidad aliadoEnPeligro;
    private readonly Dictionary<Unidad, HexCelda> destinos = new Dictionary<Unidad, HexCelda>();

    // Resultados de Dijkstra, calculados una vez por fase (solo cuando el arbol los necesita)
    private Dictionary<HexCelda, int> mapaPeligro;          // enemigos que pueden llegar a cada casilla
    private Dictionary<HexCelda, int> mapaPeligroAtaque;    // ... o atacarla desde donde llegan
    private readonly Dictionary<Unidad, Dictionary<HexCelda, InfoRutaHex>> rutasPorUnidad =
        new Dictionary<Unidad, Dictionary<HexCelda, InfoRutaHex>>();

    private NodoBT arbolReclutar;
    private NodoBT arbolEstrategia;

    private void Awake()
    {
        if (instancia == null) instancia = this;
        else if (instancia != this) { Destroy(gameObject); return; }

        ConstruirArbol();
    }

    private void OnDestroy()
    {
        if (instancia == this) instancia = null;
    }

    // =====================================================================
    // 1. ESTRUCTURA DEL ARBOL (igual que el dibujo)
    // =====================================================================

    private void ConstruirArbol()
    {
        arbolReclutar = new SiempreExitoBT(new SecuenciaBT(
            new HojaBT(TenemosMonedasParaLaMasBarata),
            new HojaBT(HayCuartelPropioConCasillaLibre),

            new SelectorBT(                                     // ? Elegir cuartel
                new SecuenciaBT(
                    new HojaBT(HayCuartelQueNingunEnemigoAlcance),
                    new HojaBT(ElegirCuartelSinEnemigos)),
                new HojaBT(ElegirCuartelMenosAmenazado)),

            new SelectorBT(                                     // ? Elegir tipo de unidad
                new SecuenciaBT(
                    new HojaBT(CuartelElegidoTieneEnemigos),
                    new HojaBT(() => ElegirUnidadDeTipo(Unidad.TipoUnidad.AltoRangoMovimiento))),
                new SecuenciaBT(
                    new HojaBT(BajaInfluenciaDeTropas),
                    new HojaBT(() => ElegirUnidadDeTipo(Unidad.TipoUnidad.Protector))),
                new SecuenciaBT(
                    new HojaBT(HayBanderaMiaEnPeligro),
                    new HojaBT(() => ElegirUnidadDeTipo(Unidad.TipoUnidad.AltoAlcance))),
                new SecuenciaBT(
                    new HojaBT(BajaInfluenciaDeEstructuras),
                    new HojaBT(() => ElegirUnidadDeTipo(Unidad.TipoUnidad.AltoRangoMovimiento))),
                new HojaBT(ElegirLaUnidadMasCaraQueSePuedaPagar))
        ));

        arbolEstrategia = new SelectorBT(
            new SecuenciaBT(new HojaBT(HayBanderaMiaEnPeligro), new HojaBT(OrdenDefenderEstructuras)),
            new SecuenciaBT(new HojaBT(BajaInfluenciaDeTropas),      new HojaBT(OrdenDefenderTropas)),
            new SecuenciaBT(new HojaBT(TengoMasInfluenciaQueElEnemigo), new HojaBT(OrdenAtacar)),
            new SecuenciaBT(new HojaBT(HayBanderasParaCapturar),     new HojaBT(OrdenCapturarBanderas)),
            new HojaBT(OrdenAvanzarBanderaCentral)
        );
    }

    // =====================================================================
    // 2. FASES (las llama TurnManager cuando es el turno de una IA)
    // =====================================================================

    /// <summary>Fase de Reclutamiento: decide, spawnea si puede y pasa SIEMPRE a Movimiento.</summary>
    public IEnumerator TurnoReclutamiento(int jugador)
    {
        PrepararPizarra(jugador);
        yield return new WaitForSeconds(pausaAccion);

        arbolReclutar.Evaluar();

        if (unidadElegida != null && celdaSpawn != null)
        {
            // Igual que el jugador: se "pulsa" el cuartel (se iluminan sus casillas) y luego la unidad
            if (MenuSpawn.Instancia != null) MenuSpawn.Instancia.AbrirParaIA(casillasLibresCuartel, celdaSpawn);
            yield return new WaitForSeconds(pausaAccion);

            bool creada = SpawnManager.Instancia != null &&
                          SpawnManager.Instancia.SpawnearUnidad(unidadElegida, celdaSpawn, jugadorId);
            Log(creada ? $"recluta {unidadElegida.name} en ({celdaSpawn.q},{celdaSpawn.r})."
                       : $"no ha podido reclutar {unidadElegida.name}.");

            if (MenuSpawn.Instancia != null) MenuSpawn.Instancia.Cerrar();
        }
        else
        {
            Log("no puede reclutar este turno: pasa directamente a Movimiento.");
        }

        yield return new WaitForSeconds(pausaAccion);
        TurnManager.Instancia.AvanzarFase();
    }

    /// <summary>Fase de Movimiento: elige una orden, mueve a cada unidad y pasa a Ataque.</summary>
    public IEnumerator TurnoMovimiento(int jugador)
    {
        // Q-Learning activo: decide las ordenes de cada unidad (cola de ordenes) en lugar del arbol.
        // QLearningIA pasa de fase solo, igual que el arbol.
        if (QLearningIA.Instancia.Activa)
        {
            yield return QLearningIA.Instancia.TurnoMovimiento(jugador);
            yield break;
        }

        PrepararPizarra(jugador);
        yield return new WaitForSeconds(pausaAccion);

        arbolEstrategia.Evaluar();
        Log($"orden elegida: {orden}.");

        // Primero terminan los Protectores que corren por la campana
        while (Unidad.HayAlguienMoviendose()) yield return null;

        // Se mueven antes las unidades mas adelantadas: dejan sitio a las de detras
        List<KeyValuePair<Unidad, HexCelda>> porCercania = new List<KeyValuePair<Unidad, HexCelda>>(destinos);
        porCercania.Sort((a, b) => Distancia(a.Key.CeldaActual, a.Value).CompareTo(Distancia(b.Key.CeldaActual, b.Value)));

        foreach (KeyValuePair<Unidad, HexCelda> par in porCercania)
        {
            yield return MoverHacia(par.Key, par.Value);
        }

        yield return new WaitForSeconds(pausaAccion);
        TurnManager.Instancia.AvanzarFase();
    }

    private void PrepararPizarra(int jugador)
    {
        jugadorId = jugador;
        HexGridGenerator tablero = FindFirstObjectByType<HexGridGenerator>();
        mapa = tablero != null ? tablero.ObtenerMapaCeldas() : new Dictionary<Vector2Int, HexCelda>();

        // Decidir siempre con los mapas de influencia al dia
        if (InfluenceMapManager.Instancia != null) InfluenceMapManager.Instancia.ActualizarTodosLosMapas();

        cuartelElegido = null;
        celdaSpawn = null;
        casillasLibresCuartel = new List<HexCelda>();
        unidadElegida = null;
        orden = Orden.Ninguna;
        aliadoEnPeligro = null;
        destinos.Clear();
        mapaPeligro = null;
        mapaPeligroAtaque = null;
        rutasPorUnidad.Clear();
    }

    // =====================================================================
    // 3. RAMA RECLUTAR
    // =====================================================================

    private bool TenemosMonedasParaLaMasBarata()
    {
        int masBarata = int.MaxValue;
        foreach (Unidad u in UnidadesReclutables()) masBarata = Mathf.Min(masBarata, u.Coste);
        return masBarata != int.MaxValue && Monedas() >= masBarata;
    }

    private bool HayCuartelPropioConCasillaLibre()
    {
        foreach (HexCelda cuartel in MisCuarteles())
        {
            if (CasillasLibresJunto(cuartel).Count > 0) return true;
        }
        return false;
    }

    private bool HayCuartelQueNingunEnemigoAlcance()
    {
        return BuscarCuartelSinEnemigos() != null;
    }

    private bool ElegirCuartelSinEnemigos()
    {
        return ElegirCuartel(BuscarCuartelSinEnemigos());
    }

    /// <summary>"Elegir el cuartel al que pueden llegar menos enemigos" (Dijkstra, P4).</summary>
    private bool ElegirCuartelMenosAmenazado()
    {
        HexCelda mejor = null;
        int menosEnemigos = int.MaxValue;
        foreach (HexCelda cuartel in MisCuarteles())
        {
            if (CasillasLibresJunto(cuartel).Count == 0) continue;
            int enemigos = EnemigosQuePuedenLlegarAlCuartel(cuartel);
            if (enemigos < menosEnemigos)
            {
                menosEnemigos = enemigos;
                mejor = cuartel;
            }
        }
        return ElegirCuartel(mejor);
    }

    /// <summary>"¿Algun enemigo puede alcanzar el cuartel elegido en su proximo turno?" (Dijkstra, P4).</summary>
    private bool CuartelElegidoTieneEnemigos()
    {
        return cuartelElegido != null && EnemigosQuePuedenLlegarAlCuartel(cuartelElegido) > 0;
    }

    /// <summary>La mas cara (la mas fuerte) de ese tipo que se pueda pagar.</summary>
    private bool ElegirUnidadDeTipo(Unidad.TipoUnidad tipo)
    {
        return ElegirUnidad(u => u.Tipo == tipo, $"tipo {tipo}");
    }

    private bool ElegirLaUnidadMasCaraQueSePuedaPagar()
    {
        return ElegirUnidad(u => true, "la mas cara que se puede pagar");
    }

    private bool ElegirUnidad(Predicate<Unidad> filtro, string motivo)
    {
        Unidad mejor = null;
        foreach (Unidad u in UnidadesReclutables())
        {
            if (!filtro(u) || u.Coste > Monedas()) continue;
            if (mejor == null || u.Coste > mejor.Coste) mejor = u;
        }
        if (mejor == null) return false;

        unidadElegida = mejor;
        Log($"elige {mejor.name} ({motivo}).");
        return true;
    }

    /// <summary>
    /// "Pulsar" un cuartel: se guardan sus casillas libres y se elige la mas segura (Dijkstra, P5):
    /// la que menos enemigos pueden alcanzar y, a igualdad, la de menos riesgo en el mapa de influencia.
    /// </summary>
    private bool ElegirCuartel(HexCelda cuartel)
    {
        if (cuartel == null) return false;

        casillasLibresCuartel = CasillasLibresJunto(cuartel);
        if (casillasLibresCuartel.Count == 0) return false;

        cuartelElegido = cuartel;
        HexCelda segura = DijkstraHex.ObtenerCasillaReclutamientoMasSegura(cuartel, MiPropietario(), mapa);
        celdaSpawn = (segura != null && casillasLibresCuartel.Contains(segura)) ? segura : casillasLibresCuartel[0];
        return true;
    }

    /// <summary>"¿Hay algun cuartel que ningun enemigo pueda alcanzar en su proximo turno?" (Dijkstra, P4).</summary>
    private HexCelda BuscarCuartelSinEnemigos()
    {
        foreach (HexCelda cuartel in MisCuarteles())
        {
            if (CasillasLibresJunto(cuartel).Count > 0 && EnemigosQuePuedenLlegarAlCuartel(cuartel) == 0) return cuartel;
        }
        return null;
    }

    /// <summary>
    /// Cuantos enemigos pueden llegar en su proximo turno al cuartel o a una casilla pegada a el
    /// (= el valor mas alto del mapa de peligro de Dijkstra en esa zona).
    /// </summary>
    private int EnemigosQuePuedenLlegarAlCuartel(HexCelda cuartel)
    {
        Dictionary<HexCelda, int> peligro = MapaPeligro();
        int maximo = 0;
        foreach (HexCelda c in HexGridUtils.ObtenerCasillasEnRango(cuartel, 1, mapa))
        {
            if (c != null && peligro.TryGetValue(c, out int n)) maximo = Mathf.Max(maximo, n);
        }
        return maximo;
    }

    // =====================================================================
    // 4. CONDICIONES COMPARTIDAS (influencia)
    // =====================================================================

    private bool BajaInfluenciaDeTropas()
    {
        return FuerzaTropasPropia() < umbralInfluenciaBaja * FuerzaTropasEnemiga();
    }

    private bool TengoMasInfluenciaQueElEnemigo()
    {
        return FuerzaTropasPropia() > FuerzaTropasEnemiga();
    }

    private bool BajaInfluenciaDeEstructuras()
    {
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        if (influencia == null) return false;

        float mia = influencia.FuerzaTotalEstructuras(MiPropietario());
        float enemiga = influencia.FuerzaTotalEstructuras(PropietarioEnemigo());
        return mia < umbralInfluenciaBaja * enemiga;
    }

    /// <summary>¿Alguna bandera mia en peligro segun el mapa de influencia de tropas? (ver BanderaMasAmenazada)</summary>
    private bool HayBanderaMiaEnPeligro()
    {
        return BanderaMasAmenazada() != null;
    }

    // =====================================================================
    // 5. RAMA ESTRATEGIA (cada orden asigna un destino a cada unidad)
    // =====================================================================

    private bool OrdenDefenderEstructuras()
    {
        HexCelda bandera = BanderaMasAmenazada();
        if (bandera == null) return false;

        // Ir a por los enemigos que ya estan en la zona; si aun no ha entrado nadie
        // (el riesgo viene de enemigos que se acercan), proteger la propia bandera
        List<Unidad> invasores = EnemigosCerca(bandera, radioZonaBanderas);
        foreach (Unidad u in MisUnidades())
        {
            Unidad invasor = invasores.Count > 0 ? EnemigoMasCercano(u, invasores) : null;
            destinos[u] = invasor != null ? invasor.CeldaActual : bandera;
        }
        orden = Orden.DefenderEstructuras;
        return true;
    }

    /// <summary>
    /// El aliado en peligro es el que mas enemigos pueden atacar en su proximo turno
    /// (Dijkstra, P11 con alcance de ataque: llegan y lo tienen a tiro).
    /// </summary>
    private bool OrdenDefenderTropas()
    {
        Dictionary<HexCelda, int> peligro = MapaPeligroAtaque();
        aliadoEnPeligro = null;
        int masEnemigos = 0;
        foreach (Unidad u in MisUnidades())
        {
            peligro.TryGetValue(u.CeldaActual, out int enemigos);
            if (enemigos > masEnemigos)
            {
                masEnemigos = enemigos;
                aliadoEnPeligro = u;
            }
        }
        if (aliadoEnPeligro == null) return false;

        // Campana: los Protectores aliados corren solos junto a el (UnidadSecundaria)
        UnidadSecundaria.ActivarCampanaPeligro(aliadoEnPeligro);

        // El resto se agrupa alrededor del aliado en peligro
        foreach (Unidad u in MisUnidades())
        {
            if (u == aliadoEnPeligro || u.EnMovimiento) continue;
            destinos[u] = aliadoEnPeligro.CeldaActual;
        }
        orden = Orden.DefenderTropas;
        return true;
    }

    /// <summary>
    /// Cada unidad va a por un enemigo al que pueda llegar y atacar este mismo turno (Dijkstra, P8);
    /// si no tiene ninguno, a por el que menos puntos le cuesta alcanzar.
    /// </summary>
    private bool OrdenAtacar()
    {
        List<Unidad> enemigos = UnidadesEnemigas();
        if (enemigos.Count == 0) return false;

        foreach (Unidad u in MisUnidades())
        {
            List<Unidad> atacables = DijkstraHex.ObtenerEnemigosAtacablesEsteTurno(u, mapa);
            Unidad objetivo = EnemigoMasCercano(u, atacables.Count > 0 ? atacables : enemigos);
            if (objetivo != null) destinos[u] = objetivo.CeldaActual;
        }
        orden = Orden.Atacar;
        return true;
    }

    private bool HayBanderasParaCapturar()
    {
        return BanderasCapturables().Count > 0;
    }

    /// <summary>
    /// Cada bandera capturable la va a buscar una unidad distinta (primero las mas rapidas).
    /// Las del enemigo se prefieren: robarlas vale doble.
    /// </summary>
    private bool OrdenCapturarBanderas()
    {
        List<HexCelda> capturables = BanderasCapturables();
        if (capturables.Count == 0) return false;

        List<Unidad> unidades = MisUnidades();
        unidades.Sort((a, b) => b.rangoMovimientoCasillas.CompareTo(a.rangoMovimientoCasillas));

        List<HexCelda> sinAsignar = new List<HexCelda>(capturables);
        foreach (Unidad u in unidades)
        {
            List<HexCelda> opciones = sinAsignar.Count > 0 ? sinAsignar : capturables;
            HexCelda bandera = MejorBanderaPara(u, opciones);
            if (bandera == null) continue;   // ninguna bandera tiene camino desde esta unidad
            destinos[u] = bandera;
            sinAsignar.Remove(bandera);
        }
        orden = Orden.CapturarBanderas;
        return true;
    }

    private bool OrdenAvanzarBanderaCentral()
    {
        HexCelda central = null;
        foreach (HexCelda c in mapa.Values)
        {
            if (c != null && c.terreno == TipoTerreno.BanderaCentral) { central = c; break; }
        }
        if (central == null) return OrdenAtacar();

        foreach (Unidad u in MisUnidades()) destinos[u] = central;
        orden = Orden.AvanzarBanderaCentral;
        return true;
    }

    // =====================================================================
    // 6. EJECUCION DEL MOVIMIENTO
    // =====================================================================

    /// <summary>
    /// Mueve la unidad con PUNTOS DE MOVIMIENTO:
    /// 1. DIJKSTRA (P2): entre las casillas que puede pagar este turno (y quedarse quieta), la mejor para
    ///    terminar: cerca del destino en puntos, segura segun el mapa de influencia, con bonus de defensa.
    /// 2. A*: el camino mas seguro hasta esa casilla (terreno de la unidad + riesgo del mapa de influencia).
    ///    Si ese camino seguro cuesta mas puntos de los que le quedan, avanza lo que pueda y se para.
    ///    Si A* no deja avanzar nada, usa el camino mas barato de Dijkstra.
    /// Las unidades (aliadas y enemigas) bloquean el paso, asi que se reparten alrededor
    /// del objetivo en vez de amontonarse.
    /// </summary>
    private IEnumerator MoverHacia(Unidad unidad, HexCelda destino)
    {
        if (unidad == null || unidad.EstaMuerta || unidad.EnMovimiento) yield break;
        if (unidad.CeldaActual == null || destino == null) yield break;
        if (unidad.PuntosDisponibles() <= 0) yield break;

        HexCelda llegada = DijkstraHex.ObtenerMejorCasillaDestino(unidad, destino, mapa, incluirQuedarse: true);
        if (llegada == null || llegada == unidad.CeldaActual) yield break;   // quedarse quieto ya es lo mejor

        List<HexCelda> camino = unidad.CaminoParcialHacia(llegada);
        if (camino.Count < 2)
        {
            Dictionary<HexCelda, InfoRutaHex> rutas = DijkstraHex.RutasAlcanzablesTurno(unidad, mapa);
            camino = DijkstraHex.ReconstruirCamino(unidad.CeldaActual, llegada, rutas);
        }
        if (camino.Count < 2) yield break;

        if (unidad.MoverPorCamino(camino))
        {
            while (unidad.EnMovimiento) yield return null;
        }
    }

    // =====================================================================
    // 7. CONSULTAS DEL TABLERO
    // =====================================================================

    private Propietario MiPropietario() => jugadorId == 0 ? Propietario.Jugador : Propietario.IA;
    private Propietario PropietarioEnemigo() => jugadorId == 0 ? Propietario.IA : Propietario.Jugador;

    private int Monedas() => TurnManager.Instancia != null ? TurnManager.Instancia.ObtenerMonedas(jugadorId) : 0;

    private List<Unidad> UnidadesReclutables()
    {
        if (unidadesDisponibles.Count == 0 && MenuSpawn.Instancia != null)
        {
            unidadesDisponibles = MenuSpawn.Instancia.ObtenerUnidadesIA();
        }
        return unidadesDisponibles;
    }

    private List<Unidad> MisUnidades()
    {
        List<Unidad> lista = new List<Unidad>();
        foreach (Unidad u in Unidad.Todas)
        {
            if (u != null && !u.EstaMuerta && u.jugadorId == jugadorId && u.CeldaActual != null) lista.Add(u);
        }
        return lista;
    }

    private List<Unidad> UnidadesEnemigas()
    {
        List<Unidad> lista = new List<Unidad>();
        foreach (Unidad u in Unidad.Todas)
        {
            if (u != null && !u.EstaMuerta && u.jugadorId != jugadorId && u.CeldaActual != null) lista.Add(u);
        }
        return lista;
    }

    private float FuerzaTropasPropia()
    {
        float total = 0f;
        foreach (Unidad u in MisUnidades()) total += u.influenciaTropa;
        return total;
    }

    private float FuerzaTropasEnemiga()
    {
        float total = 0f;
        foreach (Unidad u in UnidadesEnemigas()) total += u.influenciaTropa;
        return total;
    }

    private List<HexCelda> MisCuarteles()
    {
        List<HexCelda> lista = new List<HexCelda>();
        foreach (HexCelda c in mapa.Values)
        {
            if (c != null && c.terreno == TipoTerreno.Cuartel && c.propietario == MiPropietario()) lista.Add(c);
        }
        return lista;
    }

    private List<HexCelda> CasillasLibresJunto(HexCelda cuartel)
    {
        List<HexCelda> libres = new List<HexCelda>();
        foreach (HexCelda v in HexGridUtils.ObtenerVecinos(new Vector2Int(cuartel.q, cuartel.r), mapa))
        {
            if (v != null && v.costeMovimiento < 999 && Unidad.EnCelda(v) == null) libres.Add(v);
        }
        return libres;
    }

    private List<Unidad> EnemigosCerca(HexCelda celda, int radio)
    {
        List<Unidad> cerca = new List<Unidad>();
        foreach (Unidad e in UnidadesEnemigas())
        {
            if (Distancia(celda, e.CeldaActual) <= radio) cerca.Add(e);
        }
        return cerca;
    }

    private bool EsBandera(HexCelda c) => c.terreno == TipoTerreno.Bandera || c.terreno == TipoTerreno.BanderaCentral;

    /// <summary>
    /// Bandera mia con mas riesgo en su zona segun el MAPA DE INFLUENCIA de tropas (0..1).
    /// Riesgo de la zona = el mayor riesgo entre la bandera y las casillas a radioZonaBanderas.
    /// Devuelve null si ninguna supera umbralRiesgoBandera.
    /// </summary>
    private HexCelda BanderaMasAmenazada()
    {
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        if (influencia == null) return null;

        HexCelda peor = null;
        float mayorRiesgo = umbralRiesgoBandera;
        foreach (HexCelda bandera in mapa.Values)
        {
            if (bandera == null || !EsBandera(bandera) || bandera.propietario != MiPropietario()) continue;

            float riesgo = 0f;
            foreach (HexCelda c in HexGridUtils.ObtenerCasillasEnRango(bandera, radioZonaBanderas, mapa))
            {
                riesgo = Mathf.Max(riesgo, influencia.RiesgoPara(jugadorId, TipoMapaInfluencia.TropasFusionado, c));
            }

            if (riesgo > mayorRiesgo)
            {
                mayorRiesgo = riesgo;
                peor = bandera;
            }
        }
        return peor;
    }

    /// <summary>
    /// Banderas que no son mias (sin dueno o del enemigo) y sin nadie encima.
    /// Si un enemigo esta sobre su bandera hay que derrotarlo antes (las unidades bloquean la casilla).
    /// </summary>
    private List<HexCelda> BanderasCapturables()
    {
        Propietario mio = MiPropietario();
        List<HexCelda> capturables = new List<HexCelda>();
        foreach (HexCelda c in mapa.Values)
        {
            if (c != null && EsBandera(c) && c.propietario != mio && Unidad.EnCelda(c) == null) capturables.Add(c);
        }
        return capturables;
    }

    /// <summary>
    /// La bandera que menos PUNTOS DE MOVIMIENTO le cuesta a la unidad (Dijkstra, P9),
    /// restando preferenciaBanderaEnemiga a las del enemigo. Las que no tienen camino no cuentan.
    /// </summary>
    private HexCelda MejorBanderaPara(Unidad u, List<HexCelda> banderas)
    {
        Propietario enemigo = PropietarioEnemigo();
        HexCelda mejor = null;
        int mejorPuntuacion = int.MaxValue;
        foreach (HexCelda b in banderas)
        {
            int puntos = PuntosHasta(u, b);
            if (puntos == int.MaxValue) continue;
            int puntuacion = puntos - (b.propietario == enemigo ? preferenciaBanderaEnemiga : 0);
            if (puntuacion < mejorPuntuacion) { mejorPuntuacion = puntuacion; mejor = b; }
        }
        return mejor;
    }

    /// <summary>El enemigo que menos puntos le cuesta alcanzar a 'u' (Dijkstra); null si ninguno tiene camino.</summary>
    private Unidad EnemigoMasCercano(Unidad u, List<Unidad> enemigos)
    {
        Unidad mejor = null;
        int menosPuntos = int.MaxValue;
        foreach (Unidad e in enemigos)
        {
            int puntos = PuntosHasta(u, e.CeldaActual);
            if (puntos < menosPuntos) { menosPuntos = puntos; mejor = e; }
        }
        return mejor;
    }

    // ---------------- Dijkstra (con cache por fase) ----------------

    /// <summary>
    /// Puntos de movimiento que le cuesta a 'u' llegar a 'destino' rodeando agua (ignora unidades: se habran movido).
    /// int.MaxValue si no hay camino.
    /// </summary>
    private int PuntosHasta(Unidad u, HexCelda destino)
    {
        if (u == null || u.CeldaActual == null || destino == null) return int.MaxValue;
        if (!rutasPorUnidad.TryGetValue(u, out Dictionary<HexCelda, InfoRutaHex> rutas))
        {
            rutas = DijkstraHex.CalcularMapaRutas(u.CeldaActual, mapa, u, ignorarUnidades: true);
            rutasPorUnidad[u] = rutas;
        }
        return rutas.TryGetValue(destino, out InfoRutaHex info) ? info.puntos : int.MaxValue;
    }

    /// <summary>Para cada casilla, cuantos enemigos pueden llegar a ella en su proximo turno (P11).</summary>
    private Dictionary<HexCelda, int> MapaPeligro()
    {
        if (mapaPeligro == null) mapaPeligro = DijkstraHex.CalcularMapaPeligroEnemigo(MiPropietario(), mapa);
        return mapaPeligro;
    }

    /// <summary>Como MapaPeligro, pero contando tambien las casillas que pueden atacar desde donde llegan.</summary>
    private Dictionary<HexCelda, int> MapaPeligroAtaque()
    {
        if (mapaPeligroAtaque == null) mapaPeligroAtaque = DijkstraHex.CalcularMapaPeligroEnemigo(MiPropietario(), mapa, contarAtaque: true);
        return mapaPeligroAtaque;
    }

    private static int Distancia(HexCelda a, HexCelda b)
    {
        return HexGridUtils.CalcularDistanciaHex(new Vector2Int(a.q, a.r), new Vector2Int(b.q, b.r));
    }

    private void Log(string mensaje)
    {
        Debug.Log($"<color=magenta>[BT IA {jugadorId}]</color> {mensaje}");
    }
}
