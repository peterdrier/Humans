using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Email.Contracts;
using Humans.Grants.Data;
using Humans.Grants.Domain;
using Humans.Grants.Services;
using Humans.Notifications.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Grants.Tests.Infrastructure;

/// <summary>
/// Base class for the section's tests: a per-test in-memory <see cref="GrantsDbContext"/> and
/// factory, a deterministic clock, substitutes for every cross-section seam the service talks
/// to, and seeders for programs and grants.
/// </summary>
public abstract class GrantsTestHarness : IDisposable
{
    /// <summary>The harness "today" in Europe/Madrid: 2027-03-01.</summary>
    protected static readonly LocalDate Today = new(2027, 3, 1);

    /// <summary>The 2027 event. Seeded programs carry no event id, so they reach it through the year fallback.</summary>
    private protected static readonly EventSettingsInfo Event2027 = BurnFixtures.Burn(eventName: "Nowhere 2027", year: 2027);

    private readonly Dictionary<Guid, UserInfo> _users = [];
    private readonly HashSet<Guid> _admins = [];
    private bool _disposed;

    protected GrantsTestHarness()
    {
        var options = TestDbOptions.InMemory<GrantsDbContext>();
        Db = new GrantsDbContext(options);
        DbFactory = new TestDbContextFactory<GrantsDbContext>(options);
        Clock = new FakeClock(Instant.FromUtc(2027, 3, 1, 12, 0));

        Users = Substitute.For<IUserService>();
        Users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<UserInfo?>(_users.GetValueOrDefault(call.Arg<Guid>())));

        Notifications = Substitute.For<INotificationEmitter>();
        Email = Substitute.For<IEmailService>();
        EmailFactory = TestGrantsEmails.Create();
        AuditLog = Substitute.For<IAuditLogService>();
        Settings = Substitute.For<ISettingsService>();
        Settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([Event2027]);
        Logger = new CapturingLogger<GrantService>();
        Roles = Substitute.For<ISystemRoleService>();
        Roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => _admins.Contains(call.Arg<Guid>()));
    }

    private protected GrantsDbContext Db { get; }
    private protected TestDbContextFactory<GrantsDbContext> DbFactory { get; }
    private protected FakeClock Clock { get; }
    private protected IUserService Users { get; }
    private protected INotificationEmitter Notifications { get; }
    private protected IEmailService Email { get; }
    private protected GrantsEmails EmailFactory { get; }
    private protected IAuditLogService AuditLog { get; }
    private protected ISettingsService Settings { get; }
    private protected CapturingLogger<GrantService> Logger { get; }
    private protected ISystemRoleService Roles { get; }
    private protected FakeCurrentUserContext Caller { get; } = new();

    /// <summary>Signs <paramref name="userId"/> in as the caller, an Admin unless <paramref name="admin"/> is false.</summary>
    private protected void ActAs(Guid userId, bool admin = true)
    {
        Caller.AsUser(userId);
        if (admin) _admins.Add(userId);
        else _admins.Remove(userId);
    }

    private protected GrantsCaller NewCaller() => new(Caller, Users, Roles);

    /// <summary>The service over the real repository and the substitutes above.</summary>
    private protected GrantService NewService() => new(
        FixedOrgTimeZone.Madrid, new GrantRepository(DbFactory), Users, Notifications, Email, EmailFactory, AuditLog, Settings, NewCaller(), Clock, Logger);

    /// <summary>A fresh context over the same store — what a test reads back through.</summary>
    private protected GrantsDbContext OpenContext() => DbFactory.CreateDbContext();

    /// <summary>Moves the clock so that "today" in Madrid is <paramref name="date"/>.</summary>
    private protected void SetToday(LocalDate date) => Clock.Reset(date.AtMidnight().InUtc().ToInstant().Plus(Duration.FromHours(12)));

    /// <summary>Registers a human the <see cref="IUserService"/> substitute knows by burner name.</summary>
    protected Guid SeedUser(string burnerName = "Test Human", Guid? id = null, string language = "en", IReadOnlyList<Guid>? mergedIds = null)
    {
        var userId = id ?? Guid.NewGuid();
        _users[userId] = new UserInfo(
            userId, burnerName, false, language, Instant.FromUtc(2026, 1, 1, 0, 0),
            null, null, null, null, null, null,
            null, null, null, [], [],
            UserFixtures.Profile())
        { IdentityEmailColumn = $"{userId}@example.org", MergedUserIds = mergedIds ?? [] };
        return userId;
    }

    /// <summary>
    /// Makes <paramref name="archived"/> resolve to <paramref name="survivor"/>'s record, as
    /// <see cref="IUserService.GetUserInfoAsync"/> does for an id merged away.
    /// </summary>
    protected void AliasMergedId(Guid archived, Guid survivor) => _users[archived] = _users[survivor];

    private protected async Task<GrantProgram> SeedProgramAsync(
        GrantIssuer issuedBy = GrantIssuer.Managers,
        string? sourceKey = null,
        LocalDate? expiresOn = null,
        GrantProgramStatus status = GrantProgramStatus.Open,
        string name = "Build crew 2027",
        params Guid[] managers)
    {
        var now = Clock.GetCurrentInstant();
        var program = new GrantProgram
        {
            Id = Guid.NewGuid(),
            Name = name,
            Entitles = "a ticket at the build-crew price",
            Year = 2027,
            EventSettingsId = Event2027.Id,
            IssuedBy = issuedBy,
            SourceKey = issuedBy == GrantIssuer.Source ? sourceKey ?? "low-income" : null,
            GrantsExpireOn = expiresOn,
            Status = status,
            CreatedByUserId = SeedUser("Creator"),
            CreatedAt = now,
            UpdatedAt = now
        };
        foreach (var manager in managers)
            program.Managers.Add(new GrantProgramManager { ProgramId = program.Id, UserId = manager, AddedByUserId = program.CreatedByUserId, AddedAt = now });
        Db.Programs.Add(program);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return program;
    }

    private protected async Task<Grant> SeedGrantAsync(
        GrantProgram program, Guid? userId = null, LocalDate? expiresOn = null, bool revoked = false)
    {
        var now = Clock.GetCurrentInstant();
        var grant = new Grant
        {
            Id = Guid.NewGuid(),
            ProgramId = program.Id,
            UserId = userId ?? SeedUser("Holder"),
            ExpiresOn = expiresOn,
            IssuedAt = now,
            IssuedByUserId = program.CreatedByUserId,
            NotifiedAt = now,
            RevokedAt = revoked ? now : null,
            RevokedByUserId = revoked ? program.CreatedByUserId : null
        };
        Db.Grants.Add(grant);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return grant;
    }

    private protected async Task<Grant> ReadGrantAsync(Guid id)
    {
        await using var db = OpenContext();
        return await db.Grants.AsNoTracking().SingleAsync(g => g.Id == id);
    }

    private protected async Task<List<Grant>> ReadGrantsAsync()
    {
        await using var db = OpenContext();
        return await db.Grants.AsNoTracking().ToListAsync();
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing) Db.Dispose();
        _disposed = true;
    }
}
