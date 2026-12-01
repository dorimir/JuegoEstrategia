using System.Collections;
using TMPro;
using UnityEngine;

// Pantalla de fin de partida.
// Cuando alguien gana: para el juego, muestra quien ha ganado con una cuenta atras
// y despues carga WinScene o LoseScene (ver ResultadoPartida).
public class PantallaResultado : MonoBehaviour
{
    public static PantallaResultado Instancia;

    [SerializeField] private GameObject panel;                 // fondo oscuro, oculto durante la partida
    [SerializeField] private TextMeshProUGUI textoGanador;
    [SerializeField] private TextMeshProUGUI textoCuentaAtras;
    [SerializeField] private int segundos = 3;

    private void Awake()
    {
        Instancia = this;
        panel.SetActive(false);
    }

    public void Mostrar(bool ganaJugador)
    {
        StartCoroutine(CuentaAtras(ganaJugador));
    }

    private IEnumerator CuentaAtras(bool ganaJugador)
    {
        Time.timeScale = 0f;   // el juego se para mientras se ve el resultado
        panel.SetActive(true);
        textoGanador.text = ganaJugador ? "VICTORIA" : "DERROTA";

        for (int i = segundos; i > 0; i--)
        {
            textoCuentaAtras.text = i.ToString();
            yield return new WaitForSecondsRealtime(1f);   // tiempo real: el juego esta parado
        }

        Time.timeScale = 1f;   // muy importante: si no, la siguiente escena empezaria parada
        if (ganaJugador) ResultadoPartida.Ganar();
        else ResultadoPartida.Perder();
    }
}
