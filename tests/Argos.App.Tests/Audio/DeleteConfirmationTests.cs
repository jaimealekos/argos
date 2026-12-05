using Argos.App.Audio;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.Tests.Audio;

/// <summary>Tarea 152: la palabra escrita antes de borrar notas.</summary>
public class DeleteConfirmationTests
{
    [Theory]
    [InlineData("SI")]
    [InlineData("si")]
    [InlineData("Si")]
    [InlineData("sí")]
    [InlineData("SÍ")]
    [InlineData("  SI  ")]
    public void IsConfirmation_AcceptsTheWordInAnyCaseAndWithSpaces(string text)
    {
        Assert.True(DeleteConfirmation.IsConfirmation(text));
    }

    [Theory]
    [InlineData("s")]
    [InlineData("no")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("SII")]
    [InlineData(null)]
    public void IsConfirmation_RejectsAnythingElse(string? text)
    {
        Assert.False(DeleteConfirmation.IsConfirmation(text));
    }

    [Fact]
    public void Confirm_WithTheWord_DeletesAndUsesTheRedButton()
    {
        var dialogs = new FakeDialogService { ConfirmResult = true, PromptResult = "sí" };

        bool confirmed = DeleteConfirmation.Confirm(dialogs, "La boda", 1);

        Assert.True(confirmed);
        Assert.Empty(dialogs.Toasts);
        (string title, string message, string confirmText, _, bool danger) = Assert.Single(dialogs.Confirms);
        Assert.Equal("Borrar nota", title);
        Assert.Equal("¿Borrar la nota «La boda»?", message);
        Assert.Equal("Borrar", confirmText);
        Assert.True(danger);
    }

    [Fact]
    public void Confirm_WhenTheFirstDialogIsCancelled_DoesNothing()
    {
        var dialogs = new FakeDialogService { ConfirmResult = false };

        bool confirmed = DeleteConfirmation.Confirm(dialogs, "La boda", 1);

        Assert.False(confirmed);
        Assert.Empty(dialogs.Toasts);
        Assert.Single(dialogs.Confirms);
    }

    [Theory]
    [InlineData("no")]
    [InlineData("s")]
    [InlineData("")]
    [InlineData(null)]
    public void Confirm_WhenTheWordIsWrong_CancelsWithAToast(string? written)
    {
        var dialogs = new FakeDialogService { ConfirmResult = true, PromptResult = written };

        bool confirmed = DeleteConfirmation.Confirm(dialogs, "La boda", 1);

        Assert.False(confirmed);
        Assert.Equal("Borrado cancelado.", Assert.Single(dialogs.Toasts));
    }

    [Fact]
    public void Confirm_WithSeveralNotes_UsesThePluralMessage()
    {
        var dialogs = new FakeDialogService { ConfirmResult = true, PromptResult = "SI" };

        bool confirmed = DeleteConfirmation.Confirm(dialogs, title: null, count: 3);

        Assert.True(confirmed);
        Assert.Equal("¿Borrar las 3 notas seleccionadas?", Assert.Single(dialogs.Confirms).Message);
    }
}
