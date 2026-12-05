namespace Argos.Transcriber;

/// <summary>Error al cargar el modelo de transcripción o al transcribir.</summary>
internal sealed class TranscriptionException : Exception
{
    public TranscriptionException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
