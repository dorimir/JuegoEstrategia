using System.Collections.Generic;
using UnityEngine;

public struct InfoRutaHex
{
    public int pasos;          // Cada hexágono = 1 paso (regla de rango y turnos)
    public float costeTotal;   // Coste acumulado de terreno + preferencias de unidad (para elegir la ruta más barata)
    public HexCelda padre;     // Casilla anterior para reconstruir el camino
}

public static class DijkstraHex
{
    private static readonly Vector2Int[] DireccionesHex = new Vector2Int[]
    {
        new Vector2Int(1, 0), new Vector2Int(1, -1), new Vector2Int(0, -1),
        new Vector2Int(-1, 0), new Vector2Int(-1, 1), new Vector2Int(0, 1)
    };

    /// <summary>
    /// Ejecuta Dijkstra dual (pasos reales + coste de terreno) desde 'origen'.
    /// Si 'bloquearTodasUnidades' es true, ninguna unidad puede ser atravesada (como tu CasillasAlcanzables).
    /// </summary>
    public static Dictionary<HexCelda, InfoRutaHex> CalcularMapaRutas(
        HexCelda origen,
        Dictionary<Vector2Int, HexCelda> mapaCeldas,
        Unidad unidad = null,
        bool ignorarUnidades = false,
        bool bloquearTodasUnidades = false)
    {
        Dictionary<HexCelda, InfoRutaHex> resultados = new Dictionary<HexCelda, InfoRutaHex>();
        if (origen == null || mapaCeldas == null) return resultados;

        List<HexCelda> abiertos = new List<HexCelda>();

        resultados[origen] = new InfoRutaHex
        {
            pasos = 0,
            costeTotal = 0f,
            padre = null
        };
        abiertos.Add(origen);

        while (abiertos.Count > 0)
        {
            int indiceMejor = 0;
            float mejorCoste = resultados[abiertos[0]].costeTotal;

            for (int i = 1; i < abiertos.Count; i++)
            {
                float c = resultados[abiertos[i]].costeTotal;
                if (c < mejorCoste)
                {
                    mejorCoste = c;
                    indiceMejor = i;
                }
            }

            HexCelda actual = abiertos[indiceMejor];
            abiertos.RemoveAt(indiceMejor);
            InfoRutaHex infoActual = resultados[actual];

            foreach (Vector2Int dir in DireccionesHex)
            {
                Vector2Int coordVecino = new Vector2Int(actual.q + dir.x, actual.r + dir.y);
                if (!mapaCeldas.TryGetValue(coordVecino, out HexCelda vecino)) continue;

                // Agua u obstáculos intransitables
                if (vecino.terreno == TipoTerreno.Agua || vecino.costeMovimiento >= 999) continue;

                // Bloqueos de unidades
                if (!ignorarUnidades)
                {
                    Unidad unidadEnVecino = Unidad.EnCelda(vecino);
                    if (unidadEnVecino != null && !unidadEnVecino.EstaMuerta)
                    {
                        if (bloquearTodasUnidades) continue;
                        if (unidad != null && unidadEnVecino.jugadorId != unidad.jugadorId) continue;
                    }
                }

                int nuevosPasos = infoActual.pasos + 1;
                float nuevoCoste = infoActual.costeTotal + CalcularCostePaso(vecino, unidad);

                if (!resultados.TryGetValue(vecino, out InfoRutaHex infoVecino) || nuevoCoste < infoVecino.costeTotal)
                {
                    resultados[vecino] = new InfoRutaHex
                    {
                        pasos = nuevosPasos,
                        costeTotal = nuevoCoste,
                        padre = actual
                    };

                    if (!abiertos.Contains(vecino))
                    {
                        abiertos.Add(vecino);
                    }
                }
            }
        }

        return resultados;
    }

    private static float CalcularCostePaso(HexCelda celda, Unidad unidad)
    {
        float coste = Mathf.Max(0.5f, celda.costeMovimiento);

        if (unidad != null)
        {
            if (celda.terreno == unidad.TerrenoFavorito) coste *= 0.6f;
            else if (celda.terreno == unidad.TerrenoPenalizado) coste += 2f;
        }

        return coste;
    }

    public static List<HexCelda> ReconstruirCamino(HexCelda origen, HexCelda destino, Dictionary<HexCelda, InfoRutaHex> rutas)
    {
        List<HexCelda> camino = new List<HexCelda>();
        if (origen == null || destino == null || !rutas.ContainsKey(destino)) return camino;

        HexCelda actual = destino;
        while (actual != null)
        {
            camino.Add(actual);
            if (actual == origen) break;
            actual = rutas[actual].padre;
        }

        camino.Reverse();
        return camino;
    }

    // =========================================================================
    // MOVIMIENTO (Preguntas 1, 2 y 3)
    // =========================================================================

    /// <summary>
    /// P1: ¿A qué casillas libres puede llegar esta unidad con los pasos que le quedan este turno?
    /// </summary>
    public static List<HexCelda> ObtenerCasillasAlcanzablesTurno(Unidad unidad, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        List<HexCelda> validas = new List<HexCelda>();
        if (unidad == null || unidad.EstaMuerta || unidad.CeldaActual == null) return validas;

        int pasosMax = unidad.PasosDisponibles();
        if (pasosMax <= 0) return validas;

        // Usamos bloquearTodasUnidades: true para coincidir con la regla de tu CasillasAlcanzables()
        var rutas = CalcularMapaRutas(unidad.CeldaActual, mapaCeldas, unidad, ignorarUnidades: false, bloquearTodasUnidades: true);

        foreach (var kvp in rutas)
        {
            if (kvp.Key == unidad.CeldaActual) continue;
            if (kvp.Value.pasos <= pasosMax && Unidad.EnCelda(kvp.Key) == null)
            {
                validas.Add(kvp.Key);
            }
        }
        return validas;
    }

    /// <summary>
    /// P2: De las casillas alcanzables, ¿cuál es la mejor para terminar el movimiento?
    /// (Cerca del objetivo + segura en influencia + buen bonus de defensa + terreno favorito)
    /// </summary>
    public static HexCelda ObtenerMejorCasillaDestino(
        Unidad unidad,
        HexCelda objetivo,
        Dictionary<Vector2Int, HexCelda> mapaCeldas,
        float pesoCercania = 3f,
        float pesoDefensa = 1.5f,
        float pesoPeligroInfluencia = 1.0f)
    {
        List<HexCelda> candidatas = ObtenerCasillasAlcanzablesTurno(unidad, mapaCeldas);
        if (candidatas.Count == 0) return null;

        var rutasDesdeObjetivo = (objetivo != null)
            ? CalcularMapaRutas(objetivo, mapaCeldas, unidad, ignorarUnidades: true)
            : null;

        HexCelda mejorCelda = null;
        float mejorPuntuacion = float.MinValue;

        TipoMapaInfluencia capaPeligro = (unidad.propietario == Propietario.IA)
            ? TipoMapaInfluencia.TropasJugador
            : TipoMapaInfluencia.TropasIA;

        foreach (HexCelda celda in candidatas)
        {
            float puntuacion = 0f;

            if (rutasDesdeObjetivo != null && rutasDesdeObjetivo.TryGetValue(celda, out InfoRutaHex infoObj))
            {
                puntuacion -= infoObj.pasos * pesoCercania;
            }

            puntuacion += celda.bonusDefensa * pesoDefensa;

            if (celda.terreno == unidad.TerrenoFavorito) puntuacion += 1.5f;
            else if (celda.terreno == unidad.TerrenoPenalizado) puntuacion -= 1.5f;

            if (InfluenceMapManager.Instancia != null)
            {
                float peligro = InfluenceMapManager.Instancia.ObtenerValor(capaPeligro, celda);
                puntuacion -= peligro * pesoPeligroInfluencia;
            }

            if (puntuacion > mejorPuntuacion)
            {
                mejorPuntuacion = puntuacion;
                mejorCelda = celda;
            }
        }

        return mejorCelda;
    }

    /// <summary>
    /// P3 y P10: ¿Cuántos pasos reales y cuántos turnos necesita esta unidad para llegar a una casilla?
    /// </summary>
    public static int CalcularTurnosHasta(Unidad unidad, HexCelda destino, Dictionary<Vector2Int, HexCelda> mapaCeldas, out int pasosReales)
    {
        pasosReales = -1;
        if (unidad == null || unidad.CeldaActual == null || destino == null) return -1;

        var rutas = CalcularMapaRutas(unidad.CeldaActual, mapaCeldas, unidad, ignorarUnidades: true);
        if (!rutas.TryGetValue(destino, out InfoRutaHex info)) return -1;

        pasosReales = info.pasos;
        return Mathf.CeilToInt((float)pasosReales / Mathf.Max(1, unidad.rangoMovimientoCasillas));
    }

    // =========================================================================
    // RECLUTAR Y MAPA DE PELIGRO (Preguntas 4, 5, 6 y 11)
    // =========================================================================

    /// <summary>
    /// P11: Para cada casilla, ¿cuántos enemigos pueden llegar a ella en su próximo turno?
    /// </summary>
    public static Dictionary<HexCelda, int> CalcularMapaPeligroEnemigo(Propietario miBando, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        Dictionary<HexCelda, int> amenazas = new Dictionary<HexCelda, int>();
        foreach (HexCelda c in mapaCeldas.Values) amenazas[c] = 0;

        foreach (Unidad u in Unidad.Todas)
        {
            if (u == null || u.EstaMuerta || u.propietario == miBando || u.propietario == Propietario.Nadie || u.CeldaActual == null)
                continue;

            var rutasEnemigo = CalcularMapaRutas(u.CeldaActual, mapaCeldas, u, ignorarUnidades: false, bloquearTodasUnidades: true);
            foreach (var kvp in rutasEnemigo)
            {
                if (kvp.Value.pasos <= u.rangoMovimientoCasillas)
                {
                    amenazas[kvp.Key]++;
                }
            }
        }

        return amenazas;
    }

    /// <summary>
    /// P4 y P6: Devuelve qué estructuras propias (cuarteles o banderas) puede pisar un enemigo en su próximo turno.
    /// </summary>
    public static List<HexCelda> ObtenerEstructurasEnPeligro(Propietario miBando, TipoTerreno tipoEstructura, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        List<HexCelda> enPeligro = new List<HexCelda>();
        var mapaPeligro = CalcularMapaPeligroEnemigo(miBando, mapaCeldas);

        foreach (HexCelda c in mapaCeldas.Values)
        {
            if (c.propietario == miBando && c.terreno == tipoEstructura && mapaPeligro[c] > 0)
            {
                enPeligro.Add(c);
            }
        }
        return enPeligro;
    }

    /// <summary>
    /// P5: De las casillas libres junto a mi cuartel, devuelve la menos amenazada por enemigos.
    /// </summary>
    public static HexCelda ObtenerCasillaReclutamientoMasSegura(HexCelda cuartel, Propietario miBando, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        var mapaPeligro = CalcularMapaPeligroEnemigo(miBando, mapaCeldas);
        HexCelda mejorVecina = null;
        int menorAmenaza = int.MaxValue;
        float menorInfluenciaRival = float.MaxValue;

        TipoMapaInfluencia capaRival = (miBando == Propietario.IA) ? TipoMapaInfluencia.TropasJugador : TipoMapaInfluencia.TropasIA;

        foreach (Vector2Int dir in DireccionesHex)
        {
            Vector2Int coord = new Vector2Int(cuartel.q + dir.x, cuartel.r + dir.y);
            if (!mapaCeldas.TryGetValue(coord, out HexCelda vecina)) continue;
            if (vecina.terreno == TipoTerreno.Agua || vecina.costeMovimiento >= 999) continue;
            if (Unidad.EnCelda(vecina) != null) continue;

            int amenaza = mapaPeligro[vecina];
            float infRival = (InfluenceMapManager.Instancia != null)
                ? InfluenceMapManager.Instancia.ObtenerValor(capaRival, vecina)
                : 0f;

            if (amenaza < menorAmenaza || (amenaza == menorAmenaza && infRival < menorInfluenciaRival))
            {
                menorAmenaza = amenaza;
                menorInfluenciaRival = infRival;
                mejorVecina = vecina;
            }
        }

        return mejorVecina;
    }

    // =========================================================================
    // ESTRATEGIA (Preguntas 7, 8 y 9)
    // =========================================================================

    /// <summary>
    /// P7: ¿Qué aliados pueden llegar a tiempo junto a una unidad en peligro en este turno?
    /// </summary>
    public static List<Unidad> ObtenerAliadosQueLleganAAyudar(Unidad unidadEnPeligro, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        List<Unidad> refuerzos = new List<Unidad>();
        if (unidadEnPeligro == null || unidadEnPeligro.CeldaActual == null) return refuerzos;

        foreach (Unidad aliado in Unidad.Todas)
        {
            if (aliado == null || aliado == unidadEnPeligro || aliado.EstaMuerta) continue;
            if (aliado.jugadorId != unidadEnPeligro.jugadorId) continue;

            var alcanzables = ObtenerCasillasAlcanzablesTurno(aliado, mapaCeldas);
            foreach (HexCelda c in alcanzables)
            {
                int dist = HexGridUtils.CalcularDistanciaHex(
                    new Vector2Int(c.q, c.r),
                    new Vector2Int(unidadEnPeligro.CeldaActual.q, unidadEnPeligro.CeldaActual.r));

                if (dist == 1)
                {
                    refuerzos.Add(aliado);
                    break;
                }
            }
        }
        return refuerzos;
    }

    /// <summary>
    /// P8: Devuelve los enemigos a los que esta unidad puede llegar y atacar en este mismo turno
    /// (moviéndose a una casilla alcanzable desde la cual el enemigo quede dentro de su AlcanceAtaque).
    /// </summary>
    public static List<Unidad> ObtenerEnemigosAtacablesEsteTurno(Unidad atacante, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        List<Unidad> atacables = new List<Unidad>();
        if (atacante == null || atacante.EstaMuerta || atacante.HaAtacado || atacante.CeldaActual == null) return atacables;

        // Casillas desde donde puede disparar/golpear este turno (su posición actual + las alcanzables)
        List<HexCelda> posicionesPosibles = ObtenerCasillasAlcanzablesTurno(atacante, mapaCeldas);
        posicionesPosibles.Add(atacante.CeldaActual);

        foreach (Unidad enemigo in Unidad.Todas)
        {
            if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == atacante.jugadorId || enemigo.CeldaActual == null)
                continue;

            foreach (HexCelda pos in posicionesPosibles)
            {
                int dist = HexGridUtils.CalcularDistanciaHex(
                    new Vector2Int(pos.q, pos.r),
                    new Vector2Int(enemigo.CeldaActual.q, enemigo.CeldaActual.r));

                if (dist >= 1 && dist <= atacante.AlcanceAtaque)
                {
                    atacables.Add(enemigo);
                    break;
                }
            }
        }
        return atacables;
    }

    /// <summary>
    /// P9: Encuentra la estructura/bandera libre más cercana en pasos reales desde 'unidad'.
    /// </summary>
    public static HexCelda ObtenerObjetivoMasCercano(
        Unidad unidad,
        IEnumerable<HexCelda> objetivos,
        Dictionary<Vector2Int, HexCelda> mapaCeldas,
        out int pasosMinimos,
        out int turnosNecesarios)
    {
        pasosMinimos = int.MaxValue;
        turnosNecesarios = -1;
        HexCelda masCercano = null;

        if (unidad == null || unidad.CeldaActual == null) return null;

        var rutas = CalcularMapaRutas(unidad.CeldaActual, mapaCeldas, unidad, ignorarUnidades: true);

        foreach (HexCelda obj in objetivos)
        {
            if (obj == null) continue;
            if (rutas.TryGetValue(obj, out InfoRutaHex info) && info.pasos < pasosMinimos)
            {
                pasosMinimos = info.pasos;
                masCercano = obj;
            }
        }

        if (masCercano != null)
        {
            turnosNecesarios = Mathf.CeilToInt((float)pasosMinimos / Mathf.Max(1, unidad.rangoMovimientoCasillas));
        }

        return masCercano;
    }
}