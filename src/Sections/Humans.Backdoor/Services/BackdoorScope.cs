namespace Humans.Backdoor.Services;

/// <summary>
/// Who a key-authed controller or MCP tool serves. A person may hold a key when any scope admits them, and a key or
/// sign-in token reaches only the controllers and tools whose scope admits its owner. Another controller answers 403;
/// another tool is left out of the list and refused. A new scope is a value here plus its test in
/// <see cref="IBackdoorApiKeyService.AdmitsAsync"/>.
/// </summary>
internal enum BackdoorScope
{
    /// <summary>A full Admin or a Board member.</summary>
    AdminAndBoard,

    /// <summary>Holds <c>Tasks.Manage</c> on some team, which TasksAdmin and Admin do everywhere.</summary>
    Tasks,

    /// <summary>Any active member who has filled in the names the site asks for before any page.</summary>
    Member,
}

/// <summary>Required on every key-authed controller and MCP tool: <c>BackdoorApiKeyAuthFilter</c> and
/// <c>McpToolScopeGate</c> refuse anything without one.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class BackdoorScopeAttribute(BackdoorScope scope) : Attribute
{
    public BackdoorScope Scope { get; } = scope;
}
