using Humans.Base.Interfaces;
using Humans.Web.ViewComponents;

namespace Humans.Web;

/// <summary>
/// Shell's contribution to the client diagnostics page.
/// Registered by name in <c>Program.cs</c>: section discovery walks section assemblies only.
/// </summary>
internal sealed class ShellChrome : ISectionChrome
{
    public IEnumerable<ChromeComponent> Components() =>
        [new("client-diagnostics", typeof(SignInMethodCardViewComponent), Weight: 20)];
}
