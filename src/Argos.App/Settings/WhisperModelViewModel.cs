using System.Diagnostics;
using System.Windows.Threading;
using Argos.App.Common;
using Argos.Core.Audio;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Settings;

/// <summary>
/// Sección «Transcripción de voz» de los Ajustes y estado compartido de la descarga del modelo
/// Whisper (tarea 167). Los avisos del almacén llegan de otro hilo y se reenvían al despachador.
/// </summary>
public sealed partial class WhisperModelViewModel : ObservableObject, IDisposable
{
    private readonly WhisperModelStore _store;
    private readonly Dispatcher? _dispatcher;
    private string? _actionError;
    private bool _disposed;

    /// <summary>Crea la sección sobre el almacén del modelo y el despachador de la interfaz.</summary>
    public WhisperModelViewModel(WhisperModelStore store, Dispatcher? dispatcher = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _dispatcher = dispatcher;
        _store.StatusChanged += OnStatusChanged;
    }

    /// <summary>Estado actual del modelo.</summary>
    public WhisperModelStatus Status => _store.Status;

    /// <summary>Texto de estado que explica qué falta, cómo va la descarga o el último fallo.</summary>
    public string StatusText => _actionError ?? WhisperModelText.Status(Status);

    /// <summary>La barra de progreso se ve al descargar y al comprobar el fichero.</summary>
    public bool IsProgressVisible =>
        Status.State is WhisperModelState.Downloading or WhisperModelState.Verifying;

    /// <summary>Avance entre 0 y 1 mientras se descarga; 1 al comprobar el fichero.</summary>
    public double Progress => Status.State switch
    {
        WhisperModelState.Verifying => 1,
        WhisperModelState.Downloading when Status.BytesTotal > 0 =>
            Math.Clamp((double)Status.BytesDone / Status.BytesTotal, 0, 1),
        _ => 0,
    };

    /// <summary>Hay una descarga o una comprobación en marcha.</summary>
    public bool IsBusy => Status.State is WhisperModelState.Downloading or WhisperModelState.Verifying;

    /// <summary>Texto del botón de acción, según el estado.</summary>
    public string ActionText => Status.State switch
    {
        WhisperModelState.NotInstalled => "Descargar (3,1 GB)",
        WhisperModelState.Downloading or WhisperModelState.Verifying => "Cancelar",
        WhisperModelState.Installed => Status.UpdateAvailable switch
        {
            true => "Actualizar",
            false => "Actualizado",
            _ => "Buscar actualización",
        },
        WhisperModelState.Failed => "Reintentar",
        _ => "Descargar (3,1 GB)",
    };

    /// <summary>Empieza la descarga; lo usa el aviso de Notas de audio.</summary>
    [RelayCommand]
    private void Download() => StartDownload();

    /// <summary>
    /// Ejecuta la acción que toca según el estado: descargar, cancelar, comprobar o actualizar.
    /// Lanza la tarea y vuelve enseguida para que «Cancelar» siga disponible durante la descarga.
    /// </summary>
    [RelayCommand]
    private void WhisperAction()
    {
        WhisperModelStatus status = _store.Status;
        switch (status.State)
        {
            case WhisperModelState.NotInstalled:
            case WhisperModelState.Failed:
                StartDownload();
                break;
            case WhisperModelState.Downloading:
            case WhisperModelState.Verifying:
                _store.Cancel();
                break;
            case WhisperModelState.Installed when status.UpdateAvailable == true:
                StartDownload();
                break;
            case WhisperModelState.Installed:
                StartUpdateCheck();
                break;
        }
    }

    private void StartDownload()
    {
        ClearActionError();
        Observe(_store.DownloadAsync(), "No se pudo descargar el modelo de voz:");
    }

    private void StartUpdateCheck()
    {
        ClearActionError();
        Observe(_store.CheckForUpdateAsync(), "No se pudo comprobar si hay versión nueva del modelo:");
    }

    /// <summary>
    /// Observa la tarea del almacén: sus fallos no HTTP no deben llegar al despachador global.
    /// Si el almacén ya dejó el estado en «Failed», ese texto manda; si no, se registra y se enseña.
    /// </summary>
    private async void Observe(Task task, string fallback)
    {
        try
        {
            await task.ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_store.Status.State == WhisperModelState.Failed)
                return;

            Trace.TraceWarning($"{fallback} {ex.Message}");
            Dispatch(() =>
            {
                _actionError = $"{fallback} {ex.Message}".Trim();
                OnPropertyChanged(nameof(StatusText));
            });
        }
    }

    private void ClearActionError()
    {
        if (_actionError is null)
            return;
        _actionError = null;
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnStatusChanged(object? sender, WhisperModelStatus status) =>
        Dispatch(() =>
        {
            _actionError = null;
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(IsProgressVisible));
            OnPropertyChanged(nameof(Progress));
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(ActionText));
        });

    private void Dispatch(Action action)
    {
        if (_dispatcher is not null && !_dispatcher.CheckAccess())
            _dispatcher.BeginInvoke(action);
        else
            action();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _store.StatusChanged -= OnStatusChanged;
    }
}
