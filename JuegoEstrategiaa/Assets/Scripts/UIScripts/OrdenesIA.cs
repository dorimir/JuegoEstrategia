using System.Collections.Generic;
using TMPro;
using UnityEngine;

// Ensena encima de cada unidad de la IA la orden que le ha dado la IA global, por ejemplo "ORDEN: ATACAR".
// Solo LEE el informe de UtilityAIUnidad: no cambia nada de la IA.
// El color del texto dice como va la orden: en proceso, exito o fallo.
// Solo se ensena la orden de ESTE turno: en el reclutamiento de la IA (antes de que el arbol de las nuevas) no hay etiquetas.
// En la fase de ataque no hay ordenes nuevas (cada unidad decide sola si ataca): si una unidad ha declarado un ataque,
// la etiqueta lo anade, por ejemplo "ORDEN: AVANZAR · ATACA A PAPÁ NOEL", en naranja.
public class OrdenesIA : MonoBehaviour
{
    [SerializeField] private GameObject prefabEtiqueta;              // prefab "EtiquetaOrden" (fondo + texto)
    [SerializeField] private Vector3 alturaSobreUnidad = new Vector3(0f, 0.75f, 0f);
    [SerializeField] private bool soloEnTurnoDeIA = true;

    [Header("Color segun el estado de la orden")]
    [SerializeField] private Color colorEnProceso = Color.white;
    [SerializeField] private Color colorExito = new Color(0.45f, 1f, 0.45f);
    [SerializeField] private Color colorFallo = new Color(1f, 0.4f, 0.4f);
    [SerializeField] private Color colorAtaque = new Color(1f, 0.65f, 0.15f);

    private Dictionary<Unidad, GameObject> etiquetas = new Dictionary<Unidad, GameObject>();

    private void LateUpdate()
    {
        bool esTurnoIA = TurnManager.Instancia != null && TurnManager.Instancia.TurnoDeIA;
        // En el reclutamiento de la IA las unidades aun tienen la orden del turno ANTERIOR (el arbol las borra al
        // empezar el movimiento y da las nuevas una a una): no se ensenan hasta entonces, para no confundir.
        bool reclutandoIA = esTurnoIA && TurnManager.Instancia.FaseActual != FaseTurno.Movimiento
            && TurnManager.Instancia.FaseActual != FaseTurno.Ataque
            && TurnManager.Instancia.FaseActual != FaseTurno.ResolucionCombate;
        bool mostrar = (!soloEnTurnoDeIA || esTurnoIA) && !reclutandoIA;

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
            Unidad objetivo = ObjetivoDeclarado(u);
            texto.text = "ORDEN: " + NombreOrden(ia.Informe.orden) + (objetivo != null ? " · ATACA A " + NombreUnidad(objetivo) : "");
            texto.color = objetivo != null ? colorAtaque : ColorEstado(ia.Informe.estado);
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

    /// <summary>El enemigo al que esta unidad ha declarado un ataque en este turno, o null.</summary>
    private static Unidad ObjetivoDeclarado(Unidad u)
    {
        if (TurnManager.Instancia == null) return null;
        foreach (DeclaracionAtaque d in TurnManager.Instancia.AtaquesDeclarados)
        {
            if (d != null && d.Atacante == u) return d.Objetivo;
        }
        return null;
    }

    private static string NombreUnidad(Unidad u)
    {
        if (u == null) return "?";
        string n = u.name.Replace("(Clone)", "").Replace("UnidadSecundaria_", "").Trim().ToLower();
        switch (n)
        {
            case "unidad": return "PAPÁ NOEL";
            case "reno": return "RENO";
            case "dog": return "PERRO";
            case "wolf": return "LOBO";
            case "grinch": return "GRINCH";
            case "snowman": return "MUÑECO DE NIEVE";
            default: return n.ToUpper();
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
            case UtilityAIUnidad.OrdenTactica.Avanzar: return "AVANZAR";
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
