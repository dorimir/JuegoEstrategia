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
//  BEHAVIOUR TREE GLOBAL DE LA IA  (ver Docs/BehaviorTree_corregido.png)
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
    [Tooltip("Una unidad esta 'en peligro' si tiene enemigos a esta distancia.")]
    [SerializeField] private int radioPeligroTropas = 2;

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
                    new HojaBT(HayCuartelSinEnemigosAdyacentes),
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
                    new HojaBT(EnemigosEnZonaDeMisBanderas),
                    new HojaBT(() => ElegirUnidadDeTipo(Unidad.TipoUnidad.AltoAlcance))),
                new SecuenciaBT(
                    new HojaBT(BajaInfluenciaDeEstructuras),
                    new HojaBT(() => ElegirUnidadDeTipo(Unidad.TipoUnidad.AltoRangoMovimiento))),
                new HojaBT(ElegirLaUnidadMasCaraQueSePuedaPagar))
        ));

        arbolEstrategia = new SelectorBT(
            new SecuenciaBT(new HojaBT(EnemigosEnZonaDeMisBanderas), new HojaBT(OrdenDefenderEstructuras)),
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
            if (creada && InfluenceMapManager.Instancia != null) InfluenceMapManager.Instancia.ActualizarTodosLosMapas();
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

        cuartelElegido = null;
        celdaSpawn = null;
        casillasLibresCuartel = new List<HexCelda>();
        unidadElegida = null;
        orden = Orden.Ninguna;
        aliadoEnPeligro = null;
        destinos.Clear();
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

    private bool HayCuartelSinEnemigosAdyacentes()
    {
        return BuscarCuartelSinEnemigos() != null;
    }

    private bool ElegirCuartelSinEnemigos()
    {
        return ElegirCuartel(BuscarCuartelSinEnemigos());
    }

    private bool ElegirCuartelMenosAmenazado()
    {
        HexCelda mejor = null;
        int menosEnemigos = int.MaxValue;
        foreach (HexCelda cuartel in MisCuarteles())
        {
            if (CasillasLibresJunto(cuartel).Count == 0) continue;
            int enemigos = EnemigosAdyacentes(cuartel);
            if (enemigos < menosEnemigos)
            {
                menosEnemigos = enemigos;
                mejor = cuartel;
            }
        }
        return ElegirCuartel(mejor);
    }

    private bool CuartelElegidoTieneEnemigos()
    {
        return cuartelElegido != null && EnemigosAdyacentes(cuartelElegido) > 0;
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

    /// <summary>"Pulsar" un cuartel: se guardan sus casillas libres y la mas alejada de los enemigos.</summary>
    private bool ElegirCuartel(HexCelda cuartel)
    {
        if (cuartel == null) return false;

        casillasLibresCuartel = CasillasLibresJunto(cuartel);
        if (casillasLibresCuartel.Count == 0) return false;

        cuartelElegido = cuartel;
        celdaSpawn = casillasLibresCuartel[0];
        foreach (HexCelda c in casillasLibresCuartel)
        {
            if (DistanciaAlEnemigoMasCercano(c) > DistanciaAlEnemigoMasCercano(celdaSpawn)) celdaSpawn = c;
        }
        return true;
    }

    private HexCelda BuscarCuartelSinEnemigos()
    {
        foreach (HexCelda cuartel in MisCuarteles())
        {
            if (CasillasLibresJunto(cuartel).Count > 0 && EnemigosAdyacentes(cuartel) == 0) return cuartel;
        }
        return null;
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

    /// <summary>Zona de mis banderas = cada bandera mia y las casillas a radioZonaBanderas de ella.</summary>
    private bool EnemigosEnZonaDeMisBanderas()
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

        List<Unidad> invasores = EnemigosCerca(bandera, radioZonaBanderas);
        foreach (Unidad u in MisUnidades())
        {
            destinos[u] = MasCercana(u.CeldaActual, invasores).CeldaActual;
        }
        orden = Orden.DefenderEstructuras;
        return true;
    }

    private bool OrdenDefenderTropas()
    {
        aliadoEnPeligro = null;
        int masEnemigos = 0;
        foreach (Unidad u in MisUnidades())
        {
            int enemigos = EnemigosCerca(u.CeldaActual, radioPeligroTropas).Count;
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

    private bool OrdenAtacar()
    {
        List<Unidad> enemigos = UnidadesEnemigas();
        if (enemigos.Count == 0) return false;

        foreach (Unidad u in MisUnidades())
        {
            destinos[u] = MasCercana(u.CeldaActual, enemigos).CeldaActual;
        }
        orden = Orden.Atacar;
        return true;
    }

    private bool HayBanderasParaCapturar()
    {
        return BanderasLibres().Count > 0;
    }

    /// <summary>Cada bandera libre la va a buscar una unidad distinta (primero las mas rapidas).</summary>
    private bool OrdenCapturarBanderas()
    {
        List<HexCelda> libres = BanderasLibres();
        if (libres.Count == 0) return false;

        List<Unidad> unidades = MisUnidades();
        unidades.Sort((a, b) => b.rangoMovimientoCasillas.CompareTo(a.rangoMovimientoCasillas));

        List<HexCelda> sinAsignar = new List<HexCelda>(libres);
        foreach (Unidad u in unidades)
        {
            List<HexCelda> opciones = sinAsignar.Count > 0 ? sinAsignar : libres;
            HexCelda bandera = CeldaMasCercana(u.CeldaActual, opciones);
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
    /// Mueve la unidad a la casilla LIBRE de su alcance que mas la acerca al destino.
    /// Asi las unidades de detras no se quedan bloqueadas por sus aliados: se reparten
    /// alrededor del objetivo en vez de amontonarse.
    /// </summary>
    private IEnumerator MoverHacia(Unidad unidad, HexCelda destino)
    {
        if (unidad == null || unidad.EstaMuerta || unidad.EnMovimiento) yield break;
        if (unidad.CeldaActual == null || destino == null) yield break;

        int puntos = TurnManager.Instancia.PuntosMovimientoRestantes(unidad);
        if (puntos <= 0) yield break;

        HexCelda llegada = MejorCasillaHacia(unidad.CeldaActual, destino, puntos);
        if (llegada == null) yield break;   // quedarse quieto ya es lo mejor

        List<HexCelda> camino = AEstrella.BuscarCamino(unidad.CeldaActual, llegada, mapa, jugadorId,
            pesoEstructuras: unidad.pesoEstructuras, esAtaque: false,
            pesoMovimiento: unidad.pesoMovimiento, pesoTropas: unidad.pesoTropas);

        // A* puede dar un rodeo (por los pesos de influencia) mas largo que los puntos: usar el mas corto
        if (camino == null || camino.Count < 2 || camino.Count - 1 > puntos)
        {
            camino = CaminoMasCorto(unidad.CeldaActual, llegada);
        }
        if (camino == null || camino.Count < 2) yield break;

        if (unidad.MoverPorCamino(camino))
        {
            while (unidad.EnMovimiento) yield return null;
        }
    }

    /// <summary>Casilla libre alcanzable (en pasos) que queda mas cerca del destino; null si no mejora la actual.</summary>
    private HexCelda MejorCasillaHacia(HexCelda origen, HexCelda destino, int puntos)
    {
        HexCelda mejor = null;
        int mejorDistancia = Distancia(origen, destino);

        foreach (HexCelda c in HexGridUtils.ObtenerCasillasEnRango(origen, puntos, mapa))
        {
            if (c == origen || Unidad.EnCelda(c) != null) continue;

            int d = Distancia(c, destino);
            // Mas cerca del destino; a igualdad, la que cuesta menos pasos
            if (d < mejorDistancia || (d == mejorDistancia && mejor != null && Distancia(origen, c) < Distancia(origen, mejor)))
            {
                mejorDistancia = d;
                mejor = c;
            }
        }
        return mejor;
    }

    /// <summary>Camino con menos pasos (mismas reglas que el rango de movimiento: solo evita el agua).</summary>
    private List<HexCelda> CaminoMasCorto(HexCelda origen, HexCelda destino)
    {
        Dictionary<HexCelda, HexCelda> padre = new Dictionary<HexCelda, HexCelda> { { origen, null } };
        Queue<HexCelda> frontera = new Queue<HexCelda>();
        frontera.Enqueue(origen);

        while (frontera.Count > 0)
        {
            HexCelda actual = frontera.Dequeue();
            if (actual == destino) break;

            foreach (HexCelda v in HexGridUtils.ObtenerVecinos(new Vector2Int(actual.q, actual.r), mapa))
            {
                if (v.costeMovimiento >= 999 || padre.ContainsKey(v)) continue;
                padre[v] = actual;
                frontera.Enqueue(v);
            }
        }

        if (!padre.ContainsKey(destino)) return null;

        List<HexCelda> camino = new List<HexCelda>();
        for (HexCelda c = destino; c != null; c = padre[c]) camino.Insert(0, c);
        return camino;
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

    private int EnemigosAdyacentes(HexCelda celda)
    {
        return EnemigosCerca(celda, 1).Count;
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

    /// <summary>Bandera mia con mas enemigos en su zona (null si ninguna esta amenazada).</summary>
    private HexCelda BanderaMasAmenazada()
    {
        HexCelda peor = null;
        int masEnemigos = 0;
        foreach (HexCelda c in mapa.Values)
        {
            if (c == null || !EsBandera(c) || c.propietario != MiPropietario()) continue;
            int enemigos = EnemigosCerca(c, radioZonaBanderas).Count;
            if (enemigos > masEnemigos)
            {
                masEnemigos = enemigos;
                peor = c;
            }
        }
        return peor;
    }

    /// <summary>Banderas sin dueno y sin nadie encima (MonedasYBanderas solo conquista las de nadie).</summary>
    private List<HexCelda> BanderasLibres()
    {
        List<HexCelda> libres = new List<HexCelda>();
        foreach (HexCelda c in mapa.Values)
        {
            if (c != null && EsBandera(c) && c.propietario == Propietario.Nadie && Unidad.EnCelda(c) == null) libres.Add(c);
        }
        return libres;
    }

    private int DistanciaAlEnemigoMasCercano(HexCelda celda)
    {
        int menor = int.MaxValue;
        foreach (Unidad e in UnidadesEnemigas()) menor = Mathf.Min(menor, Distancia(celda, e.CeldaActual));
        return menor;
    }

    private Unidad MasCercana(HexCelda desde, List<Unidad> unidades)
    {
        Unidad mejor = null;
        foreach (Unidad u in unidades)
        {
            if (mejor == null || Distancia(desde, u.CeldaActual) < Distancia(desde, mejor.CeldaActual)) mejor = u;
        }
        return mejor;
    }

    private HexCelda CeldaMasCercana(HexCelda desde, List<HexCelda> celdas)
    {
        HexCelda mejor = null;
        foreach (HexCelda c in celdas)
        {
            if (mejor == null || Distancia(desde, c) < Distancia(desde, mejor)) mejor = c;
        }
        return mejor;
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
