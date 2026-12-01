using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// =========================================================================
//  COLA DE ORDENES
//  Una orden es una instruccion concreta para UNA unidad. La cola las guarda
//  en orden (FIFO) y las ejecuta fase a fase:
//     - Mover / Conquistar  -> se ejecutan en la fase de MOVIMIENTO
//     - Atacar              -> se ejecuta en la fase de ATAQUE (declara el ataque)
//  Quien decide QUE ordenes encolar es independiente de la cola: puede ser el
//  jugador, el Behaviour Tree o, como ahora, el agente de Q-Learning (QLearningIA).
// =========================================================================

public enum TipoOrden { Mover, Atacar, Conquistar }

public enum EstadoOrden { Pendiente, Completada, Fallida }

public class OrdenUnidad
{
    public readonly TipoOrden tipo;
    public readonly Unidad unidad;
    public readonly HexCelda destino;      // Mover / Conquistar
    public readonly Unidad objetivo;       // Atacar

    public EstadoOrden estado = EstadoOrden.Pendiente;
    public string motivoFallo = "";

    /// <summary>Fase del turno en la que se ejecuta esta orden.</summary>
    public FaseTurno Fase => tipo == TipoOrden.Atacar ? FaseTurno.Ataque : FaseTurno.Movimiento;

    private OrdenUnidad(TipoOrden tipo, Unidad unidad, HexCelda destino, Unidad objetivo)
    {
        this.tipo = tipo;
        this.unidad = unidad;
        this.destino = destino;
        this.objetivo = objetivo;
    }

    public static OrdenUnidad Mover(Unidad unidad, HexCelda destino) => new OrdenUnidad(TipoOrden.Mover, unidad, destino, null);
    public static OrdenUnidad Conquistar(Unidad unidad, HexCelda bandera) => new OrdenUnidad(TipoOrden.Conquistar, unidad, bandera, null);
    public static OrdenUnidad Atacar(Unidad unidad, Unidad objetivo) => new OrdenUnidad(TipoOrden.Atacar, unidad, null, objetivo);

    public override string ToString()
    {
        string quien = unidad != null ? unidad.name.Replace("(Clone)", "").Trim() : "?";
        switch (tipo)
        {
            case TipoOrden.Atacar:
                string obj = objetivo != null ? objetivo.name.Replace("(Clone)", "").Trim() : "?";
                return $"{quien}: ATACAR a {obj}";
            case TipoOrden.Conquistar:
                return destino != null ? $"{quien}: CONQUISTAR ({destino.q},{destino.r})" : $"{quien}: CONQUISTAR";
            default:
                return destino != null ? $"{quien}: MOVER a ({destino.q},{destino.r})" : $"{quien}: MOVER";
        }
    }
}

public class ColaOrdenes
{
    private readonly List<OrdenUnidad> ordenes = new List<OrdenUnidad>();

    public int Count => ordenes.Count;
    public IReadOnlyList<OrdenUnidad> Ordenes => ordenes;

    /// <summary>Se dispara cuando una orden termina (bien o mal). Lo usa el agente para saber que ha pasado.</summary>
    public event Action<OrdenUnidad> OnOrdenTerminada;

    public void Encolar(OrdenUnidad orden)
    {
        if (orden != null && orden.unidad != null) ordenes.Add(orden);
    }

    public void Vaciar()
    {
        ordenes.Clear();
    }

    /// <summary>Quita todas las ordenes pendientes de una unidad (por ejemplo si muere).</summary>
    public void CancelarDe(Unidad unidad)
    {
        ordenes.RemoveAll(o => o.unidad == unidad && o.estado == EstadoOrden.Pendiente);
    }

    public bool HayPendientes(FaseTurno fase)
    {
        return ordenes.Any(o => o.estado == EstadoOrden.Pendiente && o.Fase == fase);
    }

    /// <summary>
    /// Ejecuta, una detras de otra, las ordenes pendientes de la fase indicada.
    /// En Movimiento se mueven antes las unidades mas cercanas a su destino (dejan sitio a las de detras).
    /// Espera a que cada orden termine antes de pasar a la siguiente.
    /// </summary>
    public IEnumerator EjecutarFase(FaseTurno fase, float pausaEntreOrdenes)
    {
        List<OrdenUnidad> pendientes = ordenes
            .Where(o => o.estado == EstadoOrden.Pendiente && o.Fase == fase)
            .ToList();

        if (fase == FaseTurno.Movimiento)
        {
            // OrderBy es estable: a igual distancia se respeta el orden en que se encolaron
            pendientes = pendientes.OrderBy(DistanciaAlDestino).ToList();
        }

        foreach (OrdenUnidad orden in pendientes)
        {
            yield return Ejecutar(orden);
            OnOrdenTerminada?.Invoke(orden);

            if (pausaEntreOrdenes > 0f) yield return new WaitForSeconds(pausaEntreOrdenes);
        }
    }

    private static int DistanciaAlDestino(OrdenUnidad o)
    {
        if (o.unidad == null || o.unidad.CeldaActual == null || o.destino == null) return int.MaxValue;
        return HexGridUtils.CalcularDistanciaHex(
            new Vector2Int(o.unidad.CeldaActual.q, o.unidad.CeldaActual.r),
            new Vector2Int(o.destino.q, o.destino.r));
    }

    // ------------------------------------------------------------------
    // Ejecucion de cada tipo de orden
    // ------------------------------------------------------------------

    private IEnumerator Ejecutar(OrdenUnidad orden)
    {
        Unidad u = orden.unidad;
        if (u == null || u.EstaMuerta)
        {
            Fallar(orden, "la unidad ya no existe");
            yield break;
        }

        switch (orden.tipo)
        {
            case TipoOrden.Mover:
            case TipoOrden.Conquistar:
                yield return EjecutarMovimiento(orden);
                break;

            case TipoOrden.Atacar:
                EjecutarAtaque(orden);
                break;
        }
    }

    private IEnumerator EjecutarMovimiento(OrdenUnidad orden)
    {
        Unidad u = orden.unidad;
        HexCelda destino = orden.destino;

        if (destino == null) { Fallar(orden, "sin destino"); yield break; }

        while (u.EnMovimiento) yield return null;

        // Ya esta en el destino: la orden se cumple sin hacer nada
        if (u.CeldaActual == destino)
        {
            orden.estado = EstadoOrden.Completada;
            yield break;
        }

        if (u.PuntosDisponibles() <= 0) { Fallar(orden, "sin puntos de movimiento"); yield break; }

        // A* esquiva el riesgo de los mapas de influencia y la unidad avanza hasta donde le lleguen los puntos
        List<HexCelda> camino = u.CaminoParcialHacia(destino);
        if (camino == null || camino.Count < 2) { Fallar(orden, "no hay camino"); yield break; }

        if (u.MoverPorCamino(camino))
        {
            while (u.EnMovimiento) yield return null;
        }

        // Cumplida si ha llegado; si solo se ha acercado, cuenta como completada (ha avanzado lo que podia)
        orden.estado = EstadoOrden.Completada;
    }

    private void EjecutarAtaque(OrdenUnidad orden)
    {
        Unidad u = orden.unidad;
        Unidad objetivo = orden.objetivo;

        if (TurnManager.Instancia == null) { Fallar(orden, "no hay TurnManager"); return; }
        if (objetivo == null || objetivo.EstaMuerta) { Fallar(orden, "el objetivo ya no existe"); return; }

        if (!u.PuedeAtacar(objetivo))
        {
            Fallar(orden, "el objetivo no esta a su alcance");
            return;
        }

        TurnManager.Instancia.DeclararAtaque(u, objetivo);
        orden.estado = TurnManager.Instancia.TieneAtaqueDeclarado(u) ? EstadoOrden.Completada : EstadoOrden.Fallida;
        if (orden.estado == EstadoOrden.Fallida) orden.motivoFallo = "el TurnManager rechazo el ataque";
    }

    private static void Fallar(OrdenUnidad orden, string motivo)
    {
        orden.estado = EstadoOrden.Fallida;
        orden.motivoFallo = motivo;
    }
}
