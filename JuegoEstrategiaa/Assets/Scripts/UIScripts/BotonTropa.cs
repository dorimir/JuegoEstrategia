using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Va en cada boton de tropa del menu del cuartel.
// - Dice que tropa compra el boton.
// - Muestra su precio y lo pone en rojo si no tienes monedas suficientes.
// - Al pasar el raton por encima, ensena la ficha de la tropa (FichaUnidad).
[RequireComponent(typeof(Button))]
public class BotonTropa : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    [SerializeField] public Unidad tropa;               // prefab de la tropa que se compra
    [SerializeField] private TextMeshProUGUI textoPrecio;
    [SerializeField] private Color colorSinSaldo = Color.red;

    private Color colorNormal;

    private void Awake()
    {
        colorNormal = textoPrecio.color;
        GetComponent<Button>().onClick.AddListener(Comprar);
    }

    // Para ver el precio en el editor sin darle a Play
    private void OnValidate()
    {
        if (tropa != null && textoPrecio != null) textoPrecio.text = tropa.Coste.ToString();
    }

    private void Update()
    {
        if (tropa == null) return;
        if (textoPrecio != null) textoPrecio.text = tropa.Coste.ToString();

        int jugadorActual = TurnManager.Instancia != null ? TurnManager.Instancia.JugadorActual : 0;
        bool tengoSaldo = MonedasYBanderas.Instancia != null && MonedasYBanderas.Instancia.GetMonedas(jugadorActual) >= tropa.Coste;
        if (textoPrecio != null) textoPrecio.color = tengoSaldo ? colorNormal : colorSinSaldo;
    }

    // Raton encima: ficha de la tropa; raton fuera: se quita
    public void OnPointerEnter(PointerEventData eventData)
    {
        if (FichaUnidad.Instancia != null) FichaUnidad.Instancia.MostrarDesdeBoton(tropa);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (FichaUnidad.Instancia != null) FichaUnidad.Instancia.OcultarDesdeBoton();
    }

    // Si el boton desaparece con el raton encima (al comprar o cerrar el panel), quitamos la ficha
    private void OnDisable()
    {
        if (FichaUnidad.Instancia != null) FichaUnidad.Instancia.OcultarDesdeBoton();
    }

    private void Comprar()
    {
        MenuSpawn.Instancia.Spawnear(tropa);
    }
}
