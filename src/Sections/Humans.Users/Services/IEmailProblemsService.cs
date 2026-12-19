using Humans.Base.Interfaces;

namespace Humans.Users.Services;

/// <summary>Reads only through the section's services, never a repository or <c>DbContext</c>.</summary>
internal interface IEmailProblemsService : IApplicationService
{
    Task<EmailProblemsReport> ScanAsync(CancellationToken ct = default);

    /// <summary>
    /// Looks up the mail servers (MX, else A/AAAA) of every distinct domain in a live account's
    /// <c>UserEmail</c> rows and returns one problem per address on a domain that fails.
    /// Live DNS, so it is kept out of <see cref="ScanAsync"/>.
    /// </summary>
    Task<IReadOnlyList<EmailProblem>> CheckMailDomainsAsync(CancellationToken ct = default);
}
