
namespace Humans.Guide.Services;

internal interface IGuideRoleResolver
{
    /// <summary>The signed-in caller's roles as the guide sees them; anonymous for nobody and system callers.</summary>
    Task<GuideRoleContext> ResolveAsync(CancellationToken cancellationToken = default);
}
