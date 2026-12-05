namespace Argos.Engine.Protocol;

/// <summary>Línea del protocolo no válida: no es JSON, falta id/op u op desconocida.</summary>
public sealed class ProtocolException : Exception
{
    public ProtocolException(string message) : base(message)
    {
    }
}
