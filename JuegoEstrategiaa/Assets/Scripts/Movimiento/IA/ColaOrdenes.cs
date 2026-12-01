using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public enum TipoOrden { Mover, Atacar, Conquistar, Perseguir }

public enum EstadoOrden { Pendiente, Completada, Fallida }

public class OrdenUnidad
{
    public readonly TipoOrden tipo;
    public readonly Unidad unidad;
    public readonly HexCelda destino;      // Mover / Conquistar / Perseguir (objetivo estrategico, puede estar lejos)
    public readonly Unidad objetivo;       // Atacar / Perseguir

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
    public static OrdenUnidad Perseguir(Unidad unidad, Unidad enemigo) => new OrdenUnidad(TipoOrden.Perseguir, unidad, enemigo.CeldaActual, enemigo);

    public override string ToString()
    {
        string quien = unidad != null ? unidad.name.Replace("(Clone)", "").Trim() : "?";
        string obj = objetivo != null ? objetivo.name.Replace("(Clone)", "").Trim() : "?";
        switch (tipo)
        {
            case TipoOrden.Atacar:
                return $"{quien}: ATACAR a {obj}";
            case TipoOrden.Perseguir:
                return $"{quien}: PERSEGUIR a {obj}";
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

    /// <summary>Se dispara cuando una orden termina (bien o mal).</summary>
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
    public IEnumerator EjecutarFase(FaseTurno fase, Dictionary<Vector2Int, HexCelda> mapa, float pausaEntreOrdenes)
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
            yield return Ejecutar(orden, mapa);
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

    private IEnumerator Ejecutar(OrdenUnidad orden, Dictionary<Vector2Int, HexCelda> mapa)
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
            case TipoOrden.Perseguir:
                yield return EjecutarMovimiento(orden, mapa);
                break;

            case TipoOrden.Atacar:
                EjecutarAtaque(orden);
                break;
        }
    }

    /// <summary>
    /// 1. DIJKSTRA elige donde TERMINAR este turno: una casilla de ataque si persigue a un enemigo
    ///    que tiene a tiro, o la mejor casilla en direccion al destino (puede ser quedarse quieta).
    /// 2. A* busca el camino mas seguro hasta esa casilla.
    /// 3. Si el camino seguro no llega (cuesta demasiados puntos), se usa el camino de Dijkstra.
    /// La casilla se calcula al ejecutar la orden, con las unidades anteriores ya movidas.
    /// </summary>
    private IEnumerator EjecutarMovimiento(OrdenUnidad orden, Dictionary<Vector2Int, HexCelda> mapa)
    {
        Unidad u = orden.unidad;

        while (u.EnMovimiento) yield return null;

        if (u.CeldaActual == null || orden.destino == null || mapa == null) { Fallar(orden, "sin destino"); yield break; }
        if (u.PuntosDisponibles() <= 0) { Fallar(orden, "sin puntos de movimiento"); yield break; }

        HexCelda destino = orden.destino;
        HexCelda llegada = null;

        if (orden.tipo == TipoOrden.Perseguir && orden.objetivo != null && !orden.objetivo.EstaMuerta)
        {
            destino = orden.objetivo.CeldaActual;
            llegada = DijkstraHex.ObtenerCasillaDeAtaque(u, orden.objetivo, mapa);
        }

        if (llegada == null)
        {
            llegada = DijkstraHex.ObtenerMejorCasillaDestino(u, destino, mapa, incluirQuedarse: true);
        }

        if (llegada == null) { Fallar(orden, "no hay camino"); yield break; }

        // Quedarse quieta ya es lo mejor
        if (llegada == u.CeldaActual)
        {
            orden.estado = EstadoOrden.Completada;
            yield break;
        }

        Dictionary<HexCelda, InfoRutaHex> rutas = DijkstraHex.RutasAlcanzablesTurno(u, mapa);
        if (!rutas.ContainsKey(llegada)) { Fallar(orden, "no hay camino"); yield break; }

        List<HexCelda> camino = u.CaminoParcialHacia(llegada);
        if (camino.Count < 2 || camino[camino.Count - 1] != llegada)
        {
            camino = DijkstraHex.ReconstruirCamino(u.CeldaActual, llegada, rutas);
        }

        if (!u.MoverPorCamino(camino)) { Fallar(orden, "no se pudo mover"); yield break; }
        while (u.EnMovimiento) yield return null;

        // Completada: ha avanzado hacia el destino todo lo que podia este turno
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
