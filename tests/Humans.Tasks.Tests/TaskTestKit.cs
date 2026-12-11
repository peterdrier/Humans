using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Tasks.Contracts;
using Humans.Base.Configuration;
using Humans.Base.Enums;
using Humans.Email.Contracts;
using Humans.Settings.Contracts;
using Humans.Tasks.Data;
using Humans.Tasks.Domain;
using Humans.Tasks.Services;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Resources;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Tasks.Tests;

/// <summary>A service over an in-memory repository, two teams and two events, with the audit log captured.</summary>
internal sealed class TaskTestKit
{
    public static readonly Guid Production = Guid.NewGuid();
    public static readonly Guid Art = Guid.NewGuid();
    public static readonly Guid HiddenTeam = Guid.NewGuid();
    public static readonly Guid Everyone = Guid.NewGuid();
    public static readonly Guid Retired = Guid.NewGuid();

    public static readonly Guid Spring = Guid.NewGuid();
    public static readonly Guid Autumn = Guid.NewGuid();
    public static readonly Guid Withdrawn = Guid.NewGuid();

    public static readonly LocalDate SpringGate = new(2027, 3, 10);
    public static readonly LocalDate AutumnGate = new(2027, 9, 20);

    public Guid Actor { get; } = Guid.NewGuid();

    public FakeTaskRepository Repository { get; } = new();

    public IAuditLogService Audit { get; } = Substitute.For<IAuditLogService>();

    /// <summary>Nobody, until a test signs someone in.</summary>
    public FakeCurrentUserContext Caller { get; } = new();

    /// <summary>
    /// Answers <c>GetOwnersAsync</c> as a test sets it; <c>HasAsync</c> and <c>RequireAsync</c> on
    /// <see cref="TasksPermissions.Manage"/> follow that answer, as the real service's do for the caller.
    /// </summary>
    public IPermissionService Permissions { get; } = Substitute.For<IPermissionService>();

    /// <summary>No roles for anyone, until <see cref="SignIn"/> gives some.</summary>
    public ISystemRoleService SystemRoles { get; } = Substitute.For<ISystemRoleService>();

    /// <summary>Every person's stored state.</summary>
    public UserState State { get; set; } = UserState.Active;

    public ITeamService Teams { get; } = Substitute.For<ITeamService>();

    public IEmailService Email { get; } = Substitute.For<IEmailService>();

    public ISettingsService Settings { get; } = Substitute.For<ISettingsService>();

    /// <summary>Knows every person, unless a test says otherwise.</summary>
    public IUserService Users { get; } = Substitute.For<IUserService>();

    /// <summary>Real copy from the resx, so what a person would read can be asserted.</summary>
    public TasksEmails Emails { get; } = new(
        Options.Create(new EmailSettings { BaseUrl = "https://humans.test" }),
        new ResourceLocalizer(),
        NullLogger<TasksEmails>.Instance);

    public TaskService Service { get; }

    /// <summary>The messages <see cref="Email"/> was asked to send, in order.</summary>
    public IReadOnlyList<EmailMessage> SentEmails => Email.ReceivedCalls()
        .Where(c => string.Equals(c.GetMethodInfo().Name, nameof(IEmailService.SendAsync), StringComparison.Ordinal))
        .Select(c => (EmailMessage)c.GetArguments()[0]!)
        .ToList();

    /// <summary>Gives the person an email address and language, which <see cref="TaskTestKit"/> does not by default.</summary>
    public void GiveEmail(Guid userId, string address, string language = "en", string name = "Sam") =>
        Users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(
            Humans.Testing.UserFixtures.MakeUserInfo(userId, displayName: name) with { IdentityEmailColumn = address, PreferredLanguage = language });

    public TaskTestKit()
    {
        var teams = new[]
        {
            Team(Production, "Production", "production"),
            Team(Art, "Art", "art"),
            Team(HiddenTeam, "Secret", "secret", hidden: true),
            Team(Everyone, "Volunteers", "volunteers", system: true),
            Team(Retired, "Retired", "retired", active: false),
        };
        Teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(teams.ToDictionary(t => t.Id));
        Teams.GetTeamAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => teams.FirstOrDefault(t => t.Id == call.Arg<Guid>()));
        Teams.GetTeamBySlugAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => teams.FirstOrDefault(t => string.Equals(t.Slug, call.Arg<string>(), StringComparison.OrdinalIgnoreCase)));

        var events = new[]
        {
            Event(Spring, "Spring", SpringGate, EventSettingsStatus.Active),
            Event(Autumn, "Autumn", AutumnGate, EventSettingsStatus.Inactive),
            Event(Withdrawn, "Withdrawn", AutumnGate, EventSettingsStatus.Deleted),
        };
        Settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns(events);
        Settings.GetActiveEventSettings().Returns(events[0]);

        Users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        Users.GetRawUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<UserInfo?>(UserFixtures.MakeUserInfo(call.Arg<Guid>()) with { State = State }));
        SystemRoles.GetActiveForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);

        Permissions.HasAsync(TasksPermissions.Manage, Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(call => ManagesAsync(call.Arg<Owner>()));
        Permissions.RequireAsync(TasksPermissions.Manage, Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                if (!await ManagesAsync(call.Arg<Owner>()))
                    throw new AccessDeniedException();
            });

        Service = new TaskService(
            Repository, Teams, Settings, Users, Audit, Caller, Permissions, SystemRoles, Email, Emails,
            new FakeClock(Instant.FromUtc(2027, 1, 5, 12, 0)),
            new KeyLocalizer(),
            NullLogger<TaskService>.Instance);
    }

    /// <summary>Signs <paramref name="userId"/> in as a manager of <paramref name="manages"/> holding <paramref name="roles"/>.</summary>
    public void SignIn(Guid userId, IEnumerable<Guid> manages, params string[] roles)
    {
        Caller.AsUser(userId);
        Permissions.GetOwnersAsync(TasksPermissions.Manage, Arg.Any<CancellationToken>())
            .Returns([.. manages.Select(id => new Owner(TeamOwner.Kind, id))]);
        SystemRoles.GetActiveForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns([.. roles.Select(role => new SystemRoleSnapshot(role, null))]);
    }

    private async Task<bool> ManagesAsync(Owner owner) =>
        Caller.UserId is not null && (await Permissions.GetOwnersAsync(TasksPermissions.Manage)).Contains(owner);

    public static TaskInput Input(
        Guid? team = null,
        string title = "Build the bar",
        Guid? eventId = null,
        TaskDateInput? start = null,
        TaskDateInput? due = null,
        int slots = 1,
        bool needsApproval = false,
        string? reason = null,
        bool hidden = false,
        string? description = null) => new(
        team ?? Production, title, description, eventId, start, due, SlotPriority.Important, slots, needsApproval, reason, hidden);

    public async Task<TaskInfo> CreateAsync(TaskInput? input = null)
    {
        var result = await Service.CreateAsync(input ?? Input(), Actor);
        return result.Task ?? throw new InvalidOperationException(result.Refusal);
    }

    public async Task SetStatusAsync(Guid taskId, TaskItemStatus status, string? note = null) =>
        (await Service.SetStatusAsync(taskId, status, note, Actor))
            .Succeeded.Should().BeTrue();

    private static TeamInfo Team(Guid id, string name, string slug, bool hidden = false, bool system = false, bool active = true) => new(
        id, name, null, slug, active, system, SystemTeamType.None, RequiresApproval: false,
        IsPublicPage: false, hidden, IsPromotedToDirectory: false, Instant.FromUtc(2026, 1, 1, 0, 0), []);

    private static EventSettingsInfo Event(Guid id, string name, LocalDate gate, EventSettingsStatus status) => new(
        id, name, gate.Year, "Europe/Madrid", gate, -14, 7, 10,
        new Dictionary<int, int>(), null, null, status);

    /// <summary>Reads the section's own resx for the current UI culture, as the app does.</summary>
    internal sealed class ResourceLocalizer : IStringLocalizer<TasksResource>
    {
        private static readonly ResourceManager Manager = new("Humans.Tasks.TasksResource", typeof(TasksResource).Assembly);

        public LocalizedString this[string name] =>
            Manager.GetString(name, CultureInfo.CurrentUICulture) is { } value ? new(name, value) : new(name, name, resourceNotFound: true);

        public LocalizedString this[string name, params object[] arguments] =>
            Manager.GetString(name, CultureInfo.CurrentUICulture) is { } value
                ? new(name, string.Format(CultureInfo.CurrentCulture, value, arguments))
                : new(name, name, resourceNotFound: true);

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }

    internal sealed class KeyLocalizer : IStringLocalizer<TasksResource>
    {
        public LocalizedString this[string name] => new(name, name);

        public LocalizedString this[string name, params object[] arguments] => new(name, name);

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }
}

/// <summary>Keeps rows apart from what the service holds, as a database does: every read is a fresh copy.</summary>
internal sealed class FakeTaskRepository : ITaskRepository
{
    private readonly Dictionary<Guid, TaskItem> _tasks = [];
    private readonly List<TaskAssignment> _assignments = [];
    private readonly List<TaskDependency> _dependencies = [];

    // Concurrency tests release two writes at once; a database serializes them, so this does too.
    private readonly Lock _assignmentsLock = new();

    public Task<IReadOnlyList<TaskItem>> GetAllAsync(CancellationToken ct = default)
    {
        lock (_assignmentsLock)
        {
            IReadOnlyList<TaskItem> all = [.. _tasks.Values.Select(Copy)];
            return Task.FromResult(all);
        }
    }

    public Task AddAsync(TaskItem task, CancellationToken ct = default)
    {
        _tasks[task.Id] = Copy(task);
        return Task.CompletedTask;
    }

    public Task AddManyAsync(IReadOnlyList<TaskItem> tasks, IReadOnlyList<TaskDependency> dependencies, CancellationToken ct = default)
    {
        foreach (var task in tasks)
            _tasks[task.Id] = Copy(task);
        _dependencies.AddRange(dependencies);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(TaskItem task, CancellationToken ct = default)
    {
        _tasks[task.Id] = Copy(task);
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(Guid taskId, CancellationToken ct = default)
    {
        _assignments.RemoveAll(a => a.TaskItemId == taskId);
        _dependencies.RemoveAll(d => d.TaskItemId == taskId || d.DependsOnTaskItemId == taskId);
        return Task.FromResult(_tasks.Remove(taskId));
    }

    /// <summary>Runs before each assignment is saved, so a test can hold two writes apart until both have read.</summary>
    public Func<Task>? BeforeAddAssignment { get; set; }

    public async Task<bool> AddAssignmentAsync(TaskAssignment assignment, CancellationToken ct = default)
    {
        if (BeforeAddAssignment is { } hook)
            await hook();
        lock (_assignmentsLock)
        {
            if (_assignments.Any(a => a.TaskItemId == assignment.TaskItemId && a.UserId == assignment.UserId))
                return false;
            _assignments.Add(assignment);
            return true;
        }
    }

    public Task<bool> RemoveAssignmentAsync(Guid taskId, Guid userId, CancellationToken ct = default) =>
        Task.FromResult(_assignments.RemoveAll(a => a.TaskItemId == taskId && a.UserId == userId) > 0);

    public Task<bool> ConfirmRequestAsync(Guid taskId, Guid userId, CancellationToken ct = default)
    {
        var request = _assignments.FirstOrDefault(a => a.TaskItemId == taskId && a.UserId == userId && a.State == TaskAssignmentState.Requested);
        if (request is null)
            return Task.FromResult(false);
        request.State = TaskAssignmentState.Confirmed;
        return Task.FromResult(true);
    }

    public Task<bool> RemoveRequestAsync(Guid taskId, Guid userId, CancellationToken ct = default) =>
        Task.FromResult(_assignments.RemoveAll(a => a.TaskItemId == taskId && a.UserId == userId && a.State == TaskAssignmentState.Requested) > 0);

    public Task<bool> AddDependencyAsync(TaskDependency dependency, CancellationToken ct = default)
    {
        if (_dependencies.Any(d => d.TaskItemId == dependency.TaskItemId && d.DependsOnTaskItemId == dependency.DependsOnTaskItemId))
            return Task.FromResult(false);
        _dependencies.Add(dependency);
        return Task.FromResult(true);
    }

    public Task<bool> RemoveDependencyAsync(Guid taskId, Guid dependsOnTaskId, CancellationToken ct = default) =>
        Task.FromResult(_dependencies.RemoveAll(d => d.TaskItemId == taskId && d.DependsOnTaskItemId == dependsOnTaskId) > 0);

    public Task RemoveUserAssignmentsAsync(Guid userId, CancellationToken ct = default)
    {
        _assignments.RemoveAll(a => a.UserId == userId);
        return Task.CompletedTask;
    }

    public Task<int> ReassignUserAsync(Guid fromUserId, Guid toUserId, CancellationToken ct = default) =>
        throw new NotSupportedException("Covered against EF in TaskGdprTests.");

    public void Seed(TaskAssignment assignment) => _assignments.Add(assignment);

    private TaskItem Copy(TaskItem t)
    {
        var copy = new TaskItem
        {
            Id = t.Id,
            CreatedAt = t.CreatedAt,
            OwnerKind = t.OwnerKind,
            OwnerId = t.OwnerId,
            Title = t.Title,
            Description = t.Description,
            EventId = t.EventId,
            StartDate = t.StartDate,
            StartDayOffset = t.StartDayOffset,
            DueDate = t.DueDate,
            DueDayOffset = t.DueDayOffset,
            Status = t.Status,
            BlockedNote = t.BlockedNote,
            Priority = t.Priority,
            SlotCount = t.SlotCount,
            NeedsApproval = t.NeedsApproval,
            ApprovalReason = t.ApprovalReason,
            IsHidden = t.IsHidden,
            UpdatedAt = t.UpdatedAt,
        };
        foreach (var a in _assignments.Where(a => a.TaskItemId == t.Id))
            copy.Assignments.Add(new TaskAssignment { Id = a.Id, TaskItemId = a.TaskItemId, UserId = a.UserId, State = a.State, CreatedAt = a.CreatedAt });
        foreach (var d in _dependencies.Where(d => d.TaskItemId == t.Id))
            copy.Dependencies.Add(new TaskDependency { Id = d.Id, TaskItemId = d.TaskItemId, DependsOnTaskItemId = d.DependsOnTaskItemId });
        return copy;
    }
}
