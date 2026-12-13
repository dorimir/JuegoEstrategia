using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Fases del ciclo de turno del juego de estrategia.
/// </summary>
public enum FaseTurno
{
    Recursos,          // 1. Automática: se reparten las monedas (fijas + banderas de cada bando)
    Reclutamiento,     // 2. Solo reclutar unidades en cuarteles
    Movimiento,        // 3. Mover unidades hasta agotar puntos de movimiento
    Ataque,            // 4. Decidir si atacar o no a enemigos en rango
    ResolucionCombate  // 5. Automática: resolución y cálculo de daños de combates
}

/// <summary>
/// Representa una declaración de ataque entre dos unidades.
/// </summary>
[Serializable]
public class DeclaracionAtaque
{
    public Unidad Atacante;
    public Unidad Objetivo;

    public DeclaracionAtaque(Unidad atacante, Unidad objetivo)
    {
        Atacante = atacante;
        Objetivo = objetivo;
    }
}

/// <summary>
/// Gestor modular de turnos y fases de juego.
/// Partida de 1 jugador humano (jugador 0) contra 1 IA (jugador 1).
/// </summary>
public class TurnManager : MonoBehaviour
{
    public static TurnManager Instancia { get; private set; }

    // Jugadores fijos: el mapa solo tiene un bando IA (Propietario.IA) y un cuartel enemigo
    private const int numeroJugadores = 2;
    private static readonly List<int> jugadoresIA = new List<int> { 1 };

    [Header("Pruebas")]
    [Tooltip("Solo para probar: la IA (arbol global + Utility AI) juega tambien el turno del jugador 0. Apagado en el juego normal.")]
    public bool iaContraIA = false;

    [Header("Tiempos de Fases")]
    [SerializeField] private float pausaFaseAutomatica = 0.8f;

    [Header("Economía y Recursos")]
    [SerializeField] private int monedasBasePorRonda = 1;   // fijas cada ronda
    [SerializeField] private int monedasPorBandera = 1;     // por cada bandera conquistada
    [Tooltip("Monedas por ronda que da la bandera central a su dueno (regla 3: vale el doble que una bandera normal).")]
    [SerializeField] private int monedasBanderaCentral = 4;

    // Estado del juego
    public int JugadorActual { get; private set; } = 0;
    public int NumeroTurno { get; private set; } = 1;
    public FaseTurno FaseActual { get; private set; } = FaseTurno.Recursos;
    public bool TurnoDeIA => jugadoresIA.Contains(JugadorActual) || iaContraIA;

    // Eventos
    public event Action<int, int> OnTurnoIniciado;
    public event Action<FaseTurno, int> OnFaseIniciada;
    public event Action<List<string>> OnCombatesResueltos;

    // Registro de combate y movimiento
    private readonly List<DeclaracionAtaque> ataquesDeclarados = new List<DeclaracionAtaque>();
    private readonly Dictionary<Unidad, int> puntosMovimientoRestantes = new Dictionary<Unidad, int>();
    // Casillas que le quedan a cada unidad este turno (su rango de movimiento, que se gasta como los puntos)
    private readonly Dictionary<Unidad, int> casillasMovimientoRestantes = new Dictionary<Unidad, int>();
    private readonly Dictionary<Unidad, HexCelda> ultimaCeldaRegistrada = new Dictionary<Unidad, HexCelda>();
    private readonly List<string> ultimosReportesCombate = new List<string>();

    // Inventarios de recursos por jugador: [jugadorId -> [TipoRecurso -> cantidad]]
    private readonly Dictionary<int, Dictionary<TipoRecurso, int>> recursosPorJugador = new Dictionary<int, Dictionary<TipoRecurso, int>>();
    private readonly Dictionary<int, int> monedasPorJugador = new Dictionary<int, int>();

    /// <summary>Ataques declarados esta fase (lo usa CombateManager para dibujar flechas y previsualizar).</summary>
    public IReadOnlyList<DeclaracionAtaque> AtaquesDeclarados => ataquesDeclarados;

    private Coroutine corrutinaFaseActiva;
    private bool procesandoFaseAutomatica = false;

    private void Awake()
    {
        if (Instancia == null)
        {
            Instancia = this;
        }
        else
        {
            Destroy(gameObject);
            return;
        }

        InicializarEconomia();
    }

    private void Start()
    {
        IniciarNuevaRonda();
    }

    private void InicializarEconomia()
    {
        for (int i = 0; i < numeroJugadores; i++)
        {
            recursosPorJugador[i] = new Dictionary<TipoRecurso, int>
            {
                { TipoRecurso.Madera, 0 },
                { TipoRecurso.Oro, 0 },
                { TipoRecurso.Comida, 0 }
            };
            monedasPorJugador[i] = 5; // Solo se usa si no hay MonedasYBanderas; el saldo inicial real es su monedasIniciales
        }
    }

    private void Update()
    {
        // Actualizar seguimiento de movimiento de unidades en la fase de movimiento
        if (FaseActual == FaseTurno.Movimiento)
        {
            ActualizarSeguimientoMovimiento();
        }

        // Fuera de la fase de reclutamiento, impedir que se abra o quede abierto el menú de reclutamiento
        if (FaseActual != FaseTurno.Reclutamiento && !TurnoDeIA && MenuSpawn.Instancia != null)
        {
            if (SelectionManager.Instancia != null &&
                SelectionManager.Instancia.celdaSeleccionada != null &&
                SelectionManager.Instancia.celdaSeleccionada.terreno == TipoTerreno.Cuartel)
            {
                MenuSpawn.Instancia.Cerrar();
            }
        }

        // En fase de ataque, resaltar rango de la unidad seleccionada
        if (FaseActual == FaseTurno.Ataque && !TurnoDeIA)
        {
            if (Unidad.Seleccionada != null && Unidad.Seleccionada.jugadorId == JugadorActual)
            {
                Unidad.Seleccionada.MostrarRangoAtaque();
            }

            // Detectar clic en unidad enemiga para declarar ataque
            if (Input.GetMouseButtonDown(0))
            {
                DetectarClicAtaque();
            }
        }

        // Control por teclado para el jugador humano
        if (!TurnoDeIA && !procesandoFaseAutomatica && Input.GetKeyDown(KeyCode.Space))
        {
            AvanzarFase();
        }
    }

    // -------------------------------------------------------------
    // GESTIÓN DEL FLUJO DE RONDAS Y FASES
    // -------------------------------------------------------------

    public void IniciarNuevaRonda()
    {
        JugadorActual = 0;
        ataquesDeclarados.Clear();

        Debug.Log($"<color=cyan>================ INICIO DE RONDA {NumeroTurno} ================</color>");

        // La ronda siempre comienza con la Fase 1 (Recursos) automática para todos
        CambiarFase(FaseTurno.Recursos);
    }

    private void CambiarFase(FaseTurno nuevaFase)
    {
        FaseActual = nuevaFase;
        Debug.Log($"[TurnManager] Fase cambiada a: <color=yellow>{FaseActual}</color> (Jugador {JugadorActual + 1} - {(TurnoDeIA ? "IA" : "Humano")})");

        OnFaseIniciada?.Invoke(FaseActual, JugadorActual);

        if (corrutinaFaseActiva != null)
        {
            StopCoroutine(corrutinaFaseActiva);
            corrutinaFaseActiva = null;
        }

        // Solo permitir el menú de reclutamiento en la fase de Reclutamiento
        if (MenuSpawn.Instancia != null)
        {
            if (FaseActual == FaseTurno.Reclutamiento)
            {
                MenuSpawn.Instancia.enabled = true;
            }
            else
            {
                MenuSpawn.Instancia.Cerrar();
                MenuSpawn.Instancia.enabled = false;
            }
        }

        switch (FaseActual)
        {
            case FaseTurno.Recursos:
                corrutinaFaseActiva = StartCoroutine(RutinaFaseRecursos());
                break;

            case FaseTurno.Reclutamiento:
                PrepararFaseReclutamiento();
                if (TurnoDeIA)
                {
                    // Behaviour Tree global: recluta si puede y pasa solo a Movimiento
                    corrutinaFaseActiva = StartCoroutine(BTAIGlobal.Instancia.TurnoReclutamiento(JugadorActual));
                }
                break;

            case FaseTurno.Movimiento:
                PrepararFaseMovimiento();
                if (TurnoDeIA)
                {
                    // Behaviour Tree global: encola ordenes, las ejecuta y pasa solo a Ataque
                    corrutinaFaseActiva = StartCoroutine(BTAIGlobal.Instancia.TurnoMovimiento(JugadorActual));
                }
                break;

            case FaseTurno.Ataque:
                PrepararFaseAtaque();
                if (TurnoDeIA)
                {
                    // Behaviour Tree global: decide los ataques y pasa solo a la resolucion
                    corrutinaFaseActiva = StartCoroutine(BTAIGlobal.Instancia.TurnoAtaque(JugadorActual));
                }
                break;

            case FaseTurno.ResolucionCombate:
                corrutinaFaseActiva = StartCoroutine(RutinaResolucionCombate());
                break;
        }
    }

    public void AvanzarFase()
    {
        if (procesandoFaseAutomatica) return;

        // No permitir avanzar si alguna unidad sigue en movimiento físico
        if (Unidad.HayAlguienMoviendose())
        {
            Debug.LogWarning("[TurnManager] No se puede cambiar de fase mientras una unidad se está desplazando.");
            return;
        }

        switch (FaseActual)
        {
            case FaseTurno.Recursos:
                CambiarFase(FaseTurno.Reclutamiento);
                break;

            case FaseTurno.Reclutamiento:
                CambiarFase(FaseTurno.Movimiento);
                break;

            case FaseTurno.Movimiento:
                CambiarFase(FaseTurno.Ataque);
                break;

            case FaseTurno.Ataque:
                CambiarFase(FaseTurno.ResolucionCombate);
                break;

            case FaseTurno.ResolucionCombate:
                FinalizarTurnoJugador();
                break;
        }
    }

    public void IrAFase(FaseTurno nuevaFase)
    {
        if (procesandoFaseAutomatica || TurnoDeIA) return;
        if (Unidad.HayAlguienMoviendose())
        {
            Debug.LogWarning("[TurnManager] No se puede cambiar de fase mientras una unidad se está desplazando.");
            return;
        }
        if (FaseActual == nuevaFase) return;

        CambiarFase(nuevaFase);
    }

    private Rect rectAreaHUD = new Rect(10, 10, 430, 320);
    private Rect rectHUDMinimizado = new Rect(10, 10, 320, 42);
    [SerializeField] private bool hudMinimizado = true;

    /// <summary>
    /// Comprueba si el cursor del ratón se encuentra dentro del área del HUD de turnos.
    /// </summary>
    public bool ElRatonEstaSobreHUD()
    {
        Vector2 mouseGUI = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
        Rect actual = hudMinimizado ? rectHUDMinimizado : rectAreaHUD;
        return actual.Contains(mouseGUI);
    }

    /// <summary>
    /// Compatibilidad hacia atrás: pasar turno o avanzar fase según el contexto.
    /// </summary>
    public void FinalizarTurno()
    {
        AvanzarFase();
    }

    private void FinalizarTurnoJugador()
    {
        Unidad.Deseleccionar();

        int anterior = JugadorActual;
        JugadorActual = (JugadorActual + 1) % numeroJugadores;

        Debug.Log($"[TurnManager] Fin del turno del Jugador {anterior + 1}. Pasa el turno al Jugador {JugadorActual + 1}.");

        // Si volvemos al Jugador 0, significa que todos los participantes (humano e IAs) han jugado: nueva ronda
        if (JugadorActual == 0)
        {
            NumeroTurno++;
            IniciarNuevaRonda();
        }
        else
        {
            // El siguiente jugador empieza en Reclutamiento (los recursos ya se dieron en la Fase 1 de la ronda)
            OnTurnoIniciado?.Invoke(JugadorActual, NumeroTurno);
            CambiarFase(FaseTurno.Reclutamiento);
        }
    }

    // -------------------------------------------------------------
    // FASE 1: RECURSOS (AUTOMÁTICA PARA HUMANO Y TODAS LAS IAS)
    // -------------------------------------------------------------

    private IEnumerator RutinaFaseRecursos()
    {
        procesandoFaseAutomatica = true;
        Debug.Log("<color=green>--- FASE 1: RECURSOS (AUTOMÁTICA) ---</color>");
        Debug.Log("Otorgando recursos de casillas en la influencia del jugador y de la IA...");

        if (InfluenceMapManager.Instancia != null)
        {
            InfluenceMapManager.Instancia.ActualizarTodosLosMapas();
        }

        // En la ronda 1 no se reparte: se empieza solo con las monedas iniciales (MonedasYBanderas)
        if (NumeroTurno > 1)
        {
            DistribuirRecursosACasillasControladas();
        }

        yield return new WaitForSeconds(pausaFaseAutomatica);

        procesandoFaseAutomatica = false;

        // Disparar evento de turno iniciado para el jugador 0
        OnTurnoIniciado?.Invoke(JugadorActual, NumeroTurno);

        // Avanzar automáticamente a la siguiente fase
        CambiarFase(FaseTurno.Reclutamiento);
    }

    private void DistribuirRecursosACasillasControladas()
    {
        HexGridGenerator grid = FindFirstObjectByType<HexGridGenerator>();
        Dictionary<Vector2Int, HexCelda> mapa = grid != null ? grid.ObtenerMapaCeldas() : new Dictionary<Vector2Int, HexCelda>();

        // Contadores temporales para registrar lo obtenido
        Dictionary<int, int> monedasGanadas = new Dictionary<int, int>();
        Dictionary<int, int> casillasContadas = new Dictionary<int, int>();

        for (int i = 0; i < numeroJugadores; i++)
        {
            monedasGanadas[i] = monedasBasePorRonda;
            casillasContadas[i] = 0;
        }

        // Evaluar casillas del mapa
        foreach (var kvp in mapa)
        {
            HexCelda celda = kvp.Value;
            if (celda == null) continue;

            int duenio = DeterminarDuenioCelda(celda);
            if (duenio >= 0 && duenio < numeroJugadores)
            {
                casillasContadas[duenio]++;

                // Recursos naturales (+1 del recurso de la casilla por cada casilla bajo influencia)
                TipoRecurso rec = celda.recurso;
                if (rec == TipoRecurso.Ninguno)
                {
                    rec = celda.terreno switch
                    {
                        TipoTerreno.Bosque => TipoRecurso.Madera,
                        TipoTerreno.Montana => TipoRecurso.Oro,
                        TipoTerreno.Llanura => TipoRecurso.Comida,
                        _ => TipoRecurso.Ninguno
                    };
                }

                if (rec != TipoRecurso.Ninguno)
                {
                    SumarRecurso(duenio, rec, 1);
                }

            }
        }

        // Monedas: solo por las banderas conquistadas (su duenio es quien la conquisto, no la influencia)
        foreach (HexCelda celda in mapa.Values)
        {
            if (celda == null) continue;
            bool esBandera = celda.terreno == TipoTerreno.Bandera || celda.terreno == TipoTerreno.BanderaCentral;
            if (!esBandera) continue;

            int monedas = celda.terreno == TipoTerreno.BanderaCentral ? monedasBanderaCentral : monedasPorBandera;
            if (celda.propietario == Propietario.Jugador) monedasGanadas[0] += monedas;
            else if (celda.propietario == Propietario.IA) monedasGanadas[1] += monedas;
        }

        // Asignar monedas a cada jugador y actualizar el sistema global
        for (int i = 0; i < numeroJugadores; i++)
        {
            AgregarMonedas(i, monedasGanadas[i]);
            string rol = i == 0 ? "Humano" : $"IA {i}";
            Debug.Log($"[Recursos] Jugador {i + 1} ({rol}) controla {casillasContadas[i]} casillas y recibe {monedasGanadas[i]} monedas.");
        }
    }

    private int DeterminarDuenioCelda(HexCelda celda)
    {
        // 1. Influencia dominante de tropas y estructuras en la casilla
        if (InfluenceMapManager.Instancia != null)
        {
            float infJugador = InfluenceMapManager.Instancia.ObtenerValor(TipoMapaInfluencia.TropasJugador, celda) +
                               InfluenceMapManager.Instancia.ObtenerValor(TipoMapaInfluencia.EstructurasJugador, celda);
            float infIA = InfluenceMapManager.Instancia.ObtenerValor(TipoMapaInfluencia.TropasIA, celda) +
                          InfluenceMapManager.Instancia.ObtenerValor(TipoMapaInfluencia.EstructurasIA, celda);

            if (infJugador > infIA && infJugador > 0.001f)
            {
                return 0; // En la influencia del jugador
            }
            if (infIA > infJugador && infIA > 0.001f)
            {
                return AsignarIACercana(celda); // En la influencia de la IA
            }
        }

        // 2. Unidad presente en la casilla
        Unidad unidadPresente = Unidad.EnCelda(celda);
        if (unidadPresente != null)
        {
            return unidadPresente.jugadorId;
        }

        // 3. Propietario de la celda
        if (celda.propietario == Propietario.Jugador)
        {
            return 0; // Humano
        }
        else if (celda.propietario == Propietario.IA)
        {
            // Asignar a la IA más cercana si hay varias
            return AsignarIACercana(celda);
        }

        return -1;
    }

    private int AsignarIACercana(HexCelda celda)
    {
        if (jugadoresIA.Count == 1) return jugadoresIA[0];

        int mejorIA = jugadoresIA[0];
        int menorDist = int.MaxValue;
        Vector2Int posCelda = new Vector2Int(celda.q, celda.r);

        foreach (Unidad u in Unidad.Todas)
        {
            if (u != null && jugadoresIA.Contains(u.jugadorId) && u.CeldaActual != null)
            {
                int dist = HexGridUtils.CalcularDistanciaHex(posCelda, new Vector2Int(u.CeldaActual.q, u.CeldaActual.r));
                if (dist < menorDist)
                {
                    menorDist = dist;
                    mejorIA = u.jugadorId;
                }
            }
        }

        return mejorIA;
    }

    public void AgregarMonedas(int jugadorId, int cantidad)
    {
        if (!monedasPorJugador.ContainsKey(jugadorId)) monedasPorJugador[jugadorId] = 0;
        monedasPorJugador[jugadorId] += cantidad;

        // Sincronizar con el sistema MonedasYBanderas si existe
        if (MonedasYBanderas.Instancia != null)
        {
            MonedasYBanderas.Instancia.Gastar(jugadorId, -cantidad);
        }
    }

    public void SumarRecurso(int jugadorId, TipoRecurso recurso, int cantidad)
    {
        if (!recursosPorJugador.ContainsKey(jugadorId))
        {
            recursosPorJugador[jugadorId] = new Dictionary<TipoRecurso, int>();
        }

        if (!recursosPorJugador[jugadorId].ContainsKey(recurso))
        {
            recursosPorJugador[jugadorId][recurso] = 0;
        }

        recursosPorJugador[jugadorId][recurso] += cantidad;
    }

    public int ObtenerMonedas(int jugadorId)
    {
        if (MonedasYBanderas.Instancia != null)
        {
            return MonedasYBanderas.Instancia.GetMonedas(jugadorId);
        }
        return monedasPorJugador.ContainsKey(jugadorId) ? monedasPorJugador[jugadorId] : 0;
    }

    public int ObtenerRecurso(int jugadorId, TipoRecurso recurso)
    {
        if (recursosPorJugador.ContainsKey(jugadorId) && recursosPorJugador[jugadorId].ContainsKey(recurso))
        {
            return recursosPorJugador[jugadorId][recurso];
        }
        return 0;
    }

    // -------------------------------------------------------------
    // FASE 2: RECLUTAMIENTO
    // -------------------------------------------------------------

    private void PrepararFaseReclutamiento()
    {
        Unidad.Deseleccionar();
        Debug.Log($"<color=lightblue>--- FASE 2: RECLUTAMIENTO (Jugador {JugadorActual + 1}) ---</color>");
        Debug.Log("Solo se permite reclutar unidades en cuarteles. El movimiento está bloqueado.");
    }

    // -------------------------------------------------------------
    // FASE 3: MOVIMIENTO
    // -------------------------------------------------------------

    private void PrepararFaseMovimiento()
    {
        Unidad.Deseleccionar();
        Debug.Log($"<color=yellow>--- FASE 3: MOVIMIENTO (Jugador {JugadorActual + 1}) ---</color>");
        Debug.Log("Mueve a tus unidades solo hasta que se agote su movimiento. El reclutamiento está bloqueado.");

        // Reiniciar y registrar puntos de movimiento para las unidades del jugador activo
        puntosMovimientoRestantes.Clear();
        casillasMovimientoRestantes.Clear();
        ultimaCeldaRegistrada.Clear();

        foreach (Unidad u in Unidad.Todas)
        {
            if (u == null) continue;

            if (u.jugadorId == JugadorActual)
            {
                u.NuevoTurno();

                // Cada unidad empieza la fase con todos sus puntos de movimiento del turno
                puntosMovimientoRestantes[u] = u.PuntosMovimientoPorTurno;
                casillasMovimientoRestantes[u] = u.rangoMovimientoCasillas;
                // Una unidad recien spawneada puede no tener casilla todavia:
                // se registrara en cuanto la tenga (ActualizarSeguimientoMovimiento)
                if (u.CeldaActual != null) ultimaCeldaRegistrada[u] = u.CeldaActual;
            }
        }
    }

    private void ActualizarSeguimientoMovimiento()
    {
        foreach (Unidad u in Unidad.Todas)
        {
            if (u == null || u.jugadorId != JugadorActual || u.CeldaActual == null) continue;

            // Sin casilla previa conocida: registrar la actual sin gastar movimiento
            if (!ultimaCeldaRegistrada.TryGetValue(u, out HexCelda celdaPrevia) || celdaPrevia == null)
            {
                ultimaCeldaRegistrada[u] = u.CeldaActual;
                continue;
            }

            if (u.CeldaActual != celdaPrevia && !u.EnMovimiento)
            {
                // La unidad completó un desplazamiento: se descuentan los PUNTOS que gastó
                // (suma del coste de cada casilla en la que entró, segun su terreno y la unidad).
                // Si se movió sin recorrer un camino (caso raro), al menos 1 punto por casilla de distancia.
                int distancia = Mathf.Max(u.PuntosUltimoMovimiento, HexGridUtils.CalcularDistanciaHex(
                    new Vector2Int(celdaPrevia.q, celdaPrevia.r),
                    new Vector2Int(u.CeldaActual.q, u.CeldaActual.r)
                ));

                if (!puntosMovimientoRestantes.ContainsKey(u))
                {
                    puntosMovimientoRestantes[u] = u.PuntosMovimientoPorTurno;
                }

                puntosMovimientoRestantes[u] = Mathf.Max(0, puntosMovimientoRestantes[u] - distancia);

                // Tambien se descuentan las CASILLAS recorridas del rango del turno
                int casillas = Mathf.Max(u.CasillasUltimoMovimiento, HexGridUtils.CalcularDistanciaHex(
                    new Vector2Int(celdaPrevia.q, celdaPrevia.r),
                    new Vector2Int(u.CeldaActual.q, u.CeldaActual.r)));
                if (!casillasMovimientoRestantes.ContainsKey(u)) casillasMovimientoRestantes[u] = u.rangoMovimientoCasillas;
                casillasMovimientoRestantes[u] = Mathf.Max(0, casillasMovimientoRestantes[u] - casillas);
                ultimaCeldaRegistrada[u] = u.CeldaActual;

                Debug.Log($"[Movimiento] {u.name} gastó {distancia} puntos de movimiento y {casillas} casillas. " +
                          $"Le quedan {puntosMovimientoRestantes[u]} puntos y {casillasMovimientoRestantes[u]} casillas.");

                // Si se agotó el movimiento (puntos o casillas), deseleccionar
                if (puntosMovimientoRestantes[u] <= 0 || casillasMovimientoRestantes[u] <= 0)
                {
                    if (Unidad.Seleccionada == u)
                    {
                        Unidad.Deseleccionar();
                    }
                    Debug.Log($"[Movimiento] {u.name} ha agotado su movimiento para este turno.");
                }
            }
        }
    }

    public bool PuedeMoverseUnidad(Unidad u)
    {
        if (u == null) return false;
        if (FaseActual != FaseTurno.Movimiento) return false;
        if (casillasMovimientoRestantes.TryGetValue(u, out int cas) && cas <= 0) return false;
        if (puntosMovimientoRestantes.TryGetValue(u, out int pts))
        {
            return pts > 0;
        }
        return true;
    }

    /// <summary>Puntos de movimiento que le quedan a la unidad en esta fase.</summary>
    public int PuntosMovimientoRestantes(Unidad u)
    {
        if (u == null) return 0;
        return puntosMovimientoRestantes.TryGetValue(u, out int pts) ? pts : u.PuntosMovimientoPorTurno;
    }

    /// <summary>Casillas que le quedan a la unidad en esta fase (su rango de movimiento del turno).</summary>
    public int CasillasMovimientoRestantes(Unidad u)
    {
        if (u == null) return 0;
        return casillasMovimientoRestantes.TryGetValue(u, out int c) ? c : u.rangoMovimientoCasillas;
    }

    // -------------------------------------------------------------
    // FASE 4: ATAQUE (DECISIÓN DE ATAQUE)
    // -------------------------------------------------------------

    private int ultimoFrameAccionAtaque = -1;

    private void PrepararFaseAtaque()
    {
        if (Unidad.Seleccionada != null && Unidad.Seleccionada.jugadorId == JugadorActual)
        {
            Unidad.Seleccionada.MostrarRangoAtaque();
        }
        else
        {
            Unidad.Deseleccionar();
        }

        Debug.Log($"<color=red>--- FASE 4: ATAQUE (Jugador {JugadorActual + 1}) ---</color>");
        Debug.Log("Decide si atacar o no a las unidades enemigas que estén a rango de tus unidades.");
    }

    private void DetectarClicAtaque()
    {
        Unidad atacante = Unidad.Seleccionada;
        if (atacante == null || atacante.jugadorId != JugadorActual) return;

        // Unidad enemiga bajo el ratón (no depende de la selección de casilla)
        Unidad objetivo = CombateManager.UnidadBajoRaton();
        if (objetivo == null || objetivo.jugadorId == JugadorActual) return;

        AlternarAtaque(atacante, objetivo);
    }

    /// <summary>
    /// Alterna la declaración de ataque hacia un objetivo (clic para fijar, segundo clic para cancelar).
    /// </summary>
    public void AlternarAtaque(Unidad atacante, Unidad objetivo)
    {
        if (Time.frameCount == ultimoFrameAccionAtaque) return;
        ultimoFrameAccionAtaque = Time.frameCount;

        if (atacante == null || objetivo == null) return;

        // Si el jugador está en Movimiento y pulsa un enemigo en rango, pasar fluidamente a fase de Ataque
        if (FaseActual == FaseTurno.Movimiento && atacante.PuedeAtacar(objetivo))
        {
            AvanzarFase();
        }

        if (FaseActual != FaseTurno.Ataque) return;

        if (TieneAtaqueDeclarado(atacante) && ObtenerObjetivoDeclarado(atacante) == objetivo)
        {
            // Segundo clic sobre el mismo objetivo: cancela el ataque
            CancelarAtaque(atacante);
        }
        else if (atacante.PuedeAtacar(objetivo))
        {
            DeclararAtaque(atacante, objetivo);
            if (CombateManager.Instancia != null)
            {
                CombateManager.Instancia.MostrarTextoFlotante(objetivo.transform.position + Vector3.up * 0.4f, "¡OBJETIVO!", new Color(1f, 0.6f, 0.1f));
            }
        }
        else
        {
            Debug.LogWarning($"[Ataque] {atacante.name} no puede atacar a {objetivo.name} (fuera de alcance o ya atacó).");
        }
    }

    public bool EstaEnRangoAtaque(Unidad atacante, Unidad objetivo)
    {
        if (atacante == null || objetivo == null) return false;
        return atacante.EstaEnAlcance(objetivo.CeldaActual);
    }

    public void DeclararAtaque(Unidad atacante, Unidad objetivo)
    {
        if (atacante == null || objetivo == null) return;
        if (FaseActual != FaseTurno.Ataque) return;

        if (!atacante.PuedeAtacar(objetivo))
        {
            Debug.LogWarning($"[Ataque] {atacante.name} no puede atacar a {objetivo.name} (fuera de alcance, ya atacó o es aliado).");
            return;
        }

        // Si ya tenía un ataque declarado, lo reemplazamos
        CancelarAtaque(atacante);

        ataquesDeclarados.Add(new DeclaracionAtaque(atacante, objetivo));
        Debug.Log($"<color=orange>[Ataque Declarado]</color> {atacante.name} (Jugador {atacante.jugadorId + 1}) -> {objetivo.name} (Jugador {objetivo.jugadorId + 1}).");
    }

    public void CancelarAtaque(Unidad atacante)
    {
        ataquesDeclarados.RemoveAll(d => d.Atacante == atacante);
    }

    public bool TieneAtaqueDeclarado(Unidad atacante)
    {
        return ataquesDeclarados.Exists(d => d.Atacante == atacante);
    }

    public Unidad ObtenerObjetivoDeclarado(Unidad atacante)
    {
        var decl = ataquesDeclarados.Find(d => d.Atacante == atacante);
        return decl != null ? decl.Objetivo : null;
    }

    // -------------------------------------------------------------
    // FASE 5: RESOLUCIÓN DE COMBATE (AUTOMÁTICA)
    // -------------------------------------------------------------

    private IEnumerator RutinaResolucionCombate()
    {
        procesandoFaseAutomatica = true;
        Debug.Log("<color=red>--- FASE 5: RESOLUCIÓN DE COMBATES (AUTOMÁTICA) ---</color>");
        ultimosReportesCombate.Clear();

        if (ataquesDeclarados.Count == 0)
        {
            string sinCombates = "No se declararon ataques en esta fase.";
            Debug.Log(sinCombates);
            ultimosReportesCombate.Add(sinCombates);
        }
        else
        {
            Debug.Log($"Resolviendo {ataquesDeclarados.Count} combate(s)...");

            // Daño simultáneo, contraataque y muertes al final (ver CombateManager)
            yield return CombateManager.Instancia.Resolver(
                new List<DeclaracionAtaque>(ataquesDeclarados),
                ultimosReportesCombate
            );
        }

        ataquesDeclarados.Clear();
        OnCombatesResueltos?.Invoke(new List<string>(ultimosReportesCombate));

        yield return new WaitForSeconds(pausaFaseAutomatica);

        // Final de turno (como en Magic): el daño marcado desaparece.
        // La defensa de la campana NO se quita aqui: dura todo el turno del enemigo (que es cuando sirve)
        // y se quita al empezar el siguiente movimiento de su dueno (UnidadSecundaria.NuevoTurno).
        Unidad.LimpiarDanioTodas();

        procesandoFaseAutomatica = false;

        // Pasar al siguiente jugador o siguiente ronda
        FinalizarTurnoJugador();
    }

    // -------------------------------------------------------------
    // HELPERS (compatibilidad: ya no usan reflection)
    // -------------------------------------------------------------

    public static int ObtenerPuntosAtaque(Unidad u)
    {
        return u == null ? 0 : CombateManager.CalcularAtaque(u);
    }

    public static int ObtenerAlcanceAtaque(Unidad u)
    {
        return u == null ? 0 : u.AlcanceAtaque;
    }

    public static TipoTerreno ObtenerTerrenoFavorito(Unidad u)
    {
        return u == null ? TipoTerreno.Llanura : u.TerrenoFavorito;
    }

    // -------------------------------------------------------------
    // INTERFAZ DE USUARIO INTEGRADA (OnGUI)
    // -------------------------------------------------------------

    private void OnGUI()
    {
        // Panel Principal de Turnos y Fases
        Rect rectActual = hudMinimizado ? rectHUDMinimizado : rectAreaHUD;
        GUILayout.BeginArea(rectActual, GUI.skin.box);

        // Cabecera con Ronda, Turno y botón para minimizar/expandir
        GUILayout.BeginHorizontal();
        string rolTexto = TurnoDeIA ? $"<color=red>IA {JugadorActual}</color>" : "<color=cyan>Tú (Humano)</color>";
        string textoCabecera = hudMinimizado
            ? $"<b>Ronda {NumeroTurno}</b> ({rolTexto}) | <b>{FaseActual}</b>"
            : $"<b>Ronda {NumeroTurno}</b> | Turno: <b>Jugador {JugadorActual + 1}</b> ({rolTexto})";

        GUILayout.Label(textoCabecera);
        if (GUILayout.Button(hudMinimizado ? "[+]" : "[-]", GUILayout.Width(34), GUILayout.Height(22)))
        {
            hudMinimizado = !hudMinimizado;
        }
        GUILayout.EndHorizontal();

        if (hudMinimizado)
        {
            GUILayout.EndArea();
            return;
        }

        GUILayout.Space(2);

        // Casillas Clicables de las Fases del Turno
        GUILayout.Label("<b>Fases del Turno (clic en una casilla para ir a ella):</b>");
        GUILayout.BeginHorizontal();
        DibujarCasillaFase("Recursos", FaseTurno.Recursos, new Color(0.4f, 0.9f, 0.4f), esAutomatica: true);
        DibujarCasillaFase("Reclutar", FaseTurno.Reclutamiento, new Color(0.4f, 0.8f, 1f));
        DibujarCasillaFase("Mover", FaseTurno.Movimiento, Color.yellow);
        DibujarCasillaFase("Atacar", FaseTurno.Ataque, new Color(1f, 0.45f, 0.45f));
        DibujarCasillaFase("Resolver", FaseTurno.ResolucionCombate, new Color(1f, 0.65f, 0.2f));
        GUILayout.EndHorizontal();

        GUILayout.Space(4);

        // Recursos del jugador
        int monedas = ObtenerMonedas(JugadorActual);
        // Madera, oro y comida no se usan para nada en el juego: solo se muestran las monedas
        GUILayout.Label($"Monedas: {monedas}");

        GUILayout.Space(4);

        // Instrucciones según la fase activa
        switch (FaseActual)
        {
            case FaseTurno.Recursos:
                GUILayout.Label("<i>Distribuyendo recursos a todos los participantes...</i>");
                break;

            case FaseTurno.Reclutamiento:
                GUILayout.Label("<i>Recluta tropas en tu cuartel. Movimiento desactivado.</i>");
                break;

            case FaseTurno.Movimiento:
                GUILayout.Label("<i>Mueve tus unidades hasta agotar sus puntos. Reclutamiento desactivado.</i>");
                if (Unidad.Seleccionada != null && Unidad.Seleccionada.jugadorId == JugadorActual)
                {
                    int pts = puntosMovimientoRestantes.ContainsKey(Unidad.Seleccionada) ? puntosMovimientoRestantes[Unidad.Seleccionada] : 0;
                    int cas = CasillasMovimientoRestantes(Unidad.Seleccionada);
                    GUILayout.Label($"Unidad: <b>{Unidad.Seleccionada.name}</b> (Movimiento restante: {pts} puntos, {cas} casillas)");
                }
                break;

            case FaseTurno.Ataque:
                GUILayout.Label("<i>Selecciona tu unidad y haz clic en un enemigo para marcar objetivo.</i>");
                DibujarSeccionAtaqueGUI();
                break;

            case FaseTurno.ResolucionCombate:
                GUILayout.Label("<i>Resolviendo combates automáticamente...</i>");
                break;
        }

        GUILayout.Space(4);

        // Botón de avanzar fase
        GUI.enabled = !TurnoDeIA && !procesandoFaseAutomatica;
        string textoBoton = FaseActual switch
        {
            FaseTurno.Reclutamiento => "Avanzar a Movimiento (Espacio)",
            FaseTurno.Movimiento => "Avanzar a Ataque (Espacio)",
            FaseTurno.Ataque => "Resolver Combates (Espacio)",
            _ => "Siguiente Fase (Espacio)"
        };

        if (GUILayout.Button(textoBoton, GUILayout.Height(30)))
        {
            AvanzarFase();
        }
        GUI.enabled = true;

        GUILayout.EndArea();
    }

    private void DibujarCasillaFase(string nombre, FaseTurno fase, Color colorFase, bool esAutomatica = false)
    {
        bool esActiva = (FaseActual == fase);
        Color colorOriginalGUI = GUI.color;

        if (esActiva)
        {
            GUI.color = colorFase;
        }
        else
        {
            GUI.color = new Color(0.7f, 0.7f, 0.7f, 0.75f);
        }

        string etiqueta = esActiva ? $"<b>▶{nombre}</b>" : nombre;

        GUI.enabled = !TurnoDeIA && !procesandoFaseAutomatica;
        if (GUILayout.Button(etiqueta, GUILayout.Height(32)))
        {
            if (fase == FaseTurno.Recursos)
            {
                Debug.Log("[TurnManager] La fase de Recursos se ejecuta automáticamente al comenzar cada ronda.");
            }
            else
            {
                IrAFase(fase);
            }
        }
        GUI.enabled = true;

        GUI.color = colorOriginalGUI;
    }

    private void DibujarSeccionAtaqueGUI()
    {
        if (Unidad.Seleccionada != null && Unidad.Seleccionada.jugadorId == JugadorActual)
        {
            Unidad atacante = Unidad.Seleccionada;
            int alcance = ObtenerAlcanceAtaque(atacante);
            int poder = ObtenerPuntosAtaque(atacante);

            GUILayout.Label($"Atacante: <b>{atacante.name}</b> (Fuerza: {poder}, Alcance: {alcance}{(atacante.HaAtacado ? ", YA ATACÓ" : "")})");

            // Buscar enemigos a rango
            List<Unidad> enemigosEnRango = new List<Unidad>();
            foreach (Unidad u in Unidad.Todas)
            {
                if (u != null && u.jugadorId != JugadorActual && EstaEnRangoAtaque(atacante, u))
                {
                    enemigosEnRango.Add(u);
                }
            }

            if (enemigosEnRango.Count == 0)
            {
                GUILayout.Label("<i>No hay enemigos a rango de esta unidad.</i>");
            }
            else
            {
                foreach (Unidad enemigo in enemigosEnRango)
                {
                    bool yaDeclarado = TieneAtaqueDeclarado(atacante) && ObtenerObjetivoDeclarado(atacante) == enemigo;
                    string texto = yaDeclarado ? $"Atacando a {enemigo.name} ({CombateManager.CalcularAtaque(enemigo)}/{Mathf.Max(0, CombateManager.CalcularResistencia(enemigo) - enemigo.DanioMarcado)}) [Declarado]" : $"Atacar a {enemigo.name} ({CombateManager.CalcularAtaque(enemigo)}/{Mathf.Max(0, CombateManager.CalcularResistencia(enemigo) - enemigo.DanioMarcado)})";

                    if (GUILayout.Button(texto))
                    {
                        if (yaDeclarado)
                        {
                            CancelarAtaque(atacante);
                        }
                        else
                        {
                            DeclararAtaque(atacante, enemigo);
                        }
                    }
                }
            }
        }
        else
        {
            GUILayout.Label("<i>Selecciona una unidad aliada para ver a quién puede atacar.</i>");
        }

        if (ataquesDeclarados.Count > 0)
        {
            GUILayout.Label($"Ataques programados: {ataquesDeclarados.Count}");
        }
    }
}
