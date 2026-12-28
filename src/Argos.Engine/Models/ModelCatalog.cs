using System.IO;
using System.Text.Json;
using Argos.Engine.Clip;
using Argos.Engine.Faces;
using Microsoft.ML.OnnxRuntime;

namespace Argos.Engine.Models;

/// <summary>Error al cargar los modelos (falta el manifiesto, el fichero o está corrupto).</summary>
public sealed class ModelLoadException : Exception
{
    public ModelLoadException(string message) : base(message)
    {
    }
}

/// <summary>
/// Conjunto de modelos activos. Lee <c>active.json</c> y los manifiestos y construye las
/// implementaciones reales o falsas.
/// </summary>
public sealed class ModelCatalog : IDisposable
{
    private readonly IDisposable[] _owned;

    private ModelCatalog(
        IFaceDetector faceDetector,
        IFaceEmbedder faceEmbedder,
        IImageTextEmbedder? imageText,
        string device,
        string faceModelId)
    {
        FaceDetector = faceDetector;
        FaceEmbedder = faceEmbedder;
        ImageText = imageText;
        Device = device;
        FaceModelId = faceModelId;
        _owned = imageText is null
            ? [faceDetector, faceEmbedder]
            : [faceDetector, faceEmbedder, imageText];
    }

    public IFaceDetector FaceDetector { get; }

    public IFaceEmbedder FaceEmbedder { get; }

    public IImageTextEmbedder? ImageText { get; }

    public string Device { get; }

    public string FaceModelId { get; }

    public string? ImageTextModelId => ImageText?.Id;

    /// <summary>Carga los modelos indicados en <c>active.json</c>. DirectML con reserva a CPU.</summary>
    public static ModelCatalog Load(string modelsDir, bool preferDml)
    {
        var activePath = Path.Combine(modelsDir, "active.json");
        if (!File.Exists(activePath))
        {
            throw new ModelLoadException($"No se encuentran los modelos en '{modelsDir}' (falta active.json). Reinstala Argos.");
        }

        ActiveSet active;
        try
        {
            active = JsonSerializer.Deserialize<ActiveSet>(File.ReadAllText(activePath), ActiveOptions)
                ?? throw new InvalidDataException("active.json está vacío.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ModelLoadException($"No se pudo leer '{activePath}': {ex.Message}");
        }

        var factory = new SessionFactory(preferDml);
        IFaceDetector? detector = null;
        IFaceEmbedder? embedder = null;
        IImageTextEmbedder? imageText = null;
        try
        {
            detector = CreateDetector(ReadManifest(modelsDir, active.FaceDetector), modelsDir, factory);
            embedder = CreateEmbedder(ReadManifest(modelsDir, active.FaceEmbedder), modelsDir, factory);
            if (!string.IsNullOrWhiteSpace(active.ImageText))
            {
                imageText = CreateImageText(ReadManifest(modelsDir, active.ImageText), modelsDir, factory);
            }
        }
        catch
        {
            detector?.Dispose();
            embedder?.Dispose();
            imageText?.Dispose();
            throw;
        }

        return new ModelCatalog(detector, embedder, imageText, factory.UseDml ? "DirectML" : "CPU", detector.Id + "+" + embedder.Id);
    }

    /// <summary>Modelos falsos deterministas, sin ONNX.</summary>
    public static ModelCatalog LoadFake()
        => new(
            new Fake.FakeFaceDetector(),
            new Fake.FakeFaceEmbedder(),
            new Fake.FakeImageTextEmbedder(),
            "CPU",
            "fake-faces");

    public void Dispose()
    {
        foreach (var model in _owned)
        {
            model.Dispose();
        }
    }

    private static ModelManifest ReadManifest(string modelsDir, string id)
    {
        var path = Path.Combine(modelsDir, id, "manifest.json");
        if (!File.Exists(path))
        {
            throw new ModelLoadException($"No se encuentra el modelo '{id}' en '{path}'. Revisa 'active.json'.");
        }

        try
        {
            return ModelManifest.Load(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ModelLoadException($"El modelo '{id}' en '{path}' está corrupto: {ex.Message}");
        }
    }

    private static IFaceDetector CreateDetector(ModelManifest manifest, string modelsDir, SessionFactory factory) => manifest.Kind switch
    {
        "face-detector" => new ScrfdDetector(manifest, modelsDir, factory),
        _ => throw new ModelLoadException($"El modelo '{manifest.Id}' tiene un 'kind' no soportado: '{manifest.Kind}'."),
    };

    private static IFaceEmbedder CreateEmbedder(ModelManifest manifest, string modelsDir, SessionFactory factory) => manifest.Kind switch
    {
        "face-embedder" => new ArcFaceEmbedder(manifest, modelsDir, factory),
        _ => throw new ModelLoadException($"El modelo '{manifest.Id}' tiene un 'kind' no soportado: '{manifest.Kind}'."),
    };

    private static IImageTextEmbedder CreateImageText(ModelManifest manifest, string modelsDir, SessionFactory factory) => manifest.Kind switch
    {
        "image-text" => new MClipEmbedder(manifest, modelsDir, factory),
        _ => throw new ModelLoadException($"El modelo '{manifest.Id}' tiene un 'kind' no soportado: '{manifest.Kind}'."),
    };

    private static readonly JsonSerializerOptions ActiveOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private sealed class ActiveSet
    {
        public string FaceDetector { get; set; } = string.Empty;

        public string FaceEmbedder { get; set; } = string.Empty;

        public string? ImageText { get; set; }
    }
}

/// <summary>
/// Crea las <see cref="InferenceSession"/>. Con DirectML activado, si falla la creación
/// cae a CPU (lo comunica por stderr) y todas las sesiones siguientes usan CPU.
/// </summary>
internal sealed class SessionFactory
{
    private readonly bool _preferDml;

    public SessionFactory(bool preferDml) => _preferDml = preferDml;

    public bool FellBack { get; private set; }

    public bool UseDml => _preferDml && !FellBack;

    public InferenceSession Create(string id, string path)
    {
        if (UseDml)
        {
            Exception? dmlError = null;
            try
            {
                var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
                options.AppendExecutionProvider_DML(0);
                return new InferenceSession(path, options);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                dmlError = ex;
            }

            // El fallo puede ser del proveedor o del propio .onnx: se decide probando CPU.
            try
            {
                var session = CreateCpu(path);
                FellBack = true;
                Console.Error.WriteLine($"DirectML no está disponible ({dmlError.Message}). Uso CPU.");
                return session;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new ModelLoadException($"El modelo '{id}' en '{path}' está corrupto: {ex.Message}");
            }
        }

        try
        {
            return CreateCpu(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ModelLoadException($"El modelo '{id}' en '{path}' está corrupto: {ex.Message}");
        }
    }

    private static InferenceSession CreateCpu(string path)
        => new(path, new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR });
}
