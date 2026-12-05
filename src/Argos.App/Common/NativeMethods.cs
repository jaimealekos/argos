using System.Runtime.InteropServices;

namespace Argos.App.Common;

/// <summary>Llamadas a Windows que WPF no expone: mensaje de instancia única y Mica.</summary>
internal static class NativeMethods
{
    private const int HwndBroadcast = 0xffff;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmsbtMainWindow = 2; // Mica

    /// <summary>Registra un mensaje propio de la aplicación y devuelve su identificador.</summary>
    public static int RegisterWindowMessage(string message) =>
        unchecked((int)RegisterWindowMessageW(message));

    /// <summary>Difunde un mensaje a todas las ventanas de nivel superior.</summary>
    public static void Broadcast(int message) =>
        PostMessage(new IntPtr(HwndBroadcast), message, IntPtr.Zero, IntPtr.Zero);

    /// <summary>Intenta aplicar Mica y el modo oscuro de la barra de título. No falla si no está disponible.</summary>
    public static void TryApplyBackdrop(IntPtr handle, bool dark)
    {
        if (handle == IntPtr.Zero)
            return;

        try
        {
            int useDark = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));

            int backdrop = DwmsbtMainWindow;
            _ = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Mica es opcional: si el sistema no lo admite, se queda el fondo sólido.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
    private static extern uint RegisterWindowMessageW(string message);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
