using UnityEngine;
using System.Collections;
using System.Collections.Generic;

public class UnidadSecundaria : Unidad
{
    // =====================================================================
    //  DEFENSA GRUPAL (solo unidades de tipo Protector: reno, perro)
    //  Cuando un aliado toca la campana, cada Protector que la oye y puede
    //  llegar a una casilla junto a el corre a protegerlo y le da defensa extra
    //  hasta el final del turno. El resto de tipos ignora la campana.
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

    /// <summary>Avisa a todos los Protectores aliados de la unidad que toca la campana.</summary>
    public static void ActivarCampanaPeligro(Unidad unidadQueAlerta)
    {
        if (unidadQueAlerta == null) return;

        casillasReservadas.Clear();

        // Copia: la lista Todas podria cambiar mientras se recorre
        foreach (Unidad unidad in new List<Unidad>(Todas))
        {
            if (unidad is UnidadSecundaria protector
                && protector.EsProtector
                && protector != unidadQueAlerta
                && protector.jugadorId == unidadQueAlerta.jugadorId)
            {
                protector.AccionDefensaGrupal(unidadQueAlerta);
            }
        }

        casillasReservadas.Clear();
    }

    /// <summary>
    /// El Protector corre junto al aliado alertado. La defensa extra solo se aplica
    /// si de verdad puede llegar (hay casilla libre a su alcance y un camino).
    /// </summary>
    public void AccionDefensaGrupal(Unidad unidadAlerta)
    {
        if (!EsProtector) return;
        if (EstaMuerta || unidadAlerta == null || unidadAlerta.EstaMuerta) return;

        if (CeldaActual == null || unidadAlerta.CeldaActual == null)
        {
            Debug.LogWarning($"{name}: AccionDefensaGrupal cancelada (unidad o casilla nula).");
            return;
        }

        if (EnMovimiento)
        {
            Debug.Log($"{name}: ya se esta moviendo, no puede responder a la campana.");
            return;
        }

        float distanciaMundo = Vector3.Distance(transform.position, unidadAlerta.transform.position);
        if (distanciaMundo > radioDeOido) return;

        if (tablero == null) tablero = FindAnyObjectByType<HexGridGenerator>();
        if (tablero == null) return;
        Dictionary<Vector2Int, HexCelda> mapa = tablero.ObtenerMapaCeldas();

        // Ya esta pegado al aliado: protege sin moverse
        int distanciaCasillas = HexGridUtils.CalcularDistanciaHex(
            new Vector2Int(CeldaActual.q, CeldaActual.r),
            new Vector2Int(unidadAlerta.CeldaActual.q, unidadAlerta.CeldaActual.r));

        if (distanciaCasillas == 1)
        {
            AplicarDefensa(unidadAlerta);
            Debug.Log($"{name} ya esta junto a {unidadAlerta.name} y lo protege.");
            return;
        }

        List<HexCelda> camino = BuscarCaminoHaciaAliado(unidadAlerta, mapa);
        if (camino == null)
        {
            Debug.Log($"{name}: no puede llegar junto a {unidadAlerta.name} (sin casilla libre o fuera de rango {rangoMovimientoCasillas}).");
            return;
        }

        if (!MoverPorCamino(camino)) return;

        casillasReservadas.Add(camino[camino.Count - 1]);
        AplicarDefensa(unidadAlerta);
        Debug.Log($"{name} reacciona a la campana y corre a proteger a {unidadAlerta.name}.");
    }

    /// <summary>Mejor casilla libre junto al aliado que este dentro del rango de movimiento.</summary>
    private List<HexCelda> BuscarCaminoHaciaAliado(Unidad aliado, Dictionary<Vector2Int, HexCelda> mapa)
    {
        HashSet<HexCelda> alcanzables = CasillasAlcanzables();   // las unidades bloquean el paso
        HashSet<HexCelda> junto = HexGridUtils.ObtenerCasillasEnRango(aliado.CeldaActual, 1, mapa);

        List<HexCelda> candidatas = new List<HexCelda>();
        foreach (HexCelda c in junto)
        {
            if (c == null || c == aliado.CeldaActual) continue;
            if (!alcanzables.Contains(c)) continue;
            if (casillasReservadas.Contains(c)) continue;
            if (Unidad.EnCelda(c) != null) continue;
            candidatas.Add(c);
        }

        // Probar de la mas cercana a la mas lejana hasta encontrar un camino
        candidatas.Sort((a, b) =>
            Vector3.Distance(transform.position, a.transform.position)
                .CompareTo(Vector3.Distance(transform.position, b.transform.position)));

        foreach (HexCelda destino in candidatas)
        {
            List<HexCelda> camino = AEstrella.BuscarCamino(CeldaActual, destino, mapa, jugadorId,
                esAtaque: esAtaque, pesoMovimiento: pesoMovimiento, pesoTropas: pesoTropas,
                maxPasos: PasosDisponibles());
            if (camino != null && camino.Count >= 2) return camino;
        }
        return null;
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
