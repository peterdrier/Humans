using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Base.Interfaces;

/// <summary>
/// The Shell discovers sections by assembly and constructs them with a parameterless constructor.
/// Contributions share a singleton instance, so keep request state out of the section.
/// </summary>
public interface ISection
{
    /// <summary>
    /// The Shell skips an inactive section's contributions. It logs unmet dependencies at startup.
    /// A request that reaches a missing service can still fail.
    /// </summary>
    bool IsActive => true;

    /// <summary>
    /// Registers the section's repositories, services, jobs, options and authorization handlers. Its authorization
    /// <em>policies</em> register through <see cref="ISectionPolicies"/>; only cross-section policies stay in Shell.
    /// </summary>
    void Register(IServiceCollection services, IConfiguration configuration);
}
