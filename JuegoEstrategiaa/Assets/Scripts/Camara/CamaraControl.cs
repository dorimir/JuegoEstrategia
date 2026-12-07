using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(Camera))]
public class CamaraControl : MonoBehaviour
{
    public static CamaraControl Instancia { get; private set; }

    [Header("Zoom (Rueda del ratón)")]
    [SerializeField] private float velocidadZoom = 4f;
    [SerializeField] private float suavizadoZoom = 12f;
    [SerializeField] private float zoomMinimo = 2f;
    [SerializeField] private float zoomMaximo = 25f;

    [Header("Arrastre (Clic izquierdo)")]
    [SerializeField] private float umbralArrastre = 6f;
    [SerializeField] private float suavizadoMovimiento = 15f;

    [Header("Límites del tablero (Solo arrastre manual)")]
    [SerializeField] private bool usarLimites = true;
    [SerializeField] private Vector2 limiteMin = new Vector2(-30f, -30f);
    [SerializeField] private Vector2 limiteMax = new Vector2(30f, 30f);

    [Header("Enfoque Automático por Turno")]
    [SerializeField] private bool volverAInicioEnTurnoIA = true;
    [SerializeField] private bool volverAInicioAlAcabarTurnoIA = true;
    [SerializeField] private bool restaurarZoomInicial = true;
    [SerializeField] private float suavizadoEnfoqueAutomatico = 6f;

    [Header("Zoom en Acciones de la IA")]
    [SerializeField] private bool seguirAccionesIA = true;
    [Tooltip("Porcentaje del zoom inicial al acercar la cámara (0.55 = acerca casi al doble).")]
    [Range(0.25f, 0.9f)] [SerializeField] private float factorZoomAccionIA = 0.55f;

    private Camera cam;
    private Vector3 posicionInicial;
    private float zoomInicial;

    private float zoomObjetivo;
    private Vector3 posicionObjetivo;
    private Transform objetivoSeguimiento;

    private Vector3 posicionRatonInicioPantalla;
    private Vector3 origenArrastreMundo;
    private bool arrastrando;
    private bool moviendoAutomaticamente;
    private bool suscritoATurnos;

    private float ZoomDeAccion => Mathf.Clamp(zoomInicial * factorZoomAccionIA, zoomMinimo, zoomMaximo);

    private void Awake()
    {
        if (Instancia == null) Instancia = this;
        else if (Instancia != this) { Destroy(gameObject); return; }

        cam = GetComponent<Camera>();
        posicionInicial = transform.position;
        zoomInicial = cam.orthographic ? cam.orthographicSize : Mathf.Abs(transform.position.z);

        posicionObjetivo = posicionInicial;
        zoomObjetivo = zoomInicial;
    }

    private void OnEnable() => IntentarSuscribirTurnos();
    private void Start() => IntentarSuscribirTurnos();

    private void OnDisable()
    {
        if (suscritoATurnos && TurnManager.Instancia != null)
        {
            TurnManager.Instancia.OnTurnoIniciado -= AlIniciarTurno;
            TurnManager.Instancia.OnFaseIniciada -= AlIniciarFase;
            suscritoATurnos = false;
        }
    }

    private void IntentarSuscribirTurnos()
    {
        if (!suscritoATurnos && TurnManager.Instancia != null)
        {
            TurnManager.Instancia.OnTurnoIniciado += AlIniciarTurno;
            TurnManager.Instancia.OnFaseIniciada += AlIniciarFase;
            suscritoATurnos = true;
        }
    }

    private void AlIniciarTurno(int jugadorId, int numeroTurno)
    {
        if (TurnManager.Instancia == null) return;

        if (TurnManager.Instancia.TurnoDeIA && volverAInicioEnTurnoIA)
        {
            VolverAPosicionInicial(restaurarZoomInicial);
        }
        else if (!TurnManager.Instancia.TurnoDeIA)
        {
            // Al acabar el turno de la IA (empieza el del jugador), volver a la posición inicial
            if (volverAInicioAlAcabarTurnoIA)
            {
                VolverAPosicionInicial(restaurarZoomInicial);
            }
            else
            {
                objetivoSeguimiento = null;
                moviendoAutomaticamente = false;
            }
        }
    }

    private void AlIniciarFase(FaseTurno fase, int jugadorId)
    {
        if (!seguirAccionesIA || TurnManager.Instancia == null || !TurnManager.Instancia.TurnoDeIA) return;

        // Cuando empieza la resolución de combates de la IA, enfocar el centro de los combates declarados
        if (fase == FaseTurno.ResolucionCombate && TurnManager.Instancia.AtaquesDeclarados.Count > 0)
        {
            Vector3 suma = Vector3.zero;
            int total = 0;
            foreach (DeclaracionAtaque decl in TurnManager.Instancia.AtaquesDeclarados)
            {
                if (decl.Atacante != null && decl.Objetivo != null)
                {
                    suma += (decl.Atacante.transform.position + decl.Objetivo.transform.position) * 0.5f;
                    total++;
                }
            }
            if (total > 0)
            {
                EnfocarAccionIA(suma / total);
            }
        }
    }

    public void VolverAPosicionInicial(bool restaurarZoom = true)
    {
        objetivoSeguimiento = null;
        posicionObjetivo = posicionInicial;
        if (restaurarZoom) zoomObjetivo = zoomInicial;
        moviendoAutomaticamente = true;
    }

    public void EnfocarAccionIA(Vector3 posicionMundo)
    {
        if (!seguirAccionesIA) return;
        if (TurnManager.Instancia != null && !TurnManager.Instancia.TurnoDeIA) return;

        objetivoSeguimiento = null;
        posicionObjetivo.x = posicionMundo.x;
        posicionObjetivo.y = posicionMundo.y;
        zoomObjetivo = ZoomDeAccion;
        moviendoAutomaticamente = true;
    }

    public void SeguirUnidadIA(Transform tropa)
    {
        if (!seguirAccionesIA || tropa == null) return;
        if (TurnManager.Instancia != null && !TurnManager.Instancia.TurnoDeIA) return;

        objetivoSeguimiento = tropa;
        zoomObjetivo = ZoomDeAccion;
        moviendoAutomaticamente = true;
    }

    public void DetenerSeguimientoIA()
    {
        objetivoSeguimiento = null;
    }

    private void Update()
    {
        if (!suscritoATurnos) IntentarSuscribirTurnos();

        GestionarZoom();
        GestionarArrastre();
        ActualizarSeguimiento();
        AplicarTransformaciones();
    }

    private void ActualizarSeguimiento()
    {
        if (objetivoSeguimiento != null)
        {
            posicionObjetivo.x = objetivoSeguimiento.position.x;
            posicionObjetivo.y = objetivoSeguimiento.position.y;
        }
    }

    private void GestionarZoom()
    {
        float scroll = Input.GetAxis("Mouse ScrollWheel");
        if (Mathf.Abs(scroll) > 0.001f)
        {
            objetivoSeguimiento = null;
            moviendoAutomaticamente = false;
            zoomObjetivo -= scroll * velocidadZoom * (zoomObjetivo * 0.35f);
            zoomObjetivo = Mathf.Clamp(zoomObjetivo, zoomMinimo, zoomMaximo);
        }
    }

    private void GestionarArrastre()
    {
        if (Input.GetMouseButtonDown(0))
        {
            posicionRatonInicioPantalla = Input.mousePosition;
            origenArrastreMundo = ObtenerPuntoEnPlanoTablero(Input.mousePosition);
            arrastrando = false;
        }

        if (Input.GetMouseButton(0))
        {
            if (!arrastrando)
            {
                if (Vector3.Distance(Input.mousePosition, posicionRatonInicioPantalla) >= umbralArrastre)
                {
                    arrastrando = true;
                    objetivoSeguimiento = null;
                    moviendoAutomaticamente = false;
                    origenArrastreMundo = ObtenerPuntoEnPlanoTablero(Input.mousePosition);
                }
            }

            if (arrastrando)
            {
                Vector3 posicionActualMundo = ObtenerPuntoEnPlanoTablero(Input.mousePosition);
                Vector3 diferencia = origenArrastreMundo - posicionActualMundo;

                posicionObjetivo += new Vector3(diferencia.x, diferencia.y, 0f);
                AplicarLimitesManuales();
            }
        }

        if (Input.GetMouseButtonUp(0))
        {
            arrastrando = false;
        }
    }

    private void AplicarLimitesManuales()
    {
        if (!usarLimites) return;
        posicionObjetivo.x = Mathf.Clamp(posicionObjetivo.x, limiteMin.x, limiteMax.x);
        posicionObjetivo.y = Mathf.Clamp(posicionObjetivo.y, limiteMin.y, limiteMax.y);
    }

    private void AplicarTransformaciones()
    {
        float velocidadActual = (moviendoAutomaticamente || objetivoSeguimiento != null)
            ? suavizadoEnfoqueAutomatico
            : suavizadoMovimiento;

        if (cam.orthographic)
        {
            cam.orthographicSize = Mathf.Lerp(cam.orthographicSize, zoomObjetivo, Time.deltaTime * suavizadoZoom);
        }
        else
        {
            posicionObjetivo.z = -zoomObjetivo;
        }

        transform.position = Vector3.Lerp(transform.position, posicionObjetivo, Time.deltaTime * velocidadActual);

        if (moviendoAutomaticamente && objetivoSeguimiento == null && Vector2.Distance(transform.position, posicionObjetivo) < 0.05f)
        {
            moviendoAutomaticamente = false;
        }
    }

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