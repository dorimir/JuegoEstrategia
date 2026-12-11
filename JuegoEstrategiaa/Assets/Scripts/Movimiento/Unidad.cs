using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class Unidad : MonoBehaviour
{
    //Todas las unidades
    public static List<Unidad> Todas = new List<Unidad>();

    //unidad seleccionada actualmente
    public static Unidad Seleccionada { get; private set; }

    private static HashSet<HexCelda> casillasResaltadas = new HashSet<HexCelda>();

    // Para no recalcular el resaltado de ataque cada frame
    private static Unidad unidadConRangoAtaque;
    private static HexCelda celdaConRangoAtaque;

    [Header("Propietario")]
    public int jugadorId = 0;
    public Propietario propietario = Propietario.Jugador;

    [Header("Pesos de Ruta / Influencia")]
    public float pesoMovimiento = 1f;
    public float pesoTropas = 4f;
    public float pesoEstructuras = 2f;

    [Header("Configuración")]
    [SerializeField] protected HexGridGenerator tablero;
    [SerializeField] private float velocidad = 3f;
    [SerializeField] private Vector2Int coordenadaInicial = Vector2Int.zero;

    [Header("Movimiento")]
    [Tooltip("Rango de movimiento: maximo de casillas por TURNO (cada casilla = 1, sin importar el terreno). " +
             "Se puede repartir en varios desplazamientos, pero no se renueva hasta el turno siguiente.")]
    public int rangoMovimientoCasillas = 2;

    [Tooltip("Puntos de movimiento por TURNO. Entrar en cada casilla gasta su coste para esta unidad " +
             "(ver CosteMovimientoEn). Se pueden repartir en varios desplazamientos hasta gastarlos.")]
    [SerializeField] private int puntosMovimiento = 3;

    /// <summary>Puntos de movimiento con los que empieza cada turno.</summary>
    public int PuntosMovimientoPorTurno => puntosMovimiento;

    [Tooltip("Si se queda sin puntos antes de la meta, no se para en una casilla con riesgo de tropas (0..1) " +
             "igual o mayor que este: retrocede por el camino hasta la ultima casilla segura.")]
    [Range(0f, 1f)] [SerializeField] private float umbralRiesgoParada = 0.5f;

    protected HexCelda celdaActual;
    protected bool enMovimiento;

    public HexCelda CeldaActual => celdaActual;
    public bool EnMovimiento => enMovimiento;
    public HexGridGenerator Tablero => tablero;
    public int Coste => coste;

    [Header("Terreno favorito)")]
    [SerializeField] private TipoTerreno terrenoFavorito = TipoTerreno.Llanura;

    [Header("Terreno penalizado")]
    [SerializeField] private TipoTerreno terrenoPenalizado = TipoTerreno.Montana;

    // Precio segun el poder de la unidad (recalcular si se cambian sus estadisticas):
    //   poder = 2*ataque + defensa + (rangoMovimiento - 2)/2 + (alcance - 1) + (si es Protector: defensaBase/5)
    //   coste = max(1, redondear(poder) - 4)
    // (-4 y no -2 desde que subieron ataque y defensa: asi con las monedas iniciales ya se puede comprar)
    [Header("Coste de la unidad")]
    [Tooltip("Ver la formula en el comentario de arriba: el precio sigue al poder de la unidad.")]
    [SerializeField] private int coste = 0;

    public enum TipoUnidad : int
    {
        Protector = 0,
        AltoAlcance = 1,
        AltoRangoMovimiento = 2
    }

    [Header("Tipo de unidad")]
    [Tooltip("Protector, Alto Alcance o Alto Rango de Movimiento (RM)")]
    [SerializeField] private TipoUnidad tipoUnidad = TipoUnidad.Protector;
    public TipoUnidad Tipo => tipoUnidad;

    // =====================================================================
    //  COMBATE ESTILO MAGIC
    //  puntosAtaque / puntosDefensa = Fuerza / Resistencia (el "3/4" de una carta)
    //  DanioMarcado = daño acumulado este turno. Muere si DanioMarcado >= Resistencia.
    // =====================================================================

    [Header("Fuerza (Ataque)")]
    [SerializeField] private int puntosAtaque = 2;

    [Header("Resistencia (Defensa)")]
    [SerializeField] public int puntosDefensa = 3;

    [Header("Influencia Táctica")]
    [Tooltip("Peso de influencia que proyecta esta tropa en el mapa de influencia")]
    [SerializeField] private int influenciaTropaActual;

    public int influenciaTropa => RecalcularInfluencia();

    /// <summary>
    /// Recalcula la influencia y la guarda en influenciaTropaActual (visible en el Inspector).
    /// En Play usa los valores efectivos (con bonos de terreno); en Editor usa los valores base
    /// para no crear un CombateManager en la escena al validar.
    /// </summary>
    public int RecalcularInfluencia()
    {
        int ataque, resistencia;
        if (Application.isPlaying)
        {
            ataque = CombateManager.CalcularAtaque(this);
            resistencia = CombateManager.CalcularResistencia(this);
        }
        else
        {
            ataque = puntosAtaque;
            resistencia = puntosDefensa;
        }

        // El alcance cuenta la mitad: amenaza una zona grande, pero son unidades fragiles
        int bonusAlcance = Mathf.Max(0, alcanceAtaque - 1) / 2;
        influenciaTropaActual = Mathf.Max(1, 2 * ataque + resistencia + bonusAlcance);
        return influenciaTropaActual;
    }

    // Se llama al cambiar valores en el Inspector: así el campo nunca se queda en 0
    protected virtual void OnValidate()
    {
        jugadorId = (propietario == Propietario.Jugador) ? 0 : 1;
        RecalcularInfluencia();
    }

    [Header("Debug / Temporal")]
    public bool esAtaque = false;

    public enum TipoAtaque : int
    {
        Rectas = 1,
        Diagonales = 2,
        Largo = 3
    }

    [Header("Alcance de Ataque (en casillas)")]
    [SerializeField] private int alcanceAtaque = 1;
    [Header("Tipo de Ataque")]
    [SerializeField] private TipoAtaque tipoAtaque = TipoAtaque.Rectas;

    // --- Acceso público a los datos de combate ---
    public int PuntosAtaque => puntosAtaque;
    public int AlcanceAtaque => alcanceAtaque;
    public TipoAtaque TipoAtaqueUnidad => tipoAtaque;
    public TipoTerreno TerrenoFavorito => terrenoFavorito;
    public TipoTerreno TerrenoPenalizado => terrenoPenalizado;

    /// <summary>Fuerza real ahora mismo (incluye bono de terreno favorito).</summary>
    public int AtaqueEfectivo => CombateManager.CalcularAtaque(this);
    /// <summary>Resistencia real ahora mismo (incluye bono de defensa del terreno).</summary>
    public int ResistenciaEfectiva => CombateManager.CalcularResistencia(this);

    /// <summary>Daño marcado este turno (se borra al final del turno, como en Magic).</summary>
    public int DanioMarcado { get; private set; }
    /// <summary>
    /// Regla "pasar junto a un enemigo": -1 de ataque por cada enemigo junto al que ha pasado este turno
    /// (la -1 de defensa se marca como 1 de daño). Se borra al final del turno con el daño.
    /// </summary>
    public int PenalizacionAtaque { get; private set; }
    public bool HaAtacado { get; private set; }
    public bool EstaMuerta { get; private set; }
    public bool EnAnimacion { get; private set; }

    // Eventos para que UI/efectos se enganchen sin acoplarse
    public event Action<int> OnDanioRecibido;
    public event Action OnMuerte;

    // Visual
    private SpriteRenderer[] renderers;
    private Color[] coloresOriginales;
    private Coroutine corrutinaFlash;

    //------------------FUNCIONES ------------------------------

    protected virtual void Awake()
    {
        Todas.Add(this);
        propietario = (jugadorId == 0) ? Propietario.Jugador : Propietario.IA;

        renderers = GetComponentsInChildren<SpriteRenderer>(true);
        coloresOriginales = new Color[renderers.Length];
        for (int i = 0; i < renderers.Length; i++)
        {
            coloresOriginales[i] = renderers[i].color;
        }
    }

    // Para elegir donde aparece una unidad creada desde un cuartel.
    // Hay que llamarla justo despues de crearla (antes de que se ejecute Start).
    public void EstablecerCoordenadaInicial(Vector2Int coordenada)
    {
        coordenadaInicial = coordenada;

        // Ocupar la casilla YA (no esperar a Start, que va un frame tarde):
        // asi EnCelda() la ve enseguida y nadie la encuentra sin casilla.
        if (tablero == null) tablero = FindObjectOfType<HexGridGenerator>();
        if (tablero != null && tablero.ObtenerMapaCeldas().TryGetValue(coordenada, out HexCelda celda))
        {
            celdaActual = celda;
        }
    }

    protected virtual void OnDestroy()
    {
        Todas.Remove(this);
        if (Seleccionada == this) Deseleccionar();
        enMovimiento = false;
    }

    protected IEnumerator Start()
    {
        if (tablero == null) tablero = FindFirstObjectByType<HexGridGenerator>();

        while (tablero == null || tablero.ObtenerMapaCeldas().Count == 0)
        {
            yield return null;
        }

        Dictionary<Vector2Int, HexCelda> mapa = tablero.ObtenerMapaCeldas();

        if (mapa.TryGetValue(coordenadaInicial, out celdaActual))
        {
            transform.position = celdaActual.transform.position + Vector3.back;
        }
        else
        {
            foreach (var kvp in mapa)
            {
                celdaActual = kvp.Value;
                coordenadaInicial = kvp.Key;
                break;
            }
            if (celdaActual != null) transform.position = celdaActual.transform.position + Vector3.back;
        }

        // Ya tiene casilla: calcular la influencia con los bonos de terreno
        RecalcularInfluencia();
    }

    // ---------- Gestión de Selección y Resaltado ----------

    public static void SeleccionarUnidad(Unidad unidad)
    {
        LimpiarResaltadoRango();
        Seleccionada = unidad;

        if (unidad == null) return;

        // Según la fase se enseña el rango de movimiento o el de ataque
        if (TurnManager.Instancia == null || TurnManager.Instancia.FaseActual == FaseTurno.Movimiento)
        {
            unidad.MostrarRangoMovimiento();
        }
        else if (TurnManager.Instancia.FaseActual == FaseTurno.Ataque)
        {
            unidad.MostrarRangoAtaque();
        }
    }

    public static void Deseleccionar()
    {
        LimpiarResaltadoRango();
        Seleccionada = null;
    }

    /// <summary>
    /// Resalta todos los destinos que puede elegir: las casillas dentro de su RANGO de movimiento.
    /// Puede que no le lleguen los puntos para terminar el viaje: entonces se para donde se le acaben.
    /// </summary>
    public void MostrarRangoMovimiento()
    {
        if (tablero == null || celdaActual == null) return;
        if (PuntosDisponibles() <= 0) return;   // sin puntos no puede empezar ningun viaje

        casillasResaltadas = CasillasEnRango();

        foreach (HexCelda celda in casillasResaltadas)
        {
            if (celda != celdaActual)
            {
                celda.EstablecerEnRango(true);
            }
        }
    }

    // ---------- Puntos de movimiento ----------

    /// <summary>Valor imposible de pagar: agua o casilla inexistente.</summary>
    public const int CosteIntransitable = int.MaxValue;

    /// <summary>
    /// Puntos que gasta ESTA unidad al entrar en la casilla:
    /// coste del terreno (minimo 1), -1 en su terreno favorito (minimo 1), +1 en su terreno penalizado.
    /// Ejemplo: llanura 1, bosque 2, montana 3 (+1 si es su penalizado = 4).
    /// </summary>
    public int CosteMovimientoEn(HexCelda celda)
    {
        // Agua y cuarteles: no se puede entrar ni pasar por encima
        if (celda == null || celda.costeMovimiento >= 999 || celda.terreno == TipoTerreno.Cuartel) return CosteIntransitable;

        int coste = Mathf.Max(1, celda.costeMovimiento);
        if (celda.terreno == terrenoFavorito) coste = Mathf.Max(1, coste - 1);
        else if (celda.terreno == terrenoPenalizado) coste += 1;
        return coste;
    }

    /// <summary>Puntos que gasta en recorrer el camino (la casilla de salida no cuesta).</summary>
    public int CosteCamino(List<HexCelda> camino)
    {
        if (camino == null) return 0;
        int total = 0;
        for (int i = 1; i < camino.Count; i++) total += CosteMovimientoEn(camino[i]);
        return total;
    }

    /// <summary>
    /// Puntos de movimiento que le quedan en este turno. Si ya ha recorrido todas las casillas de su rango,
    /// devuelve 0: no puede moverse mas aunque le queden puntos.
    /// </summary>
    public int PuntosDisponibles()
    {
        if (CasillasDisponibles() <= 0) return 0;
        return TurnManager.Instancia != null ? TurnManager.Instancia.PuntosMovimientoRestantes(this) : puntosMovimiento;
    }

    /// <summary>Casillas que aun puede recorrer en este turno (su rango de movimiento menos las ya recorridas).</summary>
    public int CasillasDisponibles()
    {
        return TurnManager.Instancia != null ? TurnManager.Instancia.CasillasMovimientoRestantes(this) : rangoMovimientoCasillas;
    }

    /// <summary>
    /// Tramo del camino que puede recorrer en ESTE desplazamiento: avanza casilla a casilla y se para
    /// en cuanto llega a su rango de casillas o ya no puede pagar la siguiente (aunque no sea la meta).
    /// </summary>
    public List<HexCelda> TramoQuePuedeRecorrer(List<HexCelda> camino)
    {
        List<HexCelda> tramo = new List<HexCelda>();
        if (camino == null || camino.Count == 0) return tramo;

        int puntos = PuntosDisponibles();
        tramo.Add(camino[0]);
        for (int i = 1; i < camino.Count; i++)
        {
            if (i > CasillasDisponibles()) break;            // casillas del turno agotadas (rango)
            int coste = CosteMovimientoEn(camino[i]);
            if (coste > puntos) break;                        // puntos del turno agotados
            puntos -= coste;
            tramo.Add(camino[i]);
        }

        // No puede terminar encima de otra unidad: retrocede hasta la ultima casilla libre
        while (tramo.Count > 1 && EnCelda(tramo[tramo.Count - 1]) != null) tramo.RemoveAt(tramo.Count - 1);

        // Se queda sin puntos antes de la meta: no se para en zona del enemigo
        bool llegaALaMeta = tramo[tramo.Count - 1] == camino[camino.Count - 1];
        if (!llegaALaMeta) RecortarHastaParadaSegura(tramo);
        return tramo;
    }

    /// <summary>
    /// Deja el tramo terminando en la casilla MAS LEJANA que sea una parada segura: riesgo de tropas (mapa de
    /// influencia, 0..1, sin contar su propia influencia) menor que umbralRiesgoParada Y ningun enemigo al lado.
    /// Si ninguna lo es, termina en la menos peligrosa del tramo (primero sin enemigos al lado; puede ser quedarse donde esta).
    /// </summary>
    private float PeligroParada(InfluenceMapManager influencia, HexCelda celda)
    {
        return influencia.RiesgoTropasPara(this, celda) + EnemigosVecinos(celda, jugadorId).Count;
    }

    private void RecortarHastaParadaSegura(List<HexCelda> tramo)
    {
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        if (influencia == null || tramo.Count < 2) return;

        int fin = -1;
        for (int i = tramo.Count - 1; i >= 1; i--)
        {
            if (EnCelda(tramo[i]) != null) continue;
            if (influencia.RiesgoTropasPara(this, tramo[i]) < umbralRiesgoParada
                && EnemigosVecinos(tramo[i], jugadorId).Count == 0) { fin = i; break; }
        }

        if (fin < 0)
        {
            // Todo el tramo es peligroso: la parada con menos peligro (0 = no moverse).
            // Cada enemigo al lado cuenta como 1 de riesgo extra, asi se prefiere una casilla sin enemigos al lado.
            fin = 0;
            float menor = PeligroParada(influencia, tramo[0]);
            for (int i = 1; i < tramo.Count; i++)
            {
                if (EnCelda(tramo[i]) != null) continue;
                float r = PeligroParada(influencia, tramo[i]);
                if (r < menor) { menor = r; fin = i; }
            }
        }

        if (fin < tramo.Count - 1)
        {
            Debug.Log($"[Movimiento] {name} no llega a la meta: se para en ({tramo[fin].q}, {tramo[fin].r}) " +
                      "para no quedarse en zona del enemigo.");
            tramo.RemoveRange(fin + 1, tramo.Count - fin - 1);
        }
    }

    /// <summary>
    /// Destinos que puede ELEGIR en este desplazamiento: casillas libres a las que hay camino dentro de las
    /// casillas que le quedan este turno (sin atravesar agua ni otras unidades). No mira los puntos: el viaje puede empezar
    /// aunque no le lleguen, y la unidad se para donde se le acaben (como un coche sin gasolina).
    /// </summary>
    public HashSet<HexCelda> CasillasEnRango()
    {
        if (tablero == null) tablero = FindFirstObjectByType<HexGridGenerator>();
        if (tablero == null || celdaActual == null) return new HashSet<HexCelda>();

        HashSet<HexCelda> destinos = new HashSet<HexCelda>();
        var rutas = DijkstraHex.CalcularMapaRutas(celdaActual, tablero.ObtenerMapaCeldas(), this,
            ignorarUnidades: false, bloquearTodasUnidades: true, maxPasos: CasillasDisponibles());
        foreach (HexCelda c in rutas.Keys)
        {
            // No se puede terminar el movimiento sobre un cuartel (se puede pasar por encima)
            if (c != celdaActual && EnCelda(c) == null && c.terreno != TipoTerreno.Cuartel) destinos.Add(c);
        }
        return destinos;
    }

    /// <summary>
    /// Casillas donde puede TERMINAR este desplazamiento: dentro de su rango de casillas y pagables
    /// con los puntos que le quedan (sin atravesar agua ni otras unidades). La usan la IA y la campana.
    /// </summary>
    public HashSet<HexCelda> CasillasAlcanzables()
    {
        if (tablero == null) tablero = FindFirstObjectByType<HexGridGenerator>();
        if (tablero == null || celdaActual == null) return new HashSet<HexCelda>();
        HashSet<HexCelda> alcanzables = new HashSet<HexCelda>(DijkstraHex.ObtenerCasillasAlcanzablesTurno(this, tablero.ObtenerMapaCeldas()));
        alcanzables.RemoveWhere(c => c.terreno == TipoTerreno.Cuartel); // no se puede terminar sobre un cuartel
        return alcanzables;
    }

    /// <summary>
    /// Resalta todas las casillas a las que llega el ataque según alcance y patrón de ataque de la unidad.
    /// Se puede llamar cada frame: solo recalcula si cambia la unidad o su casilla.
    /// </summary>
    public void MostrarRangoAtaque()
    {
        if (tablero == null || celdaActual == null) return;

        if (unidadConRangoAtaque == this && celdaConRangoAtaque == celdaActual && casillasResaltadas.Count > 0)
        {
            return;
        }

        LimpiarResaltadoRango();

        casillasResaltadas = HexGridUtils.ObtenerCasillasEnRango(
            celdaActual, alcanceAtaque, tablero.ObtenerMapaCeldas(), attacking: true, tipoAtaque: tipoAtaque
        );
        casillasResaltadas.Remove(celdaActual);

        foreach (HexCelda celda in casillasResaltadas)
        {
            if (celda != null)
            {
                celda.EstablecerEnRango(true);
            }
        }

        unidadConRangoAtaque = this;
        celdaConRangoAtaque = celdaActual;
    }

    public static void LimpiarResaltadoRango()
    {
        foreach (HexCelda celda in casillasResaltadas)
        {
            if (celda != null)
            {
                celda.EstablecerEnRango(false);
            }
        }
        casillasResaltadas.Clear();
        unidadConRangoAtaque = null;
        celdaConRangoAtaque = null;
    }

    // ---------- Utilidades Estáticas ----------

    public static Unidad EnCelda(HexCelda celda)
    {
        foreach (Unidad u in Todas)
        {
            if (u.celdaActual == celda) return u;
        }
        return null;
    }

    public static bool HayAlguienMoviendose()
    {
        foreach (Unidad u in Todas)
        {
            if (u.enMovimiento) return true;
        }
        return false;
    }

    /// <summary>Borra el daño marcado de TODAS las unidades (final de turno, como en Magic).</summary>
    public static void LimpiarDanioTodas()
    {
        foreach (Unidad u in Todas)
        {
            if (u == null) continue;
            u.DanioMarcado = 0;
            u.PenalizacionAtaque = 0;
        }
    }

    public virtual void NuevoTurno()
    {
        HaAtacado = false;

        LimiteMovimiento limite = GetComponent<LimiteMovimiento>();
        if (limite != null) limite.Reiniciar();
    }

    protected bool EsMiTurno()
    {
        return TurnManager.Instancia == null || TurnManager.Instancia.JugadorActual == jugadorId;
    }

    // ---------- Combate ----------

    /// <summary>¿Está la casilla dentro del alcance y patrón de ataque de esta unidad?</summary>
    public bool EstaEnAlcance(HexCelda destino)
    {
        if (celdaActual == null || destino == null || destino == celdaActual) return false;
        if (tablero == null) tablero = FindFirstObjectByType<HexGridGenerator>();
        if (tablero == null) return false;

        HashSet<HexCelda> enRango = HexGridUtils.ObtenerCasillasEnRango(
            celdaActual, alcanceAtaque, tablero.ObtenerMapaCeldas(), attacking: true, tipoAtaque: tipoAtaque
        );
        return enRango.Contains(destino);
    }

    /// <summary>Enemigo, vivo, en alcance y esta unidad aún no ha atacado este turno.</summary>
    public bool PuedeAtacar(Unidad objetivo)
    {
        if (objetivo == null || objetivo == this) return false;
        if (EstaMuerta || objetivo.EstaMuerta) return false;
        if (HaAtacado) return false;
        if (objetivo.jugadorId == jugadorId) return false;
        if (AtaqueEfectivo <= 0) return false;   // regla "pasar junto a un enemigo": con ataque 0 no puede atacar
        return EstaEnAlcance(objetivo.celdaActual);
    }

    public void MarcarComoAtacado()
    {
        HaAtacado = true;
    }

    /// <summary>
    /// Marca daño. NO comprueba la muerte aquí: se hace después con DebeMorir()/Morir()
    /// para que el daño de un combate sea simultáneo.
    /// </summary>
    public void RecibirDanio(int cantidad)
    {
        if (EstaMuerta || cantidad <= 0) return;

        DanioMarcado += cantidad;
        OnDanioRecibido?.Invoke(cantidad);

        if (gameObject.activeInHierarchy)
        {
            if (corrutinaFlash != null) StopCoroutine(corrutinaFlash);
            corrutinaFlash = StartCoroutine(RutinaFlash());
        }
    }

    public bool DebeMorir()
    {
        return !EstaMuerta && DanioMarcado > 0 && DanioMarcado >= ResistenciaEfectiva;
    }

    /// <summary>
    /// La unidad sale del juego inmediatamente (libera casilla, sale de Todas,
    /// actualiza influencia) y se desvanece antes de destruirse.
    /// </summary>
    public void Morir()
    {
        if (EstaMuerta) return;
        EstaMuerta = true;
        enMovimiento = false;

        Todas.Remove(this);
        if (Seleccionada == this) Deseleccionar();

        OnMuerte?.Invoke();

        if (InfluenceMapManager.Instancia != null)
        {
            InfluenceMapManager.Instancia.ActualizarTodosLosMapas();
        }

        if (gameObject.activeInHierarchy)
        {
            StartCoroutine(RutinaMuerte());
        }
        else
        {
            Destroy(gameObject);
        }
    }

    // ---------- Animaciones de combate ----------

    /// <summary>Se lanza hacia el objetivo, llama a alImpactar y vuelve a su sitio.</summary>
    public IEnumerator AnimarEmbestida(Unidad objetivo, Action alImpactar)
    {
        EnAnimacion = true;

        Vector3 inicio = transform.position;

        if (objetivo != null)
        {
            Vector3 destino = Vector3.Lerp(inicio, objetivo.transform.position, 0.6f);
            destino.z = inicio.z;

            const float duracionIda = 0.15f;
            float t = 0f;
            while (t < duracionIda)
            {
                t += Time.deltaTime;
                transform.position = Vector3.Lerp(inicio, destino, t / duracionIda);
                yield return null;
            }

            alImpactar?.Invoke();

            const float duracionVuelta = 0.2f;
            t = 0f;
            while (t < duracionVuelta)
            {
                t += Time.deltaTime;
                transform.position = Vector3.Lerp(destino, inicio, t / duracionVuelta);
                yield return null;
            }
        }
        else
        {
            alImpactar?.Invoke();
        }

        transform.position = inicio;
        EnAnimacion = false;
    }

    private IEnumerator RutinaFlash()
    {
        const float duracion = 0.35f;
        float t = 0f;

        while (t < duracion)
        {
            t += Time.deltaTime;
            float k = t / duracion;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] == null) continue;
                Color o = coloresOriginales[i];
                Color c = Color.Lerp(new Color(1f, 0.15f, 0.15f, o.a), o, k);
                renderers[i].color = c;
            }
            yield return null;
        }

        RestaurarColores();
        corrutinaFlash = null;
    }

    private void RestaurarColores()
    {
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] != null) renderers[i].color = coloresOriginales[i];
        }
    }

    private IEnumerator RutinaMuerte()
    {
        if (corrutinaFlash != null)
        {
            StopCoroutine(corrutinaFlash);
            corrutinaFlash = null;
        }

        const float duracion = 0.6f;
        float t = 0f;
        Vector3 escalaInicial = transform.localScale;

        while (t < duracion)
        {
            t += Time.deltaTime;
            float k = t / duracion;

            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] == null) continue;
                Color o = coloresOriginales[i];
                renderers[i].color = new Color(o.r, o.g * (1f - k), o.b * (1f - k), o.a * (1f - k));
            }
            transform.localScale = escalaInicial * (1f - 0.3f * k);
            yield return null;
        }

        Destroy(gameObject);
    }

    // ---------- Movimiento ----------

    public void IrHacia(HexCelda destino)
    {
        if (enMovimiento) return;
        if (EstaMuerta) return;
        if (TurnManager.Instancia != null && TurnManager.Instancia.TurnoDeIA) return;
        // Solo se puede mover en la fase de movimiento
        if (TurnManager.Instancia != null && TurnManager.Instancia.FaseActual != FaseTurno.Movimiento) return;
        if (!EsMiTurno()) return;
        if (destino == null || destino == celdaActual) return;
        if (EnCelda(destino) != null) return;

        if (!CasillasEnRango().Contains(destino))
        {
            Debug.LogWarning($"[Unidad] ({destino.q}, {destino.r}) esta fuera del rango de {name} " +
                             $"(le quedan {CasillasDisponibles()} de {rangoMovimientoCasillas} casillas este turno).");
            return;
        }

        List<HexCelda> camino = CaminoParcialHacia(destino);
        if (camino.Count < 2)
        {
            Debug.LogWarning($"[Unidad] {name} no puede avanzar hacia ({destino.q}, {destino.r}): " +
                             $"le quedan {PuntosDisponibles()} puntos o no hay camino.");
            return;
        }

        LimpiarResaltadoRango();
        MoverPorCamino(camino);
    }

    /// <summary>
    /// A* planea el camino COMPLETO hasta la meta dentro de su rango de casillas (coste de terreno de esta
    /// unidad + riesgo del mapa de influencia, asi rodea las zonas del enemigo) y devuelve el tramo que puede
    /// pagar con sus puntos. Si no le llegan a la meta, empieza el viaje igual y se para donde se le acaben.
    /// </summary>
    public List<HexCelda> CaminoParcialHacia(HexCelda destino)
    {
        if (tablero == null) tablero = FindFirstObjectByType<HexGridGenerator>();
        if (tablero == null || celdaActual == null || destino == null) return new List<HexCelda>();

        List<HexCelda> camino = AEstrella.BuscarCamino(celdaActual, destino, tablero.ObtenerMapaCeldas(), jugadorId,
            esAtaque: esAtaque, pesoEstructuras: pesoEstructuras, pesoMovimiento: pesoMovimiento, pesoTropas: pesoTropas,
            unidad: this, maxPasos: CasillasDisponibles());
        return TramoQuePuedeRecorrer(camino);
    }

    public bool MoverPorCamino(List<HexCelda> camino)
    {
        if (enMovimiento || camino == null || camino.Count < 2) return false;

        // Red de seguridad: si el camino acaba en un cuartel, la unidad se para en la casilla anterior
        while (camino.Count >= 2 && camino[camino.Count - 1].terreno == TipoTerreno.Cuartel)
        {
            camino = camino.GetRange(0, camino.Count - 1);
        }
        if (camino.Count < 2) return false;

        StartCoroutine(RecorrerCamino(camino));
        return true;
    }

    // ---------- Regla: pasar junto a un enemigo debilita ----------

    /// <summary>Enemigos vivos de 'bando' que estan junto a (a distancia 1 de) la casilla.</summary>
    public static List<Unidad> EnemigosVecinos(HexCelda celda, int bando)
    {
        List<Unidad> vecinos = new List<Unidad>();
        if (celda == null) return vecinos;
        Vector2Int c = new Vector2Int(celda.q, celda.r);
        foreach (Unidad u in Todas)
        {
            if (u == null || u.EstaMuerta || u.jugadorId == bando || u.celdaActual == null) continue;
            if (HexGridUtils.CalcularDistanciaHex(c, new Vector2Int(u.celdaActual.q, u.celdaActual.r)) == 1) vecinos.Add(u);
        }
        return vecinos;
    }

    /// <summary>
    /// Al pasar por una casilla (no la de destino): cada enemigo NUEVO a su lado le quita -1 de ataque y -1 de defensa
    /// (la defensa como 1 de daño, asi muere con la regla de siempre). Devuelve true si ha muerto.
    /// </summary>
    private bool AplicarPasoJuntoAEnemigos(HexCelda celda, HashSet<Unidad> yaMePenalizaron)
    {
        foreach (Unidad enemigo in EnemigosVecinos(celda, jugadorId))
        {
            if (!yaMePenalizaron.Add(enemigo)) continue;
            PenalizacionAtaque++;
            RecibirDanio(1);
            Debug.Log($"[Regla] {name} pasa junto a {enemigo.name}: -1 de ataque y -1 de defensa " +
                      $"(ataque {AtaqueEfectivo}, vida {Mathf.Max(0, ResistenciaEfectiva - DanioMarcado)}).");
        }

        if (DebeMorir())
        {
            Debug.Log($"[Regla] {name} muere al pasar junto a enemigos (defensa a 0).");
            Morir();
            return true;
        }
        return false;
    }

    /// <summary>Puntos gastados en el ultimo desplazamiento (TurnManager los descuenta).</summary>
    public int PuntosUltimoMovimiento { get; private set; }
    /// <summary>Casillas recorridas en el ultimo desplazamiento (TurnManager las descuenta del rango del turno).</summary>
    public int CasillasUltimoMovimiento { get; private set; }

    protected IEnumerator RecorrerCamino(List<HexCelda> camino)
    {
        enMovimiento = true;
        PuntosUltimoMovimiento = CosteCamino(camino);
        CasillasUltimoMovimiento = camino.Count - 1;
        HashSet<Unidad> yaMePenalizaron = new HashSet<Unidad>();   // cada enemigo cuenta una sola vez por movimiento

        for (int i = 0; i < camino.Count; i++)
        {
            HexCelda celda = camino[i];
            Vector3 objetivo = celda.transform.position + Vector3.back;
            while (transform.position != objetivo)
            {
                transform.position = Vector3.MoveTowards(transform.position, objetivo, velocidad * Time.deltaTime);
                yield return null;
            }
            celdaActual = celda;

            // Solo cuentan las casillas por las que PASA: ni la de salida ni la de destino
            // (pararse junto a un enemigo para atacarlo no penaliza; pasar de largo junto a el, si)
            if (i > 0 && i < camino.Count - 1 && AplicarPasoJuntoAEnemigos(celda, yaMePenalizaron))
            {
                yield break;   // ha muerto por el camino (defensa a 0)
            }
        }

        enMovimiento = false;
        Deseleccionar();

        // La casilla cambió: el terreno puede dar otros bonos
        RecalcularInfluencia();

        if (InfluenceMapManager.Instancia != null)
        {
            InfluenceMapManager.Instancia.ActualizarTodosLosMapas();
        }
    }
}
