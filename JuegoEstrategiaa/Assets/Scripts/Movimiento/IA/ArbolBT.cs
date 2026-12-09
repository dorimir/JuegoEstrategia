// =========================================================================
//  ARBOL DE COMPORTAMIENTO COMPLETO
//
//  Guarda la raiz y se evalua con Tick(). Quien lo usa (BTAIGlobal) llama a Tick() una y otra
//  vez mientras es el turno de la IA: cada tick recorre el arbol desde la raiz, salvo que algun
//  nodo se quedara EnCurso, en cuyo caso continua desde ese nodo.
// =========================================================================

public class ArbolBT
{
    private readonly NodoBT raiz;
    private bool evaluando;            // hay un tick en marcha
    private bool reiniciarAlTerminar;  // alguien pidio Reiniciar() durante el tick

    /// <summary>Estado que devolvio el ultimo tick.</summary>
    public EstadoBT UltimoEstado { get; private set; } = EstadoBT.Exito;

    public ArbolBT(NodoBT raiz) { this.raiz = raiz; }

    /// <summary>Evalua el arbol una vez.</summary>
    public EstadoBT Tick()
    {
        evaluando = true;
        UltimoEstado = raiz.Tick();
        evaluando = false;

        if (reiniciarAlTerminar)
        {
            reiniciarAlTerminar = false;
            Reiniciar();
        }
        return UltimoEstado;
    }

    /// <summary>
    /// Olvida cualquier nodo EnCurso: el siguiente tick empieza desde la raiz.
    /// Si se pide en mitad de un tick (p. ej. una accion cambia de fase y la fase nueva reinicia el arbol),
    /// se hace al terminar ese tick, para no romper el recorrido que esta en marcha.
    /// </summary>
    public void Reiniciar()
    {
        if (evaluando) { reiniciarAlTerminar = true; return; }
        raiz.Reiniciar();
        UltimoEstado = EstadoBT.Exito;
    }
}
