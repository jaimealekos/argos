using System.Windows.Input;
using Argos.App.Browser;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>Atajos de etiquetado compartidos por rejilla y visor (Ctrl+0…5, Alt+0…3, Ctrl+Alt+0…9).</summary>
public class TaggingShortcutsTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void ControlDigit_SetsRating(int digit)
    {
        bool resolved = TaggingShortcuts.TryResolve(Key.D0 + digit, ModifierKeys.Control, out TagShortcut shortcut);

        Assert.True(resolved);
        Assert.Equal(digit, shortcut.Rating);
        Assert.Null(shortcut.Pick);
        Assert.Null(shortcut.Color);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void AltDigit_SetsPick(int digit)
    {
        bool resolved = TaggingShortcuts.TryResolve(Key.D0 + digit, ModifierKeys.Alt, out TagShortcut shortcut);

        Assert.True(resolved);
        Assert.Equal((Pick)digit, shortcut.Pick);
        Assert.Null(shortcut.Rating);
        Assert.Null(shortcut.Color);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(9)]
    public void ControlAltDigit_SetsColor(int digit)
    {
        bool resolved = TaggingShortcuts.TryResolve(Key.D0 + digit, ModifierKeys.Control | ModifierKeys.Alt,
            out TagShortcut shortcut);

        Assert.True(resolved);
        Assert.Equal((ColorLabel)digit, shortcut.Color);
        Assert.Null(shortcut.Rating);
        Assert.Null(shortcut.Pick);
    }

    [Fact]
    public void NumPadDigits_AreAccepted()
    {
        Assert.True(TaggingShortcuts.TryResolve(Key.NumPad3, ModifierKeys.Control, out TagShortcut stars));
        Assert.Equal(3, stars.Rating);

        Assert.True(TaggingShortcuts.TryResolve(Key.NumPad7, ModifierKeys.Control | ModifierKeys.Alt,
            out TagShortcut color));
        Assert.Equal((ColorLabel)7, color.Color);
    }

    [Theory]
    [InlineData(Key.D3, ModifierKeys.None)]
    [InlineData(Key.D3, ModifierKeys.Shift)]
    [InlineData(Key.D6, ModifierKeys.Control)]
    [InlineData(Key.D4, ModifierKeys.Alt)]
    [InlineData(Key.A, ModifierKeys.Control)]
    public void OutOfRangeOrNoModifier_DoesNotResolve(Key key, ModifierKeys modifiers)
    {
        Assert.False(TaggingShortcuts.TryResolve(key, modifiers, out _));
    }
}
