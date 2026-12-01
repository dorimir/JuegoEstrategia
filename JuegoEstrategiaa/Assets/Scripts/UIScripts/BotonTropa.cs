using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Va en cada boton de tropa del menu del cuartel.
// - Dice que tropa compra el boton.
// - Muestra su precio y lo pone en rojo si no tienes monedas suficientes.
[RequireComponent(typeof(Button))]
public class BotonTropa : MonoBehaviour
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

    private void Comprar()
    {
        MenuSpawn.Instancia.Spawnear(tropa);
    }
}
