using System;
using System.Collections.Generic;

/// <summary>
/// Cola de prioridad con un monticulo binario (min-heap): siempre saca el elemento MENOR segun 'comparar'.
/// La usan A* (lista abierta) y Dijkstra (casillas abiertas) en lugar de recorrer una lista entera.
/// - Meter: O(log n)   - Sacar el menor: O(log n)   (con una lista: sacar el menor es O(n))
/// Asi la busqueda completa pasa de O(V^2) a O((V + E) log V); en una rejilla hexagonal E <= 6V, es decir, O(V log V).
/// Unity no trae System.Collections.Generic.PriorityQueue, por eso esta clase.
/// </summary>
public class MonticuloBinario<T>
{
    private readonly List<T> elementos = new List<T>();
    private readonly Comparison<T> comparar;

    /// <param name="comparar">Negativo si a debe salir antes que b.</param>
    public MonticuloBinario(Comparison<T> comparar)
    {
        this.comparar = comparar;
    }

    public int Count => elementos.Count;

    /// <summary>Mete un elemento y lo sube hasta su sitio. O(log n).</summary>
    public void Meter(T elemento)
    {
        elementos.Add(elemento);
        int i = elementos.Count - 1;
        while (i > 0)
        {
            int padre = (i - 1) / 2;
            if (comparar(elementos[i], elementos[padre]) >= 0) break;
            Intercambiar(i, padre);
            i = padre;
        }
    }

    /// <summary>Saca el menor: pone el ultimo en la raiz y lo baja hasta su sitio. O(log n).</summary>
    public T SacarMenor()
    {
        T menor = elementos[0];
        int ultimo = elementos.Count - 1;
        elementos[0] = elementos[ultimo];
        elementos.RemoveAt(ultimo);

        int i = 0;
        int n = elementos.Count;
        while (true)
        {
            int izq = 2 * i + 1, der = izq + 1, minimo = i;
            if (izq < n && comparar(elementos[izq], elementos[minimo]) < 0) minimo = izq;
            if (der < n && comparar(elementos[der], elementos[minimo]) < 0) minimo = der;
            if (minimo == i) break;
            Intercambiar(i, minimo);
            i = minimo;
        }
        return menor;
    }

    private void Intercambiar(int a, int b)
    {
        T tmp = elementos[a];
        elementos[a] = elementos[b];
        elementos[b] = tmp;
    }
}
