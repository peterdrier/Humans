using Humans.Base.Attributes;
using Humans.Base.Interfaces;
using Humans.Tasks.Domain;

namespace Humans.Tasks.Services;

/// <summary>
/// The writes the demo story makes on behalf of the people in it. Takes the actor and checks no permission: only
/// code inside Tasks that has already decided who acts may call it.
/// </summary>
[InternalContract]
internal interface ITaskSeeding : IApplicationService
{
    /// <summary>Any task, hidden or not, whoever the caller is.</summary>
    Task<TaskInfo?> GetTaskAsync(Guid taskId, CancellationToken ct = default);

    Task<TaskResult> CreateAsync(TaskInput input, Guid actorUserId, CancellationToken ct = default);

    Task<TaskResult> SetStatusAsync(Guid taskId, TaskItemStatus status, string? blockedNote, Guid actorUserId, CancellationToken ct = default);

    Task<TaskResult> DeleteAsync(Guid taskId, Guid actorUserId, CancellationToken ct = default);

    Task<TaskResult> AssignAsync(Guid taskId, Guid userId, Guid actorUserId, CancellationToken ct = default);

    /// <summary><paramref name="actorUserId"/> takes the place, as <see cref="ITaskService.ClaimAsync"/> does for the caller.</summary>
    Task<TaskResult> ClaimAsync(Guid taskId, Guid actorUserId, CancellationToken ct = default);

    Task<TaskResult> AddDependencyAsync(Guid taskId, Guid dependsOnTaskId, Guid actorUserId, CancellationToken ct = default);
}
