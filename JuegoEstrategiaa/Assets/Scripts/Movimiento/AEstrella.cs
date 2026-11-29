using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A* sobre el tablero hexagonal.
/// - Bloquean el paso: el agua (costeMovimiento >= 999) y CUALQUIER unidad (aliada o enemiga).
/// - maxPasos: el camino nunca tiene mas casillas que esas (rango / puntos que le quedan a la unidad).
/// - Coste de cada paso: terreno + riesgo de los mapas de influencia (0..1, sin negativos).
/// </summary>
public static class AEstrella
{
    /// <summary>Activar solo para depurar: escribe en consola el coste de cada casilla con riesgo.</summary>
    public static bool MostrarDepuracion = false;

    public static List<HexCelda> BuscarCamino(HexCelda inicio, HexCelda destino, Dictionary<Vector2Int, HexCelda> mapa,
        int jugadorId = 0, float pesoEstructuras = 2f, bool esAtaque = false, float pesoMovimiento = 1f, float pesoTropas = 4f,
        int maxPasos = int.MaxValue)
    {
        if (inicio == null || destino == null || mapa == null) return null;
        if (inicio == destino) return new List<HexCelda> { inicio };
        if (!EsTransitable(destino)) return null;               // no se puede terminar en agua ni en una casilla ocupada

        bool limitado = maxPasos != int.MaxValue;
        if (limitado && Distancia(inicio, destino) > maxPasos) return null;

        // Con limite de pasos, una misma casilla puede alcanzarse con distintos pasos gastados:
        // se guardan por separado para no perder un camino mas corto aunque sea algo mas caro.
        List<NodoA> abierta = new List<NodoA>();
        Dictionary<(HexCelda, int), NodoA> abiertos = new Dictionary<(HexCelda, int), NodoA>();
        HashSet<(HexCelda, int)> cerrada = new HashSet<(HexCelda, int)>();

        NodoA raiz = new NodoA(inicio, null, 0, Distancia(inicio, destino), 0);
        abierta.Add(raiz);
        abiertos[(inicio, 0)] = raiz;

        while (abierta.Count > 0)
        {
            NodoA actual = SacarMejor(abierta);
            (HexCelda, int) claveActual = (actual.celda, limitado ? actual.pasos : 0);
            abiertos.Remove(claveActual);

            if (actual.celda == destino) return Reconstruir(actual);

            cerrada.Add(claveActual);

            foreach (HexCelda vecino in HexGridUtils.ObtenerVecinos(new Vector2Int(actual.celda.q, actual.celda.r), mapa))
            {
                if (!EsTransitable(vecino)) continue;

                int pasos = actual.pasos + 1;
                int h = Distancia(vecino, destino);
                if (limitado && pasos + h > maxPasos) continue;  // ya no llega a tiempo

                (HexCelda, int) clave = (vecino, limitado ? pasos : 0);
                if (cerrada.Contains(clave)) continue;

                int g = actual.g + CostePaso(vecino, jugadorId, pesoEstructuras, esAtaque, pesoMovimiento, pesoTropas);

                if (abiertos.TryGetValue(clave, out NodoA existente))
                {
                    if (g < existente.g)
                    {
                        existente.g = g;
                        existente.f = g + existente.h;
                        existente.padre = actual;
                    }
                }
                else
                {
                    NodoA nuevo = new NodoA(vecino, actual, g, h, pasos);
                    abierta.Add(nuevo);
                    abiertos[clave] = nuevo;
                }
            }
        }

        return null;
    }

    /// <summary>Se puede pisar: no es agua y no hay ninguna unidad (aliada o enemiga).</summary>
    public static bool EsTransitable(HexCelda celda)
    {
        return celda != null && celda.costeMovimiento < 999 && Unidad.EnCelda(celda) == null;
    }

    /// <summary>Terreno + riesgo de tropas + riesgo de estructuras. Nunca menor que 1 (asi la heuristica es valida).</summary>
    private static int CostePaso(HexCelda celda, int jugadorId, float pesoEstructuras, bool esAtaque, float pesoMovimiento, float pesoTropas)
    {
        InfluenceMapManager influencia = InfluenceMapManager.Instancia;

        float riesgoTropas = (influencia != null && pesoTropas > 0f)
            ? influencia.RiesgoPara(jugadorId, TipoMapaInfluencia.TropasFusionado, celda) : 0f;
        float riesgoEstructuras = (!esAtaque && influencia != null && pesoEstructuras > 0f)
            ? influencia.RiesgoPara(jugadorId, TipoMapaInfluencia.EstructurasFusionado, celda) : 0f;

        int costeTerreno = Mathf.RoundToInt(celda.costeMovimiento * pesoMovimiento);
        int penalizacionTropas = Mathf.RoundToInt(riesgoTropas * pesoTropas);
        int penalizacionEstructuras = Mathf.RoundToInt(riesgoEstructuras * pesoEstructuras);
        int coste = Mathf.Max(1, costeTerreno + penalizacionTropas + penalizacionEstructuras);

        if (MostrarDepuracion && riesgoTropas > 0f)
        {
            Debug.Log($"[AEstrella] ({celda.q}, {celda.r}) terreno={costeTerreno} riesgoTropas={riesgoTropas:0.00} " +
                      $"-> +{penalizacionTropas} | estructuras +{penalizacionEstructuras} | paso={coste}");
        }
        return coste;
    }

    private static NodoA SacarMejor(List<NodoA> abierta)
    {
        int mejor = 0;
        for (int i = 1; i < abierta.Count; i++)
        {
            // Menor f; a igualdad, el mas cercano al destino
            if (abierta[i].f < abierta[mejor].f || (abierta[i].f == abierta[mejor].f && abierta[i].h < abierta[mejor].h)) mejor = i;
        }
        NodoA nodo = abierta[mejor];
        abierta.RemoveAt(mejor);
        return nodo;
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
