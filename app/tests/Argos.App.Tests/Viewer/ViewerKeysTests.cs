using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Argos.App.Tests.Base;
using Argos.App.Viewer;
using Xunit;

namespace Argos.App.Tests.Viewer;

public class ViewerKeysTests
{
    [Fact]
    public void LeftAndRight_MoveToPreviousAndNextPhoto()
    {
        Assert.Equal(ViewerKeyAction.Previous, ViewerKeys.Resolve(Key.Left, false, false));
        Assert.Equal(ViewerKeyAction.Next, ViewerKeys.Resolve(Key.Right, false, false));
    }

    [Fact]
    public void Escape_ClosesTheViewer()
    {
        Assert.Equal(ViewerKeyAction.Close, ViewerKeys.Resolve(Key.Escape, false, false));
    }

    [Fact]
    public void Enter_WithoutSelectedFace_ClosesTheViewer()
    {
        Assert.Equal(ViewerKeyAction.Close, ViewerKeys.Resolve(Key.Enter, false, false));
    }

    [Fact]
    public void Enter_WithSelectedFace_ConfirmsIt()
    {
        Assert.Equal(ViewerKeyAction.ConfirmFace, ViewerKeys.Resolve(Key.Enter, true, false));
    }

    [Theory]
    [InlineData(Key.Left)]
    [InlineData(Key.Right)]
    [InlineData(Key.Enter)]
    public void InTextBox_ArrowsAndEnterStayWithTheTextBox(Key key)
    {
        Assert.Equal(ViewerKeyAction.None, ViewerKeys.Resolve(key, true, true));
    }

    [Theory]
    [InlineData(Key.OemPlus, true)]
    [InlineData(Key.Add, true)]
    [InlineData(Key.OemMinus, false)]
    [InlineData(Key.Subtract, false)]
    public void PlusAndMinus_FromBothKeyboards_Zoom(Key key, bool zoomIn)
    {
        ViewerKeyAction expected = zoomIn ? ViewerKeyAction.ZoomIn : ViewerKeyAction.ZoomOut;
        Assert.Equal(expected, ViewerKeys.Resolve(key, false, false));
    }

    [Fact]
    public void InTextBox_EscapeStillClosesTheViewer()
    {
        Assert.Equal(ViewerKeyAction.Close, ViewerKeys.Resolve(Key.Escape, true, true));
    }

    [Theory]
    [InlineData(Key.Delete, false, 1, true)]
    [InlineData(Key.A, true, 1, true)]
    [InlineData(Key.Escape, false, 2, true)]
    [InlineData(Key.Escape, false, 1, false)]
    [InlineData(Key.Left, false, 2, false)]
    [InlineData(Key.Right, false, 1, false)]
    [InlineData(Key.A, false, 1, false)]
    public void InTheNotesList_OnlyItsOwnKeysStayThere(Key key, bool control, int selected, bool expected)
    {
        Assert.Equal(expected, ViewerKeys.BelongsToNotesList(key, control, inNotesList: true, selected));
    }

    [Fact]
    public void OutsideTheNotesList_NoKeyBelongsToIt()
    {
        Assert.False(ViewerKeys.BelongsToNotesList(Key.Delete, false, inNotesList: false, selectedNotes: 3));
    }

    [Fact]
    public void RequestActivation_AsksForTheWindowAndItsFocusTarget()
    {
        Window? activated = null;
        IInputElement? focused = null;
        ViewerModule.ActivationHook = (window, target) =>
        {
            activated = window;
            focused = target;
        };

        try
        {
            StaPump.Run(_ =>
            {
                var window = new Window { Content = new Border() };
                ViewerModule.ActivateAndFocus(window, (IInputElement)window.Content);
            }, TimeSpan.FromSeconds(5));
        }
        finally
        {
            ViewerModule.ActivationHook = null;
        }

        Assert.NotNull(activated);
        Assert.NotNull(focused);
    }

    [Fact]
    public void ShouldReclaimFocus_ActiveWindowWithoutFocus_Reclaims()
    {
        Assert.True(ViewerKeys.ShouldReclaimFocus(windowActive: true, focused: null));
    }

    [Fact]
    public void ShouldReclaimFocus_FocusOnAnElementOrWindowInactive_LeavesIt()
    {
        StaPump.Run(_ =>
        {
            var menuItem = new MenuItem();
            Assert.False(ViewerKeys.ShouldReclaimFocus(windowActive: true, focused: menuItem));
            Assert.False(ViewerKeys.ShouldReclaimFocus(windowActive: false, focused: null));
        }, TimeSpan.FromSeconds(5));
    }
}
