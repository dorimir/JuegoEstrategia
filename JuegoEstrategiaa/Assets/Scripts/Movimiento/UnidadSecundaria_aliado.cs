using UnityEngine;
using System.Collections;
using System.Collections.Generic;

public class UnidadSecundaria : Unidad
{
    // =====================================================================
    //  DEFENSA GRUPAL (solo unidades de tipo Protector: reno, perro)
    //  Cuando un aliado toca la campana, el Protector MAS CERCANO que la oye y puede
    //  llegar a una casilla junto a el corre a protegerlo y le da defensa extra
    //  hasta el inicio de su siguiente turno (asi le protege durante el turno del enemigo).
    //  Solo un Protector por unidad: si ya tiene uno, la campana no hace nada.
    //  El resto de tipos ignora la campana.
    // =====================================================================

    [Header("Defensa Grupal (solo tipo Protector)")]
    [Tooltip("Distancia (en unidades de mundo) a la que el Protector oye la campana")]
    [SerializeField] private float radioDeOido = 6f;
    [Tooltip("Defensa extra que da este Protector al aliado que ha tocado la campana")]
    [SerializeField] private int defensaBase = 10;

    private int defensaExtraTurno = 0;
    private Unidad unidadEnAlerta = null;
    private int defensaAplicadaAUnidadAlerta = 0;

    // Casillas ya elegidas por otros Protectores en la misma alarma
    // (evita que dos Protectores vayan a la misma casilla).
    private static readonly HashSet<HexCelda> casillasReservadas = new HashSet<HexCelda>();

    public int DefensaTotal => defensaBase + defensaExtraTurno;
    public bool EsProtector => Tipo == TipoUnidad.Protector;

    protected override void Awake()
    {
        base.Awake();
    }

    protected override void OnDestroy()
    {
        ResetearDefensaExtra();
        base.OnDestroy();
    }

    public void MoverA(List<HexCelda> camino)
    {
        StartCoroutine(RecorrerCamino(camino));
    }

    // ---------- Campana ----------

    /// <summary>
    /// Avisa a los Protectores aliados de la unidad que toca la campana.
    /// puedeResponder (opcional): filtra quien puede acudir; la IA lo usa para que no acudan
    /// los Protectores que ya tienen otra orden este turno (capturar o defender una bandera).
    /// </summary>
    public static void ActivarCampanaPeligro(Unidad unidadQueAlerta, System.Predicate<Unidad> puedeResponder = null)
    {
        if (unidadQueAlerta == null || unidadQueAlerta.CeldaActual == null) return;

        // Solo un Protector por unidad: si ya la protege uno, no acude otro
        if (ProtectorDe(unidadQueAlerta) != null)
        {
            Debug.Log($"{unidadQueAlerta.name} ya tiene un Protector: la campana no llama a otro.");
            return;
        }

        casillasReservadas.Clear();

        // Candidatos: Protectores aliados (copia: la lista Todas podria cambiar mientras se recorre)
        List<UnidadSecundaria> candidatos = new List<UnidadSecundaria>();
        foreach (Unidad unidad in new List<Unidad>(Todas))
        {
            if (unidad is UnidadSecundaria protector
                && protector.EsProtector
                && protector != unidadQueAlerta
                && protector.jugadorId == unidadQueAlerta.jugadorId
                && protector.CeldaActual != null
                && (puedeResponder == null || puedeResponder(protector)))
            {
                candidatos.Add(protector);
            }
        }

        // Acude el mas cercano que de verdad puede llegar; los demas se quedan donde estan
        Vector2Int posAlerta = new Vector2Int(unidadQueAlerta.CeldaActual.q, unidadQueAlerta.CeldaActual.r);
        candidatos.Sort((a, b) =>
            HexGridUtils.CalcularDistanciaHex(new Vector2Int(a.CeldaActual.q, a.CeldaActual.r), posAlerta)
            .CompareTo(HexGridUtils.CalcularDistanciaHex(new Vector2Int(b.CeldaActual.q, b.CeldaActual.r), posAlerta)));

        foreach (UnidadSecundaria protector in candidatos)
        {
            if (protector.AccionDefensaGrupal(unidadQueAlerta)) break;
        }

        casillasReservadas.Clear();
    }

    /// <summary>El Protector que esta protegiendo a esta unidad (con su defensa extra), o null.</summary>
    public static UnidadSecundaria ProtectorDe(Unidad u)
    {
        if (u == null) return null;
        foreach (Unidad otra in Todas)
        {
            if (otra is UnidadSecundaria p && p.unidadEnAlerta == u && p.defensaAplicadaAUnidadAlerta != 0) return p;
        }
        return null;
    }

    /// <summary>
    /// El Protector corre junto al aliado alertado. La defensa extra solo se aplica
    /// si de verdad puede llegar (hay casilla libre a su alcance y un camino).
    /// Devuelve true si acude (y da la defensa).
    /// </summary>
    public bool AccionDefensaGrupal(Unidad unidadAlerta)
    {
        if (!EsProtector) return false;
        if (EstaMuerta || unidadAlerta == null || unidadAlerta.EstaMuerta) return false;

        if (CeldaActual == null || unidadAlerta.CeldaActual == null)
        {
            Debug.LogWarning($"{name}: AccionDefensaGrupal cancelada (unidad o casilla nula).");
            return false;
        }

        if (EnMovimiento)
        {
            Debug.Log($"{name}: ya se esta moviendo, no puede responder a la campana.");
            return false;
        }

        float distanciaMundo = Vector3.Distance(transform.position, unidadAlerta.transform.position);
        if (distanciaMundo > radioDeOido) return false;

        if (tablero == null) tablero = FindAnyObjectByType<HexGridGenerator>();
        if (tablero == null) return false;
        Dictionary<Vector2Int, HexCelda> mapa = tablero.ObtenerMapaCeldas();

        // Ya esta pegado al aliado: protege sin moverse
        int distanciaCasillas = HexGridUtils.CalcularDistanciaHex(
            new Vector2Int(CeldaActual.q, CeldaActual.r),
            new Vector2Int(unidadAlerta.CeldaActual.q, unidadAlerta.CeldaActual.r));

        if (distanciaCasillas == 1)
        {
            AplicarDefensa(unidadAlerta);
            Debug.Log($"{name} ya esta junto a {unidadAlerta.name} y lo protege.");
            return true;
        }

        List<HexCelda> camino = BuscarCaminoHaciaAliado(unidadAlerta, mapa);
        if (camino == null)
        {
            Debug.Log($"{name}: no puede llegar junto a {unidadAlerta.name} (sin casilla libre o no le llegan los {PuntosDisponibles()} puntos de movimiento).");
            return false;
        }

        if (!MoverPorCamino(camino)) return false;

        casillasReservadas.Add(camino[camino.Count - 1]);
        AplicarDefensa(unidadAlerta);
        Debug.Log($"{name} reacciona a la campana y corre a proteger a {unidadAlerta.name}.");
        return true;
    }

    /// <summary>
    /// Camino a la casilla libre junto al aliado que le cuesta MENOS PUNTOS, solo si la puede pagar
    /// este turno (Dijkstra con los puntos que le quedan; las unidades bloquean el paso).
    /// El Protector solo da la defensa si llega de verdad, asi que aqui no vale quedarse a medio camino.
    /// </summary>
    private List<HexCelda> BuscarCaminoHaciaAliado(Unidad aliado, Dictionary<Vector2Int, HexCelda> mapa)
    {
        Dictionary<HexCelda, InfoRutaHex> rutas = DijkstraHex.RutasAlcanzablesTurno(this, mapa);
        HashSet<HexCelda> junto = HexGridUtils.ObtenerCasillasEnRango(aliado.CeldaActual, 1, mapa);

        HexCelda mejor = null;
        foreach (HexCelda c in junto)
        {
            if (c == null || c == aliado.CeldaActual) continue;
            if (casillasReservadas.Contains(c)) continue;
            if (!rutas.TryGetValue(c, out InfoRutaHex info)) continue;   // no le llegan los puntos
            if (mejor == null || info.puntos < rutas[mejor].puntos) mejor = c;
        }

        if (mejor == null) return null;
        List<HexCelda> camino = DijkstraHex.ReconstruirCamino(CeldaActual, mejor, rutas);
        return camino.Count >= 2 ? camino : null;
    }

    private void AplicarDefensa(Unidad unidadAlerta)
    {
        // Si ya habia una alerta previa en este turno, revertir primero
        ResetearDefensaExtra();

        unidadEnAlerta = unidadAlerta;
        defensaExtraTurno = defensaBase;
        defensaAplicadaAUnidadAlerta = defensaExtraTurno;
        unidadAlerta.puntosDefensa += defensaAplicadaAUnidadAlerta;
        unidadAlerta.RecalcularInfluencia();
    }

    // ---------- Reseteo (final de turno) ----------

    public void ResetearDefensaExtra()
    {
        if (unidadEnAlerta != null && defensaAplicadaAUnidadAlerta != 0)
        {
            unidadEnAlerta.puntosDefensa -= defensaAplicadaAUnidadAlerta;
            unidadEnAlerta.RecalcularInfluencia();
        }

        defensaAplicadaAUnidadAlerta = 0;
        defensaExtraTurno = 0;
        unidadEnAlerta = null;
    }

    public static void ResetearDefensaDeTodosLosRenos()
    {
        foreach (Unidad unidad in Todas)
        {
            if (unidad is UnidadSecundaria protector)
            {
                protector.ResetearDefensaExtra();
            }
        }
        Debug.Log("Defensa temporal de los Protectores reseteada para el nuevo turno.");
    }

    public override void NuevoTurno()
    {
        base.NuevoTurno();
        ResetearDefensaExtra();
    }

    private void OnDrawGizmosSelected()
    {
        if (!EsProtector) return;
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, radioDeOido);
    }
}
