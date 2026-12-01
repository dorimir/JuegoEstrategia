using System.Collections.Generic;
using TMPro;
using UnityEngine;

// Sistema de monedas, banderas y puntos.
// 1. Cuando una unidad se queda parada en una bandera que no es de su bando (sin dueno o del enemigo),
//    la conquista para su bando (azul para el jugador, roja para la IA).
// 2. Al empezar cada ronda (fase de Recursos del TurnManager):
//    - las monedas las reparte el TurnManager, segun las banderas y cuarteles que controla cada uno.
//    - cada bandera conquistada da a su dueno sus puntos de victoria (Bandera = 1, BanderaCentral = 2).
// 3. El primero que llega a 'puntosParaGanar' gana la partida (WinScene / LoseScene, ver ResultadoPartida).
public class MonedasYBanderas : MonoBehaviour
{
    public static MonedasYBanderas Instancia;

    [Header("Textos de la UI")]
    [SerializeField] private TextMeshProUGUI textoMonedas;
    [SerializeField] private TextMeshProUGUI textoBanderas;           // banderas del jugador
    [SerializeField] private TextMeshProUGUI textoBanderasEnemigas;   // banderas de la IA
    [SerializeField] private TextMeshProUGUI textoPuntosAliado;
    [SerializeField] private TextMeshProUGUI textoPuntosEnemigo;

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
    [SerializeField] private int puntosParaGanar = 20;

    private Dictionary<int, int> monedasPorJugador = new Dictionary<int, int>();
    private Dictionary<int, int> puntosPorJugador = new Dictionary<int, int>();
    private List<HexCelda> banderasConquistadas = new List<HexCelda>();
    private Dictionary<HexCelda, Sprite> spritesOriginales = new Dictionary<HexCelda, Sprite>();
    private bool partidaTerminada = false;

    public int GetMonedas(int jugadorId)
    {
        if (!monedasPorJugador.ContainsKey(jugadorId)) monedasPorJugador[jugadorId] = 0;
        return monedasPorJugador[jugadorId];
    }

    public int GetPuntos(int jugadorId)
    {
        if (!puntosPorJugador.ContainsKey(jugadorId)) puntosPorJugador[jugadorId] = 0;
        return puntosPorJugador[jugadorId];
    }

    private void Awake()
    {
        Instancia = this;
        // Jugador (0) e IA (1) empiezan con las monedas iniciales y sin puntos
        monedasPorJugador[0] = monedasIniciales;
        monedasPorJugador[1] = monedasIniciales;
        puntosPorJugador[0] = 0;
        puntosPorJugador[1] = 0;
    }

    private void Start()
    {
        // Nos enteramos de cada cambio de fase para cobrar los puntos al empezar la ronda
        if (TurnManager.Instancia != null) TurnManager.Instancia.OnFaseIniciada += AlIniciarFase;
        ActualizarTextos();
    }

    private void OnDestroy()
    {
        if (TurnManager.Instancia != null) TurnManager.Instancia.OnFaseIniciada -= AlIniciarFase;
    }

    private void Update()
    {
        ConquistarBanderas();
    }

    // Solo nos interesa la fase de Recursos (el principio de cada ronda)
    private void AlIniciarFase(FaseTurno fase, int jugadorActual)
    {
        if (fase != FaseTurno.Recursos) return;

        SumarPuntosDeBanderas();
    }

    // Cada bandera conquistada da sus puntos de victoria a su dueno
    private void SumarPuntosDeBanderas()
    {
        foreach (HexCelda bandera in banderasConquistadas)
        {
            int idDuenio = (bandera.propietario == Propietario.Jugador) ? 0 : 1;
            puntosPorJugador[idDuenio] += bandera.puntosVictoria;
        }

        ActualizarTextos();
        ComprobarVictoria();
    }

    private void ComprobarVictoria()
    {
        if (partidaTerminada) return;

        if (GetPuntos(0) >= puntosParaGanar)
        {
            partidaTerminada = true;
            Debug.Log("<color=cyan>[Victoria] Has llegado a " + puntosParaGanar + " puntos. Has ganado!</color>");
            TerminarPartida(true);
        }
        else if (GetPuntos(1) >= puntosParaGanar)
        {
            partidaTerminada = true;
            Debug.Log("<color=red>[Derrota] La IA ha llegado a " + puntosParaGanar + " puntos.</color>");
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

    private void ActualizarTextos()
    {
        if (textoMonedas != null) textoMonedas.text = GetMonedas(0).ToString();
        if (textoBanderas != null) textoBanderas.text = banderasConquistadas.FindAll(c => c.propietario == Propietario.Jugador).Count.ToString();
        if (textoBanderasEnemigas != null) textoBanderasEnemigas.text = banderasConquistadas.FindAll(c => c.propietario == Propietario.IA).Count.ToString();
        if (textoPuntosAliado != null) textoPuntosAliado.text = GetPuntos(0).ToString();
        if (textoPuntosEnemigo != null) textoPuntosEnemigo.text = GetPuntos(1).ToString();
    }
}
