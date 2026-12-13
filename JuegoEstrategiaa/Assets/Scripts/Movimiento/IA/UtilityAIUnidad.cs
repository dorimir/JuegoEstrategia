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
//    - Ataque: SOLO ataca si el enemigo muere este turno (con su ataque y el de sus aliados), porque el
//      dano se borra al final de cada turno: un ataque que no mata no sirve de nada. Entre los que mueren,
//      puntua cada uno (0..1) y declara el mejor si supera un umbral.
//    - Informe: al final deja el estado de su mision (en proceso / exito / fallo) para la IA global.
//
//  Cada TIPO de unidad tiene su PERFIL de pesos (Inspector), asi cada tipo se comporta distinto.
//  En el movimiento hay un VETO: nunca elige una casilla donde moriria si tiene otra donde no.
//  Si le sobran puntos, hace mas desplazamientos (mientras la nueva casilla mejore).
//  Puede CAMBIAR DE OBJETIVO: si va a capturar/avanzar y tiene cerca una bandera propia amenazada,
//  compara las utilidades y puede pasar a defenderla (lo dice en su informe para la IA global).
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
    /// <summary>La unidad cambio de objetivo por su cuenta (orden = la nueva; ordenRecibida = la que le dio el arbol).</summary>
    public bool cambioObjetivo;
    public UtilityAIUnidad.OrdenTactica ordenRecibida;
    public HexCelda destinoRecibido;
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
        Avanzar                // hacia la bandera central o hacia el frente (el destino lo da el arbol)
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

    /// <summary>Pesos de las 4 consideraciones del ataque (se normalizan para que sumen 1).</summary>
    [System.Serializable]
    public struct PesosAtaque
    {
        [Tooltip("Matar al enemigo (o cuanto dano le hace).")] public float matar;
        [Tooltip("Lo que vale el enemigo (ataque + resistencia) frente a lo que valgo yo.")] public float valor;
        [Tooltip("No recibir mucho dano en el contraataque.")] public float seguridad;
        [Tooltip("Es el enemigo de mi mision (o el que planee atacar al moverme).")] public float mision;

        public PesosAtaque(float matar, float valor, float seguridad, float mision)
        {
            this.matar = matar; this.valor = valor; this.seguridad = seguridad; this.mision = mision;
        }
    }

    /// <summary>
    /// PERFIL de un tipo de unidad: sus pesos para cada orden, para el ataque y su caracter.
    /// Cada tipo tiene el suyo, asi se comportan de forma distinta (sugerencia del profesor).
    /// </summary>
    [System.Serializable]
    public class PerfilUtilidad
    {
        [Header("Movimiento: pesos por orden")]
        public PesosMovimiento atacar;
        public PesosMovimiento defenderEstructuras;
        public PesosMovimiento defenderTropas;
        public PesosMovimiento capturar;
        public PesosMovimiento avanzar;

        [Header("Ataque")]
        public PesosAtaque ataque;
        [Tooltip("Utilidad minima (0..1) para que la unidad decida atacar.")]
        [Range(0f, 1f)] public float umbralAtaque;
        [Tooltip("Si va a morir en el contraataque, solo ataca si mata y su valor no supera este multiplo del valor del enemigo.")]
        [Range(0f, 4f)] public float agresividad;

        [Header("Cambiar de objetivo")]
        [Tooltip("Cuanto le importa una bandera propia amenazada (0..1). Se multiplica por el riesgo de la bandera; " +
                 "si supera lo que vale seguir con su orden, la unidad cambia a defenderla.")]
        [Range(0f, 1f)] public float reaccionDefensa;
    }

    [Header("Perfiles por tipo de unidad (Utility AI)")]
    [Tooltip("Alto rango de movimiento: rapida, va a por los objetivos (mas cercania y tactico) y es agresiva.")]
    [SerializeField] private PerfilUtilidad perfilAltoMovimiento = new PerfilUtilidad
    {
        atacar = new PesosMovimiento(0.25f, 0.15f, 0.10f, 0.50f),
        defenderEstructuras = new PesosMovimiento(0.30f, 0.20f, 0.10f, 0.40f),
        defenderTropas = new PesosMovimiento(0.35f, 0.15f, 0.10f, 0.40f),
        capturar = new PesosMovimiento(0.45f, 0.15f, 0.05f, 0.35f),
        avanzar = new PesosMovimiento(0.50f, 0.20f, 0.10f, 0.20f),
        ataque = new PesosAtaque(0.40f, 0.20f, 0.25f, 0.15f),
        umbralAtaque = 0.25f,
        agresividad = 2.0f,
        reaccionDefensa = 0.7f
    };

    [Tooltip("Alto alcance: fragil, prefiere casillas seguras y con cobertura y no arriesga en el ataque.")]
    [SerializeField] private PerfilUtilidad perfilAltoAlcance = new PerfilUtilidad
    {
        atacar = new PesosMovimiento(0.15f, 0.35f, 0.15f, 0.35f),
        defenderEstructuras = new PesosMovimiento(0.20f, 0.35f, 0.15f, 0.30f),
        defenderTropas = new PesosMovimiento(0.25f, 0.30f, 0.15f, 0.30f),
        capturar = new PesosMovimiento(0.35f, 0.30f, 0.10f, 0.25f),
        avanzar = new PesosMovimiento(0.45f, 0.25f, 0.15f, 0.15f),
        ataque = new PesosAtaque(0.30f, 0.20f, 0.40f, 0.10f),
        umbralAtaque = 0.30f,
        agresividad = 1.2f,
        reaccionDefensa = 0.9f
    };

    [Tooltip("Protector: aguanta, busca terreno con defensa y estar con sus aliados; es el que mas reacciona para defender.")]
    [SerializeField] private PerfilUtilidad perfilProtector = new PerfilUtilidad
    {
        atacar = new PesosMovimiento(0.25f, 0.15f, 0.20f, 0.40f),
        defenderEstructuras = new PesosMovimiento(0.20f, 0.15f, 0.25f, 0.40f),
        defenderTropas = new PesosMovimiento(0.25f, 0.10f, 0.20f, 0.45f),
        capturar = new PesosMovimiento(0.40f, 0.15f, 0.15f, 0.30f),
        avanzar = new PesosMovimiento(0.40f, 0.20f, 0.20f, 0.20f),
        ataque = new PesosAtaque(0.30f, 0.20f, 0.35f, 0.15f),
        umbralAtaque = 0.25f,
        agresividad = 1.5f,
        reaccionDefensa = 1.0f
    };

    [Header("Comun a todos los tipos")]
    [Tooltip("Maximo de desplazamientos por turno (si le sobran puntos de movimiento, sigue moviendose).")]
    [Range(1, 5)] [SerializeField] private int maxDesplazamientos = 3;
    [Tooltip("Para hacer otro desplazamiento, la nueva casilla tiene que mejorar la utilidad al menos esto.")]
    [Range(0f, 0.5f)] [SerializeField] private float mejoraMinimaParaSeguir = 0.05f;
    [Tooltip("Lo que vale seguir con su orden (0..1), para compararlo con defender una bandera propia amenazada.")]
    [Range(0f, 1f)] [SerializeField] private float valorSeguirCapturando = 0.5f;
    [Range(0f, 1f)] [SerializeField] private float valorSeguirAvanzando = 0.35f;
    [Tooltip("Una bandera propia esta 'cerca' si la unidad puede ponerse a esta distancia de ella este turno.")]
    [SerializeField] private int radioDefensaBandera = 2;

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
            motivo = orden == OrdenTactica.Ninguna ? "sin orden" : "orden recibida",
            cambioObjetivo = false,
            ordenRecibida = orden,
            destinoRecibido = destino
        };
    }

    /// <summary>El perfil de pesos de su tipo de unidad.</summary>
    private PerfilUtilidad Perfil
    {
        get
        {
            switch (unidad.Tipo)
            {
                case Unidad.TipoUnidad.AltoAlcance: return perfilAltoAlcance;
                case Unidad.TipoUnidad.Protector: return perfilProtector;
                default: return perfilAltoMovimiento;
            }
        }
    }

    // =========================================================================
    // 1. MOVIMIENTO (Utility AI)
    // =========================================================================

    /// <param name="danioEnemigo">Dano que el enemigo puede hacer en cada casilla (Dijkstra, calculado una vez por la IA global).</param>
    /// <param name="danioPlaneado">Pizarra compartida: dano que mis unidades ya planean hacer a cada enemigo este turno.</param>
    /// <param name="banderasAmenazadas">Banderas mias en peligro que aun no tienen defensor, con su prioridad (riesgo x valor). Puede ser null.</param>
    public IEnumerator EjecutarTurnoMovimiento(
        Dictionary<Vector2Int, HexCelda> mapa,
        Dictionary<HexCelda, int> danioEnemigo,
        Dictionary<Unidad, int> danioPlaneado,
        Dictionary<HexCelda, float> banderasAmenazadas = null)
    {
        if (unidad == null || unidad.EstaMuerta || unidad.EnMovimiento || unidad.CeldaActual == null) yield break;
        if (ordenActual == OrdenTactica.Ninguna) yield break;

        // 0. Mirar alrededor: si hay una bandera mia amenazada cerca, quiza compense mas defenderla que seguir con la orden
        PensarCambioDeObjetivo(mapa, banderasAmenazadas);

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

        // Rango de la cercania (coste minimo y maximo), fijado en el primer desplazamiento y usado en todos los del turno:
        // asi cada casilla tiene la misma utilidad en todo el turno y no puede ir a una casilla y volver a la de antes
        int costeMin = int.MaxValue, costeMax = int.MinValue;

        // Varios desplazamientos: mientras le queden puntos y la nueva casilla mejore lo bastante (no desperdicia puntos)
        for (int paso = 0; paso < maxDesplazamientos; paso++)
        {
            if (unidad == null || unidad.EstaMuerta || unidad.CeldaActual == null) yield break;
            if (paso > 0 && (unidad.PuntosDisponibles() <= 0 || MisionCumplida())) break;

            HexCelda mejorCasilla = ElegirCasilla(mapa, rutasObjetivo, danioEnemigo, danioPlaneado, ref costeMin, ref costeMax,
                out float mejorUtilidad, out float utilidadQuedarse, out string factores);

            bool merece = mejorCasilla != unidad.CeldaActual
                && (paso == 0 || mejorUtilidad >= utilidadQuedarse + mejoraMinimaParaSeguir)
                && (paso == 0 || Coste(rutasObjetivo, mejorCasilla) <= Coste(rutasObjetivo, unidad.CeldaActual));   // no deshacer lo andado

            if (!merece)
            {
                if (paso == 0)
                    Debug.Log($"<color=cyan>[IA Tropa - {unidad.name}]</color> Orden: {ordenActual} -> mantiene posicion en ({unidad.CeldaActual.q},{unidad.CeldaActual.r}) (utilidad {utilidadQuedarse:0.00}).");
                break;
            }

            string queDesplazamiento = paso == 0 ? "va a" : $"desplazamiento {paso + 1}: va a";
            bool seMovio = false;
            yield return Desplazarse(mejorCasilla, mapa, ok => seMovio = ok);
            if (!seMovio) break;
            Debug.Log($"<color=cyan>[IA Tropa - {unidad.name}]</color> Orden: {ordenActual} -> {queDesplazamiento} ({mejorCasilla.q},{mejorCasilla.r}) (utilidad {mejorUtilidad:0.00}: {factores}). Le quedan {unidad.PuntosDisponibles()} puntos.");
        }

        // 6. Desde donde ha quedado, apunta en la pizarra a quien piensa atacar (para que las siguientes no lo repitan)
        PlanearAtaque(danioPlaneado);

        // 7. Informe de la mision tras moverse
        EvaluarMision(rutasObjetivo, costeAntes);
    }

    /// <summary>
    /// Puntua la casilla actual y las alcanzables (Dijkstra) y devuelve la mejor.
    /// VETO: una casilla donde moriria (seguridad 0) queda por debajo de cualquier casilla donde sobrevive;
    /// solo se elige si TODAS son mortales (entonces, la menos mala).
    /// </summary>
    private HexCelda ElegirCasilla(
        Dictionary<Vector2Int, HexCelda> mapa,
        Dictionary<HexCelda, InfoRutaHex> rutasObjetivo,
        Dictionary<HexCelda, int> danioEnemigo,
        Dictionary<Unidad, int> danioPlaneado,
        ref int costeMin, ref int costeMax,
        out float mejorUtilidad, out float utilidadQuedarse, out string factores)
    {
        // 1. Casillas candidatas: la actual y las alcanzables con los puntos que le quedan, solo si tienen camino al destino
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

        // 2. Para normalizar la cercania: coste minimo y maximo entre las candidatas del PRIMER desplazamiento
        //    (en los siguientes se mantiene, para que las utilidades no cambien a mitad de turno)
        if (rutasObjetivo != null && costeMin == int.MaxValue)
        {
            foreach (HexCelda c in candidatas)
            {
                int coste = rutasObjetivo[c].puntos;
                costeMin = Mathf.Min(costeMin, coste);
                costeMax = Mathf.Max(costeMax, coste);
            }
        }

        // 3. Pesos de la orden segun su tipo, normalizados a suma 1
        PesosMovimiento w = PesosNormalizados();

        // 4. Puntuar cada casilla y quedarse con la mejor (a igualdad, la actual: no moverse sin motivo)
        HexCelda mejorCasilla = unidad.CeldaActual;
        mejorUtilidad = float.MinValue;
        utilidadQuedarse = 0f;
        Vector4 mejoresFactores = Vector4.zero;

        foreach (HexCelda celda in candidatas)
        {
            Vector4 f = Consideraciones(celda, rutasObjetivo, costeMin, costeMax, danioEnemigo, danioPlaneado, mapa);
            float utilidad = w.cercania * f.x + w.seguridad * f.y + w.cobertura * f.z + w.tactico * f.w;
            if (f.y <= 0f) utilidad -= 1f;   // veto: moriria aqui (las utilidades normales van de 0 a 1)

            if (celda == unidad.CeldaActual) utilidadQuedarse = utilidad;
            if (utilidad > mejorUtilidad + 0.0001f)
            {
                mejorUtilidad = utilidad;
                mejorCasilla = celda;
                mejoresFactores = f;
            }
        }

        factores = $"cercania {mejoresFactores.x:0.00}, seguridad {mejoresFactores.y:0.00}, cobertura {mejoresFactores.z:0.00}, tactico {mejoresFactores.w:0.00}"
                   + (mejoresFactores.y <= 0f ? " - todas las casillas son mortales, elige la menos mala" : "");
        return mejorCasilla;
    }

    /// <summary>Un desplazamiento hasta 'destino' (A* con su rango; si no, el camino de Dijkstra). Avisa si se ha movido.</summary>
    private IEnumerator Desplazarse(HexCelda destino, Dictionary<Vector2Int, HexCelda> mapa, System.Action<bool> alTerminar)
    {
        List<HexCelda> camino = unidad.CaminoParcialHacia(destino);
        if (camino == null || camino.Count < 2)
        {
            Dictionary<HexCelda, InfoRutaHex> rutas = DijkstraHex.RutasAlcanzablesTurno(unidad, mapa);
            camino = DijkstraHex.ReconstruirCamino(unidad.CeldaActual, destino, rutas);
        }

        if (camino == null || camino.Count < 2 || !unidad.MoverPorCamino(camino))
        {
            alTerminar(false);
            yield break;
        }

        // Cámara sigue y hace zoom sobre la tropa de la IA mientras se mueve
        if (CamaraControl.Instancia != null)
            CamaraControl.Instancia.SeguirUnidadIA(unidad.transform);

        while (unidad.EnMovimiento) yield return null;
        yield return null;   // un frame para que TurnManager descuente los puntos gastados

        if (CamaraControl.Instancia != null)
            CamaraControl.Instancia.DetenerSeguimientoIA();

        alTerminar(true);
    }

    // =========================================================================
    // 1b. CAMBIAR DE OBJETIVO segun el entorno
    // =========================================================================

    /// <summary>
    /// Si la unidad va a capturar o a avanzar y tiene cerca una bandera propia amenazada (sin defensor),
    /// compara: utilidad de defenderla = riesgo x valor de la bandera (central = 2) x reaccionDefensa (de su tipo)
    ///           utilidad de seguir   = valorSeguirCapturando / valorSeguirAvanzando.
    /// Si defender gana, cambia a DefenderEstructuras y lo dice en su informe (la IA global lo lee en la pizarra).
    /// </summary>
    private void PensarCambioDeObjetivo(Dictionary<Vector2Int, HexCelda> mapa, Dictionary<HexCelda, float> banderasAmenazadas)
    {
        if (banderasAmenazadas == null || banderasAmenazadas.Count == 0) return;
        if (ordenActual != OrdenTactica.CapturarBanderas && ordenActual != OrdenTactica.Avanzar) return;

        float valorSeguir = ordenActual == OrdenTactica.CapturarBanderas ? valorSeguirCapturando : valorSeguirAvanzando;
        List<HexCelda> alcanzables = DijkstraHex.ObtenerCasillasAlcanzablesTurno(unidad, mapa);
        alcanzables.Add(unidad.CeldaActual);

        HexCelda mejorBandera = null;
        float mejorUtilidad = valorSeguir;
        foreach (var kv in banderasAmenazadas)
        {
            HexCelda bandera = kv.Key;
            if (bandera == null) continue;

            bool llega = false;
            foreach (HexCelda c in alcanzables)
            {
                if (c != null && DistanciaHex(c, bandera) <= radioDefensaBandera) { llega = true; break; }
            }
            if (!llega) continue;

            // kv.Value = prioridad de la bandera = riesgo x valor (la central vale 2)
            float utilidad = kv.Value * Perfil.reaccionDefensa;
            if (utilidad > mejorUtilidad) { mejorUtilidad = utilidad; mejorBandera = bandera; }
        }
        if (mejorBandera == null) return;

        Debug.Log($"<color=cyan>[IA Tropa - {unidad.name}]</color> cambia de objetivo: {ordenActual} -> DefenderEstructuras " +
                  $"(bandera propia amenazada en ({mejorBandera.q},{mejorBandera.r}); utilidad defender {mejorUtilidad:0.00} > seguir {valorSeguir:0.00}).");
        ordenActual = OrdenTactica.DefenderEstructuras;
        objetivoEstrategico = mejorBandera;
        informe.cambioObjetivo = true;
        Informar(EstadoMision.EnProceso, "cambia de objetivo: defiende una bandera propia amenazada");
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
            cercania = costeMax == costeMin ? 1f : Mathf.Clamp01((float)(costeMax - rutasObjetivo[celda].puntos) / (costeMax - costeMin));

        // Seguridad: 1 - (dano que puede recibir alli / vida que le queda)
        int danio = 0;
        if (danioEnemigo != null) danioEnemigo.TryGetValue(celda, out danio);
        // Regla "pasar junto a un enemigo": solo penaliza al PASAR; pararse en una casilla junto a enemigos no
        // (A* ya intenta que el camino no pase junto a otros), asi que la seguridad no resta nada por eso.
        // La vida es la que tendria EN ESA casilla (su bono de defensa), no en la que esta ahora
        int vida = VidaRestante(unidad, celda);
        float seguridad = 1f - Mathf.Clamp01((float)danio / vida);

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
            case OrdenTactica.Avanzar:
                if (celda == objetivoEstrategico) tactico = 1f;
                else if (libres > 0) tactico = 0.3f;   // hostigar de camino
                break;
        }

        return new Vector4(cercania, seguridad, cobertura, tactico);
    }

    /// <summary>Pesos de la orden actual SEGUN SU TIPO. Siempre suman 1.</summary>
    private PesosMovimiento PesosNormalizados()
    {
        PerfilUtilidad perfil = Perfil;
        PesosMovimiento p;
        switch (ordenActual)
        {
            case OrdenTactica.Atacar: p = perfil.atacar; break;
            case OrdenTactica.DefenderEstructuras: p = perfil.defenderEstructuras; break;
            case OrdenTactica.DefenderTropas: p = perfil.defenderTropas; break;
            case OrdenTactica.CapturarBanderas: p = perfil.capturar; break;
            default: p = perfil.avanzar; break;
        }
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

        Unidad objetivo = MejorObjetivoDeAtaque(null, out float utilidad, out bool habiaEnemigos, soloSiMuere: true);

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
        else
        {
            // No ataca: borra su plan, para que los aliados que deciden despues no cuenten con su dano
            objetivoPlaneado = null;
            if (ordenActual == OrdenTactica.Atacar && habiaEnemigos)
                Informar(EstadoMision.Fallo, "tenia enemigos a tiro pero ninguno moria este turno");
        }
    }

    /// <summary>
    /// El enemigo atacable (desde la casilla actual) con mayor utilidad, o null si ninguno pasa el umbral.
    /// utilidad = suma ponderada de matar, valor del enemigo, seguridad propia y objetivo de la mision (todo 0..1),
    /// con los pesos de ataque del perfil de su tipo (en el Inspector).
    /// Cuenta el dano que otros aliados ya han declarado (y, en movimiento, el que planean) sobre cada enemigo.
    /// soloSiMuere (fase de ataque): descarta los enemigos que NO mueren este turno, contando el dano declarado
    /// y el de los aliados que planearon atacarle y aun no han declarado (asi dos unidades pueden matarlo juntas).
    /// El dano se borra al final del turno: un ataque que no mata no sirve de nada.
    /// En movimiento (planear) no se exige: el primero que planea no sabe aun si otro se unira.
    /// </summary>
    private Unidad MejorObjetivoDeAtaque(Dictionary<Unidad, int> danioPlaneado, out float mejorUtilidad, out bool habiaEnemigos,
        bool soloSiMuere = false)
    {
        PerfilUtilidad perfil = Perfil;
        PesosAtaque w = PesosAtaqueNormalizados(perfil.ataque);
        Unidad mejor = null;
        mejorUtilidad = perfil.umbralAtaque;
        habiaEnemigos = false;

        float valorPropio = CombateManager.CalcularAtaque(unidad) + CombateManager.CalcularResistencia(unidad);
        float multAgresividad = (ordenActual == OrdenTactica.Atacar || ordenActual == OrdenTactica.DefenderEstructuras)
            ? perfil.agresividad
            : perfil.agresividad * 0.65f;

        foreach (Unidad enemigo in Unidad.Todas)
        {
            if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == unidad.jugadorId) continue;
            if (!unidad.PuedeAtacar(enemigo)) continue;
            habiaEnemigos = true;

            // Coordinacion (sugerencia del profesor): no gastar el ataque en un enemigo que ya va a morir.
            // En la fase de ataque, si moriria en el contraataque, solo cuenta el dano YA DECLARADO (nunca muere
            // contando con un plan); si sobrevive, cuenta tambien los planes de aliados que tambien sobreviven.
            int declarado = DanioYaDeclaradoSobre(enemigo);
            bool moririaAtacando = CombateManager.Simular(unidad, enemigo).atacanteMuere;
            int danioAliados = declarado
                + (soloSiMuere ? (moririaAtacando ? 0 : DanioPlaneadoSinDeclarar(enemigo)) : Planeado(danioPlaneado, enemigo));
            int resistenciaEnemigo = Mathf.Max(1, CombateManager.CalcularResistencia(enemigo));
            if (enemigo.DanioMarcado + danioAliados >= resistenciaEnemigo) continue;

            ResultadoCombate sim = CombateManager.Simular(unidad, enemigo, danioAliados, 0);
            float valorEnemigo = CombateManager.CalcularAtaque(enemigo) + resistenciaEnemigo;

            // Si muere en el contraataque, solo vale la pena si mata y no pierde mas de lo que gana
            if (sim.atacanteMuere && !(sim.defensorMuere && valorPropio <= valorEnemigo * multAgresividad)) continue;

            // Un ataque que no mata no sirve: el dano se borra al final del turno
            if (soloSiMuere && !sim.defensorMuere) continue;

            int vidaEnemigo = Mathf.Max(1, resistenciaEnemigo - enemigo.DanioMarcado - danioAliados);
            float matar = sim.defensorMuere ? 1f : 0.6f * Mathf.Clamp01((float)sim.ataqueAtacante / vidaEnemigo);
            float valor = valorEnemigo / Mathf.Max(1f, valorEnemigo + valorPropio);
            float seguridad = sim.atacanteMuere ? 0f : 1f - Mathf.Clamp01((float)sim.ataqueDefensor / VidaRestante(unidad));
            float mision = (enemigo == objetivoPlaneado || enemigo.CeldaActual == objetivoEstrategico) ? 1f : 0f;

            float utilidad = w.matar * matar + w.valor * valor + w.seguridad * seguridad + w.mision * mision;
            // Un aliado ya ha atacado a este enemigo contando conmigo: remato primero (si no, su ataque no serviria)
            if (soloSiMuere && declarado > 0 && enemigo == objetivoPlaneado) utilidad += 1f;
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

        if (MisionCumplida()) Informar(EstadoMision.Exito, "en su puesto");
        else if (Coste(rutasObjetivo, unidad.CeldaActual) > costeAntes) Informar(EstadoMision.Fallo, "se ha alejado del destino");
        else Informar(EstadoMision.EnProceso, "de camino");
    }

    /// <summary>¿Ya cumple la orden desde donde esta? (Atacar se decide en la fase de ataque.)</summary>
    private bool MisionCumplida()
    {
        if (unidad == null || unidad.CeldaActual == null) return false;
        int dist = objetivoEstrategico != null ? DistanciaHex(unidad.CeldaActual, objetivoEstrategico) : 0;
        switch (ordenActual)
        {
            case OrdenTactica.CapturarBanderas: return unidad.CeldaActual == objetivoEstrategico;
            case OrdenTactica.Avanzar:
                // En su destino; o al lado, si otra unidad ya lo ocupa (el frente o el centro ya estan cubiertos)
                return unidad.CeldaActual == objetivoEstrategico
                    || (dist <= 1 && objetivoEstrategico != null && Unidad.EnCelda(objetivoEstrategico) != null);
            case OrdenTactica.DefenderEstructuras: return dist <= radioDefensaBandera;
            case OrdenTactica.DefenderTropas: return dist <= 1;
            default: return false;
        }
    }

    private static PesosAtaque PesosAtaqueNormalizados(PesosAtaque p)
    {
        float suma = p.matar + p.valor + p.seguridad + p.mision;
        if (suma <= 0f) return new PesosAtaque(0.25f, 0.25f, 0.25f, 0.25f);
        return new PesosAtaque(p.matar / suma, p.valor / suma, p.seguridad / suma, p.mision / suma);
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

    /// <summary>
    /// Fase de ataque: dano de los aliados que, al moverse, planearon atacar a 'enemigo', aun no han declarado
    /// su ataque, todavia pueden hacerlo y sobreviven al contraataque. Con esto dos unidades pueden matar juntas a un enemigo
    /// que ninguna mata sola. Quien decide no atacar borra su plan, asi nadie cuenta con un aliado que ya ha dicho que no.
    /// </summary>
    private int DanioPlaneadoSinDeclarar(Unidad enemigo)
    {
        int total = 0;
        foreach (Unidad aliado in Unidad.Todas)
        {
            if (aliado == null || aliado == unidad || aliado.EstaMuerta || aliado.jugadorId != unidad.jugadorId) continue;
            if (TurnManager.Instancia.TieneAtaqueDeclarado(aliado)) continue;   // ya contado en DanioYaDeclaradoSobre
            UtilityAIUnidad ia = aliado.GetComponent<UtilityAIUnidad>();
            if (ia == null || ia.objetivoPlaneado != enemigo || !aliado.PuedeAtacar(enemigo)) continue;
            // Solo cuenta con aliados que sobreviven a su ataque: esos rematan seguro; los que moririan solo atacan
            // si la muerte ya esta asegurada con dano declarado
            if (CombateManager.Simular(aliado, enemigo).atacanteMuere) continue;
            total += CombateManager.CalcularAtaque(aliado);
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

    /// <summary>Vida que le quedaria si estuviera en 'celda' (resistencia con el bono de defensa de esa casilla).</summary>
    private static int VidaRestante(Unidad u, HexCelda celda)
    {
        return Mathf.Max(1, CombateManager.CalcularResistenciaEn(u, celda) - u.DanioMarcado);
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