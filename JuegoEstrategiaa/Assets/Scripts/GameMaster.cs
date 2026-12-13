using UnityEngine;

public class GameMaster : MonoBehaviour
{
    [Header("Audio de la Alerta")]
    [Tooltip("Opcional. Las unidades se crean durante la partida, asi que normalmente se deja vacio: " +
             "la campana la toca la unidad seleccionada (o, si no hay, el Santa del jugador).")]
    [SerializeField] private Unidad unidadSanta;
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip sonidoCampana;

    private const int jugadorHumano = 0;

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.B))  // Tecla B: el jugador toca la campana de peligro
        {
            PresionarCampanaPeligro();
        }
    }

    public void PresionarCampanaPeligro()
    {
        Unidad quienToca = UnidadQueTocaLaCampana();

        // El sonido suena siempre, aunque no haya ninguna unidad que pueda tocarla
        if (sonidoCampana != null)
        {
            if (audioSource != null) audioSource.PlayOneShot(sonidoCampana);
            else
            {
                Vector3 donde = quienToca != null ? quienToca.transform.position : Vector3.zero;
                AudioSource.PlayClipAtPoint(sonidoCampana, donde);
            }
        }

        if (quienToca == null)
        {
            Debug.Log("[Campana] Ninguna unidad tuya puede tocar la campana (selecciona una de tus unidades).");
            return;
        }

        Debug.Log($"[Campana] {quienToca.name} toca la campana.");
        UnidadSecundaria.ActivarCampanaPeligro(quienToca);
    }

    /// <summary>
    /// La unidad seleccionada si es del jugador; si no, la asignada en el inspector;
    /// si tampoco, el Santa del jugador entre las unidades creadas en la partida.
    /// </summary>
    private Unidad UnidadQueTocaLaCampana()
    {
        Unidad sel = Unidad.Seleccionada;
        if (EsMiaYViva(sel)) return sel;

        if (EsMiaYViva(unidadSanta)) return unidadSanta;

        foreach (Unidad u in Unidad.Todas)
        {
            // Santa es el prefab "Unidad" (clase base, sin subclase)
            if (EsMiaYViva(u) && u.GetType() == typeof(Unidad) && u.name.StartsWith("Unidad")) return u;
        }
        return null;
    }

    private static bool EsMiaYViva(Unidad u)
    {
        return u != null && !u.EstaMuerta && u.jugadorId == jugadorHumano && u.CeldaActual != null;
    }
}
