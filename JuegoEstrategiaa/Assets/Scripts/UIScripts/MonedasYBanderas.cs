using System.Collections.Generic;
using TMPro;
using UnityEngine;

// Sistema de monedas, banderas y puntos.
// 1. Cuando una unidad se queda parada en una bandera que no es de su bando (sin dueno o del enemigo),
//    la conquista para su bando (azul para el jugador, roja para la IA).
// 2. Las monedas las reparte el TurnManager al empezar cada ronda, segun las banderas de cada uno.
// 3. CONDICION DE VICTORIA (al final de cada turno, despues del combate). Gana quien cumpla UNA de las dos:
//    - Tropas: mas del 70 % de las unidades vivas del tablero (solo a partir de la ronda 4).
//    - Banderas: mas del 80 % de las banderas del mapa. La central vale 2 (con 9 normales: 11 en total, hacen falta 9).
//    Empate (uno cumple tropas y el otro banderas a la vez): gana el de las banderas.
//    Sustituye a la regla anterior (el primero que llegaba a 20 puntos).
public class MonedasYBanderas : MonoBehaviour
{
    public static MonedasYBanderas Instancia;

    [Header("Textos de la UI")]
    [SerializeField] private TextMeshProUGUI textoMonedas;
    [SerializeField] private TextMeshProUGUI textoBanderas;           // banderas del jugador
    [SerializeField] private TextMeshProUGUI textoBanderasEnemigas;   // banderas de la IA
    [SerializeField] private TextMeshProUGUI textoPuntosAliado;      // "Contador": % de tropas del jugador
    [SerializeField] private TextMeshProUGUI textoPuntosEnemigo;     // "Contador": % de tropas de la IA
    [Tooltip("Etiqueta de las tropas: que son los porcentajes del Contador y cuanto hace falta para ganar")]
    [SerializeField] private TextMeshProUGUI textoObjetivoTropas;
    [Tooltip("Etiqueta de las banderas: cuantas hacen falta para ganar")]
    [SerializeField] private TextMeshProUGUI textoObjetivoBanderas;

    [Header("Banderas")]
    [SerializeField] private Sprite spriteBanderaAzul;   // conquistada por el jugador
    [Tooltip("Opcional. Si esta vacio, la bandera de la IA se ve con el dibujo original tintado de rojo")]
    [SerializeField] private Sprite spriteBanderaRoja;   // conquistada por la IA

    [Header("Bandera central (opcional)")]
    [Tooltip("Si estan vacios, la bandera central usa la bandera azul/roja normal al ser conquistada")]
    [SerializeField] private Sprite spriteBanderaCentralAzul;
    [SerializeField] private Sprite spriteBanderaCentralRoja;

    [Header("Monedas")]
    [SerializeField] private int monedasIniciales = 4;   // con las que empieza cada jugador

    [Header("Victoria")]
    [Tooltip("Gana quien tenga MAS de esta fraccion de las unidades vivas del tablero.")]
    [Range(0.5f, 1f)] [SerializeField] private float fraccionTropasParaGanar = 0.7f;
    [Tooltip("Gana quien tenga MAS de esta fraccion de las banderas del mapa.")]
    [Range(0.5f, 1f)] [SerializeField] private float fraccionBanderasParaGanar = 0.8f;
    [Tooltip("Cuantas banderas vale la bandera central para ganar (regla 3).")]
    [SerializeField] private int valorBanderaCentralVictoria = 2;
    [Tooltip("La condicion de tropas solo cuenta a partir de esta ronda (al principio, 1 unidad contra 0 ya seria el 100 %).")]
    [SerializeField] private int rondaMinimaVictoriaTropas = 4;

    private Dictionary<int, int> monedasPorJugador = new Dictionary<int, int>();
    private List<HexCelda> banderasConquistadas = new List<HexCelda>();
    private Dictionary<HexCelda, Sprite> spritesOriginales = new Dictionary<HexCelda, Sprite>();
    private bool partidaTerminada = false;

    public int GetMonedas(int jugadorId)
    {
        if (!monedasPorJugador.ContainsKey(jugadorId)) monedasPorJugador[jugadorId] = 0;
        return monedasPorJugador[jugadorId];
    }

    private void Awake()
    {
        Instancia = this;
        // Jugador (0) e IA (1) empiezan con las monedas iniciales
        monedasPorJugador[0] = monedasIniciales;
        monedasPorJugador[1] = monedasIniciales;
    }

    private void Start()
    {
        // La victoria se comprueba al final de cada turno, despues de resolver los combates
        if (TurnManager.Instancia != null) TurnManager.Instancia.OnCombatesResueltos += AlResolverCombates;
        ActualizarTextos();
    }

    private void OnDestroy()
    {
        if (TurnManager.Instancia != null) TurnManager.Instancia.OnCombatesResueltos -= AlResolverCombates;
    }

    private float siguienteRefresco;

    private void Update()
    {
        ConquistarBanderas();

        // El porcentaje de tropas cambia al reclutar o al morir una unidad: refrescar los textos de vez en cuando
        if (Time.time >= siguienteRefresco)
        {
            siguienteRefresco = Time.time + 0.5f;
            ActualizarTextos();
        }
    }

    private void AlResolverCombates(List<string> reportes)
    {
        ActualizarTextos();
        ComprobarVictoria();
    }

    // ---------------- Condicion de victoria ----------------

    /// <summary>Unidades vivas de cada bando en el tablero.</summary>
    private void ContarUnidades(out int jugador, out int ia)
    {
        jugador = 0; ia = 0;
        foreach (Unidad u in Unidad.Todas)
        {
            if (u == null || u.EstaMuerta) continue;
            if (u.propietario == Propietario.Jugador) jugador++;
            else if (u.propietario == Propietario.IA) ia++;
        }
    }

    /// <summary>Banderas del mapa y cuantas tiene cada bando. La central vale valorBanderaCentralVictoria (2).</summary>
    private void ContarBanderas(out int total, out int jugador, out int ia)
    {
        total = 0; jugador = 0; ia = 0;
        foreach (HexCelda c in FindObjectsByType<HexCelda>(FindObjectsSortMode.None))
        {
            if (c == null || (c.terreno != TipoTerreno.Bandera && c.terreno != TipoTerreno.BanderaCentral)) continue;
            int valor = c.terreno == TipoTerreno.BanderaCentral ? valorBanderaCentralVictoria : 1;
            total += valor;
            if (c.propietario == Propietario.Jugador) jugador += valor;
            else if (c.propietario == Propietario.IA) ia += valor;
        }
    }

    /// <summary>Fraccion (0..1) de las unidades vivas del tablero que son del jugador indicado.</summary>
    private float FraccionTropas(int jugadorId)
    {
        ContarUnidades(out int jugador, out int ia);
        int total = jugador + ia;
        if (total == 0) return 0f;
        return (float)(jugadorId == 0 ? jugador : ia) / total;
    }

    private void ComprobarVictoria()
    {
        if (partidaTerminada) return;

        int ronda = TurnManager.Instancia != null ? TurnManager.Instancia.NumeroTurno : 1;

        // Tropas (solo a partir de la ronda minima; si no queda nadie, nadie gana por tropas)
        ContarUnidades(out int unidadesJugador, out int unidadesIA);
        int totalUnidades = unidadesJugador + unidadesIA;
        bool tropasJugador = false, tropasIA = false;
        if (ronda >= rondaMinimaVictoriaTropas && totalUnidades > 0)
        {
            tropasJugador = (float)unidadesJugador / totalUnidades > fraccionTropasParaGanar;
            tropasIA = (float)unidadesIA / totalUnidades > fraccionTropasParaGanar;
        }

        // Banderas
        ContarBanderas(out int totalBanderas, out int banderasJugador, out int banderasIA);
        bool banderasDelJugador = totalBanderas > 0 && (float)banderasJugador / totalBanderas > fraccionBanderasParaGanar;
        bool banderasDeIA = totalBanderas > 0 && (float)banderasIA / totalBanderas > fraccionBanderasParaGanar;

        string resumen = $"ronda {ronda}: unidades {unidadesJugador} vs {unidadesIA}, banderas {banderasJugador} vs {banderasIA} de {totalBanderas}";

        // Empate (uno por tropas y el otro por banderas): gana el de las banderas
        bool ganaJugador, ganaIA;
        if (banderasDelJugador || banderasDeIA)
        {
            ganaJugador = banderasDelJugador;
            ganaIA = banderasDeIA;
        }
        else
        {
            ganaJugador = tropasJugador;
            ganaIA = tropasIA;
        }

        if (ganaJugador && !ganaIA)
        {
            partidaTerminada = true;
            string motivo = banderasDelJugador ? "mas del " + Mathf.RoundToInt(fraccionBanderasParaGanar * 100) + " % de las banderas"
                                               : "mas del " + Mathf.RoundToInt(fraccionTropasParaGanar * 100) + " % de las unidades";
            Debug.Log($"<color=cyan>[Victoria] Tienes {motivo} ({resumen}). Has ganado!</color>");
            TerminarPartida(true);
        }
        else if (ganaIA && !ganaJugador)
        {
            partidaTerminada = true;
            string motivo = banderasDeIA ? "mas del " + Mathf.RoundToInt(fraccionBanderasParaGanar * 100) + " % de las banderas"
                                         : "mas del " + Mathf.RoundToInt(fraccionTropasParaGanar * 100) + " % de las unidades";
            Debug.Log($"<color=red>[Derrota] La IA tiene {motivo} ({resumen}).</color>");
            TerminarPartida(false);
        }
    }

    // Muestra la pantalla de resultado (si la escena la tiene) y despues cambia de escena
    private void TerminarPartida(bool ganaJugador)
    {
        if (PantallaResultado.Instancia != null) PantallaResultado.Instancia.Mostrar(ganaJugador);
        else if (ganaJugador) ResultadoPartida.Ganar();
        else ResultadoPartida.Perder();
    }

    // Si una unidad esta sobre una bandera que no es de su bando (sin dueño o del enemigo), la conquista.
    // Regla acordada: tambien se pueden robar las banderas del enemigo.
    private void ConquistarBanderas()
    {
        foreach (Unidad unidad in Unidad.Todas)
        {
            HexCelda celda = unidad.CeldaActual;
            if (celda == null) continue;
            if (unidad.EnMovimiento) continue; // si solo pasa por encima no conquista: tiene que quedarse en la bandera

            bool esBandera = celda.terreno == TipoTerreno.Bandera || celda.terreno == TipoTerreno.BanderaCentral;
            Propietario bandoUnidad = (unidad.jugadorId == 0) ? Propietario.Jugador : Propietario.IA;

            if (esBandera && celda.propietario != bandoUnidad)
            {
                // Conquistar (o robar) para el bando de la unidad
                celda.propietario = bandoUnidad;
                if (!banderasConquistadas.Contains(celda)) banderasConquistadas.Add(celda);   // la misma bandera solo se cuenta una vez

                if (unidad.jugadorId == 0) PonerBanderaAzul(celda);
                else PonerBanderaRoja(celda);

                // La bandera cambia de dueno: el mapa de influencia de estructuras tiene que saberlo ya
                if (InfluenceMapManager.Instancia != null) InfluenceMapManager.Instancia.ActualizarTodosLosMapas();

                ActualizarTextos();
            }
        }
    }

    // Cambia el dibujo de la bandera (hijo "SpriteBandera" de la celda) por el azul
    private void PonerBanderaAzul(HexCelda celda)
    {
        SpriteRenderer dibujo = DibujoBandera(celda);
        if (dibujo == null) return;
        Sprite azul = (EsCentral(celda) && spriteBanderaCentralAzul != null) ? spriteBanderaCentralAzul : spriteBanderaAzul;
        if (azul != null) dibujo.sprite = azul;
        dibujo.color = Color.white;   // quitar el tinte rojo si antes era de la IA
    }

    // Bandera de la IA: usa el sprite rojo si esta asignado; si no, el dibujo original tintado de rojo
    private void PonerBanderaRoja(HexCelda celda)
    {
        SpriteRenderer dibujo = DibujoBandera(celda);
        if (dibujo == null) return;

        Sprite roja = (EsCentral(celda) && spriteBanderaCentralRoja != null) ? spriteBanderaCentralRoja : spriteBanderaRoja;
        if (roja != null)
        {
            dibujo.sprite = roja;
            dibujo.color = Color.white;
        }
        else
        {
            if (spritesOriginales.TryGetValue(celda, out Sprite original)) dibujo.sprite = original;
            dibujo.color = Color.red;
        }
    }

    private bool EsCentral(HexCelda celda)
    {
        return celda.terreno == TipoTerreno.BanderaCentral;
    }

    private SpriteRenderer DibujoBandera(HexCelda celda)
    {
        Transform hijo = celda.transform.Find("SpriteBandera");
        if (hijo == null) return null;
        SpriteRenderer dibujo = hijo.GetComponent<SpriteRenderer>();
        // Guardar el sprite original la primera vez (para poder volver a el si la IA la roba)
        if (dibujo != null && !spritesOriginales.ContainsKey(celda)) spritesOriginales[celda] = dibujo.sprite;
        return dibujo;
    }

    // Resta monedas si hay suficientes. Devuelve true si se ha podido pagar.
    // (El TurnManager la usa con cantidad negativa para dar monedas.)
    public bool Gastar(int jugadorId, int cantidad)
    {
        int saldo = GetMonedas(jugadorId);
        if (saldo < cantidad) return false;

        monedasPorJugador[jugadorId] -= cantidad;
        ActualizarTextos();
        return true;
    }

    /// <summary>Banderas (ponderadas) que hacen falta para ganar: el primer entero MAYOR que el 80 % del total.</summary>
    private int BanderasParaGanar(int total)
    {
        return Mathf.FloorToInt(total * fraccionBanderasParaGanar) + 1;
    }

    // Los textos usan los mismos recuentos que la condicion de victoria, asi la UI y la regla nunca se contradicen
    private void ActualizarTextos()
    {
        if (textoMonedas != null) textoMonedas.text = GetMonedas(0).ToString();

        // Banderas: ponderadas (la central vale 2) sobre el total del mapa
        ContarBanderas(out int totalBanderas, out int banderasJugador, out int banderasIA);
        if (textoBanderas != null) textoBanderas.text = $"{banderasJugador}/{totalBanderas}";
        if (textoBanderasEnemigas != null) textoBanderasEnemigas.text = $"{banderasIA}/{totalBanderas}";
        if (textoObjetivoBanderas != null)
            textoObjetivoBanderas.text = $"Banderas: gana con {BanderasParaGanar(totalBanderas)}\n(la central vale 2)";

        // Tropas: % de las unidades vivas del tablero (el antiguo contador de puntos)
        if (textoPuntosAliado != null) textoPuntosAliado.text = Mathf.RoundToInt(FraccionTropas(0) * 100) + "%";
        if (textoPuntosEnemigo != null) textoPuntosEnemigo.text = Mathf.RoundToInt(FraccionTropas(1) * 100) + "%";
        if (textoObjetivoTropas != null)
        {
            int ronda = TurnManager.Instancia != null ? TurnManager.Instancia.NumeroTurno : 1;
            string cuando = ronda >= rondaMinimaVictoriaTropas ? "" : $" (desde la ronda {rondaMinimaVictoriaTropas})";
            textoObjetivoTropas.text = $"Tropas: gana con más del {Mathf.RoundToInt(fraccionTropasParaGanar * 100)} %{cuando}";
        }
    }
}
