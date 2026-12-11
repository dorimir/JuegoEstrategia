using System.Collections.Generic;
using UnityEngine;

public struct InfoRutaHex
{
    public int puntos;         // Puntos de movimiento gastados hasta aquí (coste de cada casilla para la unidad). Es SIEMPRE el mínimo.
    public int pasos;          // Casillas recorridas en esa ruta (desempate: a igual coste, la ruta más corta)
    public HexCelda padre;     // Casilla anterior para reconstruir el camino
    public bool ocupada;       // Casilla con una unidad que bloquea: se puede "alcanzar" (atacar, amenazar) pero no atravesar ni pisar
    internal NodoRutaHex nodo; // Ruta completa (la usa ReconstruirCamino; con limite de casillas el padre solo no basta)
}

/// <summary>Un estado de la busqueda: casilla + puntos y casillas gastados para llegar por esta ruta.</summary>
internal class NodoRutaHex
{
    public HexCelda celda;
    public int puntos;
    public int pasos;
    public NodoRutaHex padre;
    public int orden;    // orden de llegada (ultimo desempate: el que llego antes)
}

/// <summary>
/// Dijkstra sobre el tablero hexagonal con PUNTOS DE MOVIMIENTO:
/// entrar en una casilla gasta Unidad.CosteMovimientoEn(casilla) (terreno, -1 favorito, +1 penalizado, mínimo 1).
/// - Orden de exploración: primero menos puntos; a igualdad, menos casillas.
/// - Casillas abiertas en un MonticuloBinario: sacar la mejor cuesta O(log V), asi la busqueda es O(V log V) y no O(V^2).
/// - El mapa de influencia NO gasta puntos: se usa con RiesgoPara (0..1) para puntuar dónde terminar,
///   y A* lo usa para elegir el camino más seguro.
/// </summary>
public static class DijkstraHex
{
    private static readonly Vector2Int[] DireccionesHex = new Vector2Int[]
    {
        new Vector2Int(1, 0), new Vector2Int(1, -1), new Vector2Int(0, -1),
        new Vector2Int(-1, 0), new Vector2Int(-1, 1), new Vector2Int(0, 1)
    };

    /// <summary>
    /// Calcula, desde 'origen', los puntos mínimos para llegar a cada casilla.
    /// - unidad: da el coste de cada casilla para ella (si es null, el coste base del terreno, mínimo 1).
    /// - ignorarUnidades: las unidades no bloquean (para estimar distancias/turnos).
    /// - bloquearTodasUnidades: cualquier unidad bloquea (como A* y Unidad.CasillasAlcanzables).
    ///   Si es false, solo bloquean las unidades de otro bando que 'unidad'.
    /// - maxPuntos: no gasta más puntos que estos (los que le quedan en el turno).
    /// - maxPasos: no recorre más casillas que estas (las que le quedan de su rango de movimiento este turno).
    ///   Con este límite una casilla puede alcanzarse por una ruta barata pero larga o por otra cara pero corta:
    ///   cada (casilla, casillas recorridas) se guarda aparte para no perder la que sí cabe en el rango.
    /// - registrarOcupadas: las casillas con unidad que bloquea se guardan (marcadas 'ocupada') aunque no se atraviesan.
    /// </summary>
    public static Dictionary<HexCelda, InfoRutaHex> CalcularMapaRutas(
        HexCelda origen,
        Dictionary<Vector2Int, HexCelda> mapaCeldas,
        Unidad unidad = null,
        bool ignorarUnidades = false,
        bool bloquearTodasUnidades = false,
        int maxPuntos = int.MaxValue,
        bool registrarOcupadas = false,
        int maxPasos = int.MaxValue)
    {
        Dictionary<HexCelda, InfoRutaHex> resultados = new Dictionary<HexCelda, InfoRutaHex>();
        if (origen == null || mapaCeldas == null) return resultados;

        bool limitePasos = maxPasos != int.MaxValue;

        // Estados abiertos en un monticulo binario (sacar el de menos puntos en O(log n))
        // y mejor coste conocido por estado (casilla, casillas recorridas si hay límite)
        MonticuloBinario<NodoRutaHex> abiertos = new MonticuloBinario<NodoRutaHex>(CompararNodos);
        int llegadas = 0;
        Dictionary<(HexCelda, int), int> mejorPuntos = new Dictionary<(HexCelda, int), int>();
        HashSet<(HexCelda, int)> cerrados = new HashSet<(HexCelda, int)>();

        NodoRutaHex raiz = new NodoRutaHex { celda = origen, puntos = 0, pasos = 0, padre = null };
        raiz.orden = llegadas++;
        abiertos.Meter(raiz);
        mejorPuntos[(origen, 0)] = 0;

        while (abiertos.Count > 0)
        {
            // Sacar el estado de menos puntos; a igualdad, el de menos casillas
            NodoRutaHex actual = abiertos.SacarMenor();

            (HexCelda, int) clave = (actual.celda, limitePasos ? actual.pasos : 0);
            if (!cerrados.Add(clave)) continue;

            // El primer estado que sale de cada casilla es el mejor (menos puntos, luego menos casillas)
            if (!resultados.ContainsKey(actual.celda)) resultados[actual.celda] = Info(actual, false);

            if (actual.pasos >= maxPasos) continue;   // rango agotado: no sigue desde aquí

            foreach (Vector2Int dir in DireccionesHex)
            {
                Vector2Int coordVecino = new Vector2Int(actual.celda.q + dir.x, actual.celda.r + dir.y);
                if (!mapaCeldas.TryGetValue(coordVecino, out HexCelda vecino) || vecino == null) continue;

                // Agua u obstáculos intransitables
                int coste = CostePuntos(vecino, unidad);
                if (coste == Unidad.CosteIntransitable) continue;

                // No le llegan los puntos para entrar en esta casilla
                long puntosNuevos = (long)actual.puntos + coste;
                if (puntosNuevos > maxPuntos) continue;

                NodoRutaHex nuevo = new NodoRutaHex { celda = vecino, puntos = (int)puntosNuevos, pasos = actual.pasos + 1, padre = actual };

                bool bloqueada = !ignorarUnidades && Bloquea(Unidad.EnCelda(vecino), unidad, bloquearTodasUnidades);
                if (bloqueada)
                {
                    // Se registra (se puede amenazar/atacar) pero no se atraviesa
                    if (registrarOcupadas)
                    {
                        InfoRutaHex info = Info(nuevo, true);
                        if (!resultados.TryGetValue(vecino, out InfoRutaHex previa) || EsMejor(info, previa)) resultados[vecino] = info;
                    }
                    continue;
                }

                (HexCelda, int) claveVecino = (vecino, limitePasos ? nuevo.pasos : 0);
                if (cerrados.Contains(claveVecino)) continue;
                if (mejorPuntos.TryGetValue(claveVecino, out int conocidos) && conocidos <= nuevo.puntos) continue;

                mejorPuntos[claveVecino] = nuevo.puntos;
                nuevo.orden = llegadas++;
                abiertos.Meter(nuevo);
            }
        }

        return resultados;
    }

    /// <summary>Menos puntos; a igualdad, menos casillas; despues, el que llego antes.</summary>
    private static int CompararNodos(NodoRutaHex a, NodoRutaHex b)
    {
        if (a.puntos != b.puntos) return a.puntos.CompareTo(b.puntos);
        if (a.pasos != b.pasos) return a.pasos.CompareTo(b.pasos);
        return a.orden.CompareTo(b.orden);
    }

    private static InfoRutaHex Info(NodoRutaHex n, bool ocupada)
    {
        return new InfoRutaHex
        {
            puntos = n.puntos,
            pasos = n.pasos,
            padre = n.padre != null ? n.padre.celda : null,
            ocupada = ocupada,
            nodo = n
        };
    }

    /// <summary>Menos puntos gana; a igualdad de puntos, menos casillas.</summary>
    private static bool EsMejor(InfoRutaHex a, InfoRutaHex b)
    {
        return a.puntos < b.puntos || (a.puntos == b.puntos && a.pasos < b.pasos);
    }

    private static bool Bloquea(Unidad enCasilla, Unidad quienSeMueve, bool bloquearTodasUnidades)
    {
        if (enCasilla == null || enCasilla.EstaMuerta) return false;
        if (bloquearTodasUnidades) return true;
        return quienSeMueve != null && enCasilla.jugadorId != quienSeMueve.jugadorId;
    }

    /// <summary>Puntos que gasta la unidad al entrar (los mismos que descuenta TurnManager).</summary>
    private static int CostePuntos(HexCelda celda, Unidad unidad)
    {
        if (celda == null || celda.terreno == TipoTerreno.Agua || celda.terreno == TipoTerreno.Cuartel || celda.costeMovimiento >= 999) return Unidad.CosteIntransitable;
        return unidad != null ? unidad.CosteMovimientoEn(celda) : Mathf.Max(1, celda.costeMovimiento);
    }

    public static List<HexCelda> ReconstruirCamino(HexCelda origen, HexCelda destino, Dictionary<HexCelda, InfoRutaHex> rutas)
    {
        List<HexCelda> camino = new List<HexCelda>();
        if (origen == null || destino == null || !rutas.ContainsKey(destino)) return camino;

        // Ruta exacta guardada por la búsqueda
        for (NodoRutaHex n = rutas[destino].nodo; n != null; n = n.padre)
        {
            camino.Add(n.celda);
            if (n.celda == origen) break;
        }

        camino.Reverse();
        return camino;
    }

    private static int JugadorDe(Propietario bando) => bando == Propietario.IA ? 1 : 0;

    private static int Distancia(HexCelda a, HexCelda b)
    {
        return HexGridUtils.CalcularDistanciaHex(new Vector2Int(a.q, a.r), new Vector2Int(b.q, b.r));
    }

    // =========================================================================
    // MOVIMIENTO (Preguntas 1, 2 y 3)
    // =========================================================================

    /// <summary>
    /// P1: ¿A qué casillas libres puede llegar esta unidad en este desplazamiento?
    /// (Dentro de su rango de casillas y pagables con los puntos que le quedan en el turno.)
    /// Cualquier unidad bloquea el paso (igual que A*).
    /// </summary>
    public static List<HexCelda> ObtenerCasillasAlcanzablesTurno(Unidad unidad, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        return new List<HexCelda>(RutasAlcanzablesTurno(unidad, mapaCeldas).Keys);
    }

    /// <summary>Como P1, pero devuelve también las rutas (para sacar el camino con ReconstruirCamino).</summary>
    public static Dictionary<HexCelda, InfoRutaHex> RutasAlcanzablesTurno(Unidad unidad, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        Dictionary<HexCelda, InfoRutaHex> validas = new Dictionary<HexCelda, InfoRutaHex>();
        if (unidad == null || unidad.EstaMuerta || unidad.CeldaActual == null) return validas;

        int puntos = unidad.PuntosDisponibles();
        if (puntos <= 0) return validas;

        var rutas = CalcularMapaRutas(unidad.CeldaActual, mapaCeldas, unidad,
            ignorarUnidades: false, bloquearTodasUnidades: true, maxPuntos: puntos,
            maxPasos: unidad.CasillasDisponibles());

        foreach (var kvp in rutas)
        {
            if (kvp.Key == unidad.CeldaActual) continue;
            if (kvp.Key.terreno == TipoTerreno.Cuartel) continue;   // en un cuartel no se puede entrar
            if (Unidad.EnCelda(kvp.Key) == null) validas[kvp.Key] = kvp.Value;
        }
        return validas;
    }

    /// <summary>
    /// P2: De las casillas alcanzables, ¿cuál es la mejor para terminar el movimiento?
    /// (Cerca del objetivo en puntos + segura según el mapa de influencia + buen bonus de defensa + terreno favorito)
    /// incluirQuedarse: la casilla actual también compite; si gana, devuelve la casilla actual (= no moverse).
    /// </summary>
    public static HexCelda ObtenerMejorCasillaDestino(
        Unidad unidad,
        HexCelda objetivo,
        Dictionary<Vector2Int, HexCelda> mapaCeldas,
        float pesoCercania = 3f,
        float pesoDefensa = 1.5f,
        float pesoPeligroInfluencia = 4f,
        bool incluirQuedarse = false)
    {
        if (unidad == null) return null;
        List<HexCelda> candidatas = ObtenerCasillasAlcanzablesTurno(unidad, mapaCeldas);
        if (incluirQuedarse && unidad.CeldaActual != null) candidatas.Add(unidad.CeldaActual);
        if (candidatas.Count == 0) return null;

        // Puntos que faltarían desde cada casilla hasta el objetivo (sin contar unidades: se habrán movido)
        var rutasDesdeObjetivo = (objetivo != null)
            ? CalcularMapaRutas(objetivo, mapaCeldas, unidad, ignorarUnidades: true)
            : null;

        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        HexCelda mejorCelda = null;
        float mejorPuntuacion = float.MinValue;

        foreach (HexCelda celda in candidatas)
        {
            float puntuacion = 0f;

            if (rutasDesdeObjetivo != null)
            {
                // Una casilla desde la que no se llega al objetivo no puede ganar a una que sí
                if (!rutasDesdeObjetivo.TryGetValue(celda, out InfoRutaHex infoObj)) continue;
                puntuacion -= infoObj.puntos * pesoCercania;
            }

            puntuacion += celda.bonusDefensa * pesoDefensa;

            if (celda.terreno == unidad.TerrenoFavorito) puntuacion += 1.5f;
            else if (celda.terreno == unidad.TerrenoPenalizado) puntuacion -= 1.5f;

            // Riesgo 0..1 (0 = seguro, 1 = dominio total del rival), el mismo que usa A*
            // (sin contar la influencia de la propia unidad: no protege la casilla a la que va)
            if (influencia != null)
            {
                puntuacion -= influencia.RiesgoTropasPara(unidad, celda) * pesoPeligroInfluencia;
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
    /// P3 y P10: ¿Cuántos puntos y cuántos turnos (aprox.) necesita esta unidad para llegar a una casilla?
    /// (Ignora las unidades: se habrán movido.)
    /// </summary>
    public static int CalcularTurnosHasta(Unidad unidad, HexCelda destino, Dictionary<Vector2Int, HexCelda> mapaCeldas, out int puntosNecesarios)
    {
        puntosNecesarios = -1;
        if (unidad == null || unidad.CeldaActual == null || destino == null) return -1;

        var rutas = CalcularMapaRutas(unidad.CeldaActual, mapaCeldas, unidad, ignorarUnidades: true);
        if (!rutas.TryGetValue(destino, out InfoRutaHex info)) return -1;

        puntosNecesarios = info.puntos;
        return Mathf.CeilToInt((float)puntosNecesarios / Mathf.Max(1, unidad.PuntosMovimientoPorTurno));
    }

    // =========================================================================
    // RECLUTAR Y MAPA DE PELIGRO (Preguntas 4, 5, 6 y 11)
    // =========================================================================

    /// <summary>
    /// P11: Para cada casilla, ¿cuántos enemigos pueden llegar a ella en su próximo turno?
    /// (Con todos sus puntos y todo su rango de casillas del turno: los dos límites que tiene al moverse.)
    /// - Una casilla ocupada (por ejemplo, mi unidad sobre mi bandera) también cuenta si el enemigo puede llegar junto a ella.
    /// - contarAtaque: cuenta además las casillas que el enemigo puede atacar desde donde llega (su alcance de ataque).
    /// - sumarAtaque: en vez de contar enemigos (1 por enemigo), suma su ATAQUE: el daño que pueden hacer en esa casilla.
    /// </summary>
    public static Dictionary<HexCelda, int> CalcularMapaPeligroEnemigo(Propietario miBando, Dictionary<Vector2Int, HexCelda> mapaCeldas, bool contarAtaque = false, bool sumarAtaque = false)
    {
        Dictionary<HexCelda, int> amenazas = new Dictionary<HexCelda, int>();
        foreach (HexCelda c in mapaCeldas.Values) if (c != null) amenazas[c] = 0;

        foreach (Unidad u in Unidad.Todas)
        {
            if (u == null || u.EstaMuerta || u.propietario == miBando || u.propietario == Propietario.Nadie || u.CeldaActual == null)
                continue;

            var rutasEnemigo = CalcularMapaRutas(u.CeldaActual, mapaCeldas, u,
                ignorarUnidades: false, bloquearTodasUnidades: true,
                maxPuntos: u.PuntosMovimientoPorTurno, registrarOcupadas: true,
                maxPasos: u.rangoMovimientoCasillas);

            HashSet<HexCelda> amenazadas = new HashSet<HexCelda>();
            foreach (var kvp in rutasEnemigo)
            {
                amenazadas.Add(kvp.Key);

                // Desde una casilla donde puede quedarse, también amenaza lo que tenga a tiro
                // (misma regla que Unidad.EstaEnAlcance: alcance y patrón de ataque)
                if (contarAtaque && !kvp.Value.ocupada)
                {
                    amenazadas.UnionWith(HexGridUtils.ObtenerCasillasEnRango(
                        kvp.Key, u.AlcanceAtaque, mapaCeldas, attacking: true, tipoAtaque: u.TipoAtaqueUnidad));
                }
            }

            // Cada enemigo cuenta una sola vez por casilla: 1, o su ataque si sumarAtaque
            int valor = sumarAtaque ? CombateManager.CalcularAtaque(u) : 1;
            foreach (HexCelda c in amenazadas)
                if (amenazas.ContainsKey(c)) amenazas[c] += valor;
        }

        return amenazas;
    }

    /// <summary>
    /// P4 y P6: Estructuras propias (cuarteles o banderas) que un enemigo puede pisar en su próximo turno.
    /// Pedir TipoTerreno.Bandera incluye también la BanderaCentral.
    /// </summary>
    public static List<HexCelda> ObtenerEstructurasEnPeligro(Propietario miBando, TipoTerreno tipoEstructura, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        List<HexCelda> enPeligro = new List<HexCelda>();
        var mapaPeligro = CalcularMapaPeligroEnemigo(miBando, mapaCeldas);

        foreach (HexCelda c in mapaCeldas.Values)
        {
            if (c == null || c.propietario != miBando) continue;

            bool esDelTipo = c.terreno == tipoEstructura
                || (tipoEstructura == TipoTerreno.Bandera && c.terreno == TipoTerreno.BanderaCentral);

            if (esDelTipo && mapaPeligro[c] > 0) enPeligro.Add(c);
        }
        return enPeligro;
    }

    /// <summary>
    /// P5: De las casillas libres junto a mi cuartel, devuelve la menos amenazada por enemigos
    /// (desempate: menor riesgo en el mapa de influencia de tropas, 0..1).
    /// </summary>
    public static HexCelda ObtenerCasillaReclutamientoMasSegura(HexCelda cuartel, Propietario miBando, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        if (cuartel == null) return null;

        var mapaPeligro = CalcularMapaPeligroEnemigo(miBando, mapaCeldas);
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        int miJugador = JugadorDe(miBando);

        HexCelda mejorVecina = null;
        int menorAmenaza = int.MaxValue;
        float menorRiesgo = float.MaxValue;

        foreach (Vector2Int dir in DireccionesHex)
        {
            Vector2Int coord = new Vector2Int(cuartel.q + dir.x, cuartel.r + dir.y);
            if (!mapaCeldas.TryGetValue(coord, out HexCelda vecina) || vecina == null) continue;
            if (vecina.terreno == TipoTerreno.Agua || vecina.costeMovimiento >= 999) continue;
            if (Unidad.EnCelda(vecina) != null) continue;

            int amenaza = mapaPeligro[vecina];
            float riesgo = (influencia != null)
                ? influencia.RiesgoPara(miJugador, TipoMapaInfluencia.TropasFusionado, vecina)
                : 0f;

            if (amenaza < menorAmenaza || (amenaza == menorAmenaza && riesgo < menorRiesgo))
            {
                menorAmenaza = amenaza;
                menorRiesgo = riesgo;
                mejorVecina = vecina;
            }
        }

        return mejorVecina;
    }

    // =========================================================================
    // ESTRATEGIA (Preguntas 7, 8 y 9)
    // =========================================================================

    /// <summary>
    /// P7: ¿Qué aliados pueden estar junto a una unidad en peligro en este turno (con sus puntos)?
    /// Cuenta también los que ya están pegados a ella. soloProtectores: solo los que responden a la campana.
    /// </summary>
    public static List<Unidad> ObtenerAliadosQueLleganAAyudar(Unidad unidadEnPeligro, Dictionary<Vector2Int, HexCelda> mapaCeldas, bool soloProtectores = false)
    {
        List<Unidad> refuerzos = new List<Unidad>();
        if (unidadEnPeligro == null || unidadEnPeligro.CeldaActual == null) return refuerzos;

        foreach (Unidad aliado in Unidad.Todas)
        {
            if (aliado == null || aliado == unidadEnPeligro || aliado.EstaMuerta || aliado.CeldaActual == null) continue;
            if (aliado.jugadorId != unidadEnPeligro.jugadorId) continue;
            if (soloProtectores && !(aliado is UnidadSecundaria protector && protector.EsProtector)) continue;

            if (Distancia(aliado.CeldaActual, unidadEnPeligro.CeldaActual) == 1)
            {
                refuerzos.Add(aliado);
                continue;
            }

            foreach (HexCelda c in ObtenerCasillasAlcanzablesTurno(aliado, mapaCeldas))
            {
                if (Distancia(c, unidadEnPeligro.CeldaActual) == 1)
                {
                    refuerzos.Add(aliado);
                    break;
                }
            }
        }
        return refuerzos;
    }

    /// <summary>
    /// P8: Enemigos a los que esta unidad puede llegar y atacar en este mismo turno
    /// (moviéndose a una casilla alcanzable con sus puntos desde la cual el enemigo quede dentro de su alcance y patrón de ataque).
    /// </summary>
    public static List<Unidad> ObtenerEnemigosAtacablesEsteTurno(Unidad atacante, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        List<Unidad> atacables = new List<Unidad>();
        if (atacante == null || atacante.EstaMuerta || atacante.HaAtacado || atacante.CeldaActual == null) return atacables;

        // Casillas desde donde puede golpear este turno (su posición actual + las alcanzables)
        List<HexCelda> posicionesPosibles = ObtenerCasillasAlcanzablesTurno(atacante, mapaCeldas);
        posicionesPosibles.Add(atacante.CeldaActual);

        foreach (Unidad enemigo in Unidad.Todas)
        {
            if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == atacante.jugadorId || enemigo.CeldaActual == null)
                continue;

            foreach (HexCelda pos in posicionesPosibles)
            {
                if (AlcanzaDesde(atacante, pos, enemigo.CeldaActual, mapaCeldas))
                {
                    atacables.Add(enemigo);
                    break;
                }
            }
        }
        return atacables;
    }

    /// <summary>¿Alcanzaría 'u' la casilla 'objetivo' si estuviera en 'desde'? (misma regla que Unidad.EstaEnAlcance)</summary>
    public static bool AlcanzaDesde(Unidad u, HexCelda desde, HexCelda objetivo, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        if (u == null || desde == null || objetivo == null || desde == objetivo) return false;
        return HexGridUtils.ObtenerCasillasEnRango(
            desde, u.AlcanceAtaque, mapaCeldas, attacking: true, tipoAtaque: u.TipoAtaqueUnidad).Contains(objetivo);
    }

    /// <summary>
    /// La mejor casilla alcanzable este turno (o la actual) desde la que atacar a 'objetivo':
    /// buena defensa, poco riesgo, terreno favorito y sin alejarse de más. null si no puede atacarlo este turno.
    /// </summary>
    public static HexCelda ObtenerCasillaDeAtaque(Unidad atacante, Unidad objetivo, Dictionary<Vector2Int, HexCelda> mapaCeldas)
    {
        if (atacante == null || atacante.CeldaActual == null || objetivo == null || objetivo.CeldaActual == null) return null;

        List<HexCelda> candidatas = ObtenerCasillasAlcanzablesTurno(atacante, mapaCeldas);
        candidatas.Add(atacante.CeldaActual);

        InfluenceMapManager influencia = InfluenceMapManager.Instancia;
        HexCelda mejor = null;
        float mejorPuntuacion = float.MinValue;

        foreach (HexCelda c in candidatas)
        {
            if (!AlcanzaDesde(atacante, c, objetivo.CeldaActual, mapaCeldas)) continue;

            float puntuacion = c.bonusDefensa * 1.5f - 0.1f * Distancia(c, atacante.CeldaActual);
            if (c.terreno == atacante.TerrenoFavorito) puntuacion += 1.5f;
            else if (c.terreno == atacante.TerrenoPenalizado) puntuacion -= 1.5f;
            if (influencia != null) puntuacion -= influencia.RiesgoTropasPara(atacante, c) * 4f;

            if (puntuacion > mejorPuntuacion)
            {
                mejorPuntuacion = puntuacion;
                mejor = c;
            }
        }
        return mejor;
    }

    /// <summary>
    /// P9: El objetivo (bandera, estructura…) que menos puntos le cuesta alcanzar a 'unidad'.
    /// </summary>
    public static HexCelda ObtenerObjetivoMasCercano(
        Unidad unidad,
        IEnumerable<HexCelda> objetivos,
        Dictionary<Vector2Int, HexCelda> mapaCeldas,
        out int puntosMinimos,
        out int turnosNecesarios)
    {
        puntosMinimos = int.MaxValue;
        turnosNecesarios = -1;
        HexCelda masCercano = null;

        if (unidad == null || unidad.CeldaActual == null || objetivos == null) return null;

        var rutas = CalcularMapaRutas(unidad.CeldaActual, mapaCeldas, unidad, ignorarUnidades: true);

        foreach (HexCelda obj in objetivos)
        {
            if (obj == null) continue;
            if (rutas.TryGetValue(obj, out InfoRutaHex info) && info.puntos < puntosMinimos)
            {
                puntosMinimos = info.puntos;
                masCercano = obj;
            }
        }

        if (masCercano != null)
        {
            turnosNecesarios = Mathf.CeilToInt((float)puntosMinimos / Mathf.Max(1, unidad.PuntosMovimientoPorTurno));
        }

        return masCercano;
    }
}
