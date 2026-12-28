namespace Argos.Core.Engine;

/// <summary>El motor devolvió un error para una petición concreta.</summary>
public sealed class EngineRequestException : Exception
{
    public EngineRequestException(string message)
        : base(message)
    {
    }

    public EngineRequestException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
