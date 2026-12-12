namespace Humans.Base.Authorization;

/// <summary>The caller may not do this. The Shell answers 403; MCP answers a protocol error.</summary>
public sealed class AccessDeniedException : Exception
{
    public AccessDeniedException()
        : base("Access denied.")
    {
    }

    public AccessDeniedException(string message)
        : base(message)
    {
    }

    public AccessDeniedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
