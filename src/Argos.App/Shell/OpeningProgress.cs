using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Shell;

/// <summary>Pasos de la apertura de una colección, en orden (tarea 145).</summary>
public enum OpeningStep
{
    /// <summary>Cerrar la colección que estaba abierta.</summary>
    Closing,
    /// <summary>Abrir la base de datos y comprobar su integridad (lo más lento en unidad de red).</summary>
    Database,
    /// <summary>Arrancar negativos, vigilancia del disco, metadatos y miniaturas.</summary>
    Services,
    /// <summary>Montar las pantallas de la colección.</summary>
    Screens,
    /// <summary>Primer escaneo de una colección sin fotos en el catálogo.</summary>
    FirstScan,
}

/// <summary>Un paso visible en la lista de la pantalla de carga.</summary>
public sealed partial class OpeningStepItem : ObservableObject
{
    internal OpeningStepItem(OpeningStep step, string label)
    {
        Step = step;
        Label = label;
    }

    /// <summary>Paso que representa.</summary>
    public OpeningStep Step { get; }

    /// <summary>Texto del paso en la lista.</summary>
    public string Label { get; }

    /// <summary>El paso ya terminó.</summary>
    [ObservableProperty]
    private bool _isDone;

    /// <summary>El paso está en marcha.</summary>
    [ObservableProperty]
    private bool _isCurrent;
}

/// <summary>
/// Estado de la pantalla de carga que tapa la ventana mientras se abre una colección (tarea 145).
/// El porcentaje reparte la barra según lo que tardó cada paso la última vez que se abrió esa
/// colección en este ordenador (<see cref="OpeningTimes"/>), o según <see cref="DefaultDurations"/>
/// la primera vez. Dentro de un paso avanza con el tiempo transcurrido frente al esperado y nunca
/// llega al final del paso hasta que el paso termina de verdad.
/// </summary>
public sealed partial class OpeningProgress : ObservableObject
{
    /// <summary>Duraciones supuestas de cada paso cuando aún no hay medida de esa colección.</summary>
    public static readonly IReadOnlyDictionary<OpeningStep, TimeSpan> DefaultDurations = new Dictionary<OpeningStep, TimeSpan>
    {
        [OpeningStep.Closing] = TimeSpan.FromMilliseconds(300),
        [OpeningStep.Database] = TimeSpan.FromSeconds(4),
        [OpeningStep.Services] = TimeSpan.FromMilliseconds(800),
        [OpeningStep.Screens] = TimeSpan.FromMilliseconds(1200),
        [OpeningStep.FirstScan] = TimeSpan.FromSeconds(20),
    };

    /// <summary>Parte de un paso que la barra recorre al ritmo esperado; el resto se acerca sin llegar.</summary>
    private const double ExpectedShare = 0.85;

    /// <summary>Tope dentro de un paso que se alarga más de lo esperado.</summary>
    private const double StepCeiling = 0.97;

    private static readonly IReadOnlyDictionary<OpeningStep, string> Labels = new Dictionary<OpeningStep, string>
    {
        [OpeningStep.Closing] = "Cerrando la colección anterior",
        [OpeningStep.Database] = "Abriendo y comprobando la base de datos",
        [OpeningStep.Services] = "Preparando negativos, metadatos y miniaturas",
        [OpeningStep.Screens] = "Montando las pantallas",
        [OpeningStep.FirstScan] = "Buscando fotos por primera vez",
    };

    private readonly OpeningTimes _times;
    private readonly Func<TimeSpan> _clock;
    private readonly Action<string> _log;
    private readonly Dictionary<OpeningStep, TimeSpan> _expected = new();
    private readonly Dictionary<OpeningStep, TimeSpan> _measured = new();
    private string? _rootPath;
    private OpeningStep? _current;
    private TimeSpan _stepStartedAt;

    /// <summary>
    /// Crea el estado con el almacén de tiempos; el reloj y el registro (por defecto el de la
    /// aplicación, donde queda lo que tardó cada paso) son inyectables en pruebas.
    /// </summary>
    public OpeningProgress(OpeningTimes times, Func<TimeSpan>? clock = null, Action<string>? log = null)
    {
        _times = times ?? throw new ArgumentNullException(nameof(times));
        _log = log ?? App.WriteLog;
        if (clock is null)
        {
            Stopwatch watch = Stopwatch.StartNew();
            clock = () => watch.Elapsed;
        }

        _clock = clock;
    }

    /// <summary>La pantalla de carga está visible.</summary>
    [ObservableProperty]
    private bool _isActive;

    /// <summary>Avance de 0 a 1.</summary>
    [ObservableProperty]
    private double _fraction;

    /// <summary>Avance en porcentaje entero, para mostrar.</summary>
    [ObservableProperty]
    private int _percent;

    /// <summary>Nombre de la colección que se abre.</summary>
    [ObservableProperty]
    private string _collectionName = "";

    /// <summary>Qué está haciendo ahora, en una frase.</summary>
    [ObservableProperty]
    private string _stepText = "";

    /// <summary>Detalle opcional del paso (por ejemplo, fotos vistas en el primer escaneo).</summary>
    [ObservableProperty]
    private string? _detail;

    /// <summary>Pasos de esta apertura, para la lista de la pantalla de carga.</summary>
    public ObservableCollection<OpeningStepItem> Steps { get; } = new();

    /// <summary>Empieza una apertura: muestra la pantalla con la barra a cero.</summary>
    public void Begin(string rootPath, string collectionName, bool closesPrevious)
    {
        _rootPath = rootPath ?? throw new ArgumentNullException(nameof(rootPath));
        _measured.Clear();
        _expected.Clear();
        Steps.Clear();
        foreach (OpeningStep step in new[] { OpeningStep.Closing, OpeningStep.Database, OpeningStep.Services, OpeningStep.Screens })
        {
            if (step == OpeningStep.Closing && !closesPrevious)
                continue;
            AddStep(step);
        }

        _current = null;
        CollectionName = collectionName;
        StepText = "";
        Detail = null;
        Fraction = 0;
        Percent = 0;
        IsActive = true;
    }

    /// <summary>Añade el primer escaneo a la lista cuando la colección resulta estar vacía.</summary>
    public void AddFirstScan()
    {
        if (IsActive && Steps.All(item => item.Step != OpeningStep.FirstScan))
            AddStep(OpeningStep.FirstScan);
    }

    /// <summary>Entra en un paso: cierra el anterior y guarda cuánto tardó.</summary>
    public void Enter(OpeningStep step)
    {
        if (!IsActive)
            return;

        FinishCurrent();
        _current = step;
        _stepStartedAt = _clock();
        StepText = Labels[step] + "…";
        Detail = null;
        foreach (OpeningStepItem item in Steps)
            item.IsCurrent = item.Step == step;
        Tick();
    }

    /// <summary>Recalcula el avance con el tiempo transcurrido; lo llama el temporizador de la vista.</summary>
    public void Tick()
    {
        if (!IsActive || _current is not OpeningStep current)
            return;

        TimeSpan elapsed = _clock() - _stepStartedAt;
        double inside = WithinStep(elapsed, _expected[current]);
        SetFraction(Before(current) + Weight(current) * inside);
    }

    /// <summary>Termina la apertura: guarda los tiempos medidos y oculta la pantalla.</summary>
    public void Complete()
    {
        if (!IsActive)
            return;

        FinishCurrent();
        SetFraction(1);
        if (_rootPath is not null && _measured.Count > 0)
            _times.Save(_rootPath, _measured);
        _log("Apertura de " + CollectionName + ": "
            + string.Join(", ", _measured.Select(pair => $"{pair.Key} {pair.Value.TotalMilliseconds:0} ms")));
        IsActive = false;
    }

    /// <summary>Abandona la apertura (error o cancelación) sin guardar tiempos.</summary>
    public void Cancel()
    {
        _current = null;
        IsActive = false;
    }

    private void AddStep(OpeningStep step)
    {
        _expected[step] = (_rootPath is null ? null : _times.Get(_rootPath, step)) ?? DefaultDurations[step];
        Steps.Add(new OpeningStepItem(step, Labels[step]));
    }

    private void FinishCurrent()
    {
        if (_current is not OpeningStep previous)
            return;

        _measured[previous] = _clock() - _stepStartedAt;
        foreach (OpeningStepItem item in Steps)
        {
            if (item.Step == previous)
            {
                item.IsDone = true;
                item.IsCurrent = false;
            }
        }

        SetFraction(Before(previous) + Weight(previous));
        _current = null;
    }

    private double Total => Steps.Sum(item => _expected[item.Step].TotalMilliseconds);

    private double Weight(OpeningStep step)
    {
        double total = Total;
        return total <= 0 ? 0 : _expected[step].TotalMilliseconds / total;
    }

    private double Before(OpeningStep step)
    {
        double sum = 0;
        foreach (OpeningStepItem item in Steps)
        {
            if (item.Step == step)
                break;
            sum += Weight(item.Step);
        }

        return sum;
    }

    /// <summary>
    /// Avance dentro de un paso: lineal hasta <see cref="ExpectedShare"/> en el tiempo esperado y,
    /// si se alarga, se acerca a <see cref="StepCeiling"/> sin llegar.
    /// </summary>
    internal static double WithinStep(TimeSpan elapsed, TimeSpan expected)
    {
        if (expected <= TimeSpan.Zero)
            return StepCeiling;

        double ratio = elapsed / expected;
        if (ratio <= 1)
            return ExpectedShare * Math.Max(0, ratio);

        return ExpectedShare + (StepCeiling - ExpectedShare) * (1 - Math.Exp(-(ratio - 1)));
    }

    private void SetFraction(double value)
    {
        // La barra nunca retrocede: añadir el primer escaneo recoloca los pesos a mitad de camino.
        double clamped = Math.Clamp(value, 0, 1);
        if (clamped < Fraction)
            return;

        Fraction = clamped;
        Percent = (int)Math.Floor(clamped * 100);
    }
}
