using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

// =========================================================================
//  IA CON Q-LEARNING  (Tema 7.3 - Reinforcement Learning)
//
//  Componentes que pide el temario:
//    1. Estrategia de exploracion ...... epsilon-greedy (ElegirAccion)
//    2. Funcion de refuerzo ............ Recompensa() (conquistas, bajas, dano, muertes...)
//    3. Regla de aprendizaje ........... ActualizarQ():
//          Q(s,a) <- Q(s,a) + alfa * ( R + gamma * max Q(s',a') - Q(s,a) )
//       Con alfa = 1 es exactamente la regla de las diapositivas:
//          Q(s,a) = R(s,a) + gamma * Max[Q(s', todas las acciones)]
//
//  Q-Learning es "model-free": no modela como funciona el juego, solo trata el mundo
//  como un conjunto de ESTADOS y guarda un valor Q por cada pareja (estado, accion).
//
//  FLUJO POR TURNO DE LA IA
//    Fase Movimiento:
//      1. APRENDE de lo que paso con las decisiones del turno anterior (recompensa + actualizar Q).
//      2. Cada unidad ve su ESTADO, elige una ACCION (explorar o explotar) y esa accion se
//         traduce en ORDENES que van a la cola (ColaOrdenes): Mover / Atacar / Conquistar.
//      3. Se ejecutan las ordenes de Movimiento.
//    Fase Ataque:
//      4. Se ejecutan las ordenes de Ataque (declaran los ataques; el combate lo resuelve CombateManager).
//
//  La recompensa de una decision se calcula al empezar el SIGUIENTE turno de la IA, asi ya
//  se conoce el resultado de los combates y de lo que hizo el rival entre medias.
// =========================================================================

/// <summary>Acciones que puede elegir el agente para cada unidad (cada una se traduce en ordenes).</summary>
public enum AccionIA
{
    Conquistar = 0,   // ir a la bandera que no es mia mas cercana      -> orden Conquistar
    Atacar = 1,       // colocarse a tiro de un enemigo y atacarlo       -> ordenes Mover + Atacar
    Replegarse = 2,   // ir a la casilla alcanzable mas segura           -> orden Mover
    Mantener = 3      // no hacer nada                                   -> sin ordenes
}

/// <summary>
/// Estado discretizado de una unidad. Pocos valores por rasgo para que la tabla Q sea pequena
/// (288 estados x 4 acciones) y aprenda rapido.
/// </summary>
public struct EstadoIA
{
    public int bandera;      // 0 = bandera a tiro este turno | 1 = a 2 turnos | 2 = lejos | 3 = no hay
    public int enemigo;      // 0 = enemigo ya en alcance | 1 = alcanzable este turno | 2 = a 2 turnos | 3 = lejos/no hay
    public int ventaja;      // 0 = perderia el combate | 1 = igualado/sin bajas | 2 = ganaria el combate
    public int riesgo;       // 0 = seguro | 1 = disputado | 2 = zona dominada por el enemigo
    public int enMiBandera;  // 1 = esta sobre una bandera propia

    public const int NumEstados = 4 * 4 * 3 * 3 * 2;

    public int Codigo => ((((bandera * 4) + enemigo) * 3 + ventaja) * 3 + riesgo) * 2 + enMiBandera;

    public override string ToString() => $"B{bandera} E{enemigo} V{ventaja} R{riesgo} M{enMiBandera}";
}

public class QLearningIA : MonoBehaviour
{
    // Singleton con autocreacion (igual que BTAIGlobal y CombateManager): no hace falta ponerlo en la escena
    private static QLearningIA instancia;
    public static QLearningIA Instancia
    {
        get
        {
            if (instancia == null)
            {
                instancia = FindFirstObjectByType<QLearningIA>();
                if (instancia == null)
                {
                    instancia = new GameObject("QLearningIA").AddComponent<QLearningIA>();
                }
            }
            return instancia;
        }
    }

    [Header("Activacion")]
    [Tooltip("Si esta activo, la IA decide su movimiento y sus ataques con Q-Learning. Si no, usa el Behaviour Tree de siempre.")]
    [SerializeField] private bool activa = true;
    public bool Activa => activa && Application.isPlaying;

    [Header("Q-Learning (parametros del temario)")]
    [Tooltip("Tasa de aprendizaje. Con 1 se obtiene la regla exacta de las diapositivas.")]
    [Range(0f, 1f)] [SerializeField] private float alfa = 0.5f;
    [Tooltip("Gamma: cerca de 0 solo importa la recompensa inmediata; cerca de 1 se valora el futuro (el ejemplo del temario usa 0.8).")]
    [Range(0f, 0.99f)] [SerializeField] private float gamma = 0.8f;
    [Tooltip("Probabilidad de EXPLORAR (accion al azar) en vez de EXPLOTAR (la mejor conocida).")]
    [Range(0f, 1f)] [SerializeField] private float epsilon = 0.3f;
    [Range(0f, 1f)] [SerializeField] private float epsilonMinimo = 0.05f;
    [Tooltip("Cada turno de la IA, epsilon se multiplica por esto: explora mucho al principio y explota cuando ya sabe.")]
    [Range(0.5f, 1f)] [SerializeField] private float decaimientoEpsilon = 0.97f;
    [Tooltip("Conocimiento a priori: valores Q iniciales con sentido comun (conquistar y atacar > nada). Evita descubrir lo obvio desde cero.")]
    [SerializeField] private bool conocimientoPrevio = true;

    [Header("Funcion de recompensa (refuerzo)")]
    [SerializeField] private float recompensaConquista = 10f;
    [SerializeField] private float recompensaMatar = 12f;
    [SerializeField] private float recompensaPorDanioInfligido = 1.5f;
    [SerializeField] private float castigoPorDanioRecibido = 1f;
    [SerializeField] private float castigoMuerte = 15f;
    [SerializeField] private float recompensaAcercarse = 1f;
    [SerializeField] private float castigoAlejarse = 0.5f;
    [SerializeField] private float recompensaGuardia = 1f;
    [SerializeField] private float castigoInaccion = 0.2f;
    [SerializeField] private float castigoOrdenFallida = 2f;

    [Header("Persistencia")]
    [Tooltip("Guarda la tabla Q al terminar cada aprendizaje y la carga al empezar: la IA recuerda lo aprendido entre partidas.")]
    [SerializeField] private bool guardarAprendizaje = true;
    [SerializeField] private string nombreArchivo = "qtable_ia.json";

    [Header("Tiempos (segundos)")]
    [SerializeField] private float pausaAccion = 0.4f;

    [Header("Depuracion")]
    [SerializeField] private bool mostrarPanel = true;
    [SerializeField] private KeyCode teclaPanel = KeyCode.F3;

    // ---------------- Tabla Q ----------------
    private const int NumAcciones = 4;
    private static readonly float[] PriorInicial = { 0.5f, 0.3f, 0f, -0.2f };   // Conquistar, Atacar, Replegarse, Mantener
    private readonly Dictionary<int, float[]> tablaQ = new Dictionary<int, float[]>();
    private int turnosEntrenados;
    private int actualizaciones;

    // ---------------- Cola de ordenes y decisiones ----------------
    private readonly ColaOrdenes cola = new ColaOrdenes();
    public ColaOrdenes Cola => cola;

    private class Decision
    {
        public Unidad unidad;
        public EstadoIA estado;
        public AccionIA accion;
        public bool exploracion;

        public Unidad objetivo;                 // al que ataca (solo si hay orden Atacar)
        public HexCelda referencia;             // bandera o casilla del enemigo hacia la que avanza (para medir el progreso)
        public int distanciaAntes;
        public float riesgoAntes;
        public bool empezoEnBanderaPropia;

        public int danioInfligido;
        public int danioRecibido;
        public bool objetivoMurio;
        public bool unidadMurio;

        public readonly List<OrdenUnidad> ordenes = new List<OrdenUnidad>();

        public System.Action<int> alRecibirDanioUnidad;
        public System.Action<int> alRecibirDanioObjetivo;
        public System.Action alMorirUnidad;
        public System.Action alMorirObjetivo;
    }

    private readonly List<Decision> pendientes = new List<Decision>();
    private readonly HashSet<HexCelda> banderasReservadas = new HashSet<HexCelda>();

    private int jugadorId;
    private Dictionary<Vector2Int, HexCelda> mapa = new Dictionary<Vector2Int, HexCelda>();

    // ---------------- Panel de depuracion ----------------
    private readonly List<string> registro = new List<string>();
    private GUIStyle estiloPanel;

    private string Ruta => Path.Combine(Application.persistentDataPath, nombreArchivo);

    // =====================================================================
    // 0. CICLO DE VIDA
    // =====================================================================

    private void Awake()
    {
        if (instancia == null) instancia = this;
        else if (instancia != this) { Destroy(gameObject); return; }

        Cargar();
    }

    private void OnDestroy()
    {
        if (instancia == this)
        {
            Guardar();
            instancia = null;
        }
    }

    private void OnApplicationQuit()
    {
        Guardar();
    }

    private void Update()
    {
        if (Input.GetKeyDown(teclaPanel)) mostrarPanel = !mostrarPanel;
    }

    // =====================================================================
    // 1. FASES (las llama BTAIGlobal / TurnManager cuando Activa es true)
    // =====================================================================

    /// <summary>Fase de Movimiento: aprende, decide las ordenes de cada unidad, las ejecuta y pasa a Ataque.</summary>
    public IEnumerator TurnoMovimiento(int jugador)
    {
        PrepararTurno(jugador);

        // Primero terminan los Protectores que corren por la campana
        while (Unidad.HayAlguienMoviendose()) yield return null;
        yield return new WaitForSeconds(pausaAccion);

        AprenderDeLasDecisionesPrevias();
        DecidirOrdenes();

        yield return cola.EjecutarFase(FaseTurno.Movimiento, pausaAccion * 0.5f);

        while (Unidad.HayAlguienMoviendose()) yield return null;
        yield return new WaitForSeconds(pausaAccion);

        TurnManager.Instancia.AvanzarFase();
    }

    /// <summary>Fase de Ataque: declara los ataques que estaban en la cola y pasa a la resolucion.</summary>
    public IEnumerator TurnoAtaque(int jugador)
    {
        yield return new WaitForSeconds(pausaAccion);

        yield return cola.EjecutarFase(FaseTurno.Ataque, 0.1f);

        yield return new WaitForSeconds(pausaAccion);
        TurnManager.Instancia.AvanzarFase();
    }

    private void PrepararTurno(int jugador)
    {
        jugadorId = jugador;

        HexGridGenerator tablero = FindFirstObjectByType<HexGridGenerator>();
        mapa = tablero != null ? tablero.ObtenerMapaCeldas() : new Dictionary<Vector2Int, HexCelda>();

        // Estados y recompensas siempre con los mapas de influencia al dia
        if (InfluenceMapManager.Instancia != null) InfluenceMapManager.Instancia.ActualizarTodosLosMapas();
    }

    // =====================================================================
    // 2. APRENDER (regla de aprendizaje del Q-Learning)
    // =====================================================================

    private void AprenderDeLasDecisionesPrevias()
    {
        if (pendientes.Count == 0) return;

        foreach (Decision d in pendientes)
        {
            DejarDeVigilar(d);

            bool murio = d.unidadMurio || d.unidad == null || d.unidad.EstaMuerta;
            float recompensa = Recompensa(d, murio);

            // Estado terminal (la unidad ha muerto): no hay futuro que sumar
            EstadoIA siguiente = new EstadoIA();
            if (!murio) siguiente = CalcularEstado(d.unidad);

            float antes = ObtenerFila(d.estado.Codigo)[(int)d.accion];
            ActualizarQ(d.estado, d.accion, recompensa, siguiente, murio);
            float despues = ObtenerFila(d.estado.Codigo)[(int)d.accion];

            Anotar($"<color=#9CF>{Nombre(d.unidad)}</color> {d.estado} {d.accion}: R={recompensa:+0.0;-0.0;0.0}  Q {antes:0.00}->{despues:0.00}");
        }

        pendientes.Clear();
        Guardar();
    }

    /// <summary>Q(s,a) &lt;- Q(s,a) + alfa * ( R + gamma * max Q(s',a') - Q(s,a) )</summary>
    private void ActualizarQ(EstadoIA s, AccionIA a, float recompensa, EstadoIA sSiguiente, bool terminal)
    {
        float[] fila = ObtenerFila(s.Codigo);
        float mejorFuturo = terminal ? 0f : MaxQ(sSiguiente);

        fila[(int)a] += alfa * (recompensa + gamma * mejorFuturo - fila[(int)a]);
        actualizaciones++;
    }

    /// <summary>max Q(s', a') sobre las acciones que se pueden hacer desde ese estado.</summary>
    private float MaxQ(EstadoIA s)
    {
        float[] fila = ObtenerFila(s.Codigo);
        float mejor = float.MinValue;
        for (int a = 0; a < NumAcciones; a++)
        {
            if (!EsValidaPorEstado(s, (AccionIA)a)) continue;
            if (fila[a] > mejor) mejor = fila[a];
        }
        return mejor == float.MinValue ? 0f : mejor;
    }

    private float[] ObtenerFila(int estado)
    {
        if (!tablaQ.TryGetValue(estado, out float[] fila))
        {
            fila = new float[NumAcciones];
            if (conocimientoPrevio) System.Array.Copy(PriorInicial, fila, NumAcciones);
            tablaQ[estado] = fila;
        }
        return fila;
    }

    // =====================================================================
    // 3. FUNCION DE REFUERZO (recompensa)
    // =====================================================================

    private float Recompensa(Decision d, bool murio)
    {
        float r = 0f;

        r += d.danioInfligido * recompensaPorDanioInfligido;
        r -= d.danioRecibido * castigoPorDanioRecibido;
        if (d.objetivoMurio) r += recompensaMatar;
        if (murio) r -= castigoMuerte;

        // Ordenes que no se han podido cumplir (excepto quedarse sin puntos, que no es culpa de la decision)
        foreach (OrdenUnidad o in d.ordenes)
        {
            if (o.estado == EstadoOrden.Fallida && o.motivoFallo != "sin puntos de movimiento") r -= castigoOrdenFallida;
        }

        if (murio) return r;

        HexCelda ahora = d.unidad.CeldaActual;
        if (ahora == null) return r;

        // Bandera conquistada por esta unidad
        if (EsBandera(ahora) && ahora.propietario == MiPropietario() && !d.empezoEnBanderaPropia)
        {
            r += recompensaConquista;
        }

        switch (d.accion)
        {
            case AccionIA.Conquistar:
            case AccionIA.Atacar:
                r += Progreso(d, ahora);
                break;

            case AccionIA.Replegarse:
                // Premiar haber reducido el riesgo de la casilla
                r += (d.riesgoAntes - Riesgo(d.unidad, ahora)) * 2f;
                break;

            case AccionIA.Mantener:
                if (d.empezoEnBanderaPropia && EsBandera(ahora) && ahora.propietario == MiPropietario()) r += recompensaGuardia;
                else r -= castigoInaccion;
                break;
        }

        return r;
    }

    /// <summary>Recompensa por acercarse a la bandera / enemigo hacia el que iba, castigo por alejarse.</summary>
    private float Progreso(Decision d, HexCelda ahora)
    {
        if (d.referencia == null) return 0f;

        int despues = Distancia(ahora, d.referencia);
        if (despues < d.distanciaAntes) return recompensaAcercarse;
        if (despues > d.distanciaAntes) return -castigoAlejarse;
        return 0f;
    }

    // =====================================================================
    // 4. ESTADO
    // =====================================================================

    private EstadoIA CalcularEstado(Unidad u)
    {
        EstadoIA e = new EstadoIA();
        HexCelda celda = u.CeldaActual;
        int rango = Mathf.Max(1, u.rangoMovimientoCasillas);

        // Bandera que no es mia mas cercana
        HexCelda bandera = BanderaMasCercana(u, false);
        if (bandera == null) e.bandera = 3;
        else
        {
            int dist = Distancia(celda, bandera);
            e.bandera = dist <= rango ? 0 : (dist <= rango * 2 ? 1 : 2);
        }

        // Enemigo mas cercano y quien ganaria el combate
        Unidad enemigo = EnemigoMasCercano(u);
        if (enemigo == null)
        {
            e.enemigo = 3;
            e.ventaja = 1;
        }
        else
        {
            int alcance = Mathf.Max(1, u.AlcanceAtaque);
            int dist = Distancia(celda, enemigo.CeldaActual);
            e.enemigo = dist <= alcance ? 0 : (dist <= alcance + rango ? 1 : (dist <= alcance + rango * 2 ? 2 : 3));

            ResultadoCombate r = CombateManager.Simular(u, enemigo);
            if (r.defensorMuere && !r.atacanteMuere) e.ventaja = 2;
            else if (r.atacanteMuere && !r.defensorMuere) e.ventaja = 0;
            else e.ventaja = 1;
        }

        float riesgo = Riesgo(u, celda);
        e.riesgo = riesgo < 0.34f ? 0 : (riesgo < 0.67f ? 1 : 2);

        e.enMiBandera = (EsBandera(celda) && celda.propietario == MiPropietario()) ? 1 : 0;
        return e;
    }

    /// <summary>Acciones que tienen sentido desde este estado (sin bandera no se conquista, sin enemigo no se ataca).</summary>
    private static bool EsValidaPorEstado(EstadoIA s, AccionIA a)
    {
        if (a == AccionIA.Conquistar) return s.bandera != 3;
        if (a == AccionIA.Atacar) return s.enemigo != 3;
        return true;
    }

    // =====================================================================
    // 5. DECIDIR: estado -> accion (epsilon-greedy) -> ordenes en la cola
    // =====================================================================

    private void DecidirOrdenes()
    {
        cola.Vaciar();
        banderasReservadas.Clear();

        List<Unidad> mias = Unidad.Todas
            .Where(u => u != null && !u.EstaMuerta && u.jugadorId == jugadorId && u.CeldaActual != null)
            .ToList();

        foreach (Unidad u in mias)
        {
            EstadoIA estado = CalcularEstado(u);

            // Validas por estado y ademas con una bandera libre (otra unidad puede haber reservado la mas cercana)
            List<AccionIA> validas = new List<AccionIA>();
            for (int a = 0; a < NumAcciones; a++)
            {
                AccionIA accion = (AccionIA)a;
                if (!EsValidaPorEstado(estado, accion)) continue;
                if (accion == AccionIA.Conquistar && BanderaMasCercana(u, true) == null) continue;
                validas.Add(accion);
            }

            AccionIA elegida = ElegirAccion(estado, validas, out bool exploracion);

            Decision d = new Decision
            {
                unidad = u,
                estado = estado,
                accion = elegida,
                exploracion = exploracion,
                riesgoAntes = Riesgo(u, u.CeldaActual),
                empezoEnBanderaPropia = estado.enMiBandera == 1
            };

            GenerarOrdenes(d);
            Vigilar(d);
            pendientes.Add(d);

            Anotar($"{Nombre(u)} {estado} -> <b>{d.accion}</b> ({(d.exploracion ? "explora" : "explota")})");
        }

        epsilon = Mathf.Max(epsilonMinimo, epsilon * decaimientoEpsilon);
        turnosEntrenados++;
    }

    /// <summary>Estrategia de exploracion epsilon-greedy: con probabilidad epsilon prueba algo al azar, si no la mejor accion conocida.</summary>
    private AccionIA ElegirAccion(EstadoIA estado, List<AccionIA> validas, out bool exploracion)
    {
        exploracion = false;

        if (UnityEngine.Random.value < epsilon)
        {
            exploracion = true;
            return validas[UnityEngine.Random.Range(0, validas.Count)];
        }

        float[] fila = ObtenerFila(estado.Codigo);
        float mejor = float.MinValue;
        List<AccionIA> empatadas = new List<AccionIA>();

        foreach (AccionIA a in validas)
        {
            float v = fila[(int)a];
            if (v > mejor + 1e-5f)
            {
                mejor = v;
                empatadas.Clear();
                empatadas.Add(a);
            }
            else if (Mathf.Abs(v - mejor) <= 1e-5f)
            {
                empatadas.Add(a);
            }
        }

        return empatadas[UnityEngine.Random.Range(0, empatadas.Count)];
    }

    /// <summary>Traduce la accion elegida a ordenes concretas y las mete en la cola.</summary>
    private void GenerarOrdenes(Decision d)
    {
        Unidad u = d.unidad;

        switch (d.accion)
        {
            case AccionIA.Conquistar:
            {
                HexCelda bandera = BanderaMasCercana(u, true);
                if (bandera == null) { d.accion = AccionIA.Mantener; return; }

                banderasReservadas.Add(bandera);
                d.referencia = bandera;
                d.distanciaAntes = Distancia(u.CeldaActual, bandera);

                Encolar(d, OrdenUnidad.Conquistar(u, bandera));
                break;
            }

            case AccionIA.Atacar:
            {
                Unidad objetivo = ElegirObjetivo(u, out HexCelda celdaDeAtaque);
                if (objetivo == null) { d.accion = AccionIA.Mantener; return; }

                d.referencia = objetivo.CeldaActual;
                d.distanciaAntes = Distancia(u.CeldaActual, objetivo.CeldaActual);

                if (celdaDeAtaque != null)
                {
                    // Desde alguna casilla que puede pagar este turno llega a tirarle: Mover + Atacar
                    d.objetivo = objetivo;
                    if (celdaDeAtaque != u.CeldaActual) Encolar(d, OrdenUnidad.Mover(u, celdaDeAtaque));
                    Encolar(d, OrdenUnidad.Atacar(u, objetivo));
                }
                else
                {
                    // Este turno no llega a atacar: se acerca para atacar en el siguiente
                    HexCelda acercamiento = CasillaMasCercanaA(u, objetivo.CeldaActual);
                    if (acercamiento != null && acercamiento != u.CeldaActual) Encolar(d, OrdenUnidad.Mover(u, acercamiento));
                }
                break;
            }

            case AccionIA.Replegarse:
            {
                HexCelda segura = CasillaMasSegura(u);
                if (segura != null && segura != u.CeldaActual) Encolar(d, OrdenUnidad.Mover(u, segura));
                break;
            }

            case AccionIA.Mantener:
                break;
        }
    }

    private void Encolar(Decision d, OrdenUnidad orden)
    {
        d.ordenes.Add(orden);
        cola.Encolar(orden);
    }

    // =====================================================================
    // 6. VIGILAR LO QUE OCURRE (danos y muertes que cuentan para la recompensa)
    // =====================================================================

    private void Vigilar(Decision d)
    {
        d.alRecibirDanioUnidad = cantidad => d.danioRecibido += cantidad;
        d.alMorirUnidad = () => d.unidadMurio = true;
        d.unidad.OnDanioRecibido += d.alRecibirDanioUnidad;
        d.unidad.OnMuerte += d.alMorirUnidad;

        if (d.objetivo != null)
        {
            d.alRecibirDanioObjetivo = cantidad => d.danioInfligido += cantidad;
            d.alMorirObjetivo = () => d.objetivoMurio = true;
            d.objetivo.OnDanioRecibido += d.alRecibirDanioObjetivo;
            d.objetivo.OnMuerte += d.alMorirObjetivo;
        }
    }

    private void DejarDeVigilar(Decision d)
    {
        if (d.unidad != null)
        {
            if (d.alRecibirDanioUnidad != null) d.unidad.OnDanioRecibido -= d.alRecibirDanioUnidad;
            if (d.alMorirUnidad != null) d.unidad.OnMuerte -= d.alMorirUnidad;
        }

        if (d.objetivo != null)
        {
            if (d.alRecibirDanioObjetivo != null) d.objetivo.OnDanioRecibido -= d.alRecibirDanioObjetivo;
            if (d.alMorirObjetivo != null) d.objetivo.OnMuerte -= d.alMorirObjetivo;
        }
    }

    // =====================================================================
    // 7. CONSULTAS DEL TABLERO
    // =====================================================================

    private Propietario MiPropietario() => jugadorId == 0 ? Propietario.Jugador : Propietario.IA;

    private static bool EsBandera(HexCelda c)
    {
        return c != null && (c.terreno == TipoTerreno.Bandera || c.terreno == TipoTerreno.BanderaCentral);
    }

    private static int Distancia(HexCelda a, HexCelda b)
    {
        if (a == null || b == null) return int.MaxValue;
        return HexGridUtils.CalcularDistanciaHex(new Vector2Int(a.q, a.r), new Vector2Int(b.q, b.r));
    }

    private static float Riesgo(Unidad u, HexCelda celda)
    {
        if (InfluenceMapManager.Instancia == null || celda == null) return 0f;
        return InfluenceMapManager.Instancia.RiesgoTropasPara(u, celda);
    }

    /// <summary>Bandera que no es mia y a la que se puede ir (sin unidad encima). Con 'usarReservas' salta las ya elegidas por otras unidades este turno.</summary>
    private HexCelda BanderaMasCercana(Unidad u, bool usarReservas)
    {
        HexCelda mejor = null;
        int mejorDist = int.MaxValue;

        foreach (HexCelda c in mapa.Values)
        {
            if (!EsBandera(c) || c.propietario == MiPropietario()) continue;
            if (usarReservas && banderasReservadas.Contains(c)) continue;

            Unidad ocupante = Unidad.EnCelda(c);
            if (ocupante != null && ocupante != u) continue;

            int dist = Distancia(u.CeldaActual, c);
            if (dist < mejorDist)
            {
                mejorDist = dist;
                mejor = c;
            }
        }
        return mejor;
    }

    private Unidad EnemigoMasCercano(Unidad u)
    {
        Unidad mejor = null;
        int mejorDist = int.MaxValue;

        foreach (Unidad otra in Unidad.Todas)
        {
            if (otra == null || otra.EstaMuerta || otra.jugadorId == u.jugadorId || otra.CeldaActual == null) continue;

            int dist = Distancia(u.CeldaActual, otra.CeldaActual);
            if (dist < mejorDist)
            {
                mejorDist = dist;
                mejor = otra;
            }
        }
        return mejor;
    }

    /// <summary>Casillas donde la unidad puede terminar este desplazamiento (incluida la que ya ocupa).</summary>
    private List<HexCelda> CasillasDondePuedeTerminar(Unidad u)
    {
        HashSet<HexCelda> opciones = new HashSet<HexCelda>(u.CasillasAlcanzables());
        opciones.Add(u.CeldaActual);

        List<HexCelda> libres = new List<HexCelda>();
        foreach (HexCelda c in opciones)
        {
            if (c == null) continue;
            Unidad ocupante = Unidad.EnCelda(c);
            if (ocupante != null && ocupante != u) continue;
            libres.Add(c);
        }
        return libres;
    }

    /// <summary>¿Alcanzaria la unidad a 'objetivo' si estuviera en 'desde'? (mismo calculo que Unidad.EstaEnAlcance)</summary>
    private bool DesdeCasillaAlcanza(Unidad u, HexCelda desde, HexCelda objetivo)
    {
        HashSet<HexCelda> enRango = HexGridUtils.ObtenerCasillasEnRango(
            desde, u.AlcanceAtaque, mapa, true, u.TipoAtaqueUnidad);
        return enRango.Contains(objetivo);
    }

    /// <summary>
    /// Elige el enemigo a atacar: entre los que puede atacar este turno (moviendose si hace falta)
    /// el que mejor combate le da; si ninguno, el mas cercano (para acercarse).
    /// </summary>
    private Unidad ElegirObjetivo(Unidad u, out HexCelda celdaDeAtaque)
    {
        celdaDeAtaque = null;
        List<HexCelda> opciones = CasillasDondePuedeTerminar(u);

        Unidad mejor = null;
        HexCelda mejorCelda = null;
        float mejorPuntuacion = float.MinValue;

        foreach (Unidad enemigo in Unidad.Todas)
        {
            if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == u.jugadorId || enemigo.CeldaActual == null) continue;

            HexCelda celda = null;
            float mejorCeldaPuntos = float.MinValue;
            foreach (HexCelda c in opciones)
            {
                if (!DesdeCasillaAlcanza(u, c, enemigo.CeldaActual)) continue;

                // Casilla de ataque: buena defensa, poco riesgo, terreno favorito y sin alejarse de mas
                float puntos = c.bonusDefensa - 2f * Riesgo(u, c)
                               + (c.terreno == u.TerrenoFavorito ? 0.5f : 0f)
                               - 0.1f * Distancia(c, u.CeldaActual);
                if (puntos > mejorCeldaPuntos)
                {
                    mejorCeldaPuntos = puntos;
                    celda = c;
                }
            }
            if (celda == null) continue;

            ResultadoCombate r = CombateManager.Simular(u, enemigo);
            float puntuacion = (r.defensorMuere ? 10f : 0f) - (r.atacanteMuere ? 10f : 0f)
                               + r.ataqueAtacante - r.ataqueDefensor;

            if (puntuacion > mejorPuntuacion)
            {
                mejorPuntuacion = puntuacion;
                mejor = enemigo;
                mejorCelda = celda;
            }
        }

        if (mejor != null)
        {
            celdaDeAtaque = mejorCelda;
            return mejor;
        }

        // Ninguno a tiro este turno: el mas cercano, solo para acercarse
        return EnemigoMasCercano(u);
    }

    private HexCelda CasillaMasCercanaA(Unidad u, HexCelda meta)
    {
        HexCelda mejor = null;
        float mejorPuntos = float.MaxValue;

        foreach (HexCelda c in CasillasDondePuedeTerminar(u))
        {
            float puntos = Distancia(c, meta) + Riesgo(u, c) * 0.5f;
            if (puntos < mejorPuntos)
            {
                mejorPuntos = puntos;
                mejor = c;
            }
        }
        return mejor;
    }

    /// <summary>Casilla alcanzable con menos riesgo de tropas, mas defensa y mas cerca de un cuartel propio.</summary>
    private HexCelda CasillaMasSegura(Unidad u)
    {
        List<HexCelda> cuarteles = mapa.Values
            .Where(c => c != null && c.terreno == TipoTerreno.Cuartel && c.propietario == MiPropietario())
            .ToList();

        HexCelda mejor = null;
        float mejorPuntos = float.MinValue;

        foreach (HexCelda c in CasillasDondePuedeTerminar(u))
        {
            float puntos = -3f * Riesgo(u, c) + 0.5f * c.bonusDefensa;

            if (cuarteles.Count > 0)
            {
                int masCerca = int.MaxValue;
                foreach (HexCelda cuartel in cuarteles) masCerca = Mathf.Min(masCerca, Distancia(c, cuartel));
                puntos -= 0.15f * masCerca;
            }

            if (puntos > mejorPuntos)
            {
                mejorPuntos = puntos;
                mejor = c;
            }
        }
        return mejor;
    }

    private static string Nombre(Unidad u)
    {
        return u == null ? "(muerta)" : u.name.Replace("(Clone)", "").Trim();
    }

    // =====================================================================
    // 8. PERSISTENCIA DE LA TABLA Q
    // =====================================================================

    [System.Serializable]
    public class TablaGuardada
    {
        public List<int> estados = new List<int>();
        public List<float> valores = new List<float>();   // NumAcciones valores por estado, seguidos
        public float epsilon;
        public int turnosEntrenados;
        public int actualizaciones;
    }

    private void Guardar()
    {
        if (!guardarAprendizaje) return;

        try
        {
            TablaGuardada t = new TablaGuardada { epsilon = epsilon, turnosEntrenados = turnosEntrenados, actualizaciones = actualizaciones };
            foreach (KeyValuePair<int, float[]> par in tablaQ)
            {
                t.estados.Add(par.Key);
                t.valores.AddRange(par.Value);
            }
            File.WriteAllText(Ruta, JsonUtility.ToJson(t));
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[QLearningIA] No se pudo guardar la tabla Q: {e.Message}");
        }
    }

    private void Cargar()
    {
        if (!guardarAprendizaje || !File.Exists(Ruta)) return;

        try
        {
            TablaGuardada t = JsonUtility.FromJson<TablaGuardada>(File.ReadAllText(Ruta));
            if (t == null) return;

            tablaQ.Clear();
            for (int i = 0; i < t.estados.Count; i++)
            {
                float[] fila = new float[NumAcciones];
                for (int a = 0; a < NumAcciones; a++) fila[a] = t.valores[i * NumAcciones + a];
                tablaQ[t.estados[i]] = fila;
            }

            epsilon = Mathf.Clamp(t.epsilon, epsilonMinimo, 1f);
            turnosEntrenados = t.turnosEntrenados;
            actualizaciones = t.actualizaciones;
            Debug.Log($"[QLearningIA] Tabla Q cargada: {tablaQ.Count} estados, {turnosEntrenados} turnos entrenados, epsilon={epsilon:0.00}.");
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[QLearningIA] No se pudo cargar la tabla Q (se empieza de cero): {e.Message}");
        }
    }

    /// <summary>Borra lo aprendido (en memoria y el archivo). Tambien en el menu contextual del componente.</summary>
    [ContextMenu("Olvidar todo lo aprendido")]
    public void OlvidarTodo()
    {
        tablaQ.Clear();
        pendientes.Clear();
        turnosEntrenados = 0;
        actualizaciones = 0;
        epsilon = 0.3f;

        try { if (File.Exists(Ruta)) File.Delete(Ruta); }
        catch (System.Exception e) { Debug.LogWarning($"[QLearningIA] No se pudo borrar el archivo: {e.Message}"); }

        Debug.Log("[QLearningIA] Aprendizaje borrado.");
    }

    // =====================================================================
    // 9. PANEL DE DEPURACION (F3)
    // =====================================================================

    private void Anotar(string linea)
    {
        registro.Add(linea);
        if (registro.Count > 12) registro.RemoveAt(0);
    }

    private void OnGUI()
    {
        if (!mostrarPanel || !Activa) return;
        if (Event.current.type != EventType.Repaint) return;

        if (estiloPanel == null)
        {
            estiloPanel = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = 12,
                richText = true,
                wordWrap = true,
                padding = new RectOffset(8, 8, 6, 6)
            };
            estiloPanel.normal.textColor = Color.white;
        }

        string cabecera = $"<b>Q-LEARNING IA</b>  [{teclaPanel}]  turnos: {turnosEntrenados}  |  epsilon: {epsilon:0.00}  |  " +
                          $"estados: {tablaQ.Count}/{EstadoIA.NumEstados}  |  actualizaciones: {actualizaciones}  |  cola: {cola.Count}";
        string texto = cabecera + "\n" + string.Join("\n", registro);

        float ancho = 560f;
        GUIContent contenido = new GUIContent(texto);
        float alto = estiloPanel.CalcHeight(contenido, ancho);

        GUI.Box(new Rect(10f, Screen.height - alto - 10f, ancho, alto), contenido, estiloPanel);
    }
}
