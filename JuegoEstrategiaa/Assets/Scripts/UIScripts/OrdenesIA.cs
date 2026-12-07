using System.Collections.Generic;
using TMPro;
using UnityEngine;

// Ensena encima de cada unidad de la IA la orden que le ha dado la IA global, por ejemplo "ORDEN: ATACAR".
// Solo LEE el informe de UtilityAIUnidad: no cambia nada de la IA.
// El color del texto dice como va la orden: en proceso, exito o fallo.
public class OrdenesIA : MonoBehaviour
{
    [SerializeField] private GameObject prefabEtiqueta;              // prefab "EtiquetaOrden" (fondo + texto)
    [SerializeField] private Vector3 alturaSobreUnidad = new Vector3(0f, 0.75f, 0f);
    [SerializeField] private bool soloEnTurnoDeIA = true;

    [Header("Color segun el estado de la orden")]
    [SerializeField] private Color colorEnProceso = Color.white;
    [SerializeField] private Color colorExito = new Color(0.45f, 1f, 0.45f);
    [SerializeField] private Color colorFallo = new Color(1f, 0.4f, 0.4f);

    private Dictionary<Unidad, GameObject> etiquetas = new Dictionary<Unidad, GameObject>();

    private void LateUpdate()
    {
        bool esTurnoIA = TurnManager.Instancia != null && TurnManager.Instancia.TurnoDeIA;
        bool mostrar = !soloEnTurnoDeIA || esTurnoIA;

        foreach (Unidad u in Unidad.Todas)
        {
            if (u == null) continue;
            UtilityAIUnidad ia = u.GetComponent<UtilityAIUnidad>();
            bool tieneOrden = ia != null && ia.Informe.orden != UtilityAIUnidad.OrdenTactica.Ninguna;

            if (!mostrar || !tieneOrden)
            {
                if (etiquetas.ContainsKey(u)) etiquetas[u].SetActive(false);
                continue;
            }

            if (!etiquetas.ContainsKey(u)) etiquetas[u] = Instantiate(prefabEtiqueta, transform);

            GameObject etiqueta = etiquetas[u];
            TextMeshProUGUI texto = etiqueta.GetComponentInChildren<TextMeshProUGUI>();
            texto.text = "ORDEN: " + NombreOrden(ia.Informe.orden);
            texto.color = ColorEstado(ia.Informe.estado);
            etiqueta.transform.position = Camera.main.WorldToScreenPoint(u.transform.position + alturaSobreUnidad);
            etiqueta.SetActive(true);
        }

        BorrarEtiquetasDeUnidadesMuertas();
    }

    private void BorrarEtiquetasDeUnidadesMuertas()
    {
        List<Unidad> muertas = new List<Unidad>();
        foreach (Unidad u in etiquetas.Keys)
        {
            if (u == null || !Unidad.Todas.Contains(u)) muertas.Add(u);
        }
        foreach (Unidad u in muertas)
        {
            if (etiquetas[u] != null) Destroy(etiquetas[u]);
            etiquetas.Remove(u);
        }
    }

    private string NombreOrden(UtilityAIUnidad.OrdenTactica orden)
    {
        switch (orden)
        {
            case UtilityAIUnidad.OrdenTactica.Atacar: return "ATACAR";
            case UtilityAIUnidad.OrdenTactica.DefenderTropas: return "DEFENDER TROPAS";
            case UtilityAIUnidad.OrdenTactica.DefenderEstructuras: return "DEFENDER ESTRUCTURAS";
            case UtilityAIUnidad.OrdenTactica.CapturarBanderas: return "CAPTURAR BANDERA";
            case UtilityAIUnidad.OrdenTactica.AvanzarBanderaCentral: return "IR A LA BANDERA CENTRAL";
            default: return orden.ToString().ToUpper();
        }
    }

    private Color ColorEstado(EstadoMision estado)
    {
        if (estado == EstadoMision.Exito) return colorExito;
        if (estado == EstadoMision.Fallo) return colorFallo;
        return colorEnProceso;
    }
}
