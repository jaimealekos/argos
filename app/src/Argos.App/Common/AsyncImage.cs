using System.Windows;
using System.Windows.Controls;
using Argos.App.Shell;

namespace Argos.App.Common;

/// <summary>
/// Imagen que se rellena sola con la miniatura de una foto pedida a <see cref="ThumbnailLoader"/>.
/// Al reciclarse la celda, la petición se cancela; al volver a cargarse sin imagen, se pide otra vez.
/// </summary>
public sealed class AsyncImage : Image
{
    /// <summary>Identificador de la foto cuya miniatura se muestra.</summary>
    public static readonly DependencyProperty PhotoIdProperty = DependencyProperty.Register(
        nameof(PhotoId), typeof(long), typeof(AsyncImage), new PropertyMetadata(0L, OnSourceChanged));

    /// <summary>Cargador de miniaturas de la sesión abierta.</summary>
    public static readonly DependencyProperty LoaderProperty = DependencyProperty.Register(
        nameof(Loader), typeof(ThumbnailLoader), typeof(AsyncImage), new PropertyMetadata(null, OnSourceChanged));

    /// <summary>La miniatura no se ha podido generar.</summary>
    public static readonly DependencyProperty HasErrorProperty = DependencyProperty.Register(
        nameof(HasError), typeof(bool), typeof(AsyncImage), new PropertyMetadata(false));

    private ThumbnailLoader? _requestLoader;
    private ThumbnailRequest? _request;

    /// <summary>Crea la imagen asíncrona.</summary>
    public AsyncImage()
    {
        Unloaded += (_, _) => CancelRequest();
        Loaded += (_, _) => EnsureLoaded();
    }

    /// <summary>Foto cuyo thumbnail se muestra.</summary>
    public long PhotoId
    {
        get => (long)GetValue(PhotoIdProperty);
        set => SetValue(PhotoIdProperty, value);
    }

    /// <summary>Cargador de miniaturas.</summary>
    public ThumbnailLoader? Loader
    {
        get => (ThumbnailLoader?)GetValue(LoaderProperty);
        set => SetValue(LoaderProperty, value);
    }

    /// <summary>Indica que la última miniatura pedida no se pudo generar.</summary>
    public bool HasError
    {
        get => (bool)GetValue(HasErrorProperty);
        private set => SetValue(HasErrorProperty, value);
    }

    /// <summary>Se dispara cuando la miniatura no se pudo generar; el texto lleva el motivo.</summary>
    public event EventHandler<string>? LoadFailed;

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((AsyncImage)d).Refresh();

    /// <summary>Con la celda virtualizada ya no se entrega la miniatura; al volver se pide otra vez.</summary>
    private void EnsureLoaded()
    {
        if (_request is null && !HasError && PhotoId > 0 && Loader is not null && Source is null)
            Refresh();
    }

    private void Refresh()
    {
        CancelRequest();
        HasError = false;
        ThumbnailLoader? loader = Loader;
        if (loader is null || PhotoId <= 0)
        {
            Source = null;
            return;
        }

        long id = PhotoId;
        ThumbnailRequest? request = null;
        bool delivered = false;
        request = loader.Request(id,
            bitmap =>
            {
                delivered = true;
                if (PhotoId != id)
                    return;
                if (ReferenceEquals(_request, request))
                {
                    _request = null;
                    _requestLoader = null;
                }
                HasError = false;
                Source = bitmap;
            },
            error =>
            {
                delivered = true;
                if (PhotoId != id)
                    return;
                if (ReferenceEquals(_request, request))
                {
                    _request = null;
                    _requestLoader = null;
                }
                HasError = true;
                Source = null;
                LoadFailed?.Invoke(this, error);
            });

        // Si la miniatura ya estaba en caché, el callback puede haber corrido antes de recibir el
        // testigo; en ese caso no queda nada pendiente que cancelar.
        if (!delivered)
        {
            _request = request;
            _requestLoader = loader;
        }
    }

    private void CancelRequest()
    {
        ThumbnailRequest? request = _request;
        ThumbnailLoader? loader = _requestLoader;
        _request = null;
        _requestLoader = null;
        if (request is not null)
            loader?.Cancel(request);
    }
}
