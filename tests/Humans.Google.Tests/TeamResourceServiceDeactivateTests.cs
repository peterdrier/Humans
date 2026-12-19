using Humans.Google.Contracts;
using AwesomeAssertions;
using Xunit;
using Humans.Google.Services;
using Humans.Google.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using Humans.Google.Services.Workspace;
using Humans.Audit.Contracts;

namespace Humans.Google.Tests;

public sealed class TeamResourceServiceDeactivateTests : Infrastructure.GoogleTestHarness
{
    private const string TeamAuditSubjectType = "Team";
    private readonly IGoogleDrivePermissionsClient _drivePermissions;
    private readonly TeamResourceService _service;
    private readonly ITeamResourceGoogleClient _googleClient = Substitute.For<ITeamResourceGoogleClient>();

    private FakeCurrentUserContext Caller { get; } = new();

    public TeamResourceServiceDeactivateTests()
        : base(Instant.FromUtc(2026, 4, 15, 12, 0))
    {
        Caller.AsUser(Guid.NewGuid());
        _drivePermissions = Substitute.For<IGoogleDrivePermissionsClient>();

        IGoogleResourceRepository repository = new GoogleResourceRepository(GoogleDbFactory);

        _service = new TeamResourceService(
            repository,
            googleClient: _googleClient,
            drivePermissions: _drivePermissions,
            auditLogService: AuditLog,
            caller: TestGoogleCaller.Create(Caller),
            clock: Clock,
            logger: NullLogger<TeamResourceService>.Instance);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResourceAdministration_WritesAuditAfterMutation(bool unlink)
    {
        var teamId = Guid.NewGuid();
        var resourceId = SeedResource(teamId, "Resource", GoogleResourceType.DriveFolder);
        await SaveAllAsync();

        var actorId = Guid.NewGuid();
        if (unlink)
            await _service.As(Caller, actorId).UnlinkResourceAsync(resourceId);
        else
            await _service.As(Caller, actorId).UpdatePermissionLevelAsync(resourceId, DrivePermissionLevel.Viewer);

        await AuditLog.Received(1).LogAsync(
            unlink ? GoogleAuditActions.GoogleResourceUnlinked : GoogleAuditActions.GoogleResourceUpdated, TeamGoogleResource.AuditSubjectType, resourceId,
            Arg.Any<string>(), actorId, teamId, TeamAuditSubjectType);
    }

    [HumansTheory]
    [InlineData(GoogleResourceType.DriveFolder)]
    [InlineData(GoogleResourceType.DriveFile)]
    [InlineData(GoogleResourceType.Group)]
    public async Task LinkResource_AuditsCommittedLink(GoogleResourceType type)
    {
        var teamId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        const string googleId = "abcdefghijklmno";
        var url = type == GoogleResourceType.DriveFolder
            ? $"https://drive.google.com/drive/folders/{googleId}"
            : $"https://drive.google.com/file/d/{googleId}/view";
        _googleClient.GetDriveItemAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new DriveLookupResult(new DriveItem(googleId, "Resource", url,
                type == GoogleResourceType.DriveFolder, "Resource"), null));
        _googleClient.LookupGroupAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new GroupLookupResult(new ResolvedGroup(googleId, "crew@nobodies.team", "Crew", "https://groups.google.com/crew"), null));

        var result = type == GoogleResourceType.Group
            ? await _service.As(Caller, actorId).LinkGroupAsync(teamId, "crew@nobodies.team")
            : await _service.As(Caller, actorId).LinkDriveResourceAsync(teamId, url);

        Assert.True(result.Success);
        var row = await GoogleDb.GoogleResources.AsNoTracking().SingleAsync();
        row.ResourceType.Should().Be(type);
        row.GoogleId.Should().Be(googleId);
        row.TeamId.Should().Be(teamId);
        await AuditLog.Received(1).LogAsync(GoogleAuditActions.GoogleResourceLinked, TeamGoogleResource.AuditSubjectType, row.Id,
            Arg.Any<string>(), actorId, teamId, TeamAuditSubjectType);
    }

    [HumansTheory]
    [InlineData("12345")]
    [InlineData("CREW@nobodies.team")]
    public async Task LinkGroup_IdentityAlreadyActive_Refuses(string storedGoogleId)
    {
        var teamId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var resourceId = SeedResource(teamId, "Existing group", GoogleResourceType.Group, googleId: storedGoogleId);
        await SaveAllAsync();
        _googleClient.LookupGroupAsync("crew-alias@nobodies.team", Arg.Any<CancellationToken>())
            .Returns(new GroupLookupResult(
                new ResolvedGroup("12345", "crew@nobodies.team", "Crew", "https://groups.google.com/crew"), null));

        var result = await _service.As(Caller, actorId).LinkGroupAsync(
            teamId, "crew-alias@nobodies.team");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("This Google Group is already linked to this team.");
        var rows = await GoogleDb.GoogleResources.AsNoTracking().ToListAsync();
        rows.Should().ContainSingle().Which.Id.Should().Be(resourceId);
        rows[0].GoogleId.Should().Be(storedGoogleId);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task LinkGroup_InactiveResolvedNumericId_ReactivatesTheExistingResource()
    {
        var teamId = Guid.NewGuid();
        var resourceId = SeedResource(teamId, "Old group", GoogleResourceType.Group,
            isActive: false, googleId: "12345");
        await SaveAllAsync();
        _googleClient.LookupGroupAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new GroupLookupResult(
                new ResolvedGroup("12345", "crew@nobodies.team", "Crew", "https://groups.google.com/crew"), null));

        var result = await _service.LinkGroupAsync(
            teamId, "crew@nobodies.team");

        result.Success.Should().BeTrue();
        var row = await GoogleDb.GoogleResources.AsNoTracking().SingleAsync();
        row.Id.Should().Be(resourceId);
        row.IsActive.Should().BeTrue();
    }

    [HumansFact]
    public async Task InheritedAccess_EnforcementFailureStillAuditsCommittedPreference()
    {
        var actorId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var resourceId = SeedResource(teamId, "Resource", GoogleResourceType.DriveFolder);
        await SaveAllAsync();
        _drivePermissions.SetInheritedPermissionsDisabledAsync(Arg.Any<string>(), true, Arg.Any<CancellationToken>())
            .Returns(new GoogleClientError(403, "Denied"));

        var result = await _service.As(Caller, actorId).SetRestrictInheritedAccessWithResultAsync(resourceId, true);

        Assert.False(result.Succeeded);
        var row = await GoogleDb.GoogleResources.AsNoTracking().SingleAsync();
        Assert.True(row.RestrictInheritedAccess);
        await AuditLog.Received(1).LogAsync(GoogleAuditActions.GoogleResourceUpdated, TeamGoogleResource.AuditSubjectType, resourceId,
            Arg.Is<string>(text => text.Contains("desired", StringComparison.Ordinal)), actorId, teamId, TeamAuditSubjectType);
    }

    [HumansFact]
    public async Task MissingOrRefusedResourceAdministration_DoesNotAudit()
    {
        var actorId = Guid.NewGuid();
        var missingId = Guid.NewGuid();
        await _service.As(Caller, actorId).UnlinkResourceAsync(missingId);
        await _service.As(Caller, actorId).UpdatePermissionLevelAsync(missingId, DrivePermissionLevel.Viewer);
        await _service.As(Caller, actorId).SetRestrictInheritedAccessWithResultAsync(missingId, true);
        var drive = await _service.As(Caller, actorId).LinkDriveResourceAsync(Guid.NewGuid(), "invalid");
        var group = await _service.As(Caller, actorId).LinkGroupAsync(Guid.NewGuid(), string.Empty);
        Assert.False(drive.Success);
        Assert.False(group.Success);
        await AuditLog.DidNotReceive().LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), actorId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task DeactivateResourcesForTeamAsync_Deactivated_Audits()
    {
        var teamId = Guid.NewGuid();
        var otherTeamId = Guid.NewGuid();

        SeedResource(teamId, "Doomed Drive", GoogleResourceType.DriveFolder);
        SeedResource(teamId, "Doomed Group", GoogleResourceType.Group);
        SeedResource(otherTeamId, "Safe Drive", GoogleResourceType.DriveFolder);
        // Already-inactive row on target team should not generate a duplicate audit.
        SeedResource(teamId, "Already inactive", GoogleResourceType.DriveFolder, isActive: false);
        await SaveAllAsync();

        await _service.DeactivateResourcesForTeamAsync(teamId);

        var doomedRows = await GoogleDb.GoogleResources
            .AsNoTracking()
            .Where(r => r.TeamId == teamId)
            .ToListAsync();
        doomedRows.Should().OnlyContain(r => !r.IsActive);

        var safeRow = await GoogleDb.GoogleResources
            .AsNoTracking()
            .SingleAsync(r => r.TeamId == otherTeamId);
        safeRow.IsActive.Should().BeTrue();

        // Exactly two audit entries (for the two previously-active doomed resources).
        await AuditLog.Received(2).LogAsync(
            GoogleAuditActions.GoogleResourceDeactivated,
            TeamGoogleResource.AuditSubjectType,
            Arg.Any<Guid>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<Guid?>(),
            Arg.Any<string?>());
    }

    [HumansFact]
    public async Task DeactivateResourcesForTeamAsync_ResourceType_FlipsMatchingOnly()
    {
        // Guards the reconciliation-ordering bug: the nightly job runs DriveFolder then
        // Group, so when the Drive pass calls this, it must NOT touch the team's Group
        // row — otherwise the Group pass filters r.IsActive, skips it, and leaves
        // Group membership in place.
        var teamId = Guid.NewGuid();
        SeedResource(teamId, "Doomed Drive", GoogleResourceType.DriveFolder);
        SeedResource(teamId, "Doomed Group", GoogleResourceType.Group);
        await SaveAllAsync();

        await _service.DeactivateResourcesForTeamAsync(teamId, GoogleResourceType.DriveFolder);

        var rows = await GoogleDb.GoogleResources
            .AsNoTracking()
            .Where(r => r.TeamId == teamId)
            .ToListAsync();

        rows.Should().HaveCount(2);
        rows.Single(r => r.ResourceType == GoogleResourceType.DriveFolder).IsActive.Should().BeFalse();
        rows.Single(r => r.ResourceType == GoogleResourceType.Group).IsActive.Should().BeTrue();
    }

    [HumansFact]
    public async Task SetRestrictInheritedAccessWithResultAsync_Valid_UpdatesFolder()
    {
        var teamId = Guid.NewGuid();
        var resourceId = SeedResource(teamId, "Folder", GoogleResourceType.DriveFolder);
        await SaveAllAsync();
        _drivePermissions.SetInheritedPermissionsDisabledAsync(
                Arg.Any<string>(),
                true,
                Arg.Any<CancellationToken>())
            .Returns((GoogleClientError?)null);

        var result = await _service.SetRestrictInheritedAccessWithResultAsync(resourceId, restrict: true);

        result.Succeeded.Should().BeTrue();

        var stored = await GoogleDb.GoogleResources.AsNoTracking().SingleAsync(r => r.Id == resourceId);
        stored.RestrictInheritedAccess.Should().BeTrue();
        await AuditLog.Received(1).LogAsync(GoogleAuditActions.GoogleResourceUpdated, TeamGoogleResource.AuditSubjectType, resourceId,
            Arg.Any<string>(), Caller.UserId!.Value, teamId, TeamAuditSubjectType);
    }

    [HumansFact]
    public async Task GetResourceNamesByIdsAsync_EmptyInput_ReturnsEmptyDict()
    {
        var result = await _service.GetResourceNamesByIdsAsync([]);
        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetResourceNamesByIdsAsync_UnknownIds_AreSkipped()
    {
        var teamId = Guid.NewGuid();

        var knownId1 = Guid.NewGuid();
        var knownId2 = Guid.NewGuid();
        var unknownId = Guid.NewGuid();

        GoogleDb.GoogleResources.Add(new TeamGoogleResource
        {
            Id = knownId1,
            TeamId = teamId,
            Name = "Folder One",
            GoogleId = "google-1",
            ResourceType = GoogleResourceType.DriveFolder,
            IsActive = true,
            ProvisionedAt = Clock.GetCurrentInstant(),
        });
        GoogleDb.GoogleResources.Add(new TeamGoogleResource
        {
            Id = knownId2,
            TeamId = teamId,
            Name = "Group Two",
            GoogleId = "google-2",
            ResourceType = GoogleResourceType.Group,
            IsActive = true,
            ProvisionedAt = Clock.GetCurrentInstant(),
        });
        await SaveAllAsync();

        var result = await _service.GetResourceNamesByIdsAsync([knownId1, knownId2, unknownId]);

        result.Should().HaveCount(2);
        result[knownId1].Should().Be("Folder One");
        result[knownId2].Should().Be("Group Two");
        result.ContainsKey(unknownId).Should().BeFalse();
    }

    [HumansFact]
    public async Task DeactivateResourcesForTeamAsync_NoActiveResources_IsNoOp()
    {
        var teamId = Guid.NewGuid();
        await SaveAllAsync();

        await _service.DeactivateResourcesForTeamAsync(teamId);

        await AuditLog.DidNotReceive().LogAsync(
            Arg.Any<AuditActionDefinition>(),
            Arg.Any<string>(),
            Arg.Any<Guid>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<Guid?>(),
            Arg.Any<string?>());
    }

    private Guid SeedResource(Guid teamId, string name, GoogleResourceType type, bool isActive = true, string? googleId = null)
    {
        var id = Guid.NewGuid();
        GoogleDb.GoogleResources.Add(new TeamGoogleResource
        {
            Id = id,
            TeamId = teamId,
            Name = name,
            GoogleId = googleId ?? Guid.NewGuid().ToString(),
            Url = $"https://example.com/{name}",
            ResourceType = type,
            IsActive = isActive,
            ProvisionedAt = Clock.GetCurrentInstant(),
        });
        return id;
    }

    [HumansTheory]
    [InlineData("  abcdefghijklmno  ", true)]
    [InlineData("https://drive.google.com/open?id=abcdefghijklmno", true)]
    [InlineData("https://docs.google.com/spreadsheets/d/abcdefghijklmno/edit", false)]
    public async Task LookUpDriveLinkAsync_PastedLink_UsesExpectedItemType(string url, bool folder)
    {
        const string id = "abcdefghijklmno";
        _googleClient.GetDriveItemAsync(id, folder, Arg.Any<CancellationToken>())
            .Returns(new DriveLookupResult(new DriveItem(id, "Board", url, folder, "Shared/Board"), null));

        var result = await _service.LookUpDriveLinkAsync(url);

        result.Item.Should().Be(new DriveLinkItem(id,
            folder ? GoogleResourceType.DriveFolder : GoogleResourceType.DriveFile, "Shared/Board", url));
    }

    [HumansFact]
    public async Task LookUpDriveLink_Folder_StoresNothing()
    {
        _googleClient.GetDriveItemAsync("abc", true, Arg.Any<CancellationToken>())
            .Returns(new DriveLookupResult(new DriveItem("abc", "Board", "https://drive/abc", true, "Shared/Board"), null));
        _googleClient.GetDriveItemAsync("gone", false, Arg.Any<CancellationToken>())
            .Returns(new DriveLookupResult(null, new GoogleClientError(404, "not found")));
        _googleClient.GetServiceAccountEmailAsync(Arg.Any<CancellationToken>()).Returns("sa@example.com");

        (await _service.LookUpDriveLinkAsync("https://drive.google.com/drive/folders/abc")).Item
            .Should().Be(new DriveLinkItem("abc", GoogleResourceType.DriveFolder, "Shared/Board", "https://drive/abc"));
        var refused = await _service.LookUpDriveLinkAsync("https://drive.google.com/file/d/gone/view");
        refused.Item.Should().BeNull();
        refused.ErrorMessage.Should().Contain("sa@example.com");
        (await _service.LookUpDriveLinkAsync("not a link")).ErrorMessage.Should().NotBeNull();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }
}
