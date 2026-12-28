using System;
using System.Windows;
using System.Windows.Interop;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Colocación de la ventana principal real, creada con identificador y nunca mostrada:
/// la ventana queda dentro del área de trabajo también al corregir una colocación guardada.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class MainWindowPlacementVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public MainWindowPlacementVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public void WithoutPlacement_WindowFitsInWorkArea()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
            var window = new MainWindow(services, new ShellViewModel(services));
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();

            Rect work = WorkArea(handle);
            Assert.True(NativeMethods.GetWindowRect(handle, out Rect bounds));
            Assert.True(work.Contains(bounds), $"La ventana {bounds} queda fuera de {work}.");
        });
    }

    [Fact]
    public void SavedPlacementWithTopMinus86_IsMovedInsideWorkArea()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
            services.UpdateSettings(s => s with { Window = new WindowPlacement(100, -86, 1200, 800, false) });
            var window = new MainWindow(services, new ShellViewModel(services));
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();

            Rect work = WorkArea(handle);
            Assert.True(NativeMethods.GetWindowRect(handle, out Rect bounds));
            Assert.True(work.Contains(bounds), $"La ventana {bounds} queda fuera de {work}.");
        });
    }

    [Fact]
    public void SavedControllablePlacement_IsKept()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
            Rect area = SystemParameters.WorkArea;
            var placement = new WindowPlacement(
                area.Left + area.Width / 4,
                area.Top + area.Height / 4,
                Math.Min(900, area.Width / 2),
                Math.Min(600, area.Height / 2),
                false);
            services.UpdateSettings(s => s with { Window = placement });
            var window = new MainWindow(services, new ShellViewModel(services));
            new WindowInteropHelper(window).EnsureHandle();

            Assert.InRange(window.Left, placement.Left - 1, placement.Left + 1);
            Assert.InRange(window.Top, placement.Top - 1, placement.Top + 1);
            Assert.InRange(window.Width, placement.Width - 1, placement.Width + 1);
            Assert.InRange(window.Height, placement.Height - 1, placement.Height + 1);
        });
    }

    [Fact]
    public void SavedMaximizedWithBadPosition_StaysMaximizedWithCorrectedRestoreBounds()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
            services.UpdateSettings(s => s with { Window = new WindowPlacement(100, -86, 1200, 800, true) });
            var window = new MainWindow(services, new ShellViewModel(services));
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();

            Assert.Equal(WindowState.Maximized, window.WindowState);
            Rect work = WorkArea(handle);
            double scale = NativeMethods.GetDpiForWindow(handle) / 96.0;
            Rect workDip = new(work.Left / scale, work.Top / scale, work.Width / scale, work.Height / scale);
            Rect restore = window.RestoreBounds;
            Assert.True(restore.Left >= workDip.Left - 1 && restore.Top >= workDip.Top - 1 &&
                        restore.Right <= workDip.Right + 1 && restore.Bottom <= workDip.Bottom + 1,
                $"RestoreBounds {restore} queda fuera de {workDip}.");
        });
    }

    private static Rect WorkArea(IntPtr handle)
    {
        Assert.True(NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(handle), out Rect work));
        return work;
    }
}
