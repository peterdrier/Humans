using Humans.Base.Interfaces;

namespace Humans.Tasks.Contracts;

/// <summary>The one write another section calls: loading a whole set of tasks. Everything else Tasks does is internal.</summary>
public interface ITaskWrite : IApplicationService
{
    /// <summary>
    /// Creates every task in the payload, or none. The whole payload is checked first and every problem is listed; a
    /// dry run stops there. Acts as the current caller, who needs <c>Tasks.Manage</c> on every team in the payload, or
    /// it throws <c>AccessDeniedException</c>. Loading the same payload twice creates the tasks twice.
    /// </summary>
    Task<BulkLoadResult> BulkLoadAsync(BulkLoadRequest request, CancellationToken ct = default);
}
