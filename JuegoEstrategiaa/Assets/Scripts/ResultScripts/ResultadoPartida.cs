using UnityEngine.SceneManagement;

// Cambia a la escena de resultado cuando termina la partida.
// Las escenas tienen que estar en Build Settings.
public static class ResultadoPartida
{
    public const string EscenaVictoria = "WinScene";
    public const string EscenaDerrota = "LoseScene";

    public static void Ganar()
    {
        SceneManager.LoadScene(EscenaVictoria);
    }

    public static void Perder()
    {
        SceneManager.LoadScene(EscenaDerrota);
    }
}
