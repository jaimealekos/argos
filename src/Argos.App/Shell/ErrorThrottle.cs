namespace Argos.App.Shell;

/// <summary>
/// Limita los avisos de error no controlados: un mismo error (su tipo y su mensaje) repetido dentro
/// de la ventana no vuelve a abrir diálogo, y mientras hay uno abierto no se abre otro. Las
/// repeticiones suprimidas solo van al registro, contadas en una línea resumen. Sin WPF: el reloj se
/// inyecta para poder probarlo.
/// </summary>
public sealed class ErrorThrottle
{
    /// <summary>Ventana de silencio por defecto para un mismo error, en segundos.</summary>
    public const int DefaultWindowSeconds = 30;

    private readonly TimeSpan _window;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();

    private string? _lastKey;
    private DateTimeOffset _lastShown;
    private bool _dialogOpen;
    private int _suppressed;

    /// <summary>Ventana efectiva de silencio para un mismo error.</summary>
    public TimeSpan Window => _window;

    /// <summary>
    /// Crea el limitador. <paramref name="window"/> y <paramref name="clock"/> solo se fijan en las
    /// pruebas; sin argumentos usa la ventana de <see cref="DefaultWindowSeconds"/> segundos y el
    /// reloj del sistema.
    /// </summary>
    public ErrorThrottle(TimeSpan? window = null, Func<DateTimeOffset>? clock = null)
    {
        _window = window ?? TimeSpan.FromSeconds(DefaultWindowSeconds);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Identidad de un error: su tipo y su mensaje.</summary>
    public static string KeyFor(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return $"{exception.GetType().FullName}|{exception.Message}";
    }

    /// <summary>
    /// Decide si hay que mostrar el error. <c>Show</c> es falso mientras hay un diálogo abierto o
    /// cuando es el mismo error repetido dentro de la ventana; <c>Suppressed</c> es cuántas
    /// repeticiones se han silenciado desde el último aviso informado.
    /// </summary>
    public Decision Decide(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        lock (_gate)
        {
            if (_dialogOpen)
            {
                _suppressed++;
                return new Decision(false, 0);
            }

            DateTimeOffset now = _clock();
            if (key == _lastKey && now - _lastShown < _window)
            {
                // Se acumula sin devolverla: la cuenta se informa de una vez al mostrar el
                // siguiente aviso (o cuando la ventana venza y este error vuelva a mostrarse).
                _suppressed++;
                return new Decision(false, 0);
            }

            _lastKey = key;
            _lastShown = now;
            _dialogOpen = true;
            return new Decision(true, TakeSuppressed());
        }
    }

    /// <summary>El diálogo mostrado se ha cerrado; vuelve a admitir un aviso nuevo.</summary>
    /// <returns>Repeticiones silenciadas mientras estaba abierto.</returns>
    public int DialogClosed()
    {
        lock (_gate)
        {
            _dialogOpen = false;
            return TakeSuppressed();
        }
    }

    private int TakeSuppressed()
    {
        int suppressed = _suppressed;
        _suppressed = 0;
        return suppressed;
    }

    /// <summary>Resultado de <see cref="Decide"/>: si mostrar el aviso y cuántos se silenciaron.</summary>
    public readonly record struct Decision(bool Show, int Suppressed);
}
