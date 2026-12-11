using System.Collections;
using UnityEngine;

// Icono de la ronda especial: esta al 40% hasta que llega la ronda 4.
// Entonces el aviso desaparece encogiendose y el icono se pone al 100% con un rebote.
[RequireComponent(typeof(CanvasGroup))]
public class AvisoRonda : MonoBehaviour
{
    [SerializeField] private RectTransform aviso;          // RondaCuatroAviso
    [SerializeField] private int rondaObjetivo = 4;
    [SerializeField] private float transparenciaInicial = 0.4f;
    [SerializeField] private float duracion = 0.4f;

    private CanvasGroup grupo;
    private bool activado = false;

    private void Start()
    {
        grupo = GetComponent<CanvasGroup>();
        grupo.alpha = transparenciaInicial;
        if (TurnManager.Instancia != null) TurnManager.Instancia.OnTurnoIniciado += AlEmpezarTurno;
    }

    private void OnDestroy()
    {
        if (TurnManager.Instancia != null) TurnManager.Instancia.OnTurnoIniciado -= AlEmpezarTurno;
    }

    private void AlEmpezarTurno(int jugador, int ronda)
    {
        if (activado || ronda < rondaObjetivo) return;
        activado = true;
        StartCoroutine(EncogerAviso());
        StartCoroutine(ActivarIcono());
    }

    // El aviso se hace pequeno hasta desaparecer
    private IEnumerator EncogerAviso()
    {
        if (aviso == null) yield break;
        Vector3 tamanoInicial = aviso.localScale;
        for (float t = 0; t < duracion; t += Time.deltaTime)
        {
            aviso.localScale = Vector3.Lerp(tamanoInicial, Vector3.zero, t / duracion);
            yield return null;
        }
        aviso.gameObject.SetActive(false);
    }

    // El icono crece un poco y vuelve a su tamano mientras pasa del 40% al 100%
    private IEnumerator ActivarIcono()
    {
        Vector3 tamanoNormal = transform.localScale;
        for (float t = 0; t < duracion; t += Time.deltaTime)
        {
            float progreso = t / duracion;
            transform.localScale = tamanoNormal * (1f + 0.3f * Mathf.Sin(progreso * Mathf.PI));
            grupo.alpha = Mathf.Lerp(transparenciaInicial, 1f, progreso);
            yield return null;
        }
        transform.localScale = tamanoNormal;
        grupo.alpha = 1f;
    }
}
