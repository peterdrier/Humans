namespace Humans.Base.Attributes;

/// <summary>
/// Marks an interface, or one method of it, as an internal contract: sections, caches, the permission engine and
/// seeders call it, trusting the caller to have checked already. Controllers, view components, views and MCP tools
/// may not (HUM0050); they call the edge-facing method that reads the caller and returns the caller's view.
/// </summary>
/// <remarks>Interfaces extending <c>IFanout</c> are internal without this mark.</remarks>
[AttributeUsage(
    AttributeTargets.Interface | AttributeTargets.Method,
    AllowMultiple = false,
    Inherited = false)]
public sealed class InternalContractAttribute : Attribute;
