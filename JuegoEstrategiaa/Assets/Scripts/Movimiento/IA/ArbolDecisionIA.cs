using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

// =========================================================================
//  IA POR UNIDAD CON ARBOL DE DECISION APRENDIDO (ID3)
//
//  El Behaviour Tree global (BTAIGlobal) reparte ORDENES y DESTINOS entre las unidades.
//  Este arbol es la IA de CADA UNIDAD: recibe su orden y su destino y decide que hace:
//
//     Conquistar  -> cumple la orden: avanza hacia su destino (bandera, zona a defender...)
//     Atacar      -> se coloca a tiro de un enemigo y lo ataca en la fase de Ataque
//     Replegarse  -> va a la casilla alcanzable mas segura (lejos de enemigos y de su influencia)
//     Mantener    -> se queda donde esta
//
//  El arbol NO esta escrito a mano: se APRENDE con ID3 (ver ID3.cs) a partir de ejemplos
//  (situacion -> accion correcta). Los ejemplos salen de un archivo editable (ejemplos_arbol.csv);
//  si no existe, se crea con unos ejemplos por defecto.
//
//  ATRIBUTOS de cada situacion (todos discretos):
//     orden    : la orden que le dio la IA global (ninguna, defender estructuras, defender tropas,
//                atacar, capturar banderas, avanzar a la bandera central)
//     enemigo  : 0 = tiene uno a tiro ya | 1 = lo alcanza moviendose este turno | 2 = ninguno
//     ventaja  : si atacara a su mejor objetivo: 0 = perderia | 1 = igualado | 2 = ganaria
//     riesgo   : influencia enemiga en su casilla: 0 = seguro | 1 = disputado | 2 = peligroso
//     destino  : 0 = llega a su destino este turno | 1 = a dos turnos | 2 = lejos o sin destino
// =========================================================================

public enum AccionArbol
{
    Conquistar = 0,
    Atacar = 1,
    Replegarse = 2,
    Mantener = 3
}

public class ArbolDecisionIA : MonoBehaviour
{
    // Singleton con autocreacion (igual que BTAIGlobal): no hace falta ponerlo en la escena
    private static ArbolDecisionIA instancia;
    public static ArbolDecisionIA Instancia
    {
        get
        {
            if (instancia == null)
            {
                instancia = FindFirstObjectByType<ArbolDecisionIA>();
                if (instancia == null)
                {
                    instancia = new GameObject("ArbolDecisionIA").AddComponent<ArbolDecisionIA>();
                }
            }
            return instancia;
        }
    }

    [Header("Activacion")]
    [Tooltip("Si esta activo, cada unidad de la IA decide con el arbol ID3. Si no, BTAIGlobal mueve y ataca como siempre.")]
    [SerializeField] private bool activo = true;
    public bool Activo => activo && Application.isPlaying;

    [Header("Ejemplos de entrenamiento")]
    [Tooltip("Lee (y crea si no existe) el archivo de ejemplos para poder editarlo sin tocar codigo.")]
    [SerializeField] private bool usarArchivoDeEjemplos = true;
    [SerializeField] private string nombreArchivo = "ejemplos_arbol.csv";

    [Header("Depuracion")]
    [SerializeField] private bool mostrarPanel = true;
    [SerializeField] private KeyCode teclaPanel = KeyCode.F4;
    [SerializeField] private bool escribirDecisionesEnConsola = true;

    // ---------------- Definicion de atributos y clases ----------------
    private const int NumClases = 4;
    private static readonly int[] Dominio = { 6, 3, 3, 3, 3 };

    private static readonly string[] NombreAtributo = { "orden", "enemigo", "ventaja", "riesgo", "destino" };

    private static readonly string[][] NombreValor =
    {
        new[] { "ninguna", "defender estructuras", "defender tropas", "atacar", "capturar banderas", "avanzar al centro" },
        new[] { "a tiro", "alcanzable este turno", "ninguno" },
        new[] { "perderia", "igualado", "ganaria" },
        new[] { "seguro", "disputado", "peligroso" },
        new[] { "llega este turno", "a dos turnos", "lejos o sin destino" }
    };

    private static readonly string[] NombreClase = { "Conquistar", "Atacar", "Replegarse", "Mantener" };

    // ---------------- Estado ----------------
    private NodoDecision arbol;
    private List<EjemploID3> ejemplos = new List<EjemploID3>();
    private string textoArbol = "";
    private string resumenEntrenamiento = "";

    // Lo que ha decidido cada unidad este turno de la IA (la fase de Ataque consulta esto)
    private readonly Dictionary<Unidad, AccionArbol> decisiones = new Dictionary<Unidad, AccionArbol>();
    private int turnoDeLasDecisiones = -1;
    private int jugadorDeLasDecisiones = -1;

    private readonly int[] contadorAcciones = new int[NumClases];
    private readonly List<string> registro = new List<string>();
    private GUIStyle estiloPanel;

    private string Ruta => Path.Combine(Application.persistentDataPath, nombreArchivo);

    // =====================================================================
    // 0. CICLO DE VIDA
    // =====================================================================

    private void Awake()
    {
        if (instancia == null) instancia = this;
        else if (instancia != this) { Destroy(gameObject); return; }

        Entrenar();
    }

    private void OnDestroy()
    {
        if (instancia == this) instancia = null;
    }

    private void Update()
    {
        if (Input.GetKeyDown(teclaPanel)) mostrarPanel = !mostrarPanel;
    }

    // =====================================================================
    // 1. ENTRENAMIENTO (ID3)
    // =====================================================================

    /// <summary>Lee los ejemplos y construye el arbol con ID3.</summary>
    [ContextMenu("Reentrenar (volver a leer los ejemplos)")]
    public void Entrenar()
    {
        string origen;
        ejemplos = CargarEjemplos(out origen);

        List<int> atributos = new List<int>();
        for (int a = 0; a < Dominio.Length; a++) atributos.Add(a);

        arbol = ID3.Construir(ejemplos, atributos, Dominio, NumClases);
        textoArbol = ID3.ATexto(arbol, NombreAtributo, NombreValor, NombreClase);

        float precision = ID3.Precision(arbol, ejemplos);
        resumenEntrenamiento = $"{ejemplos.Count} ejemplos ({origen}) | nodos: {ID3.ContarNodos(arbol)} | hojas: {ID3.ContarHojas(arbol)} | " +
                               $"profundidad: {ID3.Profundidad(arbol)} | precision: {precision * 100f:0.#}%";

        // Informe: entropia inicial y ganancia de cada atributo en la raiz (por que pregunta primero lo que pregunta)
        float entropia = ID3.Entropia(ejemplos, NumClases);
        List<string> ganancias = new List<string>();
        for (int a = 0; a < Dominio.Length; a++)
        {
            ganancias.Add($"{NombreAtributo[a]} {ID3.Ganancia(ejemplos, a, Dominio, NumClases):0.000}");
        }

        Debug.Log($"<color=lime>[Arbol ID3]</color> Entrenado: {resumenEntrenamiento}\n" +
                  $"Entropia inicial H(S) = {entropia:0.000}. Ganancia de informacion en la raiz: {string.Join(" | ", ganancias)}\n" +
                  $"{textoArbol}");
    }

    /// <summary>Borra el archivo de ejemplos, vuelve a crear el de por defecto y reentrena.</summary>
    [ContextMenu("Restaurar ejemplos por defecto")]
    public void RestaurarEjemplosPorDefecto()
    {
        try { if (File.Exists(Ruta)) File.Delete(Ruta); }
        catch (System.Exception e) { Debug.LogWarning($"[Arbol ID3] No se pudo borrar {nombreArchivo}: {e.Message}"); }
        Entrenar();
    }

    // =====================================================================
    // 2. EJEMPLOS DE ENTRENAMIENTO
    // =====================================================================

    private List<EjemploID3> CargarEjemplos(out string origen)
    {
        if (usarArchivoDeEjemplos && File.Exists(Ruta))
        {
            try
            {
                List<EjemploID3> deArchivo = LeerCsv(File.ReadAllLines(Ruta));
                if (deArchivo.Count > 0)
                {
                    origen = "archivo " + nombreArchivo;
                    return deArchivo;
                }
                Debug.LogWarning($"[Arbol ID3] {nombreArchivo} no tiene ejemplos validos: se usan los de por defecto.");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Arbol ID3] No se pudo leer {nombreArchivo}: {e.Message}. Se usan los de por defecto.");
            }
        }

        List<EjemploID3> porDefecto = GenerarEjemplosPorDefecto();
        origen = "por defecto";
        if (usarArchivoDeEjemplos) EscribirCsv(porDefecto);
        return porDefecto;
    }

    /// <summary>
    /// Ejemplos por defecto: una situacion por cada combinacion posible de atributos, etiquetada con
    /// el criterio tactico de EtiquetaExperto. ID3 los comprime en un arbol pequeno.
    /// (Las combinaciones imposibles, p. ej. "sin enemigo pero con ventaja", no se incluyen.)
    /// </summary>
    private static List<EjemploID3> GenerarEjemplosPorDefecto()
    {
        List<EjemploID3> lista = new List<EjemploID3>();

        for (int orden = 0; orden < Dominio[0]; orden++)
        for (int enemigo = 0; enemigo < Dominio[1]; enemigo++)
        for (int ventaja = 0; ventaja < Dominio[2]; ventaja++)
        for (int riesgo = 0; riesgo < Dominio[3]; riesgo++)
        for (int destino = 0; destino < Dominio[4]; destino++)
        {
            if (enemigo == 2 && ventaja != 1) continue;   // sin enemigo no hay ventaja que valorar

            AccionArbol accion = EtiquetaExperto(orden, enemigo, ventaja, riesgo, destino);
            lista.Add(new EjemploID3(new[] { orden, enemigo, ventaja, riesgo, destino }, (int)accion));
        }
        return lista;
    }

    /// <summary>La "respuesta correcta" que se le ensena al arbol en los ejemplos por defecto.</summary>
    private static AccionArbol EtiquetaExperto(int orden, int enemigo, int ventaja, int riesgo, int destino)
    {
        bool defiende = orden == 1 || orden == 2;

        if (enemigo <= 1)   // tiene un enemigo al que puede atacar este turno
        {
            if (ventaja == 2) return AccionArbol.Atacar;                       // gana el combate: ataca

            if (ventaja == 1)                                                  // combate igualado
            {
                if (orden == 3) return AccionArbol.Atacar;                     // la IA global ordena atacar
                if (riesgo == 2) return AccionArbol.Replegarse;                // zona peligrosa: no se la juega
                if (destino == 0) return AccionArbol.Conquistar;               // puede cumplir su mision: la cumple
                return enemigo == 0 ? AccionArbol.Atacar : AccionArbol.Conquistar;
            }

            // Perderia el combate
            if (defiende && riesgo < 2) return AccionArbol.Mantener;           // defiende su puesto sin salir a pelear
            return AccionArbol.Replegarse;
        }

        // Sin enemigos a tiro
        if (riesgo == 2) return AccionArbol.Replegarse;
        if (orden == 0) return AccionArbol.Mantener;                           // sin orden ni peligro: se queda
        return AccionArbol.Conquistar;                                         // sigue con su mision
    }

    private static List<EjemploID3> LeerCsv(string[] lineas)
    {
        List<EjemploID3> lista = new List<EjemploID3>();

        for (int i = 0; i < lineas.Length; i++)
        {
            string linea = lineas[i].Trim();
            if (linea.Length == 0 || linea.StartsWith("#")) continue;

            string[] partes = linea.Split(',');
            if (partes.Length < Dominio.Length + 1) continue;

            int[] valores = new int[Dominio.Length];
            bool valido = true;
            for (int a = 0; a < Dominio.Length; a++)
            {
                // Si el primer valor no es un numero es la cabecera: se salta sin avisar
                if (!int.TryParse(partes[a].Trim(), out valores[a]) || valores[a] < 0 || valores[a] >= Dominio[a])
                {
                    valido = false;
                    if (a > 0) Debug.LogWarning($"[Arbol ID3] Linea {i + 1} ignorada (valor fuera de rango): {linea}");
                    break;
                }
            }
            if (!valido) continue;

            string textoClase = partes[Dominio.Length].Trim();
            int clase = -1;
            if (!int.TryParse(textoClase, out clase))
            {
                clase = System.Array.FindIndex(NombreClase, n => n.Equals(textoClase, System.StringComparison.OrdinalIgnoreCase));
            }
            if (clase < 0 || clase >= NumClases)
            {
                Debug.LogWarning($"[Arbol ID3] Linea {i + 1} ignorada (accion desconocida '{textoClase}'): {linea}");
                continue;
            }

            lista.Add(new EjemploID3(valores, clase));
        }
        return lista;
    }

    private void EscribirCsv(List<EjemploID3> lista)
    {
        try
        {
            List<string> lineas = new List<string>
            {
                "# Ejemplos para el arbol de decision (ID3). Edita o anade lineas y reentrena",
                "# (menu contextual del componente ArbolDecisionIA > 'Reentrenar') o reinicia la partida.",
                "# orden:   0=ninguna 1=defender estructuras 2=defender tropas 3=atacar 4=capturar banderas 5=avanzar al centro",
                "# enemigo: 0=a tiro 1=alcanzable este turno 2=ninguno",
                "# ventaja: 0=perderia 1=igualado 2=ganaria",
                "# riesgo:  0=seguro 1=disputado 2=peligroso",
                "# destino: 0=llega este turno 1=a dos turnos 2=lejos o sin destino",
                "# accion:  Conquistar | Atacar | Replegarse | Mantener",
                "orden,enemigo,ventaja,riesgo,destino,accion"
            };
            foreach (EjemploID3 e in lista)
            {
                lineas.Add($"{e.valores[0]},{e.valores[1]},{e.valores[2]},{e.valores[3]},{e.valores[4]},{NombreClase[e.clase]}");
            }
            File.WriteAllLines(Ruta, lineas);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[Arbol ID3] No se pudo crear {nombreArchivo}: {e.Message}");
        }
    }

    // =====================================================================
    // 3. DECIDIR Y EJECUTAR (las llama BTAIGlobal)
    // =====================================================================

    /// <summary>
    /// Fase de Movimiento: la unidad mira su situacion, el arbol decide la accion y la ejecuta.
    /// 'destino' y 'ordenBT' son lo que le ha dado la IA global (pueden ser null / "Ninguna").
    /// </summary>
    public IEnumerator EjecutarMovimiento(Unidad u, HexCelda destino, string ordenBT, Dictionary<Vector2Int, HexCelda> mapa)
    {
        if (u == null || u.EstaMuerta || u.EnMovimiento || u.CeldaActual == null || mapa == null) yield break;

        ReiniciarDecisionesSiEsOtroTurno(u.jugadorId);

        int[] v = CalcularAtributos(u, ordenBT, destino, mapa, out Unidad objetivo, out HexCelda casillaDeAtaque);

        int clase = ID3.ClasificarConCamino(arbol, v, NombreAtributo, NombreValor, out string camino);
        AccionArbol accion = (AccionArbol)clase;

        // Atacar sin nadie a quien atacar no tiene sentido (situacion que el arbol no vio): sigue con su mision
        if (accion == AccionArbol.Atacar && (objetivo == null || casillaDeAtaque == null))
        {
            accion = destino != null ? AccionArbol.Conquistar : AccionArbol.Mantener;
        }

        decisiones[u] = accion;
        contadorAcciones[(int)accion]++;
        Anotar(u, accion, camino);

        switch (accion)
        {
            case AccionArbol.Conquistar:
                if (destino != null)
                {
                    HexCelda llegada = DijkstraHex.ObtenerMejorCasillaDestino(u, destino, mapa, incluirQuedarse: true);
                    yield return MoverACasilla(u, llegada, mapa);
                }
                break;

            case AccionArbol.Atacar:
                // Se coloca a tiro (si ya lo esta no se mueve); el ataque se declara en la fase de Ataque
                yield return MoverACasilla(u, casillaDeAtaque, mapa);
                break;

            case AccionArbol.Replegarse:
                yield return MoverACasilla(u, CasillaMasSegura(u, mapa), mapa);
                break;

            case AccionArbol.Mantener:
                break;
        }
    }

    /// <summary>Fase de Ataque: solo ataca la unidad cuyo arbol decidio ATACAR (BTAIGlobal elige a quien).</summary>
    public bool DebeAtacar(Unidad u)
    {
        return u != null && decisiones.TryGetValue(u, out AccionArbol accion) && accion == AccionArbol.Atacar;
    }

    private void ReiniciarDecisionesSiEsOtroTurno(int jugador)
    {
        int turno = TurnManager.Instancia != null ? TurnManager.Instancia.NumeroTurno : 0;
        if (turno != turnoDeLasDecisiones || jugador != jugadorDeLasDecisiones)
        {
            decisiones.Clear();
            turnoDeLasDecisiones = turno;
            jugadorDeLasDecisiones = jugador;
        }
    }

    // =====================================================================
    // 4. ATRIBUTOS DE LA SITUACION
    // =====================================================================

    private int[] CalcularAtributos(Unidad u, string ordenBT, HexCelda destino, Dictionary<Vector2Int, HexCelda> mapa,
                                    out Unidad objetivo, out HexCelda casillaDeAtaque)
    {
        int[] v = new int[Dominio.Length];

        // orden de la IA global
        v[0] = CodigoOrden(ordenBT);

        // enemigo y ventaja: el mejor objetivo al que puede atacar este turno
        objetivo = MejorObjetivo(u, mapa, out casillaDeAtaque, out bool aTiro);
        if (objetivo == null)
        {
            v[1] = 2;
            v[2] = 1;
        }
        else
        {
            v[1] = aTiro ? 0 : 1;

            ResultadoCombate r = CombateManager.Simular(u, objetivo);
            if (r.defensorMuere && !r.atacanteMuere) v[2] = 2;
            else if (r.atacanteMuere && !r.defensorMuere) v[2] = 0;
            else v[2] = 1;
        }

        // riesgo de su casilla
        float riesgo = Riesgo(u, u.CeldaActual);
        v[3] = riesgo < 0.34f ? 0 : (riesgo < 0.67f ? 1 : 2);

        // lo lejos que esta de su destino (turnos)
        v[4] = 2;
        if (destino != null)
        {
            int turnos = DijkstraHex.CalcularTurnosHasta(u, destino, mapa, out int puntos);
            if (turnos >= 0) v[4] = turnos <= 1 ? 0 : (turnos == 2 ? 1 : 2);
        }

        return v;
    }

    /// <summary>El nombre de la orden del BT ("CapturarBanderas"...) a su codigo (el valor del atributo 'orden').</summary>
    private static int CodigoOrden(string ordenBT)
    {
        switch (ordenBT)
        {
            case "DefenderEstructuras": return 1;
            case "DefenderTropas": return 2;
            case "Atacar": return 3;
            case "CapturarBanderas": return 4;
            case "AvanzarBanderaCentral": return 5;
            default: return 0;
        }
    }

    /// <summary>
    /// El enemigo mas rentable al que puede atacar ESTE turno (ya a tiro, o moviendose a una casilla de ataque).
    /// Premia matar y castiga morir. Devuelve null si no puede atacar a nadie.
    /// </summary>
    private Unidad MejorObjetivo(Unidad u, Dictionary<Vector2Int, HexCelda> mapa, out HexCelda casillaDeAtaque, out bool aTiro)
    {
        Unidad mejor = null;
        casillaDeAtaque = null;
        aTiro = false;
        float mejorPuntuacion = float.MinValue;

        foreach (Unidad enemigo in Unidad.Todas)
        {
            if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == u.jugadorId || enemigo.CeldaActual == null) continue;

            bool yaEnAlcance = u.PuedeAtacar(enemigo);
            HexCelda celda = yaEnAlcance ? u.CeldaActual : DijkstraHex.ObtenerCasillaDeAtaque(u, enemigo, mapa);
            if (celda == null) continue;

            ResultadoCombate r = CombateManager.Simular(u, enemigo);
            float puntuacion = (r.defensorMuere ? 10f : 0f) - (r.atacanteMuere ? 10f : 0f)
                               + r.ataqueAtacante - r.ataqueDefensor + (yaEnAlcance ? 0.5f : 0f);

            if (puntuacion > mejorPuntuacion)
            {
                mejorPuntuacion = puntuacion;
                mejor = enemigo;
                casillaDeAtaque = celda;
                aTiro = yaEnAlcance;
            }
        }
        return mejor;
    }

    private static float Riesgo(Unidad u, HexCelda celda)
    {
        if (InfluenceMapManager.Instancia == null || celda == null) return 0f;
        return InfluenceMapManager.Instancia.RiesgoTropasPara(u, celda);
    }

    // =====================================================================
    // 5. MOVIMIENTO
    // =====================================================================

    /// <summary>Casilla alcanzable este turno con menos riesgo, mas defensa y mas lejos de los enemigos.</summary>
    private HexCelda CasillaMasSegura(Unidad u, Dictionary<Vector2Int, HexCelda> mapa)
    {
        List<HexCelda> opciones = new List<HexCelda>(DijkstraHex.ObtenerCasillasAlcanzablesTurno(u, mapa));
        if (!opciones.Contains(u.CeldaActual)) opciones.Add(u.CeldaActual);

        HexCelda mejor = null;
        float mejorPuntos = float.MinValue;

        foreach (HexCelda c in opciones)
        {
            if (c == null) continue;

            int masCercano = 20;
            foreach (Unidad enemigo in Unidad.Todas)
            {
                if (enemigo == null || enemigo.EstaMuerta || enemigo.jugadorId == u.jugadorId || enemigo.CeldaActual == null) continue;
                masCercano = Mathf.Min(masCercano, Distancia(c, enemigo.CeldaActual));
            }

            float puntos = -3f * Riesgo(u, c) + 0.5f * c.bonusDefensa + 0.3f * Mathf.Min(masCercano, 6) - 0.1f * Distancia(c, u.CeldaActual);
            if (puntos > mejorPuntos)
            {
                mejorPuntos = puntos;
                mejor = c;
            }
        }
        return mejor;
    }

    /// <summary>
    /// Mueve la unidad hacia una casilla: A* elige el camino mas seguro y se avanza lo que paguen los puntos.
    /// Si A* no deja avanzar nada, se usa el camino mas barato de Dijkstra (igual que hacia BTAIGlobal.MoverHacia).
    /// </summary>
    private IEnumerator MoverACasilla(Unidad unidad, HexCelda llegada, Dictionary<Vector2Int, HexCelda> mapa)
    {
        if (unidad == null || unidad.EstaMuerta || unidad.EnMovimiento) yield break;
        if (llegada == null || llegada == unidad.CeldaActual) yield break;
        if (unidad.PuntosDisponibles() <= 0) yield break;

        List<HexCelda> camino = unidad.CaminoParcialHacia(llegada);
        if (camino == null || camino.Count < 2)
        {
            Dictionary<HexCelda, InfoRutaHex> rutas = DijkstraHex.RutasAlcanzablesTurno(unidad, mapa);
            camino = DijkstraHex.ReconstruirCamino(unidad.CeldaActual, llegada, rutas);
        }
        if (camino == null || camino.Count < 2) yield break;

        if (unidad.MoverPorCamino(camino))
        {
            while (unidad.EnMovimiento) yield return null;
        }
    }

    private static int Distancia(HexCelda a, HexCelda b)
    {
        return HexGridUtils.CalcularDistanciaHex(new Vector2Int(a.q, a.r), new Vector2Int(b.q, b.r));
    }

    // =====================================================================
    // 6. PANEL DE DEPURACION (F4)
    // =====================================================================

    private void Anotar(Unidad u, AccionArbol accion, string camino)
    {
        string nombre = u.name.Replace("(Clone)", "").Trim();
        string linea = $"<b>{nombre}</b>: {camino} => <color=#7CFF8A>{NombreClase[(int)accion].ToUpper()}</color>";

        registro.Add(linea);
        if (registro.Count > 8) registro.RemoveAt(0);

        if (escribirDecisionesEnConsola)
        {
            Debug.Log($"<color=lime>[Arbol ID3]</color> {nombre}: {camino} => {NombreClase[(int)accion].ToUpper()}");
        }
    }

    private void OnGUI()
    {
        if (!mostrarPanel || !Activo) return;
        if (Event.current.type != EventType.Repaint) return;

        if (estiloPanel == null)
        {
            estiloPanel = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = 11,
                richText = true,
                wordWrap = true,
                padding = new RectOffset(8, 8, 6, 6)
            };
            estiloPanel.normal.textColor = Color.white;
        }

        // Solo se ensenan las primeras lineas del arbol; el completo esta en la consola al entrenar
        string[] lineasArbol = textoArbol.Split('\n');
        int maxLineas = 22;
        string arbolCorto = string.Join("\n", lineasArbol.Take(maxLineas));
        if (lineasArbol.Length > maxLineas) arbolCorto += "\n... (arbol completo en la consola)";

        string cuentas = string.Join("  ", Enumerable.Range(0, NumClases).Select(i => $"{NombreClase[i]}: {contadorAcciones[i]}"));
        string texto = $"<b>ARBOL DE DECISION ID3</b>  [{teclaPanel}]\n{resumenEntrenamiento}\n{arbolCorto}\n" +
                       $"<b>Decisiones:</b> {cuentas}\n{string.Join("\n", registro)}";

        float ancho = 600f;
        GUIContent contenido = new GUIContent(texto);
        float alto = estiloPanel.CalcHeight(contenido, ancho);

        GUI.Box(new Rect(10f, Screen.height - alto - 10f, ancho, alto), contenido, estiloPanel);
    }
}
