namespace Argos.Core.Engine;

/// <summary>El motor no está disponible: no arranca, ha muerto o no responde.</summary>
public sealed class EngineUnavailableException : Exception
{
    public EngineUnavailableException(string message)
        : base(message)
    {
    }

    public EngineUnavailableException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
