using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// =========================================================================
//  IA POR UNIDAD (nivel TACTICO) - Utility AI
//
//  La IA global (BTAIGlobal, arbol de comportamiento) le da a cada unidad una ORDEN y un DESTINO.
//  Esta IA decide COMO cumplirla:
//    - Movimiento: puntua cada casilla alcanzable este turno (Dijkstra) con varias consideraciones
//      NORMALIZADAS (0..1), las combina con los pesos de la orden y va a la mejor (A*).
//    - Ataque: puntua cada enemigo atacable (tambien 0..1) y declara el mejor si supera un umbral.
//    - Informe: al final deja el estado de su mision (en proceso / exito / fallo) para la IA global.
//
//  Coordinacion entre unidades (orden Atacar): el dano que las unidades anteriores ya PLANEAN hacer
//  a cada enemigo se comparte en la pizarra (danioPlaneado), para no mandar a varias a rematar al
//  mismo enemigo que ya va a morir (overkill).
// =========================================================================

/// <summary>Estado de la mision de una unidad, tal como se lo devuelve a la IA global.</summary>
public enum EstadoMision { SinMision, EnProceso, Exito, Fallo }

/// <summary>Informe de mision: que orden tenia, hacia donde, como va y por que.</summary>
public struct InformeMision
{
    public UtilityAIUnidad.OrdenTactica orden;
    public HexCelda destino;
    public EstadoMision estado;
    public string motivo;
}

[RequireComponent(typeof(Unidad))]
public class UtilityAIUnidad : MonoBehaviour
{
    public enum OrdenTactica
    {
        Ninguna,
        DefenderEstructuras,
        DefenderTropas,
        Atacar,
        CapturarBanderas,
        AvanzarBanderaCentral
    }

    /// <summary>Pesos de las 4 consideraciones del movimiento (se normalizan para que sumen 1).</summary>
    [System.Serializable]
    public struct PesosMovimiento
    {
        [Tooltip("Acercarse al destino de la orden.")] public float cercania;
        [Tooltip("Acabar en una casilla donde el enemigo no pueda hacer mucho dano.")] public float seguridad;
        [Tooltip("Bonus de defensa del terreno.")] public float cobertura;
        [Tooltip("Lo propio de la orden (pisar la bandera, estar junto al aliado, tener un enemigo a tiro...).")] public float tactico;

        public PesosMovimiento(float cercania, float seguridad, float cobertura, float tactico)
        {
            this.cercania = cercania; this.seguridad = seguridad; this.cobertura = cobertura; this.tactico = tactico;
        }
    }

    [Header("Pesos del movimiento por orden (Utility AI)")]
    [SerializeField] private PesosMovimiento pesosAtacar = new PesosMovimiento(0.25f, 0.20f, 0.10f, 0.45f);
    [SerializeField] private PesosMovimiento pesosDefenderEstructuras = new PesosMovimiento(0.25f, 0.25f, 0.15f, 0.35f);
    [SerializeField] private PesosMovimiento pesosDefenderTropas = new PesosMovimiento(0.30f, 0.20f, 0.10f, 0.40f);
    [SerializeField] private PesosMovimiento pesosCapturar = new PesosMovimiento(0.40f, 0.20f, 0.05f, 0.35f);
    [SerializeField] private PesosMovimiento pesosAvanzar = new PesosMovimiento(0.45f, 0.25f, 0.10f, 0.20f);

    [Tooltip("Por debajo de esta fraccion de vida la unidad esta herida: el peso de la seguridad se duplica.")]
    [Range(0f, 1f)] [SerializeField] private float umbralHerida = 0.35f;

    [Header("Ataque (Utility AI)")]
    [Tooltip("Utilidad minima (0..1) para que la unidad decida atacar.")]
    [Range(0f, 1f)] [SerializeField] private float umbralAtaque = 0.25f;
    [Tooltip("Si va a morir en el contraataque, solo ataca si mata y su valor no supera este multiplo del valor del enemigo.")]
    [Range(0f, 4f)] [SerializeField] private float agresividad = 1.8f;

    private Unidad unidad;
    private OrdenTactica ordenActual = OrdenTactica.Ninguna;
    private HexCelda objetivoEstrategico;
    private Unidad objetivoPlaneado;      // enemigo al que esta unidad planeo atacar al terminar de moverse
    private InformeMision informe;

    /// <summary>El estado de la mision de esta unidad, que lee la IA global.</summary>
    public InformeMision Informe => informe;

    private void Awake()
    {
        unidad = GetComponent<Unidad>();
    }

    /// <summary>
    /// Recibe la orden y el destino asignados por BTAIGlobal. Se llama para TODAS las unidades cada
    /// turno (Ninguna si el arbol no le dio orden), asi nunca se queda una orden vieja.
    /// </summary>
    public void AsignarOrden(OrdenTactica orden, HexCelda destino)
    {
        ordenActual = orden;
        objetivoEstrategico = destino;
        objetivoPlaneado = null;
        informe = new InformeMision
        {
            orden = orden,
            destino = destino,
            estado = orden == OrdenTactica.Ninguna ? EstadoMision.SinMision : EstadoMision.EnProceso,
            motivo = orden == OrdenTactica.Ninguna ? "sin orden" : "orden recibida"
        };
    }

    // =========================================================================
    // 1. MOVIMIENTO (Utility AI)
    // =========================================================================

    /// <param name="danioEnemigo">Dano que el enemigo puede hacer en cada casilla (Dijkstra, calculado una vez por la IA global).</param>
    /// <param name="danioPlaneado">Pizarra compartida: dano que mis unidades ya planean hacer a cada enemigo este turno.</param>
    public IEnumerator EjecutarTurnoMovimiento(
        Dictionary<Vector2Int, HexCelda> mapa,
        Dictionary<HexCelda, int> danioEnemigo,
        Dictionary<Unidad, int> danioPlaneado)
    {
        if (unidad == null || unidad.EstaMuerta || unidad.EnMovimiento || unidad.CeldaActual == null) yield break;
        if (ordenActual == OrdenTactica.Ninguna) yield break;

        // Coste (puntos de movimiento) de cada casilla hasta el destino de la orden
        Dictionary<HexCelda, InfoRutaHex> rutasObjetivo = objetivoEstrategico != null
            ? DijkstraHex.CalcularMapaRutas(objetivoEstrategico, mapa, unidad, ignorarUnidades: true)
            : null;

        if (rutasObjetivo != null && !rutasObjetivo.ContainsKey(unidad.CeldaActual))
        {
            Informar(EstadoMision.Fallo, "no hay camino hasta el destino");
            Debug.Log($"<color=cyan>[IA Tropa - {unidad.name}]</color> Orden: {ordenActual} -> sin camino al destino, se queda.");
            yield break;
        }
        int costeAntes = Coste(rutasObjetivo, unidad.CeldaActual);

        // 1. Casillas candidatas: la actual y las alcanzables este turno (Dijkstra), solo si tienen camino al destino
        List<HexCelda> candidatas = new List<HexCelda> { unidad.CeldaActual };
        if (unidad.PuntosDisponibles() > 0)
        {
            foreach (HexCelda c in DijkstraHex.ObtenerCasillasAlcanzablesTurno(unidad, mapa))
            {
                if (c == null || candidatas.Contains(c)) continue;
                if (rutasObjetivo != null && !rutasObjetivo.ContainsKey(c)) continue;
                candidatas.Add(c);
            }
        }

        // 2. Para normalizar la cercania: coste minimo y maximo entre las candidatas
        int costeMin = int.MaxValue, costeMax = int.MinValue;
        if (rutasObjetivo != null)
        {
            foreach (HexCelda c in candidatas)
            {
                int coste = rutasObjetivo[c].puntos;
                costeMin = Mathf.Min(costeMin, coste);
                costeMax = Mathf.Max(costeMax, coste);
            }
        }

        // 3. Pesos de la orden (si esta herida, la seguridad pesa el doble) normalizados a suma 1
        PesosMovimiento w = PesosNormalizados();

        // 4. Puntuar cada casilla y quedarse con la mejor (a igualdad, la actual: no moverse sin motivo)
        HexCelda mejorCasilla = unidad.CeldaActual;
        float mejorUtilidad = float.MinValue;
        Vector4 mejoresFactores = Vector4.zero;

        foreach (HexCelda celda in candidatas)
        {
            Vector4 f = Consideraciones(celda, rutasObjetivo, costeMin, costeMax, danioEnemigo, danioPlaneado, mapa);
            float utilidad = w.cercania * f.x + w.seguridad * f.y + w.cobertura * f.z + w.tactico * f.w;
            if (utilidad > mejorUtilidad + 0.0001f)
            {
                mejorUtilidad = utilidad;
                mejorCasilla = celda;
                mejoresFactores = f;
            }
        }

        string factores = $"cercania {mejoresFactores.x:0.00}, seguridad {mejoresFactores.y:0.00}, cobertura {mejoresFactores.z:0.00}, tactico {mejoresFactores.w:0.00}";

        // 5. Moverse (A* con los puntos del turno; si no, el camino de Dijkstra)
        if (mejorCasilla == unidad.CeldaActual)
        {
            Debug.Log($"<color=cyan>[IA Tropa - {unidad.name}]</color> Orden: {ordenActual} -> mantiene posicion en ({mejorCasilla.q},{mejorCasilla.r}) (utilidad {mejorUtilidad:0.00}: {factores}).");
        }
        else
        {
            List<HexCelda> camino = unidad.CaminoParcialHacia(mejorCasilla);
            if (camino == null || camino.Count < 2)
            {
                Dictionary<HexCelda, InfoRutaHex> rutas = DijkstraHex.RutasAlcanzablesTurno(unidad, mapa);
                camino = DijkstraHex.ReconstruirCamino(unidad.CeldaActual, mejorCasilla, rutas);
            }

            if (camino != null && camino.Count >= 2 && unidad.MoverPorCamino(camino))
            {
                Debug.Log($"<color=cyan>[IA Tropa - {unidad.name}]</color> Orden: {ordenActual} -> va a ({mejorCasilla.q},{mejorCasilla.r}) (utilidad {mejorUtilidad:0.00}: {factores}).");

                // Cámara sigue y hace zoom sobre la tropa de la IA mientras se mueve
                if (CamaraControl.Instancia != null)
                    CamaraControl.Instancia.SeguirUnidadIA(unidad.transform);

                while (unidad.EnMovimiento) yield return null;

                if (CamaraControl.Instancia != null)
                    CamaraControl.Instancia.DetenerSeguimientoIA();
            }
        }

        // 6. Desde donde ha quedado, apunta en la pizarra a quien piensa atacar (para que las siguientes no lo repitan)
        PlanearAtaque(danioPlaneado);

        // 7. Informe de la mision tras moverse
        EvaluarMision(rutasObjetivo, costeAntes);
    }

    /// <summary>
    /// Las 4 consideraciones de una casilla, cada una normalizada a 0..1:
    /// x = cercania al destino, y = seguridad, z = cobertura del terreno, w = valor tactico segun la orden.
    /// </summary>
    private Vector4 Consideraciones(
        HexCelda celda,
        Dictionary<HexCelda, InfoRutaHex> rutasObjetivo, int costeMin, int costeMax,
        Dictionary<HexCelda, int> danioEnemigo,
        Dictionary<Unidad, int> danioPlaneado,
        Dictionary<Vector2Int, HexCelda> mapa)
    {
        // Cercania: 1 en la candidata mas cercana al destino, 0 en la mas lejana (min-max)
        float cercania = 0.5f;
        if (rutasObjetivo != null)
            cercania = costeMax == costeMin ? 1f : (float)(costeMax - rutasObjetivo[celda].puntos) / (costeMax - costeMin);

        // Seguridad: 1 - (dano que puede recibir alli / vida que le queda)
        int danio = 0;
        if (danioEnemigo != null) danioEnemigo.TryGetValue(celda, out danio);
        float seguridad = 1f - Mathf.Clamp01((float)danio / VidaRestante(unidad));

        // Cobertura: bonus de defensa del terreno sobre el maximo que cuenta en combate
        int tope = CombateManager.Instancia != null ? Mathf.Max(1, CombateManager.Instancia.topeBonoDefensaTerreno) : 2;
        float cobertura = Mathf.Clamp01((float)Mathf.Min(celda.bonusDefensa, tope) / tope);

        // Tactico: depende de la orden. Enemigos a tiro con la regla REAL de ataque (alcance + patron)
        HashSet<HexCelda> aTiro = HexGridUtils.ObtenerCasillasEnRango(
            celda, unidad.AlcanceAtaque, mapa, attacking: true, tipoAtaque: unidad.TipoAtaqueUnidad);
        ContarEnemigos(celda, aTiro, danioPlaneado, out int libres, out int cubiertos, out bool adyacente);
        int dist = objetivoEstrategico != null ? DistanciaHex(celda, objetivoEstrategico) : 0;

        float tactico = 0f;
        switch (ordenActual)
        {
            case OrdenTactica.Atacar:
                // 1 si tiene a tiro un enemigo que nadie va a matar ya; 0.2 si solo tiene a tiro enemigos ya "cubiertos"
                tactico = libres > 0 ? 1f : (cubiertos > 0 ? 0.2f : 0f);
                // AltoAlcance: mejor disparar desde lejos que pegarse al enemigo
                if (unidad.Tipo == Unidad.TipoUnidad.AltoAlcance && adyacente) tactico *= 0.5f;
                break;

            case OrdenTactica.DefenderEstructuras:
                tactico = celda == objetivoEstrategico ? 1f : (dist <= 2 ? 0.7f : 0f);
                // El Protector, ademas, prefiere ponerse delante para bloquear
                if (unidad.Tipo == Unidad.TipoUnidad.Protector && libres > 0) tactico = Mathf.Min(1f, tactico + 0.3f);
                break;

            case OrdenTactica.DefenderTropas:
                tactico = dist == 1 ? 1f : (dist == 2 ? 0.4f : 0f);
                break;

            case OrdenTactica.CapturarBanderas:
            case OrdenTactica.AvanzarBanderaCentral:
                if (celda == objetivoEstrategico) tactico = 1f;
                else if (libres > 0 && FraccionVida() > 0.5f) tactico = 0.3f;   // hostigar de camino, si esta sana
                break;
        }

        return new Vector4(cercania, seguridad, cobertura, tactico);
    }

    /// <summary>Pesos de la orden actual; si la unidad esta herida, la seguridad pesa el doble. Siempre suman 1.</summary>
    private PesosMovimiento PesosNormalizados()
    {
        PesosMovimiento p;
        switch (ordenActual)
        {
            case OrdenTactica.Atacar: p = pesosAtacar; break;
            case OrdenTactica.DefenderEstructuras: p = pesosDefenderEstructuras; break;
            case OrdenTactica.DefenderTropas: p = pesosDefenderTropas; break;
            case OrdenTactica.CapturarBanderas: p = pesosCapturar; break;
            default: p = pesosAvanzar; break;
        }
        if (FraccionVida() < umbralHerida) p.seguridad *= 2f;

        float suma = p.cercania + p.seguridad + p.cobertura + p.tactico;
        if (suma <= 0f) return new PesosMovimiento(0.25f, 0.25f, 0.25f, 0.25f);
        return new PesosMovimiento(p.cercania / suma, p.seguridad / suma, p.cobertura / suma, p.tactico / suma);
    }

    /// <summary>
    /// Tras moverse: elige el enemigo que atacaria desde su casilla y suma su ataque en la pizarra
    /// (danioPlaneado), para que las unidades que se mueven despues no vayan a por el mismo si ya muere.
    /// </summary>
    private void PlanearAtaque(Dictionary<Unidad, int> danioPlaneado)
    {
        objetivoPlaneado = MejorObjetivoDeAtaque(danioPlaneado, out _, out _);
        if (objetivoPlaneado == null || danioPlaneado == null) return;

        danioPlaneado.TryGetValue(objetivoPlaneado, out int previo);
        danioPlaneado[objetivoPlaneado] = previo + CombateManager.CalcularAtaque(unidad);
        Debug.Log($"<color=cyan>[IA Tropa - {unidad.name}]</color> planea atacar a {objetivoPlaneado.name} (dano planeado sobre el: {danioPlaneado[objetivoPlaneado]}).");
    }

    // =========================================================================
    // 2. ATAQUE (Utility AI)
    // =========================================================================

    public void EjecutarTurnoAtaque()
    {
        if (unidad == null || unidad.EstaMuerta || unidad.CeldaActual == null || unidad.HaAtacado) return;
        if (TurnManager.Instancia == null || TurnManager.Instancia.TieneAtaqueDeclarado(unidad)) return;

        Unidad objetivo = MejorObjetivoDeAtaque(null, out float utilidad, out bool habiaEnemigos);

        if (objetivo != null)
        {
            // Cámara enfoca y hace zoom en el punto medio del combate
            if (CamaraControl.Instancia != null)
            {
                Vector3 puntoCombate = (unidad.transform.position + objetivo.transform.position) * 0.5f;
                CamaraControl.Instancia.EnfocarAccionIA(puntoCombate);
            }

            Debug.Log($"<color=orange>[IA Tropa - {unidad.name}]</color> Orden: {ordenActual} -> ataca a {objetivo.name} (utilidad {utilidad:0.00}).");
            TurnManager.Instancia.DeclararAtaque(unidad, objetivo);
            if (ordenActual == OrdenTactica.Atacar) Informar(EstadoMision.Exito, $"ataca a {objetivo.name}");
        }
        else if (ordenActual == OrdenTactica.Atacar && habiaEnemigos)
        {
            Informar(EstadoMision.Fallo, "tenia enemigos a tiro pero atacar no compensaba");
        }
    }

    /// <summary>
    /// El enemigo atacable (desde la casilla actual) con mayor utilidad, o null si ninguno pasa el umbral.
    /// utilidad = 0.35 matar + 0.20 valor del enemigo + 0.30 seguridad propia + 0.15 objetivo de la mision (todo 0..1).
    /// Cuenta el dano que otros aliados ya han declarado (y, en movimiento, el que planean) sobre cada enemigo.
    /// </summary>
    private Unidad MejorObjetivoDeAtaque(Dictionary<Unidad, int> danioPlaneado, out float mejorUtilidad, out bool habiaEnemigos)
    {
        Unidad mejor = null;
        mejorUtilidad = umbralAtaque;
        habiaEnemigos = false;

        float valorPropio = CombateManager.CalcularAtaque(unidad) + CombateManager.CalcularResistencia(unidad);
        float multAgresividad = (ordenActual == OrdenTactica.Atacar || ordenActual == OrdenTactica.DefenderEstructuras)
            ? agresividad
            : agresividad * 0.65f;

        foreach (Unidad enemigo in Unidad.Todas)
        {
            if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == unidad.jugadorId) continue;
            if (!unidad.PuedeAtacar(enemigo)) continue;
            habiaEnemigos = true;

            // Coordinacion (sugerencia del profesor): no gastar el ataque en un enemigo que ya va a morir
            int danioAliados = DanioYaDeclaradoSobre(enemigo) + Planeado(danioPlaneado, enemigo);
            int resistenciaEnemigo = Mathf.Max(1, CombateManager.CalcularResistencia(enemigo));
            if (enemigo.DanioMarcado + danioAliados >= resistenciaEnemigo) continue;

            ResultadoCombate sim = CombateManager.Simular(unidad, enemigo, danioAliados, 0);
            float valorEnemigo = CombateManager.CalcularAtaque(enemigo) + resistenciaEnemigo;

            // Si muere en el contraataque, solo vale la pena si mata y no pierde mas de lo que gana
            if (sim.atacanteMuere && !(sim.defensorMuere && valorPropio <= valorEnemigo * multAgresividad)) continue;

            int vidaEnemigo = Mathf.Max(1, resistenciaEnemigo - enemigo.DanioMarcado - danioAliados);
            float matar = sim.defensorMuere ? 1f : 0.6f * Mathf.Clamp01((float)sim.ataqueAtacante / vidaEnemigo);
            float valor = valorEnemigo / Mathf.Max(1f, valorEnemigo + valorPropio);
            float seguridad = sim.atacanteMuere ? 0f : 1f - Mathf.Clamp01((float)sim.ataqueDefensor / VidaRestante(unidad));
            float mision = (enemigo == objetivoPlaneado || enemigo.CeldaActual == objetivoEstrategico) ? 1f : 0f;

            float utilidad = 0.35f * matar + 0.20f * valor + 0.30f * seguridad + 0.15f * mision;
            if (utilidad > mejorUtilidad)
            {
                mejorUtilidad = utilidad;
                mejor = enemigo;
            }
        }
        return mejor;
    }

    // =========================================================================
    // 3. INFORME DE LA MISION (para la IA global)
    // =========================================================================

    /// <summary>
    /// Estado tras moverse: EXITO si ya cumple la orden; FALLO si se ha alejado del destino;
    /// EN PROCESO si sigue de camino (o, con Atacar, hasta ver si ataca en la fase de ataque).
    /// </summary>
    private void EvaluarMision(Dictionary<HexCelda, InfoRutaHex> rutasObjetivo, int costeAntes)
    {
        if (unidad == null || unidad.EstaMuerta || unidad.CeldaActual == null) return;
        int dist = objetivoEstrategico != null ? DistanciaHex(unidad.CeldaActual, objetivoEstrategico) : 0;

        bool cumplida;
        switch (ordenActual)
        {
            case OrdenTactica.CapturarBanderas:
            case OrdenTactica.AvanzarBanderaCentral: cumplida = unidad.CeldaActual == objetivoEstrategico; break;
            case OrdenTactica.DefenderEstructuras: cumplida = dist <= 2; break;
            case OrdenTactica.DefenderTropas: cumplida = dist <= 1; break;
            default: cumplida = false; break;   // Atacar: se decide en la fase de ataque
        }

        if (cumplida) Informar(EstadoMision.Exito, "en su puesto");
        else if (Coste(rutasObjetivo, unidad.CeldaActual) > costeAntes) Informar(EstadoMision.Fallo, "se ha alejado del destino");
        else Informar(EstadoMision.EnProceso, "de camino");
    }

    private void Informar(EstadoMision estado, string motivo)
    {
        informe.orden = ordenActual;
        informe.destino = objetivoEstrategico;
        informe.estado = estado;
        informe.motivo = motivo;
    }

    // ---------------- Utilidades internas ----------------

    /// <summary>
    /// Enemigos que tendria a tiro desde 'celda': 'libres' = que nadie va a matar ya; 'cubiertos' = que ya
    /// tienen dano (marcado + planeado) suficiente para morir. 'adyacente' = alguno esta pegado a la casilla.
    /// </summary>
    private void ContarEnemigos(HexCelda celda, HashSet<HexCelda> aTiro, Dictionary<Unidad, int> danioPlaneado,
                                out int libres, out int cubiertos, out bool adyacente)
    {
        libres = 0; cubiertos = 0; adyacente = false;
        foreach (Unidad enemigo in Unidad.Todas)
        {
            if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == unidad.jugadorId || enemigo.CeldaActual == null) continue;
            if (DistanciaHex(celda, enemigo.CeldaActual) == 1) adyacente = true;
            if (enemigo.CeldaActual == celda || !aTiro.Contains(enemigo.CeldaActual)) continue;

            int resistencia = CombateManager.CalcularResistencia(enemigo);
            if (enemigo.DanioMarcado + Planeado(danioPlaneado, enemigo) >= resistencia) cubiertos++;
            else libres++;
        }
    }

    private int DanioYaDeclaradoSobre(Unidad objetivo)
    {
        int total = 0;
        foreach (DeclaracionAtaque d in TurnManager.Instancia.AtaquesDeclarados)
        {
            if (d.Objetivo == objetivo && d.Atacante != unidad)
                total += CombateManager.CalcularAtaque(d.Atacante);
        }
        return total;
    }

    /// <summary>Dano planeado por OTRAS unidades sobre 'enemigo' (descuenta el de esta, si lo apunto ella).</summary>
    private int Planeado(Dictionary<Unidad, int> danioPlaneado, Unidad enemigo)
    {
        if (danioPlaneado == null || !danioPlaneado.TryGetValue(enemigo, out int d)) return 0;
        if (enemigo == objetivoPlaneado) d -= CombateManager.CalcularAtaque(unidad);
        return Mathf.Max(0, d);
    }

    private static int VidaRestante(Unidad u)
    {
        return Mathf.Max(1, CombateManager.CalcularResistencia(u) - u.DanioMarcado);
    }

    private float FraccionVida()
    {
        return (float)VidaRestante(unidad) / Mathf.Max(1, CombateManager.CalcularResistencia(unidad));
    }

    private static int Coste(Dictionary<HexCelda, InfoRutaHex> rutas, HexCelda celda)
    {
        if (rutas == null || celda == null || !rutas.TryGetValue(celda, out InfoRutaHex info)) return 0;
        return info.puntos;
    }

    private static int DistanciaHex(HexCelda a, HexCelda b)
    {
        return HexGridUtils.CalcularDistanciaHex(new Vector2Int(a.q, a.r), new Vector2Int(b.q, b.r));
    }
}