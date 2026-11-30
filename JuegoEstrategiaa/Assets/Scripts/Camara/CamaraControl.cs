using UnityEngine;

[RequireComponent(typeof(Camera))]
public class CamaraControl : MonoBehaviour
{
    [Header("Zoom (Rueda del ratón)")]
    [SerializeField] private float velocidadZoom = 4f;
    [SerializeField] private float suavizadoZoom = 12f;
    [SerializeField] private float zoomMinimo = 3f;
    [SerializeField] private float zoomMaximo = 18f;

    [Header("Arrastre (Clic izquierdo)")]
    [Tooltip("Píxeles mínimos que hay que mover el ratón para empezar a arrastrar (evita bloquear clics en casillas)")]
    [SerializeField] private float umbralArrastre = 6f;
    [SerializeField] private float suavizadoMovimiento = 15f;

    [Header("Límites del tablero (Opcional)")]
    [SerializeField] private bool usarLimites = true;
    [SerializeField] private Vector2 limiteMin = new Vector2(-20f, -20f);
    [SerializeField] private Vector2 limiteMax = new Vector2(20f, 20f);

    private Camera cam;
    private float zoomObjetivo;
    private Vector3 posicionObjetivo;

    private Vector3 posicionRatonInicioPantalla;
    private Vector3 origenArrastreMundo;
    private bool arrastrando;

    private void Awake()
    {
        cam = GetComponent<Camera>();
        posicionObjetivo = transform.position;
        zoomObjetivo = cam.orthographic ? cam.orthographicSize : Mathf.Abs(transform.position.z);
    }

    private void Update()
    {
        GestionarZoom();
        GestionarArrastre();
        AplicarTransformaciones();
    }

    private void GestionarZoom()
    {
        float scroll = Input.GetAxis("Mouse ScrollWheel");
        if (Mathf.Abs(scroll) > 0.001f)
        {
            zoomObjetivo -= scroll * velocidadZoom * (zoomObjetivo * 0.35f);
            zoomObjetivo = Mathf.Clamp(zoomObjetivo, zoomMinimo, zoomMaximo);
        }
    }

    private void GestionarArrastre()
    {
        // Al pulsar clic izquierdo, guardamos la referencia inicial
        if (Input.GetMouseButtonDown(0))
        {
            posicionRatonInicioPantalla = Input.mousePosition;
            origenArrastreMundo = ObtenerPuntoEnPlanoTablero(Input.mousePosition);
            arrastrando = false;
        }

        // Mientras se mantiene pulsado el clic izquierdo
        if (Input.GetMouseButton(0))
        {
            if (!arrastrando)
            {
                if (Vector3.Distance(Input.mousePosition, posicionRatonInicioPantalla) >= umbralArrastre)
                {
                    arrastrando = true;
                    // Recalculamos el origen justo al cruzar el umbral para evitar un salto brusco
                    origenArrastreMundo = ObtenerPuntoEnPlanoTablero(Input.mousePosition);
                }
            }

            if (arrastrando)
            {
                Vector3 posicionActualMundo = ObtenerPuntoEnPlanoTablero(Input.mousePosition);
                Vector3 diferencia = origenArrastreMundo - posicionActualMundo;

                posicionObjetivo += new Vector3(diferencia.x, diferencia.y, 0f);

                if (usarLimites)
                {
                    posicionObjetivo.x = Mathf.Clamp(posicionObjetivo.x, limiteMin.x, limiteMax.x);
                    posicionObjetivo.y = Mathf.Clamp(posicionObjetivo.y, limiteMin.y, limiteMax.y);
                }
            }
        }

        if (Input.GetMouseButtonUp(0))
        {
            arrastrando = false;
        }
    }

    private void AplicarTransformaciones()
    {
        // Aplicar zoom suave (Ortográfica o Perspectiva)
        if (cam.orthographic)
        {
            cam.orthographicSize = Mathf.Lerp(cam.orthographicSize, zoomObjetivo, Time.deltaTime * suavizadoZoom);
        }
        else
        {
            posicionObjetivo.z = -zoomObjetivo;
        }

        // Aplicar desplazamiento suave
        transform.position = Vector3.Lerp(transform.position, posicionObjetivo, Time.deltaTime * suavizadoMovimiento);
    }

    /// <summary>
    /// Proyecta la posición del ratón sobre el plano Z = 0 donde está el tablero hexagonal.
    /// </summary>
    private Vector3 ObtenerPuntoEnPlanoTablero(Vector3 posicionPantalla)
    {
        if (cam.orthographic)
        {
            posicionPantalla.z = Mathf.Abs(cam.transform.position.z);
            return cam.ScreenToWorldPoint(posicionPantalla);
        }

        Ray rayo = cam.ScreenPointToRay(posicionPantalla);
        Plane planoTablero = new Plane(Vector3.forward, Vector3.zero);
        if (planoTablero.Raycast(rayo, out float distancia))
        {
            return rayo.GetPoint(distancia);
        }
        return Vector3.zero;
    }
}