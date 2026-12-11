using Humans.Base.Interfaces;
using Humans.Base.Attributes;
namespace Humans.Google.Contracts;

/// <summary>
/// The recovery email is captured before linking the @nobodies.team address changes the notification target;
/// the credentials go to that recovery address.
/// </summary>
public interface IEmailProvisioningService : IApplicationService
{
    /// <summary>
    /// With <paramref name="teamId"/>, the caller manages that team and the target is a current member of it; without,
    /// the caller is Users Admin or Admin.
    /// </summary>
    [ExternalWrite]
    Task<EmailProvisioningResult> ProvisionNobodiesEmailAsync(
        Guid userId,
        string emailPrefix,
        Guid? teamId = null);
}

/// <summary>
/// A committed account stays successful when the credential handoff fails; <c>WarningMessage</c> says how to recover.
/// </summary>
public record EmailProvisioningResult(
    bool Success,
    string? FullEmail = null,
    string? RecoveryEmail = null,
    string? ErrorMessage = null,
    string? WarningMessage = null);
