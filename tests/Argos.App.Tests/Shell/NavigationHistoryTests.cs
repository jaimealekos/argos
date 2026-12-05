using Argos.App.Shell;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>
/// Historial de navegación con Atrás y Adelante (tarea 27): apilar, volver, avanzar, cortar la rama
/// de Adelante, no apilar pasos idénticos seguidos y tope alto de pasos.
/// </summary>
public class NavigationHistoryTests
{
    private static NavigationState State(Screen screen, int? year = null) => new()
    {
        Screen = screen,
        Year = year,
    };

    [Fact]
    public void Push_AddsCurrentStep_AndEnablesBack()
    {
        var history = new NavigationHistory();

        history.Push(State(Screen.Browser));
        history.Push(State(Screen.People));

        Assert.Equal(Screen.People, history.Current!.Screen);
        Assert.True(history.CanGoBack);
        Assert.False(history.CanGoForward);
        Assert.Equal(2, history.Count);
    }

    [Fact]
    public void Push_IgnoresStepEqualToCurrent()
    {
        var history = new NavigationHistory();
        history.Push(State(Screen.Browser));

        history.Push(State(Screen.Browser));
        history.Push(State(Screen.Browser));

        Assert.Equal(1, history.Count);
        Assert.False(history.CanGoBack);
    }

    [Fact]
    public void Push_ComparesBrowserFilterByContent()
    {
        var history = new NavigationHistory();
        history.Push(new NavigationState
        {
            Screen = Screen.Browser,
            Filter = new PhotoFilter { PersonIds = new[] { 3L }, MinRating = 4 },
        });

        // Un filtro nuevo con el mismo contenido es el mismo paso: no se apila.
        history.Push(new NavigationState
        {
            Screen = Screen.Browser,
            Filter = new PhotoFilter { PersonIds = new[] { 3L }, MinRating = 4 },
        });

        Assert.Equal(1, history.Count);
    }

    [Fact]
    public void GoBack_ReturnsPreviousStep()
    {
        var history = new NavigationHistory();
        history.Push(State(Screen.Browser));
        history.Push(State(Screen.People));

        NavigationState previous = history.GoBack();

        Assert.Equal(Screen.Browser, previous.Screen);
        Assert.Equal(Screen.Browser, history.Current!.Screen);
        Assert.True(history.CanGoForward);
    }

    [Fact]
    public void GoForward_AfterGoBack_ReturnsLaterStep()
    {
        var history = new NavigationHistory();
        history.Push(State(Screen.Browser));
        history.Push(State(Screen.People));
        history.GoBack();

        NavigationState next = history.GoForward();

        Assert.Equal(Screen.People, next.Screen);
        Assert.False(history.CanGoForward);
    }

    [Fact]
    public void Push_AfterGoBack_CutsForwardBranch()
    {
        var history = new NavigationHistory();
        history.Push(State(Screen.Browser));
        history.Push(State(Screen.People));
        history.Push(State(Screen.Timeline));
        history.GoBack();

        // Navegar desde un punto intermedio descarta lo que había delante.
        history.Push(State(Screen.Faces));

        Assert.False(history.CanGoForward);
        Assert.Equal(3, history.Count);
        Assert.Equal(Screen.Faces, history.Current!.Screen);
        Assert.Equal(Screen.People, history.GoBack().Screen);
    }

    [Fact]
    public void Push_AboveCapacity_DropsOldestStep()
    {
        var history = new NavigationHistory();
        for (int i = 0; i <= history.Capacity; i++)
            history.Push(State(Screen.Browser, i));

        Assert.Equal(history.Capacity, history.Count);
        Assert.Equal(history.Capacity, history.Current!.Year);

        int steps = 0;
        while (history.CanGoBack)
        {
            history.GoBack();
            steps++;
        }

        Assert.Equal(history.Capacity - 1, steps);
        Assert.Equal(1, history.Current!.Year);
    }

    [Fact]
    public void Capacity_ComesFromConfigurationOrDefault()
    {
        Assert.Equal(500, new NavigationHistory().Capacity);
        Assert.Equal(500, NavigationHistory.DefaultCapacity);
        Assert.Equal(3, new NavigationHistory(3).Capacity);
        Assert.Throws<ArgumentOutOfRangeException>(() => new NavigationHistory(0));
    }

    [Fact]
    public void GoBack_AtOldestStep_Throws()
    {
        var history = new NavigationHistory();
        history.Push(State(Screen.Browser));

        Assert.False(history.CanGoBack);
        Assert.Throws<InvalidOperationException>(() => history.GoBack());
    }

    [Fact]
    public void GoForward_AtNewestStep_Throws()
    {
        var history = new NavigationHistory();
        history.Push(State(Screen.Browser));
        history.Push(State(Screen.People));

        Assert.False(history.CanGoForward);
        Assert.Throws<InvalidOperationException>(() => history.GoForward());
    }

    [Fact]
    public void Changed_FiresOnPushBackAndForward()
    {
        var history = new NavigationHistory();
        int changes = 0;
        history.Changed += (_, _) => changes++;

        history.Push(State(Screen.Browser));
        history.Push(State(Screen.People));
        history.GoBack();
        history.GoForward();
        history.Push(State(Screen.People));

        Assert.Equal(4, changes);
    }

    [Fact]
    public void Clear_EmptiesHistory()
    {
        var history = new NavigationHistory();
        history.Push(State(Screen.Browser));
        history.Push(State(Screen.People));

        history.Clear();

        Assert.Null(history.Current);
        Assert.False(history.CanGoBack);
        Assert.False(history.CanGoForward);
        Assert.Equal(0, history.Count);
    }

    [Fact]
    public void ReplaceCurrent_UpdatesStepWithoutPushingNorCuttingForward()
    {
        var history = new NavigationHistory();
        history.Push(State(Screen.Browser));
        history.Push(State(Screen.People));
        history.Push(State(Screen.Timeline));
        history.GoBack();

        // Sustituye el paso actual (People) por otro con la foto seleccionada.
        history.ReplaceCurrent(new NavigationState { Screen = Screen.People, PersonId = 7 });

        Assert.Equal(3, history.Count);
        Assert.Equal(7, history.Current!.PersonId);
        Assert.True(history.CanGoForward);
    }
}
