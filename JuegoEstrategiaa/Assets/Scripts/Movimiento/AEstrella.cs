using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A* sobre el tablero hexagonal. Planea el camino COMPLETO hasta la meta (dentro del rango de casillas
/// si se pasa maxPasos); los puntos de movimiento no lo limitan aqui: la unidad recorre despues el tramo
/// que pueda pagar y se para al quedarse sin puntos, como un coche sin gasolina (Unidad.TramoQuePuedeRecorrer).
/// - Bloquean el paso: el agua (costeMovimiento >= 999), los cuarteles y CUALQUIER unidad (aliada o enemiga).
/// - Coste de cada paso = puntos de movimiento que gasta la unidad en esa casilla (Unidad.CosteMovimientoEn)
///   + riesgo de los mapas de influencia (0..1, sin negativos) multiplicado por sus pesos.
///   Asi el camino elegido evita las zonas dominadas por el enemigo aunque gaste algo mas de puntos.
/// - Regla "pasar junto a un enemigo": cada enemigo al lado de una casilla por la que PASA suma PesoPasoJuntoEnemigo
///   a su coste (al pasar por ahi, la unidad pierde -1 de ataque y -1 de defensa). Asi A* rodea a los enemigos si puede.
///   La casilla de destino no cuenta: pararse junto a un enemigo (por ejemplo, para atacarlo) no penaliza.
/// - Lista abierta en un MonticuloBinario (O(log V) por nodo) y lista cerrada en un HashSet (O(1)): O(V log V) en total.
/// </summary>
public static class AEstrella
{
    /// <summary>Activar solo para depurar: escribe en consola el coste de cada casilla con riesgo.</summary>
    public static bool MostrarDepuracion = false;

    /// <summary>
    /// Coste extra por cada enemigo junto a una casilla (regla "pasar junto a un enemigo").
    /// 10 es mas que lo que cuesta cualquier casilla de terreno (como mucho 8: montana penalizada 4 x peso de movimiento 2),
    /// asi que dar una casilla de rodeo siempre sale mas barato que pasar junto a un enemigo.
    /// </summary>
    public static int PesoPasoJuntoEnemigo = 10;

    /// <param name="unidad">Unidad que se mueve: da el coste del terreno para ella. Si es null, se usa el coste base de la casilla.</param>
    /// <param name="maxPasos">Maximo de casillas del camino (el rango de movimiento de la unidad). Sin limite por defecto.
    /// Con limite, el camino mas seguro que cabe en el rango: un rodeo que no cabe no se elige.</param>
    public static List<HexCelda> BuscarCamino(HexCelda inicio, HexCelda destino, Dictionary<Vector2Int, HexCelda> mapa,
        int jugadorId = 0, float pesoEstructuras = 2f, bool esAtaque = false, float pesoMovimiento = 1f, float pesoTropas = 4f,
        Unidad unidad = null, int maxPasos = int.MaxValue)
    {
        if (inicio == null || destino == null || mapa == null) return null;
        if (inicio == destino) return new List<HexCelda> { inicio };
        if (!EsTransitable(destino)) return null;               // no se puede terminar en agua ni en una casilla ocupada

        bool limitado = maxPasos != int.MaxValue;
        if (limitado && Distancia(inicio, destino) > maxPasos) return null;

        // Con limite de casillas, una misma casilla puede alcanzarse con distintas casillas recorridas:
        // se guardan por separado para no perder un camino mas corto aunque sea algo mas caro.
        // Lista abierta = monticulo binario (sacar el de menor f en O(log n));
        // 'abiertos' guarda el mejor nodo de cada clave y 'cerrada' las ya expandidas (consultas O(1)).
        MonticuloBinario<NodoA> abierta = new MonticuloBinario<NodoA>(CompararNodos);
        Dictionary<(HexCelda, int), NodoA> abiertos = new Dictionary<(HexCelda, int), NodoA>();
        HashSet<(HexCelda, int)> cerrada = new HashSet<(HexCelda, int)>();
        int llegadas = 0;

        NodoA raiz = new NodoA(inicio, null, 0, Distancia(inicio, destino), 0) { orden = llegadas++ };
        abierta.Meter(raiz);
        abiertos[(inicio, 0)] = raiz;

        while (abierta.Count > 0)
        {
            NodoA actual = abierta.SacarMenor();
            (HexCelda, int) claveActual = (actual.celda, limitado ? actual.pasos : 0);
            // Copia vieja de un nodo que despues se mejoro (el monticulo no puede cambiar su prioridad): se ignora
            if (cerrada.Contains(claveActual) || !abiertos.TryGetValue(claveActual, out NodoA vigente) || vigente != actual) continue;
            abiertos.Remove(claveActual);

            if (actual.celda == destino) return Reconstruir(actual);

            cerrada.Add(claveActual);

            foreach (HexCelda vecino in HexGridUtils.ObtenerVecinos(new Vector2Int(actual.celda.q, actual.celda.r), mapa))
            {
                if (!EsTransitable(vecino)) continue;

                int pasos = actual.pasos + 1;
                int h = Distancia(vecino, destino);
                if (limitado && pasos + h > maxPasos) continue;   // ya no llega dentro del rango

                (HexCelda, int) clave = (vecino, limitado ? pasos : 0);
                if (cerrada.Contains(clave)) continue;

                int g = actual.g + CostePaso(vecino, unidad, jugadorId, pesoEstructuras, esAtaque, pesoMovimiento, pesoTropas, vecino == destino);

                if (abiertos.TryGetValue(clave, out NodoA existente))
                {
                    if (g < existente.g)
                    {
                        // Camino mejor: se mete de nuevo con el coste nuevo (conserva su orden de llegada)
                        NodoA mejorado = new NodoA(vecino, actual, g, existente.h, pasos) { orden = existente.orden };
                        abierta.Meter(mejorado);
                        abiertos[clave] = mejorado;
                    }
                }
                else
                {
                    NodoA nuevo = new NodoA(vecino, actual, g, h, pasos) { orden = llegadas++ };
                    abierta.Meter(nuevo);
                    abiertos[clave] = nuevo;
                }
            }
        }

        return null;
    }

    /// <summary>Se puede pisar: no es agua ni cuartel y no hay ninguna unidad (aliada o enemiga).</summary>
    public static bool EsTransitable(HexCelda celda)
    {
        return celda != null && celda.costeMovimiento < 999 && celda.terreno != TipoTerreno.Cuartel && Unidad.EnCelda(celda) == null;
    }

    /// <summary>
    /// Puntos de movimiento de la casilla para la unidad (x pesoMovimiento) + riesgo de tropas + riesgo de estructuras.
    /// Nunca menor que 1, asi la heuristica (distancia hexagonal) es admisible.
    /// </summary>
    private static int CostePaso(HexCelda celda, Unidad unidad, int jugadorId, float pesoEstructuras, bool esAtaque, float pesoMovimiento, float pesoTropas, bool esDestino)
    {
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;

        // Con unidad: su propia influencia no cuenta (va con ella y no protege el camino)
        float riesgoTropas = 0f;
        if (influencia != null && pesoTropas > 0f)
        {
            riesgoTropas = unidad != null
                ? influencia.RiesgoTropasPara(unidad, celda)
                : influencia.RiesgoPara(jugadorId, TipoMapaInfluencia.TropasFusionado, celda);
        }
        float riesgoEstructuras = (!esAtaque && influencia != null && pesoEstructuras > 0f)
            ? influencia.RiesgoPara(jugadorId, TipoMapaInfluencia.EstructurasFusionado, celda) : 0f;

        int puntosTerreno = unidad != null ? unidad.CosteMovimientoEn(celda) : Mathf.Max(1, celda.costeMovimiento);
        int costeTerreno = Mathf.RoundToInt(puntosTerreno * pesoMovimiento);
        int penalizacionTropas = Mathf.RoundToInt(riesgoTropas * pesoTropas);
        int penalizacionEstructuras = Mathf.RoundToInt(riesgoEstructuras * pesoEstructuras);
        int bando = unidad != null ? unidad.jugadorId : jugadorId;
        int penalizacionPaso = esDestino ? 0 : Unidad.EnemigosVecinos(celda, bando).Count * PesoPasoJuntoEnemigo;
        int coste = Mathf.Max(1, costeTerreno + penalizacionTropas + penalizacionEstructuras + penalizacionPaso);

        if (MostrarDepuracion && riesgoTropas > 0f)
        {
            Debug.Log($"[AEstrella] ({celda.q}, {celda.r}) puntos={puntosTerreno} riesgoTropas={riesgoTropas:0.00} " +
                      $"-> +{penalizacionTropas} | estructuras +{penalizacionEstructuras} | junto a enemigos +{penalizacionPaso} | paso={coste}");
        }
        return coste;
    }

    /// <summary>Menor f; a igualdad, el mas cercano al destino (menor h); despues, el que llego antes.</summary>
    private static int CompararNodos(NodoA a, NodoA b)
    {
        if (a.f != b.f) return a.f.CompareTo(b.f);
        if (a.h != b.h) return a.h.CompareTo(b.h);
        return a.orden.CompareTo(b.orden);
    }

    private static List<HexCelda> Reconstruir(NodoA final)
    {
        List<HexCelda> camino = new List<HexCelda>();
        for (NodoA n = final; n != null; n = n.padre) camino.Insert(0, n.celda);
        return camino;
    }

    private static int Distancia(HexCelda a, HexCelda b)
    {
        return HexGridUtils.CalcularDistanciaHex(new Vector2Int(a.q, a.r), new Vector2Int(b.q, b.r));
    }
}
