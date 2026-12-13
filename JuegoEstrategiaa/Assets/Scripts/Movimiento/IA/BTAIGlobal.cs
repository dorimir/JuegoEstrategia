using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Orden = UtilityAIUnidad.OrdenTactica;   // la orden que el arbol da a cada unidad

// =========================================================================
//  BEHAVIOUR TREE GLOBAL DE LA IA  (ver Docs/BehaviorTree_v10.png)
//
//  ? Turno de la IA  (cada tick empieza en la raiz, salvo si un nodo quedo EnCurso: entonces sigue desde el)
//  |-- -> Fase de reclutamiento
//  |       ¿fase de reclutamiento? -> ? ( -> Reclutar UNA unidad , Ir a la fase de movimiento )
//  '-- -> Fase de movimiento
//          ¿fase de movimiento?    -> ? ( -> Mover UNA unidad , Ir a la fase de ataque )
//              Mover una unidad: ¿queda alguna libre? -> ? Elegir orden y unidad
//                                -> Cumplir la orden (EN CURSO mientras se mueve) -> Guardar el informe
//
//  - Los nodos genericos estan en NodosBT.cs, el arbol completo en ArbolBT.cs y la pizarra en PizarraIA.cs.
//  - No hay "Siempre exito" ni "Repetir hasta fallo": el bucle lo hace el tick. Mientras es el turno
//    de la IA, EjecutarArbol() llama a arbol.Tick() una y otra vez; cada tick recluta UNA unidad o da
//    una orden a UNA unidad, y el siguiente tick vuelve a decidir con el tablero ya actualizado.
//  - Primero la orden, despues la unidad: cada rama de "Elegir orden y unidad" es
//    "necesidad del equipo -> unidad adecuada -> orden".
//  - El arbol solo PIDE el cambio de fase (Ir a la fase de ...); quien cambia la fase es TurnManager.
//  - La fase de ataque NO esta en el arbol: cada unidad decide a quien atacar con su Utility AI.
//  - Distancias y casillas alcanzables: DIJKSTRA (DijkstraHex). Riesgo: MAPAS DE INFLUENCIA.
//    Caminos: A* tactico (dentro de la IA de cada unidad).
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
    [Tooltip("Baja influencia de tropas: Protectores que quiere tener antes de reclutar Alto Alcance.")]
    [SerializeField] private int maxProtectores = 2;
    [Tooltip("Maximo de unidades que se juntan para matar a un enemigo en el mismo turno (ataque en grupo).")]
    [Range(1, 4)] [SerializeField] private int maxAtacantesGrupo = 3;
    [Tooltip("Baja influencia de estructuras: unidades Alto RM que quiere tener antes de reclutar Alto Alcance.")]
    [SerializeField] private int maxAltoMovimiento = 2;
    [Tooltip("Preferencia por robar banderas del enemigo: cuentan como si estuvieran estas casillas mas cerca (efecto doble: yo gano y el pierde).")]
    [SerializeField] private int preferenciaBanderaEnemiga = 2;
    [Tooltip("Frente: casilla de mi lado (riesgo de tropas por debajo de esto) con alguna vecina donde domina el enemigo (riesgo por encima).")]
    [Range(0f, 1f)] [SerializeField] private float umbralFrente = 0.1f;
    [Tooltip("Informe de la IA por unidad: una unidad que iba de camino a una bandera la prefiere (cuenta como si estuviera estas casillas mas cerca), para no cambiar de objetivo cada turno.")]
    [SerializeField] private int constanciaMision = 2;

    [Header("Tiempos (segundos)")]
    [Tooltip("Pausa entre ticks del arbol (y duracion de la accion de reclutar), para que se vea lo que hace la IA.")]
    [SerializeField] private float pausaAccion = 0.5f;
    [Tooltip("Seguridad: si una fase pasa de estos ticks, se fuerza el cambio de fase.")]
    [SerializeField] private int maxTicksPorFase = 3000;

    private readonly PizarraIA pizarra = new PizarraIA();
    private ArbolBT arbol;
    private bool ejecucionTerminada = true;   // la IA de la unidad ha terminado de moverse (accion Cumplir la orden)

    private void Awake()
    {
        if (instancia == null) instancia = this;
        else if (instancia != this) { Destroy(gameObject); return; }

        arbol = new ArbolBT(ConstruirArbol());
    }

    private void OnDestroy()
    {
        if (instancia == this) instancia = null;
    }

    // =====================================================================
    // 1. ESTRUCTURA DEL ARBOL (igual que el dibujo v10)
    // =====================================================================

    private NodoBT ConstruirArbol()
    {
        NodoBT reclutamiento = new SecuenciaBT("Fase de reclutamiento",
            new CondicionBT("¿Estamos en la fase de reclutamiento?", () => EnFase(FaseTurno.Reclutamiento)),
            new SelectorBT("?",
                new SecuenciaBT("Reclutar una unidad",
                    new CondicionBT("¿Tengo suficientes monedas para la unidad mas barata?", TenemosMonedasParaLaMasBarata),
                    new CondicionBT("¿Hay al menos una casilla de reclutamiento libre?", HayCuartelPropioConCasillaLibre),
                    new CondicionBT("¿La unidad nueva tendria salida desde alguna casilla de reclutamiento libre?", HayCuartelConSalida),
                    new AccionBT("Elegir al azar una casilla de reclutamiento con salida", ElegirCuartelConSalida),
                    new SelectorBT("Elegir y reclutar tipo de unidad",
                        new SecuenciaBT("Baja influencia de tropas",
                            new CondicionBT("¿Mi equipo tiene baja influencia de tropas frente al enemigo?", BajaInfluenciaDeTropas),
                            new SelectorBT("?",
                                new SecuenciaBT("->",
                                    new CondicionBT("¿Tengo menos de 2 unidades tipo Protector?", () => CuantasTengoDeTipo(Unidad.TipoUnidad.Protector) < maxProtectores),
                                    new CondicionBT("¿Puedo pagar una unidad tipo Protector?", () => PuedoPagarUnidadDeTipo(Unidad.TipoUnidad.Protector)),
                                    new AccionBT("Reclutar una unidad tipo Protector", () => Reclutar(() => MasCaraDeTipo(Unidad.TipoUnidad.Protector), "baja influencia de tropas"))),
                                new SecuenciaBT("->",
                                    new CondicionBT("¿Puedo pagar una unidad tipo Alto Alcance?", () => PuedoPagarUnidadDeTipo(Unidad.TipoUnidad.AltoAlcance)),
                                    new AccionBT("Reclutar una unidad tipo Alto Alcance", () => Reclutar(() => MasCaraDeTipo(Unidad.TipoUnidad.AltoAlcance), "baja influencia de tropas (ya tiene sus protectores)"))))),
                        new SecuenciaBT("Banderas mias alcanzables por el enemigo",
                            new CondicionBT("¿Hay enemigos que pueden llegar a una bandera mia el proximo turno?", EnemigosPuedenLlegarABanderaMia),
                            new CondicionBT("¿Puedo pagar una unidad tipo Alto Alcance?", () => PuedoPagarUnidadDeTipo(Unidad.TipoUnidad.AltoAlcance)),
                            new AccionBT("Reclutar una unidad tipo Alto Alcance", () => Reclutar(() => MasCaraDeTipo(Unidad.TipoUnidad.AltoAlcance), "el enemigo puede llegar a una bandera mia"))),
                        new SecuenciaBT("Baja influencia de estructuras",
                            new CondicionBT("¿Mi equipo tiene baja influencia de estructuras frente al enemigo o la bandera central se puede capturar?",
                                () => BajaInfluenciaDeEstructuras() || CentralSePuedeCapturar()),
                            new SelectorBT("?",
                                new SecuenciaBT("->",
                                    new CondicionBT("¿Tengo menos de 2 unidades tipo Alto RM?", () => CuantasTengoDeTipo(Unidad.TipoUnidad.AltoRangoMovimiento) < maxAltoMovimiento),
                                    new CondicionBT("¿Puedo pagar una unidad tipo Alto RM?", () => PuedoPagarUnidadDeTipo(Unidad.TipoUnidad.AltoRangoMovimiento)),
                                    new AccionBT("Reclutar una unidad tipo Alto RM", () => Reclutar(() => MasCaraDeTipo(Unidad.TipoUnidad.AltoRangoMovimiento), MotivoEstructuras()))),
                                new SecuenciaBT("->",
                                    new CondicionBT("¿Puedo pagar una unidad tipo Alto Alcance?", () => PuedoPagarUnidadDeTipo(Unidad.TipoUnidad.AltoAlcance)),
                                    new AccionBT("Reclutar una unidad tipo Alto Alcance", () => Reclutar(() => MasCaraDeTipo(Unidad.TipoUnidad.AltoAlcance), MotivoEstructuras() + " (ya tiene sus Alto RM)"))))),
                        new SelectorBT("Sin necesidad concreta",
                            new SecuenciaBT("->",
                                new CondicionBT("¿Puedo pagar mas de una unidad?", PuedoPagarMasDeUnaUnidad),
                                new AccionBT("Reclutar al azar una de las unidades que puedo pagar", () => Reclutar(UnidadAlAzar, "al azar, ponderado por el precio"))),
                            new AccionBT("Reclutar la unidad mas cara que puedo pagar", () => Reclutar(UnidadMasCara, "la mas cara que puede pagar"))))),
                new AccionBT("Ir a la fase de movimiento", () => IrAFase(FaseTurno.Reclutamiento, "no puede reclutar mas"))));

        NodoBT elegirOrdenYUnidad = new SelectorBT("Elegir orden y unidad",
            new SecuenciaBT("Defender tropas",
                new CondicionBT("¿Mi equipo tiene baja influencia de tropas frente al enemigo?", BajaInfluenciaDeTropas),
                new CondicionBT("¿Hay un aliado amenazado que aun no ha tocado la campana este turno?", HayAliadoAmenazadoSinCampana),
                new CondicionBT("¿Quedan protectores libres?", QuedanProtectoresLibres),
                new AccionBT("Elegir al aliado mas amenazado y debil", ElegirAliadoEnPeligro),
                new AccionBT("Orden: tocar la campana", OrdenTocarCampana)),
            new SecuenciaBT("Estructuras",
                new CondicionBT("¿Mi equipo tiene baja influencia de estructuras frente al enemigo?", BajaInfluenciaDeEstructuras),
                new SelectorBT("?",
                    new SecuenciaBT("Defender bandera",
                        new CondicionBT("¿Hay una bandera mia amenazada que aun no tiene defensor?", HayBanderaAmenazadaSinDefensor),
                        new SelectorBT("Elegir unidad",
                            new SecuenciaBT("->",
                                new CondicionBT("¿Hay una unidad libre tipo Alto Alcance que llega a tiempo?", () => HayUnidadLibreQueLlegaABandera(soloAltoAlcance: true)),
                                new AccionBT("Elegir esa unidad", ElegirCandidataMasCercanaABandera)),
                            new SecuenciaBT("->",
                                new CondicionBT("¿Hay otra unidad libre que llega a tiempo?", () => HayUnidadLibreQueLlegaABandera(soloAltoAlcance: false)),
                                new AccionBT("Elegir la mas cercana", ElegirCandidataMasCercanaABandera))),
                        new AccionBT("Orden: defender esa bandera", OrdenDefenderBandera)),
                    new SecuenciaBT("Capturar bandera",
                        new CondicionBT("¿Hay banderas sin dueno o del enemigo que una unidad libre puede alcanzar?", HayBanderaCapturableAlcanzable),
                        new AccionBT("Elegir la unidad libre mas cercana (Dijkstra)", ElegirUnidadParaCapturar),
                        new AccionBT("Orden: capturar esa bandera", OrdenCapturarBandera)))),
            new SecuenciaBT("Atacar",
                new CondicionBT("¿Mi equipo tiene influencia combinada moderada o alta?", InfluenciaCombinadaModeradaOAlta),
                new CondicionBT("¿Hay un enemigo que una unidad libre (o un grupo de hasta 3) puede matar este turno sin morir, desde casillas seguras?", HayEnemigoQueUnaUnidadLibreGana),
                new AccionBT("Elegir esa unidad (simulando el combate)", ElegirAtacante),
                new AccionBT("Orden: atacar a ese enemigo", OrdenAtacar)),
            new SelectorBT("Avanzar",
                new SecuenciaBT("Al centro",
                    new CondicionBT("¿La bandera central no es mia y ninguna unidad va ya a por ella?", CentralPorConseguir),
                    new AccionBT("Elegir la unidad libre mas cercana a la bandera central", ElegirUnidadParaCentro),
                    new AccionBT("Orden: avanzar hacia la bandera central", OrdenAvanzar)),
                new SecuenciaBT("Al frente",
                    new AccionBT("Elegir una unidad libre y su casilla del frente mas cercana", ElegirUnidadParaFrente),
                    new AccionBT("Orden: avanzar hacia el frente", OrdenAvanzar))));

        NodoBT movimiento = new SecuenciaBT("Fase de movimiento",
            new CondicionBT("¿Estamos en la fase de movimiento?", () => EnFase(FaseTurno.Movimiento)),
            new SelectorBT("?",
                new SecuenciaBT("Mover una unidad",
                    new CondicionBT("¿Queda alguna unidad mia libre?", () => UnidadesLibres().Count > 0),
                    elegirOrdenYUnidad,
                    new AccionBT("Cumplir la orden (Utility AI + A*)", CumplirOrden),
                    new AccionBT("Guardar el informe de la mision en la pizarra", GuardarInforme)),
                new AccionBT("Ir a la fase de ataque", () => IrAFase(FaseTurno.Movimiento, $"todas las unidades tienen orden ({ResumenOrdenes()})"))));

        return new SelectorBT("Turno de la IA", reclutamiento, movimiento);
    }

    // =====================================================================
    // 2. EL TICK: TurnManager llama a estas corrutinas cuando es el turno de la IA
    // =====================================================================

    public IEnumerator TurnoReclutamiento(int jugador)
    {
        yield return EjecutarArbol(jugador, FaseTurno.Reclutamiento);
    }

    public IEnumerator TurnoMovimiento(int jugador)
    {
        // Ninguna unidad se queda con la orden del turno anterior
        EmpezarFase(jugador);
        foreach (Unidad u in MisUnidades()) IAUnidad(u).AsignarOrden(Orden.Ninguna, null);

        yield return EjecutarArbol(jugador, FaseTurno.Movimiento);
    }

    /// <summary>
    /// Llama a arbol.Tick() mientras siga siendo esta fase y el turno de la IA. El propio arbol
    /// pide el cambio de fase cuando ya no le queda nada que hacer.
    /// </summary>
    private IEnumerator EjecutarArbol(int jugador, FaseTurno fase)
    {
        EmpezarFase(jugador);
        arbol.Reiniciar();
        yield return new WaitForSeconds(pausaAccion);

        // Primero terminan los Protectores que ya estuvieran corriendo
        while (Unidad.HayAlguienMoviendose()) yield return null;

        int ticks = 0;
        while (SigueLaFase(fase))
        {
            // Si el tick anterior termino, este empieza de cero: lo elegido antes ya no vale
            if (arbol.UltimoEstado != EstadoBT.EnCurso) pizarra.LimpiarSeleccion();

            EstadoBT estado = arbol.Tick();
            ticks++;

            if (!SigueLaFase(fase)) yield break;   // el arbol ha pedido el cambio de fase

            if (ticks > maxTicksPorFase)
            {
                Debug.LogWarning($"[BTAIGlobal] La fase {fase} pasa de {maxTicksPorFase} ticks: se fuerza el cambio de fase.");
                arbol.Reiniciar();
                TurnManager.Instancia.AvanzarFase();
                yield break;
            }

            if (estado == EstadoBT.EnCurso) yield return null;                       // la accion sigue: siguiente frame
            else
            {
                if (estado == EstadoBT.Fallo) Debug.LogWarning("[BTAIGlobal] El arbol ha fallado (no deberia: cada fase termina con 'Ir a la fase de ...').");
                yield return new WaitForSeconds(pausaAccion);                       // pausa para que se vea
            }
        }
    }

    private bool SigueLaFase(FaseTurno fase)
    {
        TurnManager tm = TurnManager.Instancia;
        return tm != null && tm.TurnoDeIA && tm.FaseActual == fase;
    }

    /// <summary>
    /// Fase de Ataque: NO es parte del arbol global. Cada unidad decide por si misma a quien atacar
    /// (IA por unidad, Utility AI) y la fase pasa sola a la resolucion.
    /// </summary>
    public IEnumerator TurnoAtaque(int jugador)
    {
        EmpezarFase(jugador);
        yield return new WaitForSeconds(pausaAccion);

        // Cada unidad elige a quien atacar segun su orden (los ataques ya declarados cuentan para las siguientes)
        foreach (Unidad u in MisUnidades())
        {
            IAUnidad(u).EjecutarTurnoAtaque();
            if (TurnManager.Instancia != null && TurnManager.Instancia.TieneAtaqueDeclarado(u))
            {
                yield return new WaitForSeconds(0.6f);
            }
        }

        // Informe final de las misiones de este turno: el arbol lo lee en el turno siguiente
        RecogerInformes();
        Log($"estado de las misiones: {ResumenInformes()}.");

        yield return new WaitForSeconds(pausaAccion);
        TurnManager.Instancia.AvanzarFase();
    }

    private void EmpezarFase(int jugador)
    {
        HexGridGenerator tablero = FindFirstObjectByType<HexGridGenerator>();
        pizarra.EmpezarFase(jugador, tablero != null ? tablero.ObtenerMapaCeldas() : new Dictionary<Vector2Int, HexCelda>());
        ActualizarInfluencia();
    }

    /// <summary>Decidir siempre con los mapas de influencia al dia.</summary>
    private void ActualizarInfluencia()
    {
        if (InfluenceMapManager.Instancia != null) InfluenceMapManager.Instancia.ActualizarTodosLosMapas();
    }

    // =====================================================================
    // 3. ACCIONES COMUNES
    // =====================================================================

    private bool EnFase(FaseTurno fase) => TurnManager.Instancia != null && TurnManager.Instancia.FaseActual == fase;

    /// <summary>
    /// "Ir a la fase de ...": solo PIDE el cambio a TurnManager. Si alguna unidad aun se esta moviendo,
    /// espera (EnCurso), porque TurnManager no deja cambiar de fase con unidades en movimiento.
    /// Solo pide el cambio si seguimos en la fase que hay que dejar (nunca se salta dos fases).
    /// </summary>
    private EstadoBT IrAFase(FaseTurno faseQueSeDeja, string motivo)
    {
        if (!EnFase(faseQueSeDeja)) return EstadoBT.Fallo;
        if (Unidad.HayAlguienMoviendose()) return EstadoBT.EnCurso;
        Log($"{motivo}: pide pasar de fase.");
        if (MenuSpawn.Instancia != null) MenuSpawn.Instancia.Cerrar();
        TurnManager.Instancia.AvanzarFase();
        return EstadoBT.Exito;
    }

    // =====================================================================
    // 4. RAMA RECLUTAMIENTO
    // =====================================================================

    private bool TenemosMonedasParaLaMasBarata()
    {
        int masBarata = int.MaxValue;
        foreach (Unidad u in UnidadesReclutables()) if (u != null) masBarata = Mathf.Min(masBarata, u.Coste);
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

    /// <summary>
    /// ¿Una unidad que aparece en esta casilla podria salir de la zona del cuartel?
    /// Busca (en anchura) un camino por casillas transitables (sin agua, sin cuartel y sin ninguna unidad)
    /// hasta una casilla que ya no esta pegada al cuartel. Si todas las salidas estan tapadas (por enemigos,
    /// aliados o el borde del mapa), reclutar ahi seria malgastar monedas: la unidad no podria moverse.
    /// </summary>
    private bool TieneSalida(HexCelda inicio, HexCelda cuartel)
    {
        HashSet<HexCelda> zona = new HashSet<HexCelda>(HexGridUtils.ObtenerVecinos(new Vector2Int(cuartel.q, cuartel.r), pizarra.mapa));
        HashSet<HexCelda> visitadas = new HashSet<HexCelda> { inicio };
        Queue<HexCelda> frontera = new Queue<HexCelda>();
        frontera.Enqueue(inicio);
        while (frontera.Count > 0)
        {
            HexCelda actual = frontera.Dequeue();
            foreach (HexCelda v in HexGridUtils.ObtenerVecinos(new Vector2Int(actual.q, actual.r), pizarra.mapa))
            {
                if (v == null || visitadas.Contains(v) || !AEstrella.EsTransitable(v)) continue;
                if (!zona.Contains(v)) return true;   // ya ha salido de la zona del cuartel
                visitadas.Add(v);
                frontera.Enqueue(v);
            }
        }
        return false;
    }

    /// <summary>Casillas de reclutamiento (las libres junto al cuartel) desde las que una unidad nueva podria salir.</summary>
    private List<HexCelda> CasillasConSalida(HexCelda cuartel)
    {
        List<HexCelda> lista = new List<HexCelda>();
        foreach (HexCelda c in CasillasLibresJunto(cuartel)) if (TieneSalida(c, cuartel)) lista.Add(c);
        return lista;
    }

    /// <summary>Cuarteles mios con al menos una casilla libre con salida.</summary>
    private List<HexCelda> CuartelesConSalida()
    {
        List<HexCelda> lista = new List<HexCelda>();
        foreach (HexCelda cuartel in MisCuarteles())
        {
            if (CasillasConSalida(cuartel).Count > 0) lista.Add(cuartel);
        }
        return lista;
    }

    private bool HayCuartelConSalida() => CuartelesConSalida().Count > 0;

    /// <summary>
    /// Uno de esos cuarteles al azar (en este mapa cada bando tiene uno). No se mira cual es mas seguro:
    /// la unidad nueva se mueve en la fase de movimiento de este mismo turno, y su Utility AI nunca
    /// elige una casilla donde moriria si tiene otra segura.
    /// </summary>
    private bool ElegirCuartelConSalida()
    {
        List<HexCelda> cuarteles = CuartelesConSalida();
        if (cuarteles.Count == 0) return false;
        return ElegirCuartel(cuarteles[UnityEngine.Random.Range(0, cuarteles.Count)]);
    }

    /// <summary>"Pulsar" un cuartel: se guardan sus casillas de reclutamiento CON SALIDA y se elige una al azar.</summary>
    private bool ElegirCuartel(HexCelda cuartel)
    {
        if (cuartel == null) return false;

        List<HexCelda> libres = CasillasConSalida(cuartel);
        if (libres.Count == 0) return false;

        pizarra.cuartelElegido = cuartel;
        pizarra.casillasLibresCuartel = libres;
        pizarra.celdaSpawn = libres[UnityEngine.Random.Range(0, libres.Count)];
        return true;
    }

    /// <summary>Cuantas unidades vivas de ese tipo tiene mi equipo.</summary>
    private int CuantasTengoDeTipo(Unidad.TipoUnidad tipo)
    {
        int n = 0;
        foreach (Unidad u in MisUnidades()) if (u.Tipo == tipo) n++;
        return n;
    }

    /// <summary>¿Algun enemigo puede llegar a una de mis banderas en su proximo turno? (Dijkstra)</summary>
    private bool EnemigosPuedenLlegarABanderaMia()
    {
        Dictionary<HexCelda, int> peligro = MapaPeligro();
        foreach (HexCelda c in pizarra.mapa.Values)
        {
            if (c != null && EsBandera(c) && c.propietario == MiPropietario()
                && peligro.TryGetValue(c, out int n) && n > 0) return true;
        }
        return false;
    }

    private bool PuedoPagarUnidadDeTipo(Unidad.TipoUnidad tipo) => MasCaraDeTipo(tipo) != null;

    private bool PuedoPagarMasDeUnaUnidad() => UnidadesQuePuedoPagar().Count > 1;

    private List<Unidad> UnidadesQuePuedoPagar()
    {
        List<Unidad> lista = new List<Unidad>();
        foreach (Unidad u in UnidadesReclutables())
        {
            if (u != null && u.Coste <= Monedas() && !lista.Contains(u)) lista.Add(u);
        }
        return lista;
    }

    /// <summary>La mas cara (la mas fuerte) de ese tipo que se puede pagar; null si ninguna.</summary>
    private Unidad MasCaraDeTipo(Unidad.TipoUnidad tipo) => MasCara(u => u.Tipo == tipo);

    private Unidad UnidadMasCara() => MasCara(u => true);

    /// <summary>
    /// La mas cara de las que cumplen el filtro y se pueden pagar. Si varias cuestan lo mismo,
    /// una AL AZAR entre ellas (si no, siempre saldria la primera de la lista).
    /// </summary>
    private Unidad MasCara(Predicate<Unidad> filtro)
    {
        List<Unidad> empatadas = new List<Unidad>();
        int maxCoste = int.MinValue;
        foreach (Unidad u in UnidadesQuePuedoPagar())
        {
            if (!filtro(u)) continue;
            if (u.Coste > maxCoste) { maxCoste = u.Coste; empatadas.Clear(); }
            if (u.Coste == maxCoste) empatadas.Add(u);
        }
        return empatadas.Count > 0 ? empatadas[UnityEngine.Random.Range(0, empatadas.Count)] : null;
    }

    /// <summary>
    /// Al azar PONDERADO por el precio: las unidades mas caras (mas fuertes) salen mas a menudo,
    /// pero cualquiera puede salir: la IA no es predecible y aun asi tiende a comprar lo mejor.
    /// </summary>
    private Unidad UnidadAlAzar()
    {
        List<Unidad> opciones = UnidadesQuePuedoPagar();
        if (opciones.Count == 0) return null;

        float total = 0f;
        foreach (Unidad u in opciones) total += Mathf.Max(1, u.Coste);

        float tirada = UnityEngine.Random.Range(0f, total);
        foreach (Unidad u in opciones)
        {
            tirada -= Mathf.Max(1, u.Coste);
            if (tirada < 0f) return u;
        }
        return opciones[opciones.Count - 1];
    }

    /// <summary>
    /// Accion "Reclutar una unidad tipo X" (tarda dos ticks, como el jugador):
    ///   1er tick: se "pulsa" el cuartel (se iluminan sus casillas) y se elige la unidad -> EnCurso
    ///   tras pausaAccion: se crea la unidad -> Exito (o Fallo si no se ha podido)
    /// </summary>
    private EstadoBT Reclutar(Func<Unidad> elegir, string motivo)
    {
        if (!pizarra.accionEmpezada)
        {
            Unidad elegida = elegir();
            if (elegida == null || pizarra.celdaSpawn == null) return EstadoBT.Fallo;

            pizarra.unidadAReclutar = elegida;
            pizarra.accionEmpezada = true;
            pizarra.inicioAccion = Time.time;
            Log($"elige {elegida.name} ({motivo}).");

            if (MenuSpawn.Instancia != null) MenuSpawn.Instancia.AbrirParaIA(pizarra.casillasLibresCuartel, pizarra.celdaSpawn);
            if (CamaraControl.Instancia != null) CamaraControl.Instancia.EnfocarAccionIA(pizarra.celdaSpawn.transform.position);
            return EstadoBT.EnCurso;
        }

        if (Time.time - pizarra.inicioAccion < pausaAccion) return EstadoBT.EnCurso;
        pizarra.accionEmpezada = false;

        Unidad unidad = pizarra.unidadAReclutar;
        int monedasAntes = Monedas();
        bool creada = SpawnManager.Instancia != null &&
                      SpawnManager.Instancia.SpawnearUnidad(unidad, pizarra.celdaSpawn, pizarra.jugadorId);
        if (MenuSpawn.Instancia != null) MenuSpawn.Instancia.Cerrar();

        if (!creada)
        {
            Log($"no ha podido reclutar {unidad.name}.");
            return EstadoBT.Fallo;
        }
        Log($"recluta {unidad.name} en ({pizarra.celdaSpawn.q},{pizarra.celdaSpawn.r}). Le quedan {Monedas()} monedas.");

        pizarra.TableroCambiado();
        ActualizarInfluencia();

        // Seguridad: si no se esta cobrando, no seguir reclutando gratis
        if (unidad.Coste > 0 && Monedas() >= monedasAntes)
        {
            Debug.LogWarning("[BTAIGlobal] No se han descontado monedas: revisa 'Sistema Monedas' en el SpawnManager.");
            return EstadoBT.Fallo;
        }
        return EstadoBT.Exito;
    }

    // =====================================================================
    // 5. CONDICIONES DE INFLUENCIA (compartidas)
    // =====================================================================

    private bool BajaInfluenciaDeTropas() => FuerzaTropasPropia() < umbralInfluenciaBaja * FuerzaTropasEnemiga();

    private bool BajaInfluenciaDeEstructuras() => FuerzaEstructuras(MiPropietario()) < umbralInfluenciaBaja * FuerzaEstructuras(PropietarioEnemigo());

    /// <summary>Influencia combinada (tropas + estructuras) moderada o alta = NO es baja frente a la del enemigo.</summary>
    private bool InfluenciaCombinadaModeradaOAlta()
    {
        float mia = FuerzaTropasPropia() + FuerzaEstructuras(MiPropietario());
        float enemiga = FuerzaTropasEnemiga() + FuerzaEstructuras(PropietarioEnemigo());
        return mia >= umbralInfluenciaBaja * enemiga;
    }

    // =====================================================================
    // 6. RAMA MOVIMIENTO: primero la orden, despues la unidad adecuada
    // =====================================================================

    // ---------------- Defender tropas (campana) ----------------

    /// <summary>
    /// El aliado MAS AMENAZADO Y MAS DEBIL que aun no ha tocado la campana este turno:
    ///   peligro = dano que los enemigos pueden hacerle en su proximo turno / su resistencia (Dijkstra).
    /// </summary>
    private bool HayAliadoAmenazadoSinCampana()
    {
        Dictionary<HexCelda, int> danio = MapaDanioEnemigo();
        Unidad peor = null;
        float mayorPeligro = 0f;
        foreach (Unidad u in MisUnidades())
        {
            if (pizarra.yaTocaronCampana.Contains(u)) continue;
            danio.TryGetValue(u.CeldaActual, out int danioPosible);
            if (danioPosible <= 0) continue;

            float peligro = (float)danioPosible / Mathf.Max(1, CombateManager.CalcularResistencia(u));
            if (peligro > mayorPeligro) { mayorPeligro = peligro; peor = u; }
        }
        pizarra.aliadoEnPeligro = peor;
        return peor != null;
    }

    /// <summary>Protectores libres que pueden ponerse junto al aliado este turno (Dijkstra).</summary>
    private bool QuedanProtectoresLibres()
    {
        pizarra.candidatas = new List<Unidad>();
        foreach (Unidad p in DijkstraHex.ObtenerAliadosQueLleganAAyudar(pizarra.aliadoEnPeligro, pizarra.mapa, soloProtectores: true))
        {
            if (p != pizarra.aliadoEnPeligro && EstaLibre(p)) pizarra.candidatas.Add(p);
        }
        return pizarra.candidatas.Count > 0;
    }

    /// <summary>El aliado en peligro recibe la orden (si aun no tenia una): se queda a salvo mientras llegan los protectores.</summary>
    private bool ElegirAliadoEnPeligro()
    {
        Unidad aliado = pizarra.aliadoEnPeligro;
        if (aliado == null) return false;
        if (EstaLibre(aliado))
        {
            pizarra.unidadElegida = aliado;
            pizarra.ordenElegida = Orden.DefenderTropas;
            pizarra.destinoElegido = aliado.CeldaActual;
        }
        Log($"{aliado.name} es el aliado mas amenazado y debil: toca la campana.");
        return true;
    }

    /// <summary>
    /// Campana: los Protectores libres que la oyen y llegan corren solos junto al aliado (UnidadSecundaria).
    /// Los que acuden quedan ocupados con la orden "defender tropas".
    /// </summary>
    private bool OrdenTocarCampana()
    {
        Unidad aliado = pizarra.aliadoEnPeligro;
        pizarra.yaTocaronCampana.Add(aliado);
        if (pizarra.unidadElegida != null) pizarra.Asignar(aliado, Orden.DefenderTropas, aliado.CeldaActual);

        List<Unidad> llamados = pizarra.candidatas;
        UnidadSecundaria.ActivarCampanaPeligro(aliado, llamados.Contains);

        // Solo acude un Protector por unidad (el mas cercano que llega); el resto sigue libre para otras ordenes
        UnidadSecundaria protector = UnidadSecundaria.ProtectorDe(aliado);
        if (protector != null && llamados.Contains(protector))
        {
            pizarra.Asignar(protector, Orden.DefenderTropas, aliado.CeldaActual);
            IAUnidad(protector).AsignarOrden(Orden.DefenderTropas, aliado.CeldaActual);
        }
        Log(protector != null ? $"acude {protector.name} a la campana de {aliado.name}." : $"ningun protector acude a la campana de {aliado.name}.");
        return true;
    }

    // ---------------- Estructuras: defender o capturar banderas ----------------

    /// <summary>Bandera mia con mas riesgo (mapa de influencia de tropas) que aun no tiene defensor este turno.</summary>
    private bool HayBanderaAmenazadaSinDefensor()
    {
        pizarra.banderaObjetivo = BanderaMasAmenazada(pizarra.banderasConDefensor);
        return pizarra.banderaObjetivo != null;
    }

    /// <summary>Unidades libres que ya estan en la zona de la bandera o pueden ponerse a su lado este turno (Dijkstra).</summary>
    private bool HayUnidadLibreQueLlegaABandera(bool soloAltoAlcance)
    {
        HexCelda bandera = pizarra.banderaObjetivo;
        pizarra.candidatas = new List<Unidad>();
        foreach (Unidad u in UnidadesLibres())
        {
            if (soloAltoAlcance && u.Tipo != Unidad.TipoUnidad.AltoAlcance) continue;
            bool yaEnLaZona = Distancia(u.CeldaActual, bandera) <= radioZonaBanderas;
            if (yaEnLaZona || PuedeLlegarEsteTurno(u, bandera, 1)) pizarra.candidatas.Add(u);
        }
        return pizarra.candidatas.Count > 0;
    }

    private bool ElegirCandidataMasCercanaABandera()
    {
        Unidad mejor = null;
        int menosPuntos = int.MaxValue;
        foreach (Unidad u in pizarra.candidatas)
        {
            int puntos = Distancia(u.CeldaActual, pizarra.banderaObjetivo) <= radioZonaBanderas ? 0 : PuntosHasta(u, pizarra.banderaObjetivo);
            if (mejor == null || puntos < menosPuntos) { menosPuntos = puntos; mejor = u; }
        }
        pizarra.unidadElegida = mejor;
        return mejor != null;
    }

    /// <summary>Ir a por el enemigo que ya esta en la zona; si aun no ha entrado nadie, proteger la propia bandera.</summary>
    private bool OrdenDefenderBandera()
    {
        Unidad u = pizarra.unidadElegida;
        HexCelda bandera = pizarra.banderaObjetivo;
        List<Unidad> invasores = EnemigosCerca(bandera, radioZonaBanderas);
        Unidad invasor = invasores.Count > 0 ? EnemigoMasCercano(u, invasores) : null;

        DarOrden(u, Orden.DefenderEstructuras, invasor != null ? invasor.CeldaActual : bandera);
        pizarra.banderasConDefensor.Add(bandera);
        return true;
    }

    private bool HayBanderaCapturableAlcanzable()
    {
        List<HexCelda> banderas = BanderasCapturables();
        foreach (Unidad u in UnidadesLibres())
        {
            if (MejorBanderaPara(u, banderas, out _) != null) return true;
        }
        return false;
    }

    /// <summary>
    /// PRIMERO la bandera central (vale el doble): si no es mia, nadie mio esta encima ni va a por ella y una
    /// unidad libre puede llegar, va la unidad libre mas cercana a ella (Dijkstra).
    /// Si no, la pareja (unidad libre, bandera) que menos puntos de movimiento cuesta.
    /// </summary>
    private bool ElegirUnidadParaCapturar()
    {
        List<HexCelda> banderas = BanderasCapturables();
        HexCelda central = BanderaCentral();
        if (central != null && banderas.Contains(central) && CentralPorConseguir())
        {
            int menosPuntos = int.MaxValue;
            foreach (Unidad u in UnidadesLibres())
            {
                int puntos = PuntosHasta(u, central);
                if (puntos < menosPuntos && PuedeAcercarseSeguro(u, central)) { menosPuntos = puntos; pizarra.unidadElegida = u; pizarra.banderaObjetivo = central; }
            }
            if (pizarra.unidadElegida != null)
            {
                Log($"prioridad: la bandera central ({central.q},{central.r}) no es mia, va {pizarra.unidadElegida.name}.");
                return true;
            }
        }

        int mejorPuntuacion = int.MaxValue;
        foreach (Unidad u in UnidadesLibres())
        {
            HexCelda b = MejorBanderaPara(u, banderas, out int puntuacion);
            if (b != null && puntuacion < mejorPuntuacion)
            {
                mejorPuntuacion = puntuacion;
                pizarra.unidadElegida = u;
                pizarra.banderaObjetivo = b;
            }
        }
        return pizarra.unidadElegida != null;
    }

    private bool OrdenCapturarBandera()
    {
        DarOrden(pizarra.unidadElegida, Orden.CapturarBanderas, pizarra.banderaObjetivo);
        pizarra.banderasEnCaptura.Add(pizarra.banderaObjetivo);
        return true;
    }

    // ---------------- Atacar ----------------

    /// <summary>
    /// Ataque en grupo ("fuego concentrado"). El dano se borra al final del turno, asi que un ataque solo sirve si mata,
    /// y casi ningun enemigo muere con un solo golpe (ataque 1-3 contra resistencia 3-4). Por eso se buscan GRUPOS:
    /// 1. Atacantes posibles de cada enemigo: unidades libres que llegan a atacarle este turno (Dijkstra) desde una
    ///    casilla SEGURA en la que SOBREVIVEN a su contraataque (ver MejorAtaqueDesdeCasillaSegura). La fuerza, la vida
    ///    y el contraataque se calculan EN esa casilla, no en la que esta ahora la unidad.
    /// 2. Con los mas fuertes primero, se suman ataques hasta cubrir la vida que le queda (resistencia - dano marcado
    ///    - dano que mis unidades ya planean hacerle). El grupo es el menor numero de unidades que lo mata (como mucho
    ///    maxAtacantesGrupo); si no llega, ese enemigo no se ataca.
    /// 3. Se elige el enemigo que necesita menos atacantes; a igualdad, el que mas vale (ataque + resistencia).
    /// El grupo se guarda en la pizarra y en cada tick recibe la orden el siguiente; antes se comprueba que el plan
    /// sigue saliendo con el dano ya planeado. Ningun atacante muere: solo entran los que sobreviven al contraataque.
    /// </summary>
    private bool HayEnemigoQueUnaUnidadLibreGana()
    {
        pizarra.unidadElegida = null;
        pizarra.enemigoObjetivo = null;

        // Ya hay un ataque en grupo en marcha: le toca al siguiente
        if (SiguienteDelGrupo()) return true;

        // Atacantes posibles de cada enemigo, con la fuerza que tendrian desde su mejor casilla de ataque
        Dictionary<Unidad, Dictionary<Unidad, int>> atacantes = new Dictionary<Unidad, Dictionary<Unidad, int>>();
        foreach (Unidad u in UnidadesLibres())
        {
            foreach (Unidad e in DijkstraHex.ObtenerEnemigosAtacablesEsteTurno(u, pizarra.mapa))
            {
                int ataque = MejorAtaqueDesdeCasillaSegura(u, e);
                if (ataque <= 0) continue;   // ninguna casilla segura desde la que sobreviva al contraataque
                if (!atacantes.TryGetValue(e, out Dictionary<Unidad, int> lista)) atacantes[e] = lista = new Dictionary<Unidad, int>();
                lista[u] = ataque;
            }
        }

        // El enemigo que mata el grupo mas pequeno (a igualdad, el que mas vale)
        Unidad mejorEnemigo = null;
        List<Unidad> mejorGrupo = null;
        Dictionary<Unidad, int> mejorAtaques = null;
        float mejorValor = float.MinValue;
        foreach (KeyValuePair<Unidad, Dictionary<Unidad, int>> par in atacantes)
        {
            Unidad e = par.Key;
            int falta = VidaQueLeQueda(e);
            if (falta <= 0) continue;   // ya va a morir con lo planeado

            Dictionary<Unidad, int> ataques = par.Value;
            List<Unidad> candidatos = new List<Unidad>(ataques.Keys);
            candidatos.Sort((a, b) => ataques[b].CompareTo(ataques[a]));
            List<Unidad> grupo = new List<Unidad>();
            int suma = 0;
            foreach (Unidad u in candidatos)
            {
                if (suma >= falta || grupo.Count >= maxAtacantesGrupo) break;
                grupo.Add(u);
                suma += ataques[u];
            }
            if (suma < falta) continue;

            float valor = CombateManager.CalcularAtaque(e) + CombateManager.CalcularResistencia(e);
            if (mejorGrupo == null || grupo.Count < mejorGrupo.Count || (grupo.Count == mejorGrupo.Count && valor > mejorValor))
            {
                mejorEnemigo = e;
                mejorGrupo = grupo;
                mejorAtaques = ataques;
                mejorValor = valor;
            }
        }
        if (mejorEnemigo == null) return false;

        pizarra.objetivoGrupo = mejorEnemigo;
        pizarra.grupoAtaque.AddRange(mejorGrupo);
        foreach (Unidad u in mejorGrupo) pizarra.ataqueGrupo[u] = mejorAtaques[u];
        if (mejorGrupo.Count > 1)
        {
            List<string> nombres = new List<string>();
            foreach (Unidad u in mejorGrupo) nombres.Add(u.name);
            Log($"ataque en grupo contra {mejorEnemigo.name} (le quedan {VidaQueLeQueda(mejorEnemigo)} de vida): {string.Join(", ", nombres)}.");
        }
        return SiguienteDelGrupo();
    }

    /// <summary>Vida que le queda a un enemigo contando el dano que mis unidades ya planean hacerle este turno.</summary>
    private int VidaQueLeQueda(Unidad e)
    {
        pizarra.danioPlaneado.TryGetValue(e, out int planeado);
        return CombateManager.CalcularResistencia(e) - e.DanioMarcado - planeado;
    }

    /// <summary>
    /// Elige al siguiente atacante del grupo guardado, si el plan sigue saliendo: el enemigo vive, aun le falta vida
    /// por quitar y los que quedan por mover la cubren. Si no, borra el grupo.
    /// </summary>
    private bool SiguienteDelGrupo()
    {
        Unidad e = pizarra.objetivoGrupo;
        if (e != null && !e.EstaMuerta)
        {
            pizarra.grupoAtaque.RemoveAll(u => !EstaLibre(u));
            int falta = VidaQueLeQueda(e);
            int suma = 0;
            foreach (Unidad u in pizarra.grupoAtaque)
                suma += pizarra.ataqueGrupo.TryGetValue(u, out int ataque) ? ataque : CombateManager.CalcularAtaque(u);
            if (falta > 0 && pizarra.grupoAtaque.Count > 0 && suma >= falta)
            {
                pizarra.unidadElegida = pizarra.grupoAtaque[0];
                pizarra.enemigoObjetivo = e;
                return true;
            }
        }
        pizarra.objetivoGrupo = null;
        pizarra.grupoAtaque.Clear();
        pizarra.ataqueGrupo.Clear();
        return false;
    }

    /// <summary>
    /// Fuerza con la que 'u' atacaria a 'e' desde su mejor casilla de ataque de este turno (o la actual); 0 si no hay ninguna valida.
    /// Una casilla vale si desde ella alcanza a 'e', NO muere alli en el turno del enemigo (misma regla que el veto
    /// de la Utility AI: dano enemigo en la casilla, MapaDanioEnemigo, menor que la vida) y sobrevive al contraataque.
    /// Todo se calcula EN esa casilla (terreno favorito, bono de defensa y si el enemigo le alcanza desde alli),
    /// asi el arbol no da ordenes de ataque que la unidad no puede cumplir.
    /// </summary>
    private int MejorAtaqueDesdeCasillaSegura(Unidad u, Unidad e)
    {
        Dictionary<HexCelda, int> danio = MapaDanioEnemigo();

        List<HexCelda> posiciones = DijkstraHex.ObtenerCasillasAlcanzablesTurno(u, pizarra.mapa);
        posiciones.Add(u.CeldaActual);
        int mejor = 0;
        foreach (HexCelda c in posiciones)
        {
            if (!DijkstraHex.AlcanzaDesde(u, c, e.CeldaActual, pizarra.mapa)) continue;
            int vida = Mathf.Max(1, CombateManager.CalcularResistenciaEn(u, c) - u.DanioMarcado);
            danio.TryGetValue(c, out int d);
            if (d >= vida) continue;                                                // moriria alli en el turno del enemigo
            ResultadoCombate sim = CombateManager.SimularDesde(u, c, e);
            if (sim.atacanteMuere) continue;                                         // moriria en el contraataque
            mejor = Mathf.Max(mejor, sim.ataqueAtacante);
        }
        return mejor;
    }

    private bool ElegirAtacante()
    {
        if (pizarra.unidadElegida == null || pizarra.enemigoObjetivo == null) return false;
        Log($"{pizarra.unidadElegida.name} va a atacar a {pizarra.enemigoObjetivo.name}" +
            (pizarra.grupoAtaque.Count > 1 ? $" (en grupo, quedan {pizarra.grupoAtaque.Count - 1} por mover)." : "."));
        return true;
    }

    /// <summary>Como todas las ordenes, solo se escribe en la pizarra: la Utility AI acerca la unidad y el ataque se hace en la fase de ataque.</summary>
    private bool OrdenAtacar()
    {
        DarOrden(pizarra.unidadElegida, Orden.Atacar, pizarra.enemigoObjetivo.CeldaActual);
        return true;
    }

    // ---------------- Avanzar ----------------

    /// <summary>Reclutamiento: la bandera central no es mia y no hay nadie encima (libre, o del enemigo sin unidad encima).</summary>
    private bool CentralSePuedeCapturar()
    {
        HexCelda central = BanderaCentral();
        return central != null && central.propietario != MiPropietario() && Unidad.EnCelda(central) == null;
    }

    private string MotivoEstructuras() =>
        BajaInfluenciaDeEstructuras() ? "baja influencia de estructuras" : "la bandera central se puede capturar";

    /// <summary>La bandera central no es mia, nadie mio esta encima y ninguna unidad va ya a por ella este turno.</summary>
    private bool CentralPorConseguir()
    {
        HexCelda central = BanderaCentral();
        if (central == null || central.propietario == MiPropietario()) return false;
        Unidad encima = Unidad.EnCelda(central);
        if (encima != null && encima.jugadorId == pizarra.jugadorId) return false;
        return !pizarra.destinos.ContainsValue(central) && !pizarra.banderasEnCaptura.Contains(central);
    }

    /// <summary>La unidad libre que menos puntos gasta hasta la bandera central (Dijkstra).</summary>
    private bool ElegirUnidadParaCentro()
    {
        pizarra.unidadElegida = null;
        pizarra.destinoElegido = null;
        HexCelda central = BanderaCentral();
        int menosPuntos = int.MaxValue;
        foreach (Unidad u in UnidadesLibres())
        {
            int puntos = PuntosHasta(u, central);
            if (puntos < menosPuntos && PuedeAcercarseSeguro(u, central)) { menosPuntos = puntos; pizarra.unidadElegida = u; pizarra.destinoElegido = central; }
        }
        return pizarra.unidadElegida != null;
    }

    /// <summary>
    /// FRENTE (mapa de influencia de tropas): casillas libres de mi lado (riesgo &lt; umbralFrente) que tienen
    /// al lado una casilla donde domina el enemigo (riesgo &gt; umbralFrente), y a las que no va ya otra unidad.
    /// </summary>
    private List<HexCelda> CasillasDelFrente()
    {
        List<HexCelda> frente = new List<HexCelda>();
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        if (influencia == null) return frente;

        foreach (HexCelda c in pizarra.mapa.Values)
        {
            if (c == null || c.terreno == TipoTerreno.Cuartel || !AEstrella.EsTransitable(c)) continue;
            if (pizarra.destinos.ContainsValue(c)) continue;
            if (influencia.RiesgoPara(pizarra.jugadorId, TipoMapaInfluencia.TropasFusionado, c) >= umbralFrente) continue;

            foreach (HexCelda v in HexGridUtils.ObtenerVecinos(new Vector2Int(c.q, c.r), pizarra.mapa))
            {
                if (v != null && influencia.RiesgoPara(pizarra.jugadorId, TipoMapaInfluencia.TropasFusionado, v) > umbralFrente)
                {
                    frente.Add(c);
                    break;
                }
            }
        }
        return frente;
    }

    /// <summary>
    /// La pareja (unidad libre, casilla del frente) que menos puntos cuesta (Dijkstra).
    /// Sin frente (el enemigo no tiene tropas): hacia el enemigo mas cercano; si tampoco hay, se queda en su sitio.
    /// </summary>
    private bool ElegirUnidadParaFrente()
    {
        pizarra.unidadElegida = null;
        pizarra.destinoElegido = null;
        List<HexCelda> frente = CasillasDelFrente();
        List<Unidad> enemigos = UnidadesEnemigas();
        int menosPuntos = int.MaxValue;

        foreach (Unidad u in UnidadesLibres())
        {
            if (frente.Count > 0)
            {
                foreach (HexCelda c in frente)
                {
                    int puntos = PuntosHasta(u, c);
                    if (puntos < menosPuntos) { menosPuntos = puntos; pizarra.unidadElegida = u; pizarra.destinoElegido = c; }
                }
            }
            else
            {
                Unidad e = enemigos.Count > 0 ? EnemigoMasCercano(u, enemigos) : null;
                HexCelda destino = e != null ? e.CeldaActual : u.CeldaActual;
                int puntos = e != null ? PuntosHasta(u, destino) : int.MaxValue - 1;
                if (pizarra.unidadElegida == null || puntos < menosPuntos) { menosPuntos = puntos; pizarra.unidadElegida = u; pizarra.destinoElegido = destino; }
            }
        }

        // Si ninguna llega a ninguna casilla del frente, la primera libre se queda donde esta
        if (pizarra.unidadElegida == null)
        {
            List<Unidad> libres = UnidadesLibres();
            if (libres.Count > 0) { pizarra.unidadElegida = libres[0]; pizarra.destinoElegido = libres[0].CeldaActual; }
        }
        return pizarra.unidadElegida != null;
    }

    private bool OrdenAvanzar()
    {
        DarOrden(pizarra.unidadElegida, Orden.Avanzar, pizarra.destinoElegido);
        return true;
    }

    // ---------------- Cumplir la orden y guardar el informe ----------------

    /// <summary>Escribe la orden en la pizarra: a partir de ahora la unidad ya no esta libre.</summary>
    private void DarOrden(Unidad u, Orden orden, HexCelda destino)
    {
        pizarra.unidadElegida = u;
        pizarra.ordenElegida = orden;
        pizarra.destinoElegido = destino;
        pizarra.Asignar(u, orden, destino);
        Log($"orden {orden} para {u.name}" + (destino != null ? $" (destino {destino.q},{destino.r})." : "."));
    }

    /// <summary>
    /// Accion con estado EN CURSO: la IA de la unidad (Utility AI) elige casilla y se mueve con A*.
    /// Devuelve EnCurso mientras se mueve (o mientras corren los protectores de la campana) y Exito al terminar.
    /// </summary>
    private EstadoBT CumplirOrden()
    {
        if (!pizarra.accionEmpezada)
        {
            pizarra.accionEmpezada = true;
            Unidad u = pizarra.unidadElegida;
            if (u != null && !u.EstaMuerta)
            {
                UtilityAIUnidad ia = IAUnidad(u);
                ia.AsignarOrden(pizarra.ordenElegida, pizarra.destinoElegido);
                ejecucionTerminada = false;
                StartCoroutine(EjecutarIAUnidad(ia));
            }
            else ejecucionTerminada = true;   // p. ej. la campana la toco una unidad que ya tenia orden
            return EstadoBT.EnCurso;
        }

        if (!ejecucionTerminada || Unidad.HayAlguienMoviendose()) return EstadoBT.EnCurso;
        pizarra.accionEmpezada = false;
        return EstadoBT.Exito;
    }

    private IEnumerator EjecutarIAUnidad(UtilityAIUnidad ia)
    {
        yield return ia.EjecutarTurnoMovimiento(pizarra.mapa, MapaDanioEnemigo(), pizarra.danioPlaneado,
                                                BanderasAmenazadas(pizarra.banderasConDefensor));
        ejecucionTerminada = true;
    }

    /// <summary>Guarda el informe de la mision y avisa de que el tablero ha cambiado (el siguiente tick recalcula).</summary>
    private bool GuardarInforme()
    {
        Unidad u = pizarra.unidadElegida;
        if (u != null && !u.EstaMuerta)
        {
            InformeMision informe = IAUnidad(u).Informe;
            pizarra.informes[u] = informe;
            if (informe.cambioObjetivo) ApuntarCambioDeObjetivo(u, informe);
            Log($"{u.name}: mision {informe.orden} -> {informe.estado} ({informe.motivo}).");
        }
        pizarra.TableroCambiado();
        ActualizarInfluencia();
        return true;
    }

    /// <summary>
    /// La unidad cambio de objetivo por su cuenta (Utility AI): la pizarra se actualiza para que el resto del
    /// arbol lo sepa. Su bandera a capturar queda libre para otra unidad y la bandera que defiende ya tiene defensor.
    /// </summary>
    private void ApuntarCambioDeObjetivo(Unidad u, InformeMision informe)
    {
        pizarra.Asignar(u, informe.orden, informe.destino);
        if (informe.destinoRecibido != null) pizarra.banderasEnCaptura.Remove(informe.destinoRecibido);
        if (informe.orden == Orden.DefenderEstructuras && informe.destino != null) pizarra.banderasConDefensor.Add(informe.destino);
        Log($"{u.name} cambia su orden {informe.ordenRecibida} por {informe.orden} (destino {informe.destino?.q},{informe.destino?.r}).");
    }

    // ---------------- Unidades libres ----------------

    /// <summary>Libre = aun no tiene orden este turno y no esta corriendo (por ejemplo por la campana).</summary>
    private bool EstaLibre(Unidad u) => u != null && !u.EstaMuerta && !pizarra.TieneOrden(u) && !u.EnMovimiento;

    private List<Unidad> UnidadesLibres()
    {
        List<Unidad> libres = new List<Unidad>();
        foreach (Unidad u in MisUnidades()) if (EstaLibre(u)) libres.Add(u);
        return libres;
    }

    /// <summary>Componente de IA individual de la unidad (lo crea si no venia en el prefab).</summary>
    private static UtilityAIUnidad IAUnidad(Unidad u)
    {
        UtilityAIUnidad ia = u.GetComponent<UtilityAIUnidad>();
        return ia != null ? ia : u.gameObject.AddComponent<UtilityAIUnidad>();
    }

    private void RecogerInformes()
    {
        foreach (Unidad u in MisUnidades()) pizarra.informes[u] = IAUnidad(u).Informe;
    }

    private string ResumenInformes()
    {
        Dictionary<EstadoMision, int> cuenta = new Dictionary<EstadoMision, int>();
        foreach (Unidad u in MisUnidades())
        {
            if (!pizarra.informes.TryGetValue(u, out InformeMision inf) || inf.estado == EstadoMision.SinMision) continue;
            cuenta.TryGetValue(inf.estado, out int n);
            cuenta[inf.estado] = n + 1;
        }
        if (cuenta.Count == 0) return "sin misiones activas";
        List<string> partes = new List<string>();
        foreach (var kv in cuenta) partes.Add($"{kv.Key}: {kv.Value}");
        return string.Join(", ", partes);
    }

    /// <summary>Resumen para la consola: cuantas unidades han recibido cada orden.</summary>
    private string ResumenOrdenes()
    {
        if (pizarra.ordenes.Count == 0) return "ninguna unidad recibe orden";
        Dictionary<Orden, int> cuenta = new Dictionary<Orden, int>();
        foreach (Orden o in pizarra.ordenes.Values) { cuenta.TryGetValue(o, out int n); cuenta[o] = n + 1; }
        List<string> partes = new List<string>();
        foreach (var kv in cuenta) partes.Add($"{kv.Key}: {kv.Value}");
        return string.Join(", ", partes);
    }

    /// <summary>
    /// ¿Puede la unidad ponerse a 'distanciaMax' casillas (o menos) del objetivo ESTE turno?
    /// Dijkstra con sus puntos de movimiento y su rango; las unidades bloquean el paso.
    /// </summary>
    private bool PuedeLlegarEsteTurno(Unidad u, HexCelda objetivo, int distanciaMax)
    {
        if (u == null || u.CeldaActual == null || objetivo == null) return false;
        if (Distancia(u.CeldaActual, objetivo) <= distanciaMax) return true;

        foreach (HexCelda c in DijkstraHex.ObtenerCasillasAlcanzablesTurno(u, pizarra.mapa))
        {
            if (Distancia(c, objetivo) <= distanciaMax) return true;
        }
        return false;
    }

    // =====================================================================
    // 7. CONSULTAS DEL TABLERO
    // =====================================================================

    private Propietario MiPropietario() => pizarra.jugadorId == 0 ? Propietario.Jugador : Propietario.IA;
    private Propietario PropietarioEnemigo() => pizarra.jugadorId == 0 ? Propietario.IA : Propietario.Jugador;

    private int Monedas() => TurnManager.Instancia != null ? TurnManager.Instancia.ObtenerMonedas(pizarra.jugadorId) : 0;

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
            if (u != null && !u.EstaMuerta && u.jugadorId == pizarra.jugadorId && u.CeldaActual != null) lista.Add(u);
        }
        return lista;
    }

    private List<Unidad> UnidadesEnemigas()
    {
        List<Unidad> lista = new List<Unidad>();
        foreach (Unidad u in Unidad.Todas)
        {
            if (u != null && !u.EstaMuerta && u.jugadorId != pizarra.jugadorId && u.CeldaActual != null) lista.Add(u);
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

    private float FuerzaEstructuras(Propietario propietario)
    {
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        return influencia != null ? influencia.FuerzaTotalEstructuras(propietario) : 0f;
    }

    private List<HexCelda> MisCuarteles()
    {
        List<HexCelda> lista = new List<HexCelda>();
        foreach (HexCelda c in pizarra.mapa.Values)
        {
            if (c != null && c.terreno == TipoTerreno.Cuartel && c.propietario == MiPropietario()) lista.Add(c);
        }
        return lista;
    }

    private List<HexCelda> CasillasLibresJunto(HexCelda cuartel)
    {
        List<HexCelda> libres = new List<HexCelda>();
        foreach (HexCelda v in HexGridUtils.ObtenerVecinos(new Vector2Int(cuartel.q, cuartel.r), pizarra.mapa))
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

    /// <summary>Lo que vale una bandera: la central, el doble (regla 3).</summary>
    private static float ValorBandera(HexCelda c) => c != null && c.terreno == TipoTerreno.BanderaCentral ? 2f : 1f;

    private HexCelda BanderaCentral()
    {
        foreach (HexCelda c in pizarra.mapa.Values)
        {
            if (c != null && c.terreno == TipoTerreno.BanderaCentral) return c;
        }
        return null;
    }

    /// <summary>
    /// Bandera mia con mas riesgo en su zona segun el MAPA DE INFLUENCIA de tropas (0..1).
    /// Riesgo de la zona = el mayor riesgo entre la bandera y las casillas a radioZonaBanderas.
    /// Devuelve null si ninguna (de las no excluidas) supera umbralRiesgoBandera.
    /// </summary>
    private HexCelda BanderaMasAmenazada(HashSet<HexCelda> excluir)
    {
        // Se defiende primero la de mayor PRIORIDAD = riesgo x valor (la central vale 2;
        // si un enemigo puede llegar a ella, tiene la prioridad maxima y va siempre primero)
        HexCelda peor = null;
        float mayorRiesgo = 0f;
        foreach (var kv in BanderasAmenazadas(excluir))
        {
            if (kv.Value > mayorRiesgo) { mayorRiesgo = kv.Value; peor = kv.Key; }
        }
        return peor;
    }

    /// <summary>
    /// Banderas mias cuyo riesgo (mapa de influencia de tropas, 0..1) supera umbralRiesgoBandera,
    /// con su PRIORIDAD = riesgo x valor (normal = 1, central = 2: da el doble de monedas y cuenta doble para ganar).
    /// Riesgo de la zona = el mayor riesgo entre la bandera y las casillas a radioZonaBanderas.
    /// Tambien se le pasa a la IA de cada unidad, para que pueda cambiar de objetivo y defender una.
    /// No cuenta las que ya tienen una unidad mia encima: esas ya estan defendidas.
    /// </summary>
    private Dictionary<HexCelda, float> BanderasAmenazadas(HashSet<HexCelda> excluir)
    {
        Dictionary<HexCelda, float> amenazadas = new Dictionary<HexCelda, float>();
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        if (influencia == null) return amenazadas;

        foreach (HexCelda bandera in pizarra.mapa.Values)
        {
            if (bandera == null || !EsBandera(bandera) || bandera.propietario != MiPropietario()) continue;
            if (excluir != null && excluir.Contains(bandera)) continue;
            if (TieneUnidadMiaEncima(bandera)) continue;   // ya hay una unidad mia en ella: esta defendida

            float riesgo = 0f;
            foreach (HexCelda c in HexGridUtils.ObtenerCasillasEnRango(bandera, radioZonaBanderas, pizarra.mapa))
            {
                riesgo = Mathf.Max(riesgo, influencia.RiesgoPara(pizarra.jugadorId, TipoMapaInfluencia.TropasFusionado, c));
            }

            if (riesgo > umbralRiesgoBandera) amenazadas[bandera] = riesgo * ValorBandera(bandera);
        }

        // La bandera central va PRIMERO: si es mia y un enemigo puede llegar a ella el proximo turno (Dijkstra),
        // se le da la prioridad maxima (riesgo 1 x valor 2), por encima de cualquier bandera normal (maximo 1).
        HexCelda central = BanderaCentral();
        if (central != null && central.propietario == MiPropietario() && (excluir == null || !excluir.Contains(central))
            && !TieneUnidadMiaEncima(central)
            && MapaPeligro().TryGetValue(central, out int enemigosQueLlegan) && enemigosQueLlegan > 0)
        {
            amenazadas[central] = ValorBandera(central);
        }
        return amenazadas;
    }

    /// <summary>
    /// Una bandera con una unidad mia encima ya esta defendida, sea cual sea la orden de esa unidad
    /// (por ejemplo, la que acaba de capturarla): no hace falta mandar a otra.
    /// </summary>
    private bool TieneUnidadMiaEncima(HexCelda bandera)
    {
        Unidad encima = Unidad.EnCelda(bandera);
        return encima != null && !encima.EstaMuerta && encima.jugadorId == pizarra.jugadorId;
    }

    /// <summary>
    /// Banderas que no son mias (sin dueno o del enemigo), sin nadie encima y que ninguna de mis
    /// unidades va ya a capturar este turno.
    /// </summary>
    private List<HexCelda> BanderasCapturables()
    {
        Propietario mio = MiPropietario();
        List<HexCelda> capturables = new List<HexCelda>();
        foreach (HexCelda c in pizarra.mapa.Values)
        {
            if (c != null && EsBandera(c) && c.propietario != mio && Unidad.EnCelda(c) == null
                && !pizarra.banderasEnCaptura.Contains(c)) capturables.Add(c);
        }
        return capturables;
    }

    /// <summary>
    /// La bandera que menos PUNTOS DE MOVIMIENTO le cuesta a la unidad (Dijkstra),
    /// restando preferenciaBanderaEnemiga a las del enemigo y constanciaMision si la unidad ya
    /// iba de camino a ella (informe EnProceso de la IA por unidad). Las que no tienen camino no cuentan, ni
    /// aquellas a las que no puede acercarse este turno sin quedarse donde moriria (PuedeAcercarseSeguro).
    /// </summary>
    private HexCelda MejorBanderaPara(Unidad u, List<HexCelda> banderas, out int mejorPuntuacion)
    {
        Propietario enemigo = PropietarioEnemigo();
        HexCelda destinoAnterior = null;
        if (pizarra.informes.TryGetValue(u, out InformeMision inf)
            && inf.orden == Orden.CapturarBanderas && inf.estado == EstadoMision.EnProceso)
        {
            destinoAnterior = inf.destino;
        }

        HexCelda mejor = null;
        mejorPuntuacion = int.MaxValue;
        foreach (HexCelda b in banderas)
        {
            int puntos = PuntosHasta(u, b);
            if (puntos == int.MaxValue) continue;
            if (!PuedeAcercarseSeguro(u, b)) continue;   // solo podria quedarse o huir: esa bandera no es para ella este turno
            int puntuacion = puntos
                - (b.propietario == enemigo ? preferenciaBanderaEnemiga : 0)
                - (b == destinoAnterior ? constanciaMision : 0);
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

    // ---------------- Dijkstra (con cache en la pizarra; se borra cuando cambia el tablero) ----------------

    /// <summary>
    /// Puntos de movimiento que le cuesta a 'u' llegar a 'destino' rodeando agua (ignora unidades: se habran movido).
    /// int.MaxValue si no hay camino.
    /// </summary>
    private int PuntosHasta(Unidad u, HexCelda destino)
    {
        if (u == null || u.CeldaActual == null || destino == null) return int.MaxValue;
        if (!pizarra.rutasPorUnidad.TryGetValue(u, out Dictionary<HexCelda, InfoRutaHex> rutas))
        {
            rutas = DijkstraHex.CalcularMapaRutas(u.CeldaActual, pizarra.mapa, u, ignorarUnidades: true);
            pizarra.rutasPorUnidad[u] = rutas;
        }
        return rutas.TryGetValue(destino, out InfoRutaHex info) ? info.puntos : int.MaxValue;
    }

    /// <summary>
    /// ¿Puede 'u' acercarse ESTE turno a 'destino' sin quedarse en una casilla donde moriria? Hay alguna casilla
    /// alcanzable mas cerca del destino (en puntos de movimiento) donde el dano enemigo (MapaDanioEnemigo) es menor
    /// que la vida que tendria alli. Es la misma regla que el veto de la Utility AI: si no hay ninguna, la unidad
    /// solo podria quedarse o huir, asi que el arbol no le da esa orden.
    /// </summary>
    private bool PuedeAcercarseSeguro(Unidad u, HexCelda destino)
    {
        if (u == null || u.CeldaActual == null || destino == null) return false;
        if (pizarra.acercamientoSeguro.TryGetValue((u, destino), out bool guardado)) return guardado;

        // Mismo calculo de cercania que la Utility AI: coste de cada casilla hasta el destino
        Dictionary<HexCelda, InfoRutaHex> rutasDestino = DijkstraHex.CalcularMapaRutas(destino, pizarra.mapa, u, ignorarUnidades: true);
        bool puede = false;
        if (rutasDestino.TryGetValue(u.CeldaActual, out InfoRutaHex desdeAqui))
        {
            if (!pizarra.alcanzablesPorUnidad.TryGetValue(u, out List<HexCelda> alcanzables))
            {
                alcanzables = DijkstraHex.ObtenerCasillasAlcanzablesTurno(u, pizarra.mapa);
                pizarra.alcanzablesPorUnidad[u] = alcanzables;
            }

            Dictionary<HexCelda, int> danio = MapaDanioEnemigo();
            foreach (HexCelda c in alcanzables)
            {
                if (c == null || !rutasDestino.TryGetValue(c, out InfoRutaHex info) || info.puntos >= desdeAqui.puntos) continue;
                int vida = Mathf.Max(1, CombateManager.CalcularResistenciaEn(u, c) - u.DanioMarcado);
                danio.TryGetValue(c, out int d);
                if (d < vida) { puede = true; break; }
            }
        }

        pizarra.acercamientoSeguro[(u, destino)] = puede;
        return puede;
    }

    /// <summary>Para cada casilla, cuantos enemigos pueden llegar a ella en su proximo turno.</summary>
    private Dictionary<HexCelda, int> MapaPeligro()
    {
        if (pizarra.mapaPeligro == null) pizarra.mapaPeligro = DijkstraHex.CalcularMapaPeligroEnemigo(MiPropietario(), pizarra.mapa);
        return pizarra.mapaPeligro;
    }

    /// <summary>
    /// Para cada casilla, el DAÑO que los enemigos pueden hacer en ella en su proximo turno:
    /// la suma del ataque de los que pueden llegar y tenerla a tiro (Dijkstra con alcance de ataque).
    /// </summary>
    private Dictionary<HexCelda, int> MapaDanioEnemigo()
    {
        if (pizarra.mapaDanioEnemigo == null)
            pizarra.mapaDanioEnemigo = DijkstraHex.CalcularMapaPeligroEnemigo(MiPropietario(), pizarra.mapa, contarAtaque: true, sumarAtaque: true);
        return pizarra.mapaDanioEnemigo;
    }

    private static int Distancia(HexCelda a, HexCelda b)
    {
        return HexGridUtils.CalcularDistanciaHex(new Vector2Int(a.q, a.r), new Vector2Int(b.q, b.r));
    }

    private void Log(string mensaje)
    {
        Debug.Log($"<color=magenta>[BT IA {pizarra.jugadorId}]</color> {mensaje}");
    }
}
