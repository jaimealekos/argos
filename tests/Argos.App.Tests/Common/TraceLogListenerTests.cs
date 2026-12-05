using System.Diagnostics;
using Argos.App.Common;
using Xunit;

namespace Argos.App.Tests.Common;

/// <summary>Tarea 148: lo trazado con Trace llega al registro con su tipo.</summary>
public sealed class TraceLogListenerTests
{
    [Fact]
    public void AvisoLlegaConEtiqueta()
    {
        var lines = new List<string>();
        var listener = new TraceLogListener(lines.Add);

        listener.TraceEvent(null, "Argos", TraceEventType.Warning, 0, "No puedo escanear la colección: disco ocupado");

        Assert.Equal(new[] { "Aviso: No puedo escanear la colección: disco ocupado" }, lines);
    }

    [Fact]
    public void FormatoConArgumentosSeAplica()
    {
        var lines = new List<string>();
        var listener = new TraceLogListener(lines.Add);

        listener.TraceEvent(null, "Argos", TraceEventType.Error, 0, "{0} de {1}", 5, 13620);

        Assert.Equal(new[] { "Error: 5 de 13620" }, lines);
    }

    [Fact]
    public void FormatoSinArgumentosNoInterpretaLlaves()
    {
        var lines = new List<string>();
        var listener = new TraceLogListener(lines.Add);

        listener.TraceEvent(null, "Argos", TraceEventType.Information, 0, "{sin formato}", Array.Empty<object>());

        Assert.Equal(new[] { "Info: {sin formato}" }, lines);
    }

    [Fact]
    public void TraceWarningGlobalPasaPorElListener()
    {
        // Otras pruebas en paralelo también trazan: colección segura entre hilos.
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var listener = new TraceLogListener(lines.Enqueue);
        Trace.Listeners.Add(listener);
        try
        {
            Trace.TraceWarning("aviso de prueba 148");
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }

        Assert.Contains("Aviso: aviso de prueba 148", lines);
    }

    [Fact]
    public void SinEscritorFalla() =>
        Assert.Throws<ArgumentNullException>(() => new TraceLogListener(null!));
}
