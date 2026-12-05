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
//  BEHAVIOUR TREE GLOBAL DE LA IA  (ver Docs/BehaviorTree_v6.png)
//
//  -> Turno de la IA
//     |-- [Siempre exito] -> Reclutar          (fase Reclutamiento, una vez por tropa)
//     |       cada necesidad: condicion -> ¿puedo pagarla? -> elegirla, o AHORRAR
//     |       sin necesidad concreta: ¿puedo pagar mas de una unidad? -> elegir una AL AZAR
//     |       (azar ponderado por el precio), o AHORRAR
//     '-- -> Estrategia                         (fase Movimiento)
//             todas las prioridades en orden; cada orden se queda solo con las unidades
//             libres que necesita y el resto pasa a la siguiente prioridad
//
//  Esto es la IA GLOBAL: el arbol solo DECIDE (rellena la "pizarra": que reclutar, que orden
//  y que destino recibe cada unidad). Las corrutinas EJECUTAN lo decidido (spawnear, mover)
//  y siempre pasan de fase solas, aunque no haya nada que hacer.
//  TurnManager llama a TurnoReclutamiento(), TurnoMovimiento() y TurnoAtaque().
//  Las distancias, casillas alcanzables y caminos salen de DIJKSTRA (DijkstraHex):
//  puntos de movimiento reales (terreno de cada unidad) rodeando agua y unidades,
//  no la distancia en linea recta. A* elige el camino mas seguro con el mapa de influencia.
//  La fase de Ataque NO es parte del arbol: es una decision de cada unidad (IA por unidad).
//  Lo que debe pasar a la IA por unidad esta marcado con [SUSTITUIR POR LA IA POR UNIDAD].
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

    [Tooltip("Al atacar, acepta perder unidades que valgan hasta este multiplo del enemigo que matan.")]
    [Range(0f, 4f)] [SerializeField] private float agresividad = 2f;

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
    private readonly Dictionary<Unidad, Orden> ordenes = new Dictionary<Unidad, Orden>();   // orden que recibe cada unidad
    private Unidad aliadoEnPeligro;
    private readonly Dictionary<Unidad, HexCelda> destinos = new Dictionary<Unidad, HexCelda>();   // destino de cada unidad

    // Fase de ataque (fuera del arbol)  [SUSTITUIR POR LA IA POR UNIDAD]
    private Unidad atacanteActual;

    // Resultados de Dijkstra, calculados una vez por fase (solo cuando el arbol los necesita)
    private Dictionary<HexCelda, int> mapaPeligro;          // enemigos que pueden llegar a cada casilla
    private Dictionary<HexCelda, int> mapaPeligroAtaque;    // dano que los enemigos pueden hacer en cada casilla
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
                RamaNecesidad(CuartelElegidoTieneEnemigos,  Unidad.TipoUnidad.AltoRangoMovimiento),
                RamaNecesidad(BajaInfluenciaDeTropas,       Unidad.TipoUnidad.Protector),
                RamaNecesidad(HayBanderaMiaEnPeligro,       Unidad.TipoUnidad.AltoAlcance),
                RamaNecesidad(BajaInfluenciaDeEstructuras,  Unidad.TipoUnidad.AltoRangoMovimiento),
                new SelectorBT(                                 // sin necesidad concreta: una al azar
                    new SecuenciaBT(
                        new HojaBT(PuedoPagarMasDeUnaUnidad),
                        new HojaBT(ElegirUnidadAlAzar)),
                    new HojaBT(() => Ahorrar("no necesita nada concreto y solo puede pagar una unidad: ahorra"))))
        ));

        // Estrategia: las prioridades se recorren TODAS en orden. Cada orden se queda solo con las
        // unidades libres que de verdad necesita (p. ej. defender una bandera: solo las que llegan a tiempo)
        // y el resto pasa a la siguiente prioridad. Asi no van todas las unidades a una misma bandera.
        arbolEstrategia = new SecuenciaBT(
            new SiempreExitoBT(new SecuenciaBT(new HojaBT(HayBanderaMiaEnPeligro),         new HojaBT(OrdenDefenderEstructuras))),
            new SiempreExitoBT(new SecuenciaBT(new HojaBT(BajaInfluenciaDeTropas),         new HojaBT(OrdenDefenderTropas))),
            new SiempreExitoBT(new SecuenciaBT(new HojaBT(TengoMasInfluenciaQueElEnemigo), new HojaBT(OrdenAtacar))),
            new SiempreExitoBT(new SecuenciaBT(new HojaBT(HayBanderasParaCapturar),        new HojaBT(OrdenCapturarBanderas))),
            new SiempreExitoBT(new HojaBT(OrdenAvanzarBanderaCentral))
        );
    }

    // =====================================================================
    // 2. FASES (las llama TurnManager cuando es el turno de una IA)
    // =====================================================================

    /// <summary>
    /// Fase de Reclutamiento: recorre el arbol una vez por tropa, hasta que no le queden monedas o casillas
    /// libres junto a sus cuarteles, y pasa SIEMPRE a Movimiento.
    /// </summary>
    public IEnumerator TurnoReclutamiento(int jugador)
    {
        PrepararPizarra(jugador);
        yield return new WaitForSeconds(pausaAccion);

        int reclutadas = 0;
        while (true)
        {
            // Pizarra limpia: la tropa anterior ha cambiado las monedas, las casillas libres y la influencia
            cuartelElegido = null;
            celdaSpawn = null;
            casillasLibresCuartel = new List<HexCelda>();
            unidadElegida = null;
            mapaPeligro = null;

            arbolReclutar.Evaluar();
            if (unidadElegida == null || celdaSpawn == null) break;

            // Igual que el jugador: se "pulsa" el cuartel (se iluminan sus casillas) y luego la unidad
            if (MenuSpawn.Instancia != null) MenuSpawn.Instancia.AbrirParaIA(casillasLibresCuartel, celdaSpawn);
            yield return new WaitForSeconds(pausaAccion);

            int monedasAntes = Monedas();
            bool creada = SpawnManager.Instancia != null &&
                          SpawnManager.Instancia.SpawnearUnidad(unidadElegida, celdaSpawn, jugadorId);
            Log(creada ? $"recluta {unidadElegida.name} en ({celdaSpawn.q},{celdaSpawn.r}). Le quedan {Monedas()} monedas."
                       : $"no ha podido reclutar {unidadElegida.name}.");

            if (MenuSpawn.Instancia != null) MenuSpawn.Instancia.Cerrar();
            if (!creada) break;
            reclutadas++;

            // Seguridad: si no se esta cobrando, no seguir reclutando gratis
            if (unidadElegida.Coste > 0 && Monedas() >= monedasAntes)
            {
                Debug.LogWarning("[BTAIGlobal] No se han descontado monedas: revisa 'Sistema Monedas' en el SpawnManager.");
                break;
            }
        }

        Log($"fin del reclutamiento: {reclutadas} tropa(s) nueva(s).");

        yield return new WaitForSeconds(pausaAccion);
        TurnManager.Instancia.AvanzarFase();
    }

    /// <summary>Fase de Movimiento: el arbol reparte las ordenes entre las unidades, se mueven y pasa a Ataque.</summary>
    public IEnumerator TurnoMovimiento(int jugador)
    {
        PrepararPizarra(jugador);
        yield return new WaitForSeconds(pausaAccion);

        // Primero terminan los Protectores que ya estuvieran corriendo
        while (Unidad.HayAlguienMoviendose()) yield return null;

        arbolEstrategia.Evaluar();
        Log($"ordenes: {ResumenOrdenes()}.");

        // Los Protectores que corren por la campana terminan antes de mover al resto
        while (Unidad.HayAlguienMoviendose()) yield return null;

        // Se mueven antes las unidades mas cercanas a su destino: dejan sitio a las de detras
        List<KeyValuePair<Unidad, HexCelda>> porCercania = new List<KeyValuePair<Unidad, HexCelda>>(destinos);
        porCercania.Sort((a, b) => Distancia(a.Key.CeldaActual, a.Value).CompareTo(Distancia(b.Key.CeldaActual, b.Value)));

        // [SUSTITUIR POR LA IA POR UNIDAD] Aqui cada unidad deberia recibir su orden (unidad, orden, destino)
        // y decidir ELLA como cumplirla (ruta, casilla donde parar, aprovechar un ataque por el camino).
        // De momento la IA global la mueve directamente con MoverHacia.
        foreach (KeyValuePair<Unidad, HexCelda> par in porCercania)
        {
            if (ArbolDecisionIA.Instancia.Activo)
            {
                // IA por unidad: el arbol de decision (ID3) decide que hace con su orden y su destino
                string nombreOrden = ordenes.TryGetValue(par.Key, out Orden ordenDeLaUnidad) ? ordenDeLaUnidad.ToString() : "Ninguna";
                yield return ArbolDecisionIA.Instancia.EjecutarMovimiento(par.Key, par.Value, nombreOrden, mapa);
            }
            else
            {
                yield return MoverHacia(par.Key, par.Value);   // [SUSTITUIR POR LA IA POR UNIDAD]
            }
        }

        // Las unidades sin orden tambien deciden con el arbol (atacar, replegarse o mantener)
        if (ArbolDecisionIA.Instancia.Activo)
        {
            foreach (Unidad unidadSinOrden in MisUnidades())
            {
                if (destinos.ContainsKey(unidadSinOrden)) continue;
                yield return ArbolDecisionIA.Instancia.EjecutarMovimiento(unidadSinOrden, null, "Ninguna", mapa);
            }
        }

        yield return new WaitForSeconds(pausaAccion);
        TurnManager.Instancia.AvanzarFase();
    }

    /// <summary>
    /// Fase de Ataque: NO es parte del arbol global. Cada unidad decide por si misma a quien atacar
    /// (sustituto sencillo hasta tener la IA por unidad) y la fase pasa sola a la resolucion.
    /// </summary>
    public IEnumerator TurnoAtaque(int jugador)
    {
        PrepararPizarra(jugador);
        yield return new WaitForSeconds(pausaAccion);

        // [SUSTITUIR POR LA IA POR UNIDAD] Todo este bucle es provisional: cada unidad deberia
        // elegir su objetivo con su propia logica (segun su orden). Solo esta para que la IA ataque.
        foreach (Unidad u in MisUnidades())
        {
            atacanteActual = u;
            if (!AtacanteDisponible()) continue;

            // Arbol de decision (ID3): solo ataca la unidad cuyo arbol ha decidido ATACAR
            if (ArbolDecisionIA.Instancia.Activo && !ArbolDecisionIA.Instancia.DebeAtacar(u)) continue;
            Unidad objetivo = ElegirObjetivoDeAtaque();
            if (objetivo != null) TurnManager.Instancia.DeclararAtaque(u, objetivo);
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
        ordenes.Clear();
        aliadoEnPeligro = null;
        destinos.Clear();
        atacanteActual = null;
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

    /// <summary>
    /// Rama "necesito una unidad de este tipo":
    ///   -> [condicion] [¿Hay unidades de ese tipo?] ? ( -> [¿Puedo pagar una de ese tipo?] [Elegirla] , [Ahorrar] )
    /// Si la necesita pero aun no la puede pagar, AHORRA: no compra otra cosa que no le hace falta.
    /// </summary>
    private NodoBT RamaNecesidad(Func<bool> condicion, Unidad.TipoUnidad tipo)
    {
        return new SecuenciaBT(
            new HojaBT(condicion),
            new HojaBT(() => HayUnidadesDeTipo(tipo)),
            new SelectorBT(
                new SecuenciaBT(
                    new HojaBT(() => PuedoPagarUnidadDeTipo(tipo)),
                    new HojaBT(() => ElegirUnidadDeTipo(tipo))),
                new HojaBT(() => Ahorrar($"necesita una unidad {tipo} y aun no le llega"))));
    }

    /// <summary>Accion "Ahorrar": este turno no compra nada (siempre tiene exito).</summary>
    private bool Ahorrar(string motivo)
    {
        unidadElegida = null;
        Log($"ahorra ({motivo}). Monedas: {Monedas()}.");
        return true;
    }

    /// <summary>¿La IA tiene en su catalogo alguna unidad de ese tipo? (si no, la necesidad no se puede cubrir nunca)</summary>
    private bool HayUnidadesDeTipo(Unidad.TipoUnidad tipo)
    {
        foreach (Unidad u in UnidadesReclutables()) if (u != null && u.Tipo == tipo) return true;
        return false;
    }

    /// <summary>"¿Tengo suficientes monedas para una unidad de este tipo?" (la mas barata de ese tipo).</summary>
    private bool PuedoPagarUnidadDeTipo(Unidad.TipoUnidad tipo)
    {
        foreach (Unidad u in UnidadesReclutables()) if (u != null && u.Tipo == tipo && u.Coste <= Monedas()) return true;
        return false;
    }

    /// <summary>"¿Puedo pagar mas de un tipo de unidad?" (sin una necesidad concreta: hay donde elegir).</summary>
    private bool PuedoPagarMasDeUnaUnidad()
    {
        return UnidadesQuePuedoPagar().Count > 1;
    }

    private List<Unidad> UnidadesQuePuedoPagar()
    {
        List<Unidad> lista = new List<Unidad>();
        foreach (Unidad u in UnidadesReclutables())
        {
            if (u != null && u.Coste <= Monedas() && !lista.Contains(u)) lista.Add(u);
        }
        return lista;
    }

    /// <summary>La mas cara (la mas fuerte) de ese tipo que se pueda pagar.</summary>
    private bool ElegirUnidadDeTipo(Unidad.TipoUnidad tipo)
    {
        return ElegirUnidad(u => u.Tipo == tipo, $"tipo {tipo}");
    }

    /// <summary>
    /// "Elegir al azar una de las unidades que puedo pagar": azar PONDERADO por el precio.
    /// Las unidades mas caras (mas fuertes) salen mas a menudo, pero cualquiera puede salir:
    /// la IA no es predecible y aun asi tiende a comprar lo mejor.
    /// </summary>
    private bool ElegirUnidadAlAzar()
    {
        List<Unidad> opciones = UnidadesQuePuedoPagar();
        if (opciones.Count == 0) return false;

        float total = 0f;
        foreach (Unidad u in opciones) total += Mathf.Max(1, u.Coste);

        float tirada = UnityEngine.Random.Range(0f, total);
        Unidad elegida = opciones[opciones.Count - 1];
        foreach (Unidad u in opciones)
        {
            tirada -= Mathf.Max(1, u.Coste);
            if (tirada < 0f) { elegida = u; break; }
        }

        unidadElegida = elegida;
        Log($"elige al azar {elegida.name} entre {opciones.Count} unidades que puede pagar (probabilidad {Mathf.Max(1, elegida.Coste) / total:P0}).");
        return true;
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
    // 5. RAMA ESTRATEGIA (cada orden asigna destino SOLO a las unidades libres que necesita)
    // =====================================================================

    /// <summary>
    /// Defender la bandera mas amenazada SOLO con las unidades que pueden llegar a tiempo
    /// (este turno, con sus puntos y su rango, segun Dijkstra) o que ya estan en su zona.
    /// Las demas siguen libres para las siguientes prioridades. Falla si ninguna llega.
    /// </summary>
    private bool OrdenDefenderEstructuras()
    {
        HexCelda bandera = BanderaMasAmenazada();
        if (bandera == null) return false;

        // Ir a por los enemigos que ya estan en la zona; si aun no ha entrado nadie
        // (el riesgo viene de enemigos que se acercan), proteger la propia bandera
        List<Unidad> invasores = EnemigosCerca(bandera, radioZonaBanderas);
        int asignadas = 0;
        foreach (Unidad u in UnidadesLibres())
        {
            bool yaEnLaZona = Distancia(u.CeldaActual, bandera) <= radioZonaBanderas;
            if (!yaEnLaZona && !PuedeLlegarEsteTurno(u, bandera, 1)) continue;

            Unidad invasor = invasores.Count > 0 ? EnemigoMasCercano(u, invasores) : null;
            Asignar(u, invasor != null ? invasor.CeldaActual : bandera, Orden.DefenderEstructuras);
            asignadas++;
        }

        if (asignadas == 0) Log($"bandera ({bandera.q},{bandera.r}) en peligro, pero ninguna unidad llega a tiempo.");
        return asignadas > 0;
    }

    /// <summary>
    /// El aliado en peligro es el MAS AMENAZADO Y MAS DEBIL a la vez:
    ///   peligro = dano que los enemigos pueden hacerle en su proximo turno / su resistencia
    /// (el dano sale de Dijkstra: enemigos que llegan y lo tienen a tiro, sumando su ataque).
    /// Peligro >= 1 significa que muere si nadie le ayuda. Ese aliado toca la campana.
    /// </summary>
    private bool OrdenDefenderTropas()
    {
        Dictionary<HexCelda, int> danio = MapaDanioEnemigo();
        aliadoEnPeligro = null;
        float mayorPeligro = 0f;
        foreach (Unidad u in MisUnidades())
        {
            danio.TryGetValue(u.CeldaActual, out int danioPosible);
            if (danioPosible <= 0) continue;

            float peligro = (float)danioPosible / Mathf.Max(1, CombateManager.CalcularResistencia(u));
            if (peligro > mayorPeligro)
            {
                mayorPeligro = peligro;
                aliadoEnPeligro = u;
            }
        }
        if (aliadoEnPeligro == null) return false;
        Log($"{aliadoEnPeligro.name} es el aliado mas amenazado y debil (peligro {mayorPeligro:0.00}"
            + (mayorPeligro >= 1f ? ", moriria sin ayuda" : "") + "): toca la campana.");

        // Campana: los Protectores LIBRES que la oyen y llegan corren solos junto a el (UnidadSecundaria).
        // Los que ya tienen orden (capturar, defender una bandera) no la dejan: esa prioridad va antes.
        List<Unidad> libresAntes = UnidadesLibres();
        UnidadSecundaria.ActivarCampanaPeligro(aliadoEnPeligro, libresAntes.Contains);

        // Los Protectores que han acudido ya estan ocupados: se apuntan para que nadie mas les de orden
        foreach (Unidad u in libresAntes)
        {
            if (u.EnMovimiento) ordenes[u] = Orden.DefenderTropas;
        }

        // Del resto, solo se acercan las que pueden ponerse a su lado este turno (Dijkstra, P7)
        HashSet<Unidad> llegan = new HashSet<Unidad>(DijkstraHex.ObtenerAliadosQueLleganAAyudar(aliadoEnPeligro, mapa));
        foreach (Unidad u in UnidadesLibres())
        {
            if (u == aliadoEnPeligro || !llegan.Contains(u)) continue;
            Asignar(u, aliadoEnPeligro.CeldaActual, Orden.DefenderTropas);
        }
        return true;
    }

    /// <summary>
    /// Atacan SOLO las unidades libres que pueden llegar y atacar a un enemigo este mismo turno
    /// (Dijkstra, P8); cada una va a por el que menos puntos le cuesta. Las demas siguen libres.
    /// </summary>
    private bool OrdenAtacar()
    {
        int asignadas = 0;
        foreach (Unidad u in UnidadesLibres())
        {
            List<Unidad> atacables = DijkstraHex.ObtenerEnemigosAtacablesEsteTurno(u, mapa);
            if (atacables.Count == 0) continue;
            Unidad objetivo = EnemigoMasCercano(u, atacables);
            if (objetivo == null) continue;
            Asignar(u, objetivo.CeldaActual, Orden.Atacar);
            asignadas++;
        }
        return asignadas > 0;
    }

    private bool HayBanderasParaCapturar()
    {
        return BanderasCapturables().Count > 0;
    }

    /// <summary>
    /// UNA unidad libre por bandera capturable (primero las mas rapidas); las del enemigo se prefieren:
    /// robarlas vale doble. Si sobran unidades, quedan libres para la siguiente prioridad.
    /// </summary>
    private bool OrdenCapturarBanderas()
    {
        List<HexCelda> sinAsignar = BanderasCapturables();
        if (sinAsignar.Count == 0) return false;

        List<Unidad> unidades = UnidadesLibres();
        unidades.Sort((a, b) => b.rangoMovimientoCasillas.CompareTo(a.rangoMovimientoCasillas));

        int asignadas = 0;
        foreach (Unidad u in unidades)
        {
            if (sinAsignar.Count == 0) break;   // cada bandera ya tiene quien vaya a por ella
            HexCelda bandera = MejorBanderaPara(u, sinAsignar);
            if (bandera == null) continue;      // ninguna bandera tiene camino desde esta unidad
            Asignar(u, bandera, Orden.CapturarBanderas);
            sinAsignar.Remove(bandera);
            asignadas++;
        }
        return asignadas > 0;
    }

    /// <summary>Las unidades que quedan libres avanzan hacia la bandera central (o, si no hay, hacia el enemigo mas cercano).</summary>
    private bool OrdenAvanzarBanderaCentral()
    {
        HexCelda central = null;
        foreach (HexCelda c in mapa.Values)
        {
            if (c != null && c.terreno == TipoTerreno.BanderaCentral) { central = c; break; }
        }

        List<Unidad> enemigos = UnidadesEnemigas();
        int asignadas = 0;
        foreach (Unidad u in UnidadesLibres())
        {
            HexCelda destino = central;
            if (destino == null && enemigos.Count > 0)
            {
                Unidad e = EnemigoMasCercano(u, enemigos);
                if (e != null) destino = e.CeldaActual;
            }
            if (destino == null) continue;
            Asignar(u, destino, Orden.AvanzarBanderaCentral);
            asignadas++;
        }
        return asignadas > 0;
    }

    // ---------------- Reparto de unidades entre las ordenes ----------------

    /// <summary>Mis unidades que aun no tienen orden este turno (y no estan corriendo por la campana).</summary>
    private List<Unidad> UnidadesLibres()
    {
        List<Unidad> libres = new List<Unidad>();
        foreach (Unidad u in MisUnidades())
        {
            if (!ordenes.ContainsKey(u) && !u.EnMovimiento) libres.Add(u);
        }
        return libres;
    }

    private void Asignar(Unidad u, HexCelda destino, Orden ordenDada)
    {
        destinos[u] = destino;
        ordenes[u] = ordenDada;
    }

    /// <summary>
    /// ¿Puede la unidad ponerse a 'distanciaMax' casillas (o menos) del objetivo ESTE turno?
    /// Dijkstra con sus puntos de movimiento y su rango; las unidades bloquean el paso.
    /// </summary>
    private bool PuedeLlegarEsteTurno(Unidad u, HexCelda objetivo, int distanciaMax)
    {
        if (u == null || u.CeldaActual == null || objetivo == null) return false;
        if (Distancia(u.CeldaActual, objetivo) <= distanciaMax) return true;

        foreach (HexCelda c in DijkstraHex.ObtenerCasillasAlcanzablesTurno(u, mapa))
        {
            if (Distancia(c, objetivo) <= distanciaMax) return true;
        }
        return false;
    }

    /// <summary>Resumen para la consola: cuantas unidades ha recibido cada orden.</summary>
    private string ResumenOrdenes()
    {
        if (ordenes.Count == 0) return "ninguna unidad recibe orden";
        Dictionary<Orden, int> cuenta = new Dictionary<Orden, int>();
        foreach (Orden o in ordenes.Values) { cuenta.TryGetValue(o, out int n); cuenta[o] = n + 1; }
        List<string> partes = new List<string>();
        foreach (var kv in cuenta) partes.Add($"{kv.Key}: {kv.Value}");
        return string.Join(", ", partes);
    }

    // =====================================================================
    // 6. EJECUCION DEL MOVIMIENTO
    // [SUSTITUIR POR LA IA POR UNIDAD] Toda esta seccion (MoverHacia) es como CUMPLE una unidad su
    // orden: la casilla donde parar y el camino. Debe pasar a la IA por unidad; la IA global solo
    // tiene que dar la orden y el destino.
    // =====================================================================

    /// <summary>
    /// Mueve la unidad con PUNTOS DE MOVIMIENTO:
    /// 1. DIJKSTRA: entre las casillas que puede pagar este turno (y quedarse quieta), la mejor para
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
    // 7. ATAQUE (fuera del arbol: decision de cada unidad)
    // [SUSTITUIR POR LA IA POR UNIDAD] Toda esta seccion (AtacanteDisponible, ElegirObjetivoDeAtaque,
    // DanioPlaneadoSobre) es provisional: elegir a quien atacar es una decision de cada unidad.
    // =====================================================================

    private bool AtacanteDisponible()
    {
        return atacanteActual != null && !atacanteActual.EstaMuerta
               && atacanteActual.CeldaActual != null && !atacanteActual.HaAtacado
               && !TurnManager.Instancia.TieneAtaqueDeclarado(atacanteActual);
    }

    /// <summary>
    /// El mejor enemigo a tiro: premia matar, castiga morir y no gasta ataques en quien ya va a caer.
    /// Ataca siempre que sobreviva; si va a morir, solo cuando mata y el cambio entra en la agresividad.
    /// Devuelve null si no le compensa atacar a nadie.
    /// </summary>
    private Unidad ElegirObjetivoDeAtaque()
    {
        Unidad mejor = null;
        float mejorPuntuacion = float.MinValue;
        bool descartadoPorMorir = false;

        foreach (Unidad enemigo in UnidadesEnemigas())
        {
            if (!atacanteActual.PuedeAtacar(enemigo)) continue;

            int danioPlaneado = DanioPlaneadoSobre(enemigo);
            if (enemigo.DanioMarcado + danioPlaneado >= CombateManager.CalcularResistencia(enemigo)) continue;

            ResultadoCombate r = CombateManager.Simular(atacanteActual, enemigo, danioPlaneado, 0);

            float valorEnemigo = CombateManager.CalcularAtaque(enemigo) + CombateManager.CalcularResistencia(enemigo);
            float valorPropio = CombateManager.CalcularAtaque(atacanteActual) + CombateManager.CalcularResistencia(atacanteActual);

            if (r.atacanteMuere && !(r.defensorMuere && valorPropio <= valorEnemigo * agresividad))
            {
                descartadoPorMorir = true;
                continue;
            }

            float puntuacion = r.defensorMuere ? valorEnemigo * 2f : r.ataqueAtacante * 0.5f;
            puntuacion -= r.atacanteMuere ? valorPropio : r.ataqueDefensor * 0.5f;

            if (puntuacion > mejorPuntuacion)
            {
                mejorPuntuacion = puntuacion;
                mejor = enemigo;
            }
        }

        if (mejor == null)
        {
            Log(descartadoPorMorir
                ? $"{atacanteActual.name} no ataca: moriria y no le compensa."
                : $"{atacanteActual.name} no ataca: no tiene a tiro ningun enemigo que lo necesite.");
        }
        return mejor;
    }

    /// <summary>Daño que otros atacantes ya han declarado contra este objetivo (para concentrar fuego).</summary>
    private int DanioPlaneadoSobre(Unidad objetivo)
    {
        int total = 0;
        foreach (DeclaracionAtaque d in TurnManager.Instancia.AtaquesDeclarados)
        {
            if (d.Objetivo == objetivo && d.Atacante != atacanteActual)
            {
                total += CombateManager.CalcularAtaque(d.Atacante);
            }
        }
        return total;
    }

    // =====================================================================
    // 8. CONSULTAS DEL TABLERO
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

    /// <summary>
    /// Para cada casilla, el DAÑO que los enemigos pueden hacer en ella en su proximo turno:
    /// la suma del ataque de los que pueden llegar y tenerla a tiro (Dijkstra, P11 con alcance de ataque).
    /// </summary>
    private Dictionary<HexCelda, int> MapaDanioEnemigo()
    {
        if (mapaPeligroAtaque == null)
            mapaPeligroAtaque = DijkstraHex.CalcularMapaPeligroEnemigo(MiPropietario(), mapa, contarAtaque: true, sumarAtaque: true);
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