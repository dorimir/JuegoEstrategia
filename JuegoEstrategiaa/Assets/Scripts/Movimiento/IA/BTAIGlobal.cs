using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// =========================================================================
//  NODOS DEL BEHAVIOUR TREE
// =========================================================================

public enum EstadoNodo { Exito, Fallo }

public abstract class NodoBT
{
    public abstract EstadoNodo Evaluar();
}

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
//  BEHAVIOUR TREE GLOBAL DE LA IA
//  Decide la estrategia global (qué reclutar y qué orden + destino dar a cada unidad)
//  y delega la ejecución táctica a la IA individual de cada tropa (UtilityAIUnidad).
// =========================================================================

public class BTAIGlobal : MonoBehaviour
{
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

    public static bool Activo => Application.isPlaying;

    [Header("Unidades que puede reclutar la IA")]
    [SerializeField] private List<Unidad> unidadesDisponibles = new List<Unidad>();

    [Header("Umbrales")]
    [Range(0f, 1f)] [SerializeField] private float umbralInfluenciaBaja = 0.8f;
    [SerializeField] private int radioZonaBanderas = 2;
    [Range(0f, 1f)] [SerializeField] private float umbralRiesgoBandera = 0.5f;
    [SerializeField] private int preferenciaBanderaEnemiga = 2;

    [Header("Tiempos (segundos)")]
    [SerializeField] private float pausaAccion = 0.5f;

    // Pizarra de decisiones globales
    private int jugadorId;
    private Dictionary<Vector2Int, HexCelda> mapa;
    private HexCelda cuartelElegido;
    private HexCelda celdaSpawn;
    private List<HexCelda> casillasLibresCuartel = new List<HexCelda>();
    private Unidad unidadElegida;

    private readonly Dictionary<Unidad, UtilityAIUnidad.OrdenTactica> ordenes =
        new Dictionary<Unidad, UtilityAIUnidad.OrdenTactica>();
    private readonly Dictionary<Unidad, HexCelda> destinos =
        new Dictionary<Unidad, HexCelda>();
    private Unidad aliadoEnPeligro;

    // Caché de Dijkstra por fase
    private Dictionary<HexCelda, int> mapaPeligro;
    private Dictionary<HexCelda, int> mapaPeligroAtaque;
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
    // 1. ESTRUCTURA DEL ÁRBOL DE DECISIÓN GLOBAL
    // =====================================================================

    private void ConstruirArbol()
    {
        arbolReclutar = new SiempreExitoBT(new SecuenciaBT(
            new HojaBT(TenemosMonedasParaLaMasBarata),
            new HojaBT(HayCuartelPropioConCasillaLibre),

            new SelectorBT(
                new SecuenciaBT(
                    new HojaBT(HayCuartelQueNingunEnemigoAlcance),
                    new HojaBT(ElegirCuartelSinEnemigos)),
                new HojaBT(ElegirCuartelMenosAmenazado)),

            new SelectorBT(
                RamaNecesidad(CuartelElegidoTieneEnemigos, Unidad.TipoUnidad.AltoRangoMovimiento),
                RamaNecesidad(BajaInfluenciaDeTropas, Unidad.TipoUnidad.Protector),
                RamaNecesidad(HayBanderaMiaEnPeligro, Unidad.TipoUnidad.AltoAlcance),
                RamaNecesidad(BajaInfluenciaDeEstructuras, Unidad.TipoUnidad.AltoRangoMovimiento),
                new SelectorBT(
                    new SecuenciaBT(
                        new HojaBT(PuedoPagarMasDeUnaUnidad),
                        new HojaBT(ElegirUnidadAlAzar)),
                    new HojaBT(() => Ahorrar("no necesita nada concreto y solo puede pagar una unidad: ahorra"))))
        ));

        arbolEstrategia = new SecuenciaBT(
            new SiempreExitoBT(new SecuenciaBT(new HojaBT(HayBanderaMiaEnPeligro), new HojaBT(OrdenDefenderEstructuras))),
            new SiempreExitoBT(new SecuenciaBT(new HojaBT(BajaInfluenciaDeTropas), new HojaBT(OrdenDefenderTropas))),
            new SiempreExitoBT(new SecuenciaBT(new HojaBT(TengoMasInfluenciaQueElEnemigo), new HojaBT(OrdenAtacar))),
            new SiempreExitoBT(new SecuenciaBT(new HojaBT(HayBanderasParaCapturar), new HojaBT(OrdenCapturarBanderas))),
            new SiempreExitoBT(new HojaBT(OrdenAvanzarBanderaCentral))
        );
    }

    // =====================================================================
    // 2. FASES DEL TURNO (Llamadas por TurnManager)
    // =====================================================================

    public IEnumerator TurnoReclutamiento(int jugador)
    {
        PrepararPizarra(jugador);
        yield return new WaitForSeconds(pausaAccion);

        int reclutadas = 0;
        while (true)
        {
            cuartelElegido = null;
            celdaSpawn = null;
            casillasLibresCuartel = new List<HexCelda>();
            unidadElegida = null;
            mapaPeligro = null;

            arbolReclutar.Evaluar();
            if (unidadElegida == null || celdaSpawn == null) break;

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

    public IEnumerator TurnoMovimiento(int jugador)
    {
        PrepararPizarra(jugador);
        yield return new WaitForSeconds(pausaAccion);

        while (Unidad.HayAlguienMoviendose()) yield return null;

        // 1. La IA Global evalúa el tablero y reparte órdenes y objetivos en la pizarra
        arbolEstrategia.Evaluar();
        Log($"órdenes repartidas: {ResumenOrdenes()}.");

        while (Unidad.HayAlguienMoviendose()) yield return null;

        // Ordenar por cercanía al objetivo para que las vanguardias despejen el paso
        List<KeyValuePair<Unidad, HexCelda>> porCercania = new List<KeyValuePair<Unidad, HexCelda>>(destinos);
        porCercania.Sort((a, b) => Distancia(a.Key.CeldaActual, a.Value).CompareTo(Distancia(b.Key.CeldaActual, b.Value)));

        // 2. Delegar en la IA Individual (UtilityAIUnidad) de cada tropa para que ejecute su orden
        foreach (KeyValuePair<Unidad, HexCelda> par in porCercania)
        {
            UtilityAIUnidad iaTropa = ObtenerOCrearIAUnidad(par.Key);
            UtilityAIUnidad.OrdenTactica orden = ordenes.TryGetValue(par.Key, out var o)
                ? o
                : UtilityAIUnidad.OrdenTactica.Ninguna;

            iaTropa.AsignarOrden(orden, par.Value);
            yield return iaTropa.EjecutarTurnoMovimiento(mapa);
        }

        yield return new WaitForSeconds(pausaAccion);
        TurnManager.Instancia.AvanzarFase();
    }

    public IEnumerator TurnoAtaque(int jugador)
    {
        PrepararPizarra(jugador);
        yield return new WaitForSeconds(pausaAccion);

        // Cada tropa decide autónomamente a quién atacar mediante su UtilityAIUnidad
        foreach (Unidad u in MisUnidades())
        {
            UtilityAIUnidad iaTropa = ObtenerOCrearIAUnidad(u);
            iaTropa.EjecutarTurnoAtaque();
        }

        yield return new WaitForSeconds(pausaAccion);
        TurnManager.Instancia.AvanzarFase();
    }

    private UtilityAIUnidad ObtenerOCrearIAUnidad(Unidad u)
    {
        UtilityAIUnidad ia = u.GetComponent<UtilityAIUnidad>();
        if (ia == null) ia = u.gameObject.AddComponent<UtilityAIUnidad>();
        return ia;
    }

    private void PrepararPizarra(int jugador)
    {
        jugadorId = jugador;
        HexGridGenerator tablero = FindFirstObjectByType<HexGridGenerator>();
        mapa = tablero != null ? tablero.ObtenerMapaCeldas() : new Dictionary<Vector2Int, HexCelda>();

        if (InfluenceMapManager.Instancia != null) InfluenceMapManager.Instancia.ActualizarTodosLosMapas();

        cuartelElegido = null;
        celdaSpawn = null;
        casillasLibresCuartel = new List<HexCelda>();
        unidadElegida = null;
        ordenes.Clear();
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

    private bool HayCuartelQueNingunEnemigoAlcance() => BuscarCuartelSinEnemigos() != null;
    private bool ElegirCuartelSinEnemigos() => ElegirCuartel(BuscarCuartelSinEnemigos());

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

    private bool CuartelElegidoTieneEnemigos()
    {
        return cuartelElegido != null && EnemigosQuePuedenLlegarAlCuartel(cuartelElegido) > 0;
    }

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

    private bool Ahorrar(string motivo)
    {
        unidadElegida = null;
        Log($"ahorra ({motivo}). Monedas: {Monedas()}.");
        return true;
    }

    private bool HayUnidadesDeTipo(Unidad.TipoUnidad tipo)
    {
        foreach (Unidad u in UnidadesReclutables()) if (u != null && u.Tipo == tipo) return true;
        return false;
    }

    private bool PuedoPagarUnidadDeTipo(Unidad.TipoUnidad tipo)
    {
        foreach (Unidad u in UnidadesReclutables()) if (u != null && u.Tipo == tipo && u.Coste <= Monedas()) return true;
        return false;
    }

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

    private bool ElegirUnidadDeTipo(Unidad.TipoUnidad tipo) => ElegirUnidad(u => u.Tipo == tipo, $"tipo {tipo}");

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
        Log($"elige al azar {elegida.name} entre {opciones.Count} unidades que puede pagar.");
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

    private HexCelda BuscarCuartelSinEnemigos()
    {
        foreach (HexCelda cuartel in MisCuarteles())
        {
            if (CasillasLibresJunto(cuartel).Count > 0 && EnemigosQuePuedenLlegarAlCuartel(cuartel) == 0) return cuartel;
        }
        return null;
    }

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
    // 4. CONDICIONES COMPARTIDAS (Influencia)
    // =====================================================================

    private bool BajaInfluenciaDeTropas() => FuerzaTropasPropia() < umbralInfluenciaBaja * FuerzaTropasEnemiga();
    private bool TengoMasInfluenciaQueElEnemigo() => FuerzaTropasPropia() > FuerzaTropasEnemiga();

    private bool BajaInfluenciaDeEstructuras()
    {
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        if (influencia == null) return false;

        float mia = influencia.FuerzaTotalEstructuras(MiPropietario());
        float enemiga = influencia.FuerzaTotalEstructuras(PropietarioEnemigo());
        return mia < umbralInfluenciaBaja * enemiga;
    }

    private bool HayBanderaMiaEnPeligro() => BanderaMasAmenazada() != null;

    // =====================================================================
    // 5. RAMA ESTRATEGIA (Asigna Orden + Destino a cada unidad libre)
    // =====================================================================

    private bool OrdenDefenderEstructuras()
    {
        HexCelda bandera = BanderaMasAmenazada();
        if (bandera == null) return false;

        List<Unidad> invasores = EnemigosCerca(bandera, radioZonaBanderas);
        int asignadas = 0;
        foreach (Unidad u in UnidadesLibres())
        {
            bool yaEnLaZona = Distancia(u.CeldaActual, bandera) <= radioZonaBanderas;
            if (!yaEnLaZona && !PuedeLlegarEsteTurno(u, bandera, 1)) continue;

            Unidad invasor = invasores.Count > 0 ? EnemigoMasCercano(u, invasores) : null;
            Asignar(u, invasor != null ? invasor.CeldaActual : bandera, UtilityAIUnidad.OrdenTactica.DefenderEstructuras);
            asignadas++;
        }

        if (asignadas == 0) Log($"bandera ({bandera.q},{bandera.r}) en peligro, pero ninguna unidad llega a tiempo.");
        return asignadas > 0;
    }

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

        List<Unidad> libresAntes = UnidadesLibres();
        UnidadSecundaria.ActivarCampanaPeligro(aliadoEnPeligro, libresAntes.Contains);

        foreach (Unidad u in libresAntes)
        {
            if (u.EnMovimiento) ordenes[u] = UtilityAIUnidad.OrdenTactica.DefenderTropas;
        }

        HashSet<Unidad> llegan = new HashSet<Unidad>(DijkstraHex.ObtenerAliadosQueLleganAAyudar(aliadoEnPeligro, mapa));
        foreach (Unidad u in UnidadesLibres())
        {
            if (u == aliadoEnPeligro || !llegan.Contains(u)) continue;
            Asignar(u, aliadoEnPeligro.CeldaActual, UtilityAIUnidad.OrdenTactica.DefenderTropas);
        }
        return true;
    }

    private bool OrdenAtacar()
    {
        int asignadas = 0;
        foreach (Unidad u in UnidadesLibres())
        {
            List<Unidad> atacables = DijkstraHex.ObtenerEnemigosAtacablesEsteTurno(u, mapa);
            if (atacables.Count == 0) continue;
            Unidad objetivo = EnemigoMasCercano(u, atacables);
            if (objetivo == null) continue;
            Asignar(u, objetivo.CeldaActual, UtilityAIUnidad.OrdenTactica.Atacar);
            asignadas++;
        }
        return asignadas > 0;
    }

    private bool HayBanderasParaCapturar() => BanderasCapturables().Count > 0;

    private bool OrdenCapturarBanderas()
    {
        List<HexCelda> sinAsignar = BanderasCapturables();
        if (sinAsignar.Count == 0) return false;

        List<Unidad> unidades = UnidadesLibres();
        unidades.Sort((a, b) => b.rangoMovimientoCasillas.CompareTo(a.rangoMovimientoCasillas));

        int asignadas = 0;
        foreach (Unidad u in unidades)
        {
            if (sinAsignar.Count == 0) break;
            HexCelda bandera = MejorBanderaPara(u, sinAsignar);
            if (bandera == null) continue;
            Asignar(u, bandera, UtilityAIUnidad.OrdenTactica.CapturarBanderas);
            sinAsignar.Remove(bandera);
            asignadas++;
        }
        return asignadas > 0;
    }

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
            Asignar(u, destino, UtilityAIUnidad.OrdenTactica.AvanzarBanderaCentral);
            asignadas++;
        }
        return asignadas > 0;
    }

    private List<Unidad> UnidadesLibres()
    {
        List<Unidad> libres = new List<Unidad>();
        foreach (Unidad u in MisUnidades())
        {
            if (!ordenes.ContainsKey(u) && !u.EnMovimiento) libres.Add(u);
        }
        return libres;
    }

    private void Asignar(Unidad u, HexCelda destino, UtilityAIUnidad.OrdenTactica ordenDada)
    {
        destinos[u] = destino;
        ordenes[u] = ordenDada;
    }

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

    private string ResumenOrdenes()
    {
        if (ordenes.Count == 0) return "ninguna unidad recibe orden";
        Dictionary<UtilityAIUnidad.OrdenTactica, int> cuenta = new Dictionary<UtilityAIUnidad.OrdenTactica, int>();
        foreach (var o in ordenes.Values) { cuenta.TryGetValue(o, out int n); cuenta[o] = n + 1; }
        List<string> partes = new List<string>();
        foreach (var kv in cuenta) partes.Add($"{kv.Key}: {kv.Value}");
        return string.Join(", ", partes);
    }

    // =====================================================================
    // 6. CONSULTAS DEL TABLERO Y DIJKSTRA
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

    private Dictionary<HexCelda, int> MapaPeligro()
    {
        if (mapaPeligro == null) mapaPeligro = DijkstraHex.CalcularMapaPeligroEnemigo(MiPropietario(), mapa);
        return mapaPeligro;
    }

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