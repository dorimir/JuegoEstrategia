using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Ficha con los atributos de una unidad.
// Sale al pasar el raton:
//   - por un boton de compra (BotonTropa le dice que tropa ensenar)
//   - por una unidad del tablero
// Esta en el prefab "FichaUnidad": cambia ahi el fondo y los iconos.
public class FichaUnidad : MonoBehaviour
{
    public static FichaUnidad Instancia;

    [Header("Partes de la ficha")]
    [SerializeField] private RectTransform panel;
    [SerializeField] private Image retrato;
    [SerializeField] private TextMeshProUGUI textoTipo;
    [SerializeField] private TextMeshProUGUI textoCoste;
    [SerializeField] private TextMeshProUGUI textoAtaque;
    [SerializeField] private TextMeshProUGUI textoDefensa;
    [SerializeField] private TextMeshProUGUI textoAlcance;
    [SerializeField] private TextMeshProUGUI textoMovimiento;
    [SerializeField] private TextMeshProUGUI textoFavorito;
    [SerializeField] private TextMeshProUGUI textoPenalizado;

    [Header("Ajustes")]
    [SerializeField] private Vector2 separacionDelRaton = new Vector2(30f, 30f);
    [SerializeField] private float radioDeteccionUnidad = 0.7f;   // en unidades del mundo

    private Unidad unidadDeBoton;     // tropa del boton de compra que tiene el raton encima
    private Unidad unidadMostrada;    // la que esta pintada ahora en la ficha

    private void Awake()
    {
        Instancia = this;
        panel.gameObject.SetActive(false);
    }

    // Lo llama BotonTropa al entrar y salir el raton
    public void MostrarDesdeBoton(Unidad tropa) { unidadDeBoton = tropa; }
    public void OcultarDesdeBoton() { unidadDeBoton = null; }

    private void Update()
    {
        Unidad unidad = unidadDeBoton != null ? unidadDeBoton : UnidadBajoElRaton();

        if (unidad == null)
        {
            panel.gameObject.SetActive(false);
            unidadMostrada = null;
            return;
        }

        if (unidad != unidadMostrada) Rellenar(unidad);
        Colocar();
        panel.gameObject.SetActive(true);
    }

    // Busca la unidad del tablero mas cercana al raton (si el raton no esta sobre la interfaz)
    private Unidad UnidadBajoElRaton()
    {
        if (Camera.main == null) return null;
        if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()) return null;

        Vector2 raton = Camera.main.ScreenToWorldPoint(Input.mousePosition);
        Unidad mejor = null;
        float mejorDistancia = radioDeteccionUnidad;

        foreach (Unidad u in Unidad.Todas)
        {
            if (u == null) continue;
            float distancia = Vector2.Distance(raton, u.transform.position);
            if (distancia < mejorDistancia)
            {
                mejorDistancia = distancia;
                mejor = u;
            }
        }
        return mejor;
    }

    private void Rellenar(Unidad u)
    {
        unidadMostrada = u;

        SpriteRenderer dibujo = u.GetComponent<SpriteRenderer>();
        retrato.sprite = dibujo != null ? dibujo.sprite : null;
        retrato.enabled = retrato.sprite != null;

        textoTipo.text = NombreUnidad(u) + "\n<size=60%>" + NombreTipo(u.Tipo) + "</size>";
        textoCoste.text = "Coste: " + u.Coste;
        textoAtaque.text = "Ataque: " + u.PuntosAtaque;
        textoDefensa.text = "Defensa: " + u.puntosDefensa;
        textoAlcance.text = "Alcance: " + u.AlcanceAtaque + " (" + NombreTipoAtaque(u.TipoAtaqueUnidad) + ")";
        textoMovimiento.text = "Movimiento: " + u.PuntosMovimientoPorTurno;
        textoFavorito.text = "Terreno favorito: " + NombreTerreno(u.TerrenoFavorito);
        textoPenalizado.text = "Terreno penalizado: " + NombreTerreno(u.TerrenoPenalizado);
    }

    // La ficha sigue al raton. Si no cabe a la derecha o arriba, se pone al otro lado, y nunca se sale de la pantalla.
    private void Colocar()
    {
        Vector2 raton = Input.mousePosition;
        bool aLaIzquierda = raton.x > Screen.width * 0.6f;
        bool abajo = raton.y > Screen.height * 0.5f;

        panel.pivot = new Vector2(aLaIzquierda ? 1f : 0f, abajo ? 1f : 0f);
        Vector2 separacion = new Vector2(aLaIzquierda ? -separacionDelRaton.x : separacionDelRaton.x,
                                         abajo ? -separacionDelRaton.y : separacionDelRaton.y);
        panel.position = raton + separacion;

        // Que no se salga nunca de la pantalla
        Vector3[] esquinas = new Vector3[4];
        panel.GetWorldCorners(esquinas);   // 0 = abajo-izquierda, 2 = arriba-derecha
        Vector3 ajuste = Vector3.zero;
        if (esquinas[0].x < 0) ajuste.x = -esquinas[0].x;
        else if (esquinas[2].x > Screen.width) ajuste.x = Screen.width - esquinas[2].x;
        if (esquinas[0].y < 0) ajuste.y = -esquinas[0].y;
        else if (esquinas[2].y > Screen.height) ajuste.y = Screen.height - esquinas[2].y;
        panel.position += ajuste;
    }

    // Nombre de la tropa segun su prefab (Papa Noel es el prefab "Unidad")
    private string NombreUnidad(Unidad u)
    {
        string nombre = u.name.ToLower();
        if (nombre.Contains("snowman")) return "Snow Man";
        if (nombre.Contains("reno")) return "Reno";
        if (nombre.Contains("grinch")) return "Grinch";
        if (nombre.Contains("dog")) return "Perro";
        if (nombre.Contains("wolf")) return "Lobo";
        return "Papa Noel";
    }

    private string NombreTipo(Unidad.TipoUnidad tipo)
    {
        switch (tipo)
        {
            case Unidad.TipoUnidad.Protector: return "Protector";
            case Unidad.TipoUnidad.AltoAlcance: return "Alto alcance";
            case Unidad.TipoUnidad.AltoRangoMovimiento: return "Alto movimiento";
            default: return tipo.ToString();
        }
    }

    private string NombreTipoAtaque(Unidad.TipoAtaque tipo)
    {
        switch (tipo)
        {
            case Unidad.TipoAtaque.Rectas: return "línea recta";
            case Unidad.TipoAtaque.Diagonales: return "diagonal";
            case Unidad.TipoAtaque.Largo: return "a distancia";
            default: return tipo.ToString();
        }
    }

    private string NombreTerreno(TipoTerreno terreno)
    {
        if (terreno == TipoTerreno.Montana) return "Montaña";
        return terreno.ToString();
    }
}
