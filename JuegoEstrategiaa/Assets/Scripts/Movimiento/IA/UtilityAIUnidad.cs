using System.Collections;
using System.Collections.Generic;
using UnityEngine;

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

    [Header("Pesos de Decisión Individual (Utility AI)")]
    [SerializeField] private float pesoObjetivo = 3.2f;
    [SerializeField] private float pesoSupervivencia = 2.0f;
    [SerializeField] private float pesoDefensaTerreno = 1.6f;
    [SerializeField] private float pesoPosicionTactica = 2.5f;
    [SerializeField] private float agresividad = 1.8f;

    private Unidad unidad;
    private OrdenTactica ordenActual = OrdenTactica.Ninguna;
    private HexCelda objetivoEstrategico;

    private void Awake()
    {
        unidad = GetComponent<Unidad>();
    }

    /// <summary>
    /// Recibe la orden y el objetivo estratégico asignados por BTAIGlobal.
    /// </summary>
    public void AsignarOrden(OrdenTactica orden, HexCelda destino)
    {
        ordenActual = orden;
        objetivoEstrategico = destino;
    }

    // =========================================================================
    // 1. DECISIÓN Y EJECUCIÓN DE MOVIMIENTO (Utility AI)
    // =========================================================================

    public IEnumerator EjecutarTurnoMovimiento(Dictionary<Vector2Int, HexCelda> mapa)
    {
        if (unidad == null || unidad.EstaMuerta || unidad.EnMovimiento) yield break;
        if (unidad.CeldaActual == null || ordenActual == OrdenTactica.Ninguna) yield break;
        if (unidad.PuntosDisponibles() <= 0) yield break;

        // 1. Obtener todas las casillas reales alcanzables este turno con Dijkstra (incluida la actual)
        List<HexCelda> candidatas = DijkstraHex.ObtenerCasillasAlcanzablesTurno(unidad, mapa);
        if (!candidatas.Contains(unidad.CeldaActual)) candidatas.Add(unidad.CeldaActual);

        // 2. Mapas auxiliares de Dijkstra para evaluar distancias reales y daño enemigo
        Dictionary<HexCelda, InfoRutaHex> rutasObjetivo = (objetivoEstrategico != null)
            ? DijkstraHex.CalcularMapaRutas(objetivoEstrategico, mapa, unidad, ignorarUnidades: true)
            : null;

        Propietario bandoPropio = unidad.jugadorId == 0 ? Propietario.Jugador : Propietario.IA;
        Dictionary<HexCelda, int> mapaDanioEnemigo = DijkstraHex.CalcularMapaPeligroEnemigo(
            bandoPropio, mapa, contarAtaque: true, sumarAtaque: true);

        // 3. Evaluar la utilidad de cada acción/casilla posible y elegir la mejor
        HexCelda mejorCasilla = unidad.CeldaActual;
        float mejorUtilidad = float.MinValue;

        foreach (HexCelda celda in candidatas)
        {
            float utilidad = CalcularUtilidadPosicion(celda, rutasObjetivo, mapaDanioEnemigo);
            if (utilidad > mejorUtilidad)
            {
                mejorUtilidad = utilidad;
                mejorCasilla = celda;
            }
        }

        // Si quedarse quieto tiene la mayor utilidad, la unidad decide mantener posición
        if (mejorCasilla == null || mejorCasilla == unidad.CeldaActual)
        {
            Debug.Log($"<color=cyan>[IA Tropa - {unidad.name}]</color> Orden: {ordenActual} -> Decide mantener posición en ({unidad.CeldaActual.q},{unidad.CeldaActual.r}).");
            yield break;
        }

        // 4. Trazar el camino óptimo (A* seguro o Dijkstra) y desplazarse
        List<HexCelda> camino = unidad.CaminoParcialHacia(mejorCasilla);
        if (camino.Count < 2)
        {
            Dictionary<HexCelda, InfoRutaHex> rutas = DijkstraHex.RutasAlcanzablesTurno(unidad, mapa);
            camino = DijkstraHex.ReconstruirCamino(unidad.CeldaActual, mejorCasilla, rutas);
        }

        if (camino.Count >= 2 && unidad.MoverPorCamino(camino))
        {
            Debug.Log($"<color=cyan>[IA Tropa - {unidad.name}]</color> Orden: {ordenActual} -> Se mueve a ({mejorCasilla.q},{mejorCasilla.r}) (Utilidad: {mejorUtilidad:0.0}).");
            while (unidad.EnMovimiento) yield return null;
        }
    }

    /// <summary>
    /// Evalúa una casilla candidata adaptando la estrategia según:
    /// - La orden dada por la IA Global
    /// - El tipo de unidad (Protector, AltoAlcance, AltoRangoMovimiento)
    /// - El estado de vida actual de la unidad
    /// </summary>
    private float CalcularUtilidadPosicion(
        HexCelda celda,
        Dictionary<HexCelda, InfoRutaHex> rutasObjetivo,
        Dictionary<HexCelda, int> mapaDanioEnemigo)
    {
        float utilidad = 0f;

        int resistenciaMax = Mathf.Max(1, CombateManager.CalcularResistencia(unidad));
        int vidaRestante = Mathf.Max(1, resistenciaMax - unidad.DanioMarcado);
        float ratioVida = (float)vidaRestante / resistenciaMax;

        // Modificadores dinámicos según la orden global
        float wObjetivo = pesoObjetivo;
        float wSupervivencia = pesoSupervivencia;
        float wDefensa = pesoDefensaTerreno;
        float wTactica = pesoPosicionTactica;

        // Si la tropa está gravemente herida (< 35% vida), prioriza sobrevivir y buscar cobertura
        if (ratioVida < 0.35f)
        {
            wSupervivencia *= 2.0f;
            wDefensa *= 1.5f;
        }

        // Factor 1: Proximidad al objetivo estratégico asignado por BTAIGlobal
        if (rutasObjetivo != null && rutasObjetivo.TryGetValue(celda, out InfoRutaHex infoObj))
        {
            utilidad -= infoObj.puntos * wObjetivo;
        }

        // Factor 2: Cobertura defensiva del terreno
        utilidad += celda.bonusDefensa * wDefensa;

        // Factor 3: Evaluación de supervivencia frente al daño enemigo posible en esa casilla
        if (mapaDanioEnemigo != null && mapaDanioEnemigo.TryGetValue(celda, out int danioPotencial))
        {
            float peligro = (float)danioPotencial / vidaRestante;
            // Penalización exponencial si el enemigo puede matarla el próximo turno
            utilidad -= (peligro >= 1f ? peligro * 14f : peligro * 4f) * wSupervivencia;
        }

        // Factor 4: Comportamiento táctico específico según la ORDEN y el TIPO DE TROPA
        int enemigosATiro = ContarEnemigosEnRangoDesde(celda);
        int distObjetivo = objetivoEstrategico != null ? DistanciaHex(celda, objetivoEstrategico) : 0;

        switch (ordenActual)
        {
            case OrdenTactica.Atacar:
                // Premia colocarse en rango de ataque este mismo turno
                if (enemigosATiro > 0) utilidad += 12f * wTactica;

                // Una unidad de AltoAlcance prefiere disparar desde su alcance máximo (sin pegarse al enemigo)
                if (unidad.Tipo == Unidad.TipoUnidad.AltoAlcance && objetivoEstrategico != null)
                {
                    if (distObjetivo == unidad.AlcanceAtaque) utilidad += 8f * wTactica;
                    else if (distObjetivo == 1) utilidad -= 6f * wTactica;
                }
                break;

            case OrdenTactica.DefenderEstructuras:
                // Premia ocupar la estructura o formar un perímetro defensivo a distancia 1-2
                if (celda == objetivoEstrategico) utilidad += 10f * wTactica;
                else if (distObjetivo <= 2) utilidad += 6f * wTactica;

                // Los Protectores buscan ponerse en vanguardia (más cerca de enemigos) para bloquear
                if (unidad.Tipo == Unidad.TipoUnidad.Protector && enemigosATiro > 0)
                    utilidad += 5f * wTactica;
                break;

            case OrdenTactica.DefenderTropas:
                // Colocarse adyacente al aliado en peligro para darle cobertura/aura
                if (distObjetivo == 1) utilidad += 14f * wTactica;
                if (unidad.Tipo == Unidad.TipoUnidad.Protector && distObjetivo == 1)
                    utilidad += 8f * wTactica;
                break;

            case OrdenTactica.CapturarBanderas:
            case OrdenTactica.AvanzarBanderaCentral:
                // Premio máximo por pisar y capturar la bandera este turno
                if (celda == objetivoEstrategico) utilidad += 30f * wTactica;
                // Bonus secundario si además puede hostigar a un enemigo mientras avanza
                if (enemigosATiro > 0 && ratioVida > 0.5f) utilidad += 4f * wTactica;
                break;
        }

        return utilidad;
    }

    // =========================================================================
    // 2. DECISIÓN Y EJECUCIÓN DE ATAQUE (Utility AI)
    // =========================================================================

    public void EjecutarTurnoAtaque()
    {
        if (unidad == null || unidad.EstaMuerta || unidad.CeldaActual == null || unidad.HaAtacado) return;
        if (TurnManager.Instancia == null || TurnManager.Instancia.TieneAtaqueDeclarado(unidad)) return;

        Unidad mejorObjetivo = null;
        float mejorUtilidad = 0f; // Si ningún objetivo supera 0, la tropa decide no atacar

        foreach (Unidad enemigo in Unidad.Todas)
        {
            if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == unidad.jugadorId) continue;
            if (!unidad.PuedeAtacar(enemigo)) continue;

            // Coordinación táctica: no gastar ataques en un enemigo que ya va a morir por otro aliado
            int danioAliados = DanioYaDeclaradoSobre(enemigo);
            int resistenciaEnemigo = CombateManager.CalcularResistencia(enemigo);
            if (enemigo.DanioMarcado + danioAliados >= resistenciaEnemigo) continue;

            ResultadoCombate sim = CombateManager.Simular(unidad, enemigo, danioAliados, 0);

            float valorEnemigo = CombateManager.CalcularAtaque(enemigo) + resistenciaEnemigo;
            float valorPropio = CombateManager.CalcularAtaque(unidad) + CombateManager.CalcularResistencia(unidad);

            // Evaluación de riesgo: si va a morir en el contraataque, solo acepta si mata y compensa
            float multAgresividad = (ordenActual == OrdenTactica.Atacar || ordenActual == OrdenTactica.DefenderEstructuras)
                ? agresividad
                : agresividad * 0.65f;

            if (sim.atacanteMuere && !(sim.defensorMuere && valorPropio <= valorEnemigo * multAgresividad))
                continue;

            float utilidad = sim.defensorMuere ? valorEnemigo * 2.5f : sim.ataqueAtacante * 0.7f;
            utilidad -= sim.atacanteMuere ? valorPropio * 1.4f : sim.ataqueDefensor * 0.5f;

            // Priorizar al objetivo asignado por la IA Global
            if (enemigo.CeldaActual == objetivoEstrategico)
                utilidad += 6f;

            // Priorizar rematar enemigos heridos
            if (enemigo.DanioMarcado > 0 || danioAliados > 0)
                utilidad += 3f;

            if (utilidad > mejorUtilidad)
            {
                mejorUtilidad = utilidad;
                mejorObjetivo = enemigo;
            }
        }

        if (mejorObjetivo != null)
        {
            Debug.Log($"<color=orange>[IA Tropa - {unidad.name}]</color> Orden: {ordenActual} -> Decide atacar a {mejorObjetivo.name} (Utilidad: {mejorUtilidad:0.0}).");
            TurnManager.Instancia.DeclararAtaque(unidad, mejorObjetivo);
        }
    }

    // ---------------- Utilidades internas ----------------

    private int ContarEnemigosEnRangoDesde(HexCelda celdaSimulada)
    {
        int cuenta = 0;
        foreach (Unidad enemigo in Unidad.Todas)
        {
            if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == unidad.jugadorId || enemigo.CeldaActual == null)
                continue;

            if (DistanciaHex(celdaSimulada, enemigo.CeldaActual) <= unidad.AlcanceAtaque)
                cuenta++;
        }
        return cuenta;
    }

    private int DanioYaDeclaradoSobre(Unidad objetivo)
    {
        int total = 0;
        foreach (DeclaracionAtaque d in TurnManager.Instancia.AtaquesDeclarados)
        {
            if (d.Objetivo == objetivo && d.Atacante != unidad)
            {
                total += CombateManager.CalcularAtaque(d.Atacante);
            }
        }
        return total;
    }

    private static int DistanciaHex(HexCelda a, HexCelda b)
    {
        return HexGridUtils.CalcularDistanciaHex(new Vector2Int(a.q, a.r), new Vector2Int(b.q, b.r));
    }
}