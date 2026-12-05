using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Storage;

/// <summary>
/// Un grupo de deshacer abierto en un hilo de fondo (unir notas con ffmpeg, tarea 152) no captura
/// las ediciones de otro hilo ni impide deshacerlas.
/// </summary>
public class UndoStackThreadTests
{
    [Fact]
    public void GroupOnAnotherThread_DoesNotCaptureOrBlockThisThread()
    {
        var undo = new UndoStack();
        var log = new List<string>();
        using var groupOpen = new ManualResetEventSlim();
        using var mayClose = new ManualResetEventSlim();

        Task background = Task.Run(() =>
        {
            using (undo.BeginGroup("Unir 3 notas"))
            {
                undo.Push("unir 1", () => log.Add("deshacer unir 1"), () => { });
                groupOpen.Set();
                mayClose.Wait();
                undo.Push("unir 2", () => log.Add("deshacer unir 2"), () => { });
            }
        });

        groupOpen.Wait();
        undo.Push("estrellas", () => log.Add("deshacer estrellas"), () => { });
        Assert.Equal("estrellas", undo.UndoDescription);
        undo.Undo();
        Assert.Equal(new[] { "deshacer estrellas" }, log);

        mayClose.Set();
        background.Wait();

        Assert.Equal("Unir 3 notas", undo.UndoDescription);
        undo.Undo();
        Assert.Equal(new[] { "deshacer estrellas", "deshacer unir 2", "deshacer unir 1" }, log);
        Assert.False(undo.CanUndo);
    }
}
