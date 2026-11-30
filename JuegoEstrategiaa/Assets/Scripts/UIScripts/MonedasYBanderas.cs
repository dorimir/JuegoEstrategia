using System.Collections.Generic;
using TMPro;
using UnityEngine;

// Sistema de monedas y banderas.
// 1. Cuando una unidad toca una celda con bandera que no es de su bando (sin dueño o del enemigo),
//    esa bandera pasa a ser suya (azul para el jugador, roja para la IA).
// 2. Cada X segundos se cobran monedas por cada bandera conquistada.
public class MonedasYBanderas : MonoBehaviour
{
    public static MonedasYBanderas Instancia;

    [SerializeField] private TextMeshProUGUI textoMonedas;
    [SerializeField] private TextMeshProUGUI textoBanderas;
    [SerializeField] private Sprite spriteBanderaAzul;
    [Tooltip("Opcional. Si esta vacio, la bandera de la IA se ve con el dibujo original tintado de rojo")]
    [SerializeField] private Sprite spriteBanderaRoja;
    [SerializeField] private int jugadorId = 0;           // solo cuentan las unidades de este jugador
    [SerializeField] private int monedasPorBandera = 1;
    [SerializeField] private float segundosEntrePagos = 5f;

    private Dictionary<int, int> monedasPorJugador = new Dictionary<int, int>();
    private List<HexCelda> banderasConquistadas = new List<HexCelda>();
    private Dictionary<HexCelda, Sprite> spritesOriginales = new Dictionary<HexCelda, Sprite>();
    private float temporizador = 0f;

    public int GetMonedas(int jugadorId) 
    {
        if (!monedasPorJugador.ContainsKey(jugadorId)) monedasPorJugador[jugadorId] = 0;
        return monedasPorJugador[jugadorId];
    }

    private void Awake()
    {
        Instancia = this;
        // Inicializar carteras para Jugador (0) e IA (1)
        monedasPorJugador[0] = 0;
        monedasPorJugador[1] = 0;
    }

    private void Start()
    {
        ActualizarTextos();
    }

    private void Update()
    {
        ConquistarBanderas();

        temporizador += Time.deltaTime;
        if (temporizador >= segundosEntrePagos)
        {
            temporizador = 0f;
            ProcesarPagos();
            ActualizarTextos();
        }
    }

    private void ProcesarPagos()
    {
        foreach (HexCelda celda in banderasConquistadas)
        {
            // Aquí asumimos que las banderas guardan quién las conquistó.
            // Por ahora, el script original solo manejaba jugadorId=0.
            // Si la celda tiene un propietario, le pagamos a él.
            int idDuenio = (celda.propietario == Propietario.Jugador) ? 0 : 1;
            if (!monedasPorJugador.ContainsKey(idDuenio)) monedasPorJugador[idDuenio] = 0;
            monedasPorJugador[idDuenio] += monedasPorBandera;
        }
    }

    // Si una unidad esta sobre una bandera que no es de su bando (sin dueño o del enemigo), la conquista.
    // Regla acordada: tambien se pueden robar las banderas del enemigo.
    private void ConquistarBanderas()
    {
        foreach (Unidad unidad in Unidad.Todas)
        {
            HexCelda celda = unidad.CeldaActual;
            if (celda == null) continue;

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
        if (spriteBanderaAzul != null) dibujo.sprite = spriteBanderaAzul;
        dibujo.color = Color.white;   // quitar el tinte rojo si antes era de la IA
    }

    // Bandera de la IA: usa el sprite rojo si esta asignado; si no, el dibujo original tintado de rojo
    private void PonerBanderaRoja(HexCelda celda)
    {
        SpriteRenderer dibujo = DibujoBandera(celda);
        if (dibujo == null) return;

        if (spriteBanderaRoja != null)
        {
            dibujo.sprite = spriteBanderaRoja;
            dibujo.color = Color.white;
        }
        else
        {
            if (spritesOriginales.TryGetValue(celda, out Sprite original)) dibujo.sprite = original;
            dibujo.color = Color.red;
        }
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
    }
}
