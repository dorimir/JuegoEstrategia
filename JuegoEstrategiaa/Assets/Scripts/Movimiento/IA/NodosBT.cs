using System;

// =========================================================================
//  NODOS DEL BEHAVIOUR TREE (genericos: no saben nada del juego)
//
//  Cada nodo devuelve uno de tres estados:
//    Exito   : ha terminado bien
//    Fallo   : ha terminado mal (o la condicion no se cumple)
//    EnCurso : todavia no ha terminado (p. ej. una unidad que se esta moviendo)
//
//  El arbol se evalua (Tick) muchas veces. Las secuencias y los selectores RECUERDAN que hijo
//  devolvio EnCurso, y en el siguiente tick continuan desde ese hijo en vez de empezar de nuevo.
// =========================================================================

public enum EstadoBT { Exito, Fallo, EnCurso }

/// <summary>Nodo base del arbol.</summary>
public abstract class NodoBT
{
    public string Nombre { get; }

    protected NodoBT(string nombre) { Nombre = nombre; }

    /// <summary>Evalua el nodo una vez (un tick).</summary>
    public abstract EstadoBT Tick();

    /// <summary>Olvida lo que estaba haciendo (se llama cuando el arbol empieza de cero).</summary>
    public virtual void Reiniciar() { }
}

/// <summary>Nodo con hijos (secuencia o selector). Recuerda el hijo que estaba EnCurso.</summary>
public abstract class CompuestoBT : NodoBT
{
    protected readonly NodoBT[] hijos;
    protected int hijoActual;   // el hijo por el que se continua en el siguiente tick

    protected CompuestoBT(string nombre, NodoBT[] hijos) : base(nombre) { this.hijos = hijos; }

    public override void Reiniciar()
    {
        hijoActual = 0;
        foreach (NodoBT hijo in hijos) hijo.Reiniciar();
    }
}

/// <summary>
/// Secuencia (->): ejecuta sus hijos en orden mientras tienen exito.
/// Falla en cuanto uno falla; EnCurso si un hijo esta EnCurso (y en el siguiente tick sigue por el).
/// </summary>
public class SecuenciaBT : CompuestoBT
{
    public SecuenciaBT(string nombre, params NodoBT[] hijos) : base(nombre, hijos) { }

    public override EstadoBT Tick()
    {
        while (hijoActual < hijos.Length)
        {
            EstadoBT estado = hijos[hijoActual].Tick();
            if (estado == EstadoBT.EnCurso) return EstadoBT.EnCurso;
            if (estado == EstadoBT.Fallo) { hijoActual = 0; return EstadoBT.Fallo; }
            hijoActual++;
        }
        hijoActual = 0;
        return EstadoBT.Exito;
    }
}

/// <summary>
/// Selector (?): prueba sus hijos en orden hasta que uno tiene exito.
/// Falla si todos fallan; EnCurso si un hijo esta EnCurso (y en el siguiente tick sigue por el).
/// </summary>
public class SelectorBT : CompuestoBT
{
    public SelectorBT(string nombre, params NodoBT[] hijos) : base(nombre, hijos) { }

    public override EstadoBT Tick()
    {
        while (hijoActual < hijos.Length)
        {
            EstadoBT estado = hijos[hijoActual].Tick();
            if (estado == EstadoBT.EnCurso) return EstadoBT.EnCurso;
            if (estado == EstadoBT.Exito) { hijoActual = 0; return EstadoBT.Exito; }
            hijoActual++;
        }
        hijoActual = 0;
        return EstadoBT.Fallo;
    }
}

/// <summary>Hoja condicion (pregunta): Exito si se cumple, Fallo si no. Nunca devuelve EnCurso.</summary>
public class CondicionBT : NodoBT
{
    private readonly Func<bool> condicion;

    public CondicionBT(string nombre, Func<bool> condicion) : base(nombre) { this.condicion = condicion; }

    public override EstadoBT Tick() => condicion() ? EstadoBT.Exito : EstadoBT.Fallo;
}

/// <summary>Hoja accion: hace algo en el juego y devuelve Exito, Fallo o EnCurso (si tarda varios ticks).</summary>
public class AccionBT : NodoBT
{
    private readonly Func<EstadoBT> accion;

    public AccionBT(string nombre, Func<EstadoBT> accion) : base(nombre) { this.accion = accion; }

    /// <summary>Accion instantanea: Exito si la funcion devuelve true, Fallo si no.</summary>
    public AccionBT(string nombre, Func<bool> accion) : base(nombre)
    {
        this.accion = () => accion() ? EstadoBT.Exito : EstadoBT.Fallo;
    }

    public override EstadoBT Tick() => accion();
}
