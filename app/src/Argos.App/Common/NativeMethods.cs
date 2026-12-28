using System.Runtime.InteropServices;
using System.Windows;

namespace Argos.App.Common;

/// <summary>Llamadas a Windows que WPF no expone: instancia única, Mica y colocación física.</summary>
internal static class NativeMethods
{
    private const int HwndBroadcast = 0xffff;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmsbtMainWindow = 2; // Mica
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint MonitorDefaultToNull = 0;
    private const uint MonitorDefaultToNearest = 2;

    /// <summary>Rectángulo de la ventana en píxeles físicos.</summary>
    public static bool GetWindowRect(IntPtr handle, out Rect rect)
    {
        if (handle != IntPtr.Zero && GetWindowRectNative(handle, out NativeRect native))
        {
            rect = new Rect(native.Left, native.Top, native.Right - native.Left, native.Bottom - native.Top);
            return true;
        }

        rect = Rect.Empty;
        return false;
    }

    /// <summary>Coloca la ventana en píxeles físicos sin activarla ni cambiar su orden Z.</summary>
    public static bool SetWindowPos(IntPtr handle, Rect rect)
    {
        if (handle == IntPtr.Zero)
            return false;

        NativeRect native = ToNative(rect);
        return SetWindowPosNative(handle, IntPtr.Zero, native.Left, native.Top,
            native.Right - native.Left, native.Bottom - native.Top, SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>Puntos por pulgada (DPI) del monitor de la ventana; 96 si no se puede consultar.</summary>
    public static uint GetDpiForWindow(IntPtr handle) =>
        handle == IntPtr.Zero ? 96 : GetDpiForWindowNative(handle);

    /// <summary>Monitor más cercano a la ventana.</summary>
    public static IntPtr MonitorFromWindow(IntPtr handle) =>
        MonitorFromWindowNative(handle, MonitorDefaultToNearest);

    /// <summary>Monitor que toca el rectángulo, o nulo si no toca ninguno.</summary>
    public static IntPtr MonitorFromRect(Rect rect)
    {
        NativeRect native = ToNative(rect);
        return MonitorFromRectNative(ref native, MonitorDefaultToNull);
    }

    /// <summary>Área de trabajo del monitor en píxeles físicos, sin la barra de tareas.</summary>
    public static bool GetMonitorInfo(IntPtr monitor, out Rect workArea)
    {
        if (monitor != IntPtr.Zero)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoNative(monitor, ref info))
            {
                NativeRect work = info.Work;
                workArea = new Rect(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
                return true;
            }
        }

        workArea = Rect.Empty;
        return false;
    }

    private static NativeRect ToNative(Rect rect) => new()
    {
        Left = (int)Math.Round(rect.Left),
        Top = (int)Math.Round(rect.Top),
        Right = (int)Math.Round(rect.Right),
        Bottom = (int)Math.Round(rect.Bottom),
    };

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

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowRect", SetLastError = true)]
    private static extern bool GetWindowRectNative(IntPtr handle, out NativeRect rect);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    private static extern bool SetWindowPosNative(IntPtr handle, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint GetDpiForWindowNative(IntPtr handle);

    [DllImport("user32.dll", EntryPoint = "MonitorFromWindow")]
    private static extern IntPtr MonitorFromWindowNative(IntPtr handle, uint flags);

    [DllImport("user32.dll", EntryPoint = "MonitorFromRect")]
    private static extern IntPtr MonitorFromRectNative(ref NativeRect rect, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    private static extern bool GetMonitorInfoNative(IntPtr monitor, ref MonitorInfo info);
}
