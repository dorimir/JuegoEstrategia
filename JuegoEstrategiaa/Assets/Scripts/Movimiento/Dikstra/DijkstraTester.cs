using System.Collections.Generic;
using UnityEngine;

public class DijkstraTester : MonoBehaviour
{
    [SerializeField] private HexGridGenerator tablero;

    private void Start()
    {
        if (tablero == null) tablero = FindFirstObjectByType<HexGridGenerator>();
    }

    private void Update()
    {
        // Pulsa D para analizar la unidad seleccionada (o la primera tropa disponible)
        if (Input.GetKeyDown(KeyCode.D))
        {
            EjecutarPruebaCompleta();
        }
    }

    private void EjecutarPruebaCompleta()
    {
        if (tablero == null) return;
        var mapa = tablero.ObtenerMapaCeldas();

        if (InfluenceMapManager.Instancia != null)
            InfluenceMapManager.Instancia.ActualizarTodosLosMapas();

        Unidad u = Unidad.Seleccionada != null ? Unidad.Seleccionada : (Unidad.Todas.Count > 0 ? Unidad.Todas[0] : null);
        if (u == null)
        {
            Debug.LogWarning("[DijkstraTester] No hay unidades en la escena.");
            return;
        }

        Debug.Log($"================ INFORME DIJKSTRA: {u.name} ({u.propietario} | Tipo: {u.Tipo}) ================");

        // P1: Casillas alcanzables
        var alcanzables = DijkstraHex.ObtenerCasillasAlcanzablesTurno(u, mapa);
        Debug.Log($"[P1] Casillas alcanzables este turno ({u.PuntosDisponibles()} puntos): {alcanzables.Count}");

        // P4 y P6: Estructuras propias amenazadas
        var cuartelesPeligro = DijkstraHex.ObtenerEstructurasEnPeligro(u.propietario, TipoTerreno.Cuartel, mapa);
        var banderasPeligro = DijkstraHex.ObtenerEstructurasEnPeligro(u.propietario, TipoTerreno.Bandera, mapa);
        Debug.Log($"[P4/P6] Cuarteles propios en peligro: {cuartelesPeligro.Count} | Banderas propias en peligro: {banderasPeligro.Count}");

        // P7: Aliados que llegan a protegerla este turno
        var refuerzos = DijkstraHex.ObtenerAliadosQueLleganAAyudar(u, mapa);
        Debug.Log($"[P7] Aliados que pueden llegar junto a {u.name} este turno: {refuerzos.Count}");

        // P8: Enemigos atacables este turno
        var enemigosAtacables = DijkstraHex.ObtenerEnemigosAtacablesEsteTurno(u, mapa);
        Debug.Log($"[P8] Enemigos a los que puede llegar y atacar este turno: {enemigosAtacables.Count}");

        // P9 y P10: Banderas objetivo y Bandera Central
        List<HexCelda> banderasObjetivo = new List<HexCelda>();
        HexCelda banderaCentral = null;
        foreach (HexCelda c in mapa.Values)
        {
            if (c.terreno == TipoTerreno.BanderaCentral) banderaCentral = c;
            if ((c.terreno == TipoTerreno.Bandera || c.terreno == TipoTerreno.BanderaCentral) && c.propietario != u.propietario)
                banderasObjetivo.Add(c);
        }

        HexCelda banderaCercana = DijkstraHex.ObtenerObjetivoMasCercano(u, banderasObjetivo, mapa, out int puntosBandera, out int turnosBandera);
        if (banderaCercana != null)
            Debug.Log($"[P9] Bandera objetivo más cercana en ({banderaCercana.q}, {banderaCercana.r}): {puntosBandera} puntos ({turnosBandera} turnos).");

        if (banderaCentral != null)
        {
            int turnosCentral = DijkstraHex.CalcularTurnosHasta(u, banderaCentral, mapa, out int puntosCentral);
            Debug.Log($"[P10] Bandera Central: {puntosCentral} puntos de movimiento ({turnosCentral} turnos).");
        }

        // P2: Mejor casilla táctica para terminar el turno (se ilumina en blanco en el tablero)
        HexCelda objetivoRef = banderaCercana != null ? banderaCercana : banderaCentral;
        HexCelda mejorCasilla = DijkstraHex.ObtenerMejorCasillaDestino(u, objetivoRef, mapa);
        if (mejorCasilla != null)
        {
            Debug.Log($"[P2] MEJOR CASILLA TÁCTICA DESTINO: ({mejorCasilla.q}, {mejorCasilla.r}) | Terreno: {mejorCasilla.terreno} | Def: +{mejorCasilla.bonusDefensa}");
            mejorCasilla.EstablecerSeleccionada(true);
        }
    }
}