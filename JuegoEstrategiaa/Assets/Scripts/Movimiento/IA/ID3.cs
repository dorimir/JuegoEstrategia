using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

// =========================================================================
//  ID3  (Tema 7.1 - Aprendizaje de arboles de decision)
//
//  Aprende un arbol de decision a partir de EJEMPLOS: cada ejemplo es una situacion
//  descrita con atributos discretos (0, 1, 2...) y la clase (la accion correcta).
//
//  Algoritmo (recursivo):
//    1. Si todos los ejemplos son de la misma clase  -> hoja con esa clase.
//    2. Si no quedan atributos                       -> hoja con la clase mayoritaria.
//    3. Si no, se elige el atributo con MAYOR GANANCIA DE INFORMACION, se divide el
//       conjunto por cada uno de sus valores y se repite con cada trozo.
//
//    Entropia(S)    = - suma( p_i * log2(p_i) )          (p_i = proporcion de la clase i)
//    Ganancia(S,A)  = Entropia(S) - suma( |Sv|/|S| * Entropia(Sv) )
//
//  La entropia mide el desorden: 0 = todos iguales, mas alta = mas mezclados.
//  La ganancia dice cuanto orden se consigue al preguntar por un atributo.
// =========================================================================

public class EjemploID3
{
    public int[] valores;   // valor de cada atributo
    public int clase;       // accion correcta para esa situacion

    public EjemploID3(int[] valores, int clase)
    {
        this.valores = valores;
        this.clase = clase;
    }
}

public class NodoDecision
{
    public int atributo = -1;          // atributo por el que pregunta (-1 = es una hoja)
    public int clase = -1;             // clase que devuelve (solo hojas)
    public int claseMayoritaria;       // si llega un valor que no se vio al entrenar, se usa esta
    public int numEjemplos;            // con cuantos ejemplos se construyo este nodo
    public readonly Dictionary<int, NodoDecision> hijos = new Dictionary<int, NodoDecision>();

    public bool EsHoja => atributo < 0;
}

public static class ID3
{
    // ------------------------------------------------------------------
    // Entropia y ganancia de informacion
    // ------------------------------------------------------------------

    public static float Entropia(List<EjemploID3> ejemplos, int numClases)
    {
        if (ejemplos.Count == 0) return 0f;

        int[] cuenta = new int[numClases];
        foreach (EjemploID3 e in ejemplos) cuenta[e.clase]++;

        float h = 0f;
        for (int c = 0; c < numClases; c++)
        {
            if (cuenta[c] == 0) continue;
            float p = (float)cuenta[c] / ejemplos.Count;
            h -= p * Mathf.Log(p, 2f);
        }
        return h;
    }

    public static float Ganancia(List<EjemploID3> ejemplos, int atributo, int[] dominio, int numClases)
    {
        float ganancia = Entropia(ejemplos, numClases);

        for (int v = 0; v < dominio[atributo]; v++)
        {
            List<EjemploID3> sub = ejemplos.Where(e => e.valores[atributo] == v).ToList();
            if (sub.Count == 0) continue;
            ganancia -= ((float)sub.Count / ejemplos.Count) * Entropia(sub, numClases);
        }
        return ganancia;
    }

    // ------------------------------------------------------------------
    // Construccion del arbol
    // ------------------------------------------------------------------

    /// <param name="dominio">Cuantos valores distintos tiene cada atributo (0..dominio-1).</param>
    public static NodoDecision Construir(List<EjemploID3> ejemplos, List<int> atributos, int[] dominio, int numClases)
    {
        NodoDecision nodo = new NodoDecision
        {
            numEjemplos = ejemplos.Count,
            claseMayoritaria = Mayoritaria(ejemplos, numClases)
        };

        // 1. Todos los ejemplos son de la misma clase: hoja
        if (Entropia(ejemplos, numClases) <= 1e-6f)
        {
            nodo.clase = nodo.claseMayoritaria;
            return nodo;
        }

        // 2. No quedan atributos por los que preguntar: hoja con la clase mayoritaria
        if (atributos.Count == 0)
        {
            nodo.clase = nodo.claseMayoritaria;
            return nodo;
        }

        // 3. Elegir el atributo con mas ganancia de informacion
        int mejor = -1;
        float mejorGanancia = 0f;
        foreach (int a in atributos)
        {
            float g = Ganancia(ejemplos, a, dominio, numClases);
            if (g > mejorGanancia + 1e-6f)
            {
                mejorGanancia = g;
                mejor = a;
            }
        }

        // Ningun atributo ayuda (ejemplos contradictorios): hoja con la clase mayoritaria
        if (mejor < 0)
        {
            nodo.clase = nodo.claseMayoritaria;
            return nodo;
        }

        nodo.atributo = mejor;
        List<int> restantes = atributos.Where(a => a != mejor).ToList();

        // Una rama por cada valor posible del atributo
        for (int v = 0; v < dominio[mejor]; v++)
        {
            int valor = v;
            List<EjemploID3> sub = ejemplos.Where(e => e.valores[mejor] == valor).ToList();

            if (sub.Count == 0)
            {
                // Valor sin ejemplos: hoja con la clase mayoritaria del nodo padre
                nodo.hijos[v] = new NodoDecision
                {
                    clase = nodo.claseMayoritaria,
                    claseMayoritaria = nodo.claseMayoritaria,
                    numEjemplos = 0
                };
            }
            else
            {
                nodo.hijos[v] = Construir(sub, restantes, dominio, numClases);
            }
        }

        return nodo;
    }

    public static int Mayoritaria(List<EjemploID3> ejemplos, int numClases)
    {
        if (ejemplos.Count == 0) return 0;

        int[] cuenta = new int[numClases];
        foreach (EjemploID3 e in ejemplos) cuenta[e.clase]++;

        int mejor = 0;
        for (int c = 1; c < numClases; c++)
        {
            if (cuenta[c] > cuenta[mejor]) mejor = c;
        }
        return mejor;
    }

    // ------------------------------------------------------------------
    // Clasificacion: bajar por el arbol respondiendo a cada pregunta
    // ------------------------------------------------------------------

    public static int Clasificar(NodoDecision raiz, int[] valores)
    {
        NodoDecision n = raiz;
        while (!n.EsHoja)
        {
            if (!n.hijos.TryGetValue(valores[n.atributo], out NodoDecision hijo)) return n.claseMayoritaria;
            n = hijo;
        }
        return n.clase;
    }

    /// <summary>Igual que Clasificar, pero devuelve tambien las preguntas y respuestas por las que ha pasado (para explicar la decision).</summary>
    public static int ClasificarConCamino(NodoDecision raiz, int[] valores, string[] nombreAtributo, string[][] nombreValor, out string camino)
    {
        List<string> pasos = new List<string>();
        NodoDecision n = raiz;

        while (!n.EsHoja)
        {
            int v = valores[n.atributo];
            pasos.Add($"{nombreAtributo[n.atributo]}={nombreValor[n.atributo][v]}");
            if (!n.hijos.TryGetValue(v, out NodoDecision hijo))
            {
                camino = string.Join(" > ", pasos);
                return n.claseMayoritaria;
            }
            n = hijo;
        }

        camino = string.Join(" > ", pasos);
        return n.clase;
    }

    // ------------------------------------------------------------------
    // Estadisticas y representacion en texto
    // ------------------------------------------------------------------

    public static int ContarNodos(NodoDecision n)
    {
        int total = 1;
        foreach (NodoDecision h in n.hijos.Values) total += ContarNodos(h);
        return total;
    }

    public static int ContarHojas(NodoDecision n)
    {
        if (n.EsHoja) return 1;
        int total = 0;
        foreach (NodoDecision h in n.hijos.Values) total += ContarHojas(h);
        return total;
    }

    public static int Profundidad(NodoDecision n)
    {
        if (n.EsHoja) return 0;
        int max = 0;
        foreach (NodoDecision h in n.hijos.Values) max = Mathf.Max(max, Profundidad(h));
        return max + 1;
    }

    /// <summary>Porcentaje (0..1) de ejemplos que el arbol clasifica bien.</summary>
    public static float Precision(NodoDecision raiz, List<EjemploID3> ejemplos)
    {
        if (ejemplos.Count == 0) return 1f;
        int aciertos = ejemplos.Count(e => Clasificar(raiz, e.valores) == e.clase);
        return (float)aciertos / ejemplos.Count;
    }

    /// <summary>Dibuja el arbol con sangrias: una linea por rama, y la accion al final de cada camino.</summary>
    public static string ATexto(NodoDecision raiz, string[] nombreAtributo, string[][] nombreValor, string[] nombreClase)
    {
        StringBuilder sb = new StringBuilder();

        if (raiz.EsHoja)
        {
            sb.AppendLine("=> " + nombreClase[raiz.clase].ToUpper());
            return sb.ToString();
        }

        sb.AppendLine("RAIZ: pregunta por '" + nombreAtributo[raiz.atributo] + "'");
        Escribir(raiz, 0, sb, nombreAtributo, nombreValor, nombreClase);
        return sb.ToString();
    }

    private static void Escribir(NodoDecision n, int nivel, StringBuilder sb, string[] nombreAtributo, string[][] nombreValor, string[] nombreClase)
    {
        foreach (KeyValuePair<int, NodoDecision> par in n.hijos.OrderBy(p => p.Key))
        {
            string linea = new string(' ', nivel * 2) + nombreAtributo[n.atributo] + " = " + nombreValor[n.atributo][par.Key];

            if (par.Value.EsHoja)
            {
                sb.AppendLine(linea + "  =>  " + nombreClase[par.Value.clase].ToUpper());
            }
            else
            {
                sb.AppendLine(linea);
                Escribir(par.Value, nivel + 1, sb, nombreAtributo, nombreValor, nombreClase);
            }
        }
    }
}
