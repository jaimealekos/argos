using System.Linq;
using System.Threading.Tasks;
using Argos.App.Memory;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.Tests.AudioNotes;

/// <summary>Tarea 129 F: el botón Entrevista solo se enciende donde hay una foto.</summary>
public class InterviewAvailabilityTests
{
    [Fact]
    public void CanStartDependsOnTheScreenViewerAndPersonDetail()
    {
        Assert.True(InterviewAvailability.CanStart(Screen.Browser, viewerOpen: false, personDetailOpen: false));
        Assert.True(InterviewAvailability.CanStart(Screen.Timeline, viewerOpen: false, personDetailOpen: false));
        Assert.True(InterviewAvailability.CanStart(Screen.People, viewerOpen: false, personDetailOpen: true));
        Assert.True(InterviewAvailability.CanStart(Screen.Map, viewerOpen: true, personDetailOpen: false));

        Assert.False(InterviewAvailability.CanStart(Screen.Home, viewerOpen: false, personDetailOpen: false));
        Assert.False(InterviewAvailability.CanStart(Screen.Negatives, viewerOpen: false, personDetailOpen: false));
        Assert.False(InterviewAvailability.CanStart(Screen.Map, viewerOpen: false, personDetailOpen: false));
        Assert.False(InterviewAvailability.CanStart(Screen.Faces, viewerOpen: false, personDetailOpen: false));
        Assert.False(InterviewAvailability.CanStart(Screen.People, viewerOpen: false, personDetailOpen: false));
        Assert.False(InterviewAvailability.CanStart(Screen.AudioNotes, viewerOpen: false, personDetailOpen: false));
        Assert.False(InterviewAvailability.CanStart(null, viewerOpen: false, personDetailOpen: false));
    }

    [Fact]
    public void DisabledScreenIsShownWithItsOwnTooltipAndDoesNotStart()
    {
        using var tmp = new TempCollection();
        var dialogs = new FakeDialogService();
        var services = new AppServices(new Argos.Core.Settings.AppSettingsStore(tmp.SettingsPath), dialogs);
        var controller = new InterviewController(services) { CanStartProvider = () => false };

        Assert.False(controller.CanStart);
        Assert.Equal(InterviewController.NoPhotoToolTip, controller.ToolTipText);

        controller.ToggleAsync().GetAwaiter().GetResult();

        Assert.False(controller.IsRecording);
        Assert.Contains(dialogs.Toasts,
            toast => toast.Contains("pantalla", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RecordingAlwaysStaysAvailableEvenOnAScreenWithoutPhoto()
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new Argos.Core.Settings.AppSettingsStore(tmp.SettingsPath),
            new FakeDialogService());
        var controller = new InterviewController(services) { CanStartProvider = () => false };
        controller.IsRecording = true;

        Assert.True(controller.CanStart);
        Assert.StartsWith("Grabando entrevista", controller.ToolTipText);

        controller.IsRecording = false;
        Assert.False(controller.CanStart);
    }
}
