using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Enums;
using Humans.Base.Interfaces;
using Humans.Audit.Contracts;
using Humans.Camps.Contracts;
using Humans.Containers.Contracts;
using Humans.Containers.Data;
using Humans.Containers.Domain;
using Humans.Containers.Services;
using Humans.Teams.Contracts;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Humans.Containers.Tests.Services;

public sealed class ServicePlacementTests
{
    private const string GeoJson = """{"type":"Feature","geometry":{"type":"Polygon","coordinates":[[[0,0],[0,1],[1,1],[1,0.75],[1.25,0.5],[1,0.25],[1,0],[0,0]]]},"properties":{"center_lng":-0.137,"center_lat":41.699,"rotation_degrees":0}}""";
    private static readonly Guid CampId = Guid.Parse("00000000-0000-0000-0099-000000000002");
    private static readonly Guid ActorUserId = Guid.Parse("00000000-0000-0000-0099-000000000003");

    private readonly IFileStorage _fileStorage = Substitute.For<IFileStorage>();
    private readonly IAuditLogService _auditLog = Substitute.For<IAuditLogService>();
    private readonly FakeCurrentUserContext _caller = new FakeCurrentUserContext().AsUser(ActorUserId);
    private readonly Service _sut;
    private readonly FakeClock _clock = new(Instant.FromUtc(2026, 4, 26, 10, 0));

    private readonly DbContextOptions<ContainersDbContext> _containersOptions =
        TestDbOptions.InMemory<ContainersDbContext>();

    public ServicePlacementTests()
    {
        var repo = new Repository(new TestDbContextFactory<ContainersDbContext>(_containersOptions));
        _sut = new Service(
            repo,
            _fileStorage,
            Substitute.For<ICampService>(),
            Substitute.For<ITeamService>(),
            TestEvents.Settings(),
            _auditLog,
            _clock, TestContainersCaller.Create(_caller), Microsoft.Extensions.Logging.Abstractions.NullLogger<Service>.Instance);
    }

    private static ContainerImageUpload Sketch(string name = "sketch.jpg") =>
        new(Stream.Null, "image/jpeg", name, 1024);

    private async Task<Container> SeedContainerAsync(Guid? campId = null)
    {
        var now = _clock.GetCurrentInstant();
        var container = new Container
        {
            Id = Guid.NewGuid(),
            CampId = campId ?? CampId,
            Name = "Container A",
            CreatedAt = now,
            UpdatedAt = now,
        };
        await using var ctx = new ContainersDbContext(_containersOptions);
        ctx.Containers.Add(container);
        await ctx.SaveChangesAsync();
        return container;
    }

    private async Task<Container> SeedPlacedContainerAsync()
    {
        var container = await SeedContainerAsync();
        await _sut.SavePlacementAsync(container.Id, TestEvents.Event.Id, GeoJson);
        return container;
    }

    private async Task<ContainerPlacementDto> GetPlacementAsync(Guid containerId) =>
        (await _sut.GetPlacementsForEventAsync(TestEvents.Event.Id))
            .Single(p => p.ContainerId == containerId);

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlacementNotes_RejectOverlongText_BeforeImageOrMetadataChanges(bool removeImage)
    {
        var container = await SeedPlacedContainerAsync();
        await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "Original notes", Sketch(), false);
        var before = await GetPlacementAsync(container.Id);
        _fileStorage.ClearReceivedCalls();
        _auditLog.ClearReceivedCalls();
        _clock.AdvanceSeconds(60);

        var result = await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, new string('x', 5001),
            removeImage ? null : Sketch("replacement.jpg"), removeImage);

        result.ErrorKey.Should().Be("Containers_Error_PlacementNotesLength");
        result.ErrorArgs.Should().ContainSingle().Which.Should().Be(5000);
        result.Value.Should().BeNull();
        (await GetPlacementAsync(container.Id)).Should().BeEquivalentTo(before);
        _fileStorage.ReceivedCalls().Should().BeEmpty();
        _auditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(5000, false)]
    [InlineData(5001, true)]
    public async Task PlacementNotes_MaxLength_AreAccepted(int length, bool whitespace)
    {
        var container = await SeedPlacedContainerAsync();
        await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "Original notes", null, false);
        var notes = new string(whitespace ? ' ' : 'x', length);

        var result = await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, notes, null, false);

        result.ErrorKey.Should().BeNull();
        result.Value!.PlacementNotes.Should().Be(whitespace ? null : notes);
    }

    [HumansFact]
    public async Task SavePlacementAsync_ValidMapData_SetsLocation()
    {
        var container = await SeedContainerAsync();
        _clock.AdvanceSeconds(60);

        var result = (await _sut.SavePlacementAsync(container.Id, TestEvents.Event.Id, GeoJson)).Value!;

        result.LocationGeoJson.Should().Be(GeoJson);
        result.UpdatedAt.Should().Be(_clock.GetCurrentInstant());
        result.EventSettingsId.Should().Be(TestEvents.Event.Id);
    }

    [HumansFact]
    public async Task SavePlacementAsync_RejectsInvalidGeometry()
    {
        using var cultureScope = new Base.Extensions.CultureScope("en");
        var container = await SeedContainerAsync();

        var act = () => _sut.SavePlacementAsync(container.Id, TestEvents.Event.Id, "{}");

        var refusal = await act();
        refusal.ErrorKey.Should().Be("Containers_Error_InvalidPlacementGeoJson");
        ServiceImageTests.Localizer[refusal.ErrorKey!].Value.Should().Be("Invalid container placement GeoJSON.");
        (await _sut.GetPlacementsForEventAsync(TestEvents.Event.Id)).Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("root", "[]")]
    [InlineData("coordinates", "null")]
    [InlineData("coordinates", "[]")]
    [InlineData("coordinates", "[[]]")]
    [InlineData("coordinates", "[[[0,0],[0,1],[1,1],[1,0]]]")]
    [InlineData("coordinates", "[[[0,0],[0,1],[1],[0,0]]]")]
    [InlineData("center_lng", "null")]
    [InlineData("center_lat", "\"41.699\"")]
    [InlineData("rotation_degrees", "1e400")]
    [InlineData("center_lat", "90.01")]
    [InlineData("center_lat", "-90.01")]
    [InlineData("center_lng", "180.01")]
    [InlineData("coordinates", "[[[0,0],[0,90.01],[1,1],[0,0]]]")]
    [InlineData("coordinates", "[[[0,0],[180.01,1],[1,1],[0,0]]]")]
    [InlineData("coordinates", "[[[0,0],[0,1],[\"1\",1],[0,0]]]")]
    public async Task SavePlacementAsync_MalformedMapData_ChangesNothing(string field, string value)
    {
        var container = await SeedPlacedContainerAsync();
        var before = await GetPlacementAsync(container.Id);
        _auditLog.ClearReceivedCalls();
        var feature = System.Text.Json.Nodes.JsonNode.Parse(GeoJson)!;
        string invalid;
        if (string.Equals(field, "root", StringComparison.Ordinal))
            invalid = value;
        else
        {
            var target = string.Equals(field, "coordinates", StringComparison.Ordinal)
                ? feature["geometry"]! : feature["properties"]!;
            target[field] = System.Text.Json.Nodes.JsonNode.Parse(value);
            invalid = feature.ToJsonString();
        }

        var act = () => _sut.SavePlacementAsync(container.Id, TestEvents.Event.Id, invalid);

        (await act()).ErrorKey.Should().Be("Containers_Error_InvalidPlacementGeoJson");
        (await GetPlacementAsync(container.Id)).Should().BeEquivalentTo(before);
        await _auditLog.DidNotReceive().LogAsync(
            ContainersAuditActions.ContainerPlacementSaved, Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
            Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SavePlacementAsync_AuditsUnderThePlacementEntityType()
    {
        var container = await SeedContainerAsync();

        await _sut.SavePlacementAsync(container.Id, TestEvents.Event.Id, GeoJson);

        await _auditLog.Received(1).LogAsync(
            ContainersAuditActions.ContainerPlacementSaved,
            ContainersAuditSubjectTypes.ContainerPlacement,
            container.Id,
            Arg.Any<string>(),
            ActorUserId,
            container.Id,
            ContainersAuditSubjectTypes.Container);
    }

    [HumansFact]
    public async Task SavePlacementAsync_ThrowsWhenContainerNotFound()
    {
        var act = async () => await _sut.SavePlacementAsync(Guid.NewGuid(), TestEvents.Event.Id, GeoJson);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Container not found.");
    }

    [HumansFact]
    public async Task SavePlacementAsync_ExistingRow_KeepsNotesWithImage()
    {
        var container = await SeedPlacedContainerAsync();
        await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "by the gate", Sketch(), removeImage: false);
        var moved = GeoJson.Replace("-0.137", "-0.138", StringComparison.Ordinal);

        var result = (await _sut.SavePlacementAsync(container.Id, TestEvents.Event.Id, moved)).Value!;

        result.LocationGeoJson.Should().Be(moved);
        result.PlacementNotes.Should().Be("by the gate");
        result.PlacementImageUrl.Should().StartWith($"/uploads/containers/{container.Id}/");
        result.PlacementImageFileName.Should().Be("sketch.jpg");
    }

    [HumansFact]
    public async Task UpdatePlacementNotesAsync_RequiresAnExistingPlacementRow()
    {
        var container = await SeedContainerAsync();

        var act = async () => await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "notes", image: null, removeImage: false);

        (await act()).ErrorKey.Should().Be("Containers_Error_PlacementNotFound");
        await _auditLog.DidNotReceive().LogAsync(
            ContainersAuditActions.ContainerPlacementNotesUpdated, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task UpdatePlacementNotesAsync_AddsTheImageUnderTheContainersPrefix()
    {
        var container = await SeedPlacedContainerAsync();

        var result = (await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, null, Sketch(), removeImage: false)).Value!;

        result.PlacementImageUrl.Should().StartWith($"/uploads/containers/{container.Id}/").And.EndWith(".jpg");
        result.PlacementImageFileName.Should().Be("sketch.jpg");
        await _fileStorage.Received(1).SaveAsync(
            Arg.Is<string>(k => k.StartsWith($"uploads/containers/{container.Id}/")), Arg.Any<Stream>(), Arg.Any<CancellationToken>());
        await _fileStorage.DidNotReceive().DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdatePlacementNotesAsync_ReplacingTheImageDeletesTheOldFile()
    {
        var container = await SeedPlacedContainerAsync();
        var first = (await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, null, Sketch("first.jpg"), removeImage: false)).Value!;

        var second = (await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, null, Sketch("second.jpg"), removeImage: false)).Value!;

        second.PlacementImageUrl.Should().NotBe(first.PlacementImageUrl);
        second.PlacementImageFileName.Should().Be("second.jpg");
        await _fileStorage.Received(1).DeleteAsync(first.PlacementImageUrl!.TrimStart('/'), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdatePlacementNotesAsync_FailedReplacementSavePreservesTheOldImage()
    {
        var container = await SeedPlacedContainerAsync();
        var first = (await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "original notes", Sketch(), false)).Value!;
        _fileStorage.ClearReceivedCalls();
        _auditLog.ClearReceivedCalls();
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("Disk full"));

        var act = () => _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "new notes", Sketch("replacement.jpg"), false);

        await act.Should().ThrowAsync<IOException>();
        var unchanged = await GetPlacementAsync(container.Id);
        unchanged.PlacementImageUrl.Should().Be(first.PlacementImageUrl);
        unchanged.PlacementNotes.Should().Be("original notes");
        await _fileStorage.DidNotReceive().DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _auditLog.DidNotReceive().LogAsync(
            ContainersAuditActions.ContainerPlacementNotesUpdated, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdatePlacementNotesAsync_CleanupFailureDoesNotUndoCommittedMetadata(bool removeImage)
    {
        var container = await SeedPlacedContainerAsync();
        var first = (await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, null, Sketch(), false)).Value!;
        _auditLog.ClearReceivedCalls();
        _fileStorage.DeleteAsync(first.PlacementImageUrl!.TrimStart('/'), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("File locked"));

        var result = (await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "updated notes",
            removeImage ? null : Sketch("replacement.jpg"), removeImage)).Value!;

        result.PlacementNotes.Should().Be("updated notes");
        if (removeImage)
            result.PlacementImageUrl.Should().BeNull();
        else
            result.PlacementImageFileName.Should().Be("replacement.jpg");
        (await GetPlacementAsync(container.Id)).Should().BeEquivalentTo(result);
        await _auditLog.Received(1).LogAsync(
            ContainersAuditActions.ContainerPlacementNotesUpdated, Arg.Any<string>(), container.Id,
            Arg.Any<string>(), ActorUserId, container.Id, Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlacementMetadataFailure_DeletesOnlyAnUnlinkedReplacement(bool afterCommit)
    {
        var container = await SeedPlacedContainerAsync();
        var before = (await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "old notes", Sketch(), false)).Value!;
        _fileStorage.ClearReceivedCalls();
        string? uploaded = null;
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call => { uploaded = call.Arg<string>(); return Task.CompletedTask; });
        var failure = new IOException("Metadata save failed");
        var options = new DbContextOptionsBuilder<ContainersDbContext>(_containersOptions)
            .AddInterceptors(new ServiceImageTests.FailImageMetadataSave(afterCommit, failure)).Options;
        var service = new Service(new Repository(new TestDbContextFactory<ContainersDbContext>(options)),
            _fileStorage, Substitute.For<ICampService>(), Substitute.For<ITeamService>(), TestEvents.Settings(), _auditLog, _clock, TestContainersCaller.Create(_caller),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Service>.Instance);

        var save = () => service.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "new notes", Sketch("new.jpg"), false);

        (await save.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
        uploaded.Should().NotBeNull();
        var saved = await GetPlacementAsync(container.Id);
        if (afterCommit)
        {
            saved.PlacementImageUrl.Should().Be('/' + uploaded);
            await _fileStorage.Received(1).DeleteAsync(before.PlacementImageUrl!.TrimStart('/'), CancellationToken.None);
            await _fileStorage.DidNotReceive().DeleteAsync(uploaded!, Arg.Any<CancellationToken>());
        }
        else
        {
            saved.Should().BeEquivalentTo(before);
            await _fileStorage.Received(1).DeleteAsync(uploaded!, CancellationToken.None);
            await _fileStorage.DidNotReceive().DeleteAsync(before.PlacementImageUrl!.TrimStart('/'), Arg.Any<CancellationToken>());
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdatePlacementNotesAsync_MetadataFailurePreservesTheOldFile(bool removeImage)
    {
        var id = Guid.NewGuid();
        var repo = Substitute.For<IContainerRepository>();
        repo.GetPlacementAsync(id, TestEvents.Key, Arg.Any<CancellationToken>()).Returns(_ => new ContainerPlacement
        {
            ContainerId = id,
            Year = TestEvents.Event.Year,
            PlacementImageStoragePath = "uploads/containers/original.jpg",
            CreatedAt = _clock.GetCurrentInstant(),
            UpdatedAt = _clock.GetCurrentInstant()
        });
        repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(new Container { Id = id, CampId = CampId, Name = "Container" });
        repo.UpsertPlacementAsync(Arg.Any<ContainerPlacement>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("Database write failed"));
        var service = new Service(repo, _fileStorage, Substitute.For<ICampService>(), Substitute.For<ITeamService>(), TestEvents.Settings(), _auditLog,
            _clock, TestContainersCaller.Create(_caller), Microsoft.Extensions.Logging.Abstractions.NullLogger<Service>.Instance);

        var act = () => service.UpdatePlacementNotesAsync(id, TestEvents.Event.Id, "notes",
            removeImage ? null : Sketch(), removeImage);

        await act.Should().ThrowAsync<IOException>();
        await _fileStorage.DidNotReceive().DeleteAsync("uploads/containers/original.jpg", Arg.Any<CancellationToken>());
        if (removeImage)
            await _fileStorage.DidNotReceiveWithAnyArgs().DeleteAsync(default!);
        else
        {
            var savedKey = (string)_fileStorage.ReceivedCalls().Single(call =>
                string.Equals(call.GetMethodInfo().Name, nameof(IFileStorage.SaveAsync), StringComparison.Ordinal)).GetArguments()[0]!;
            await _fileStorage.Received(1).DeleteAsync(savedKey, CancellationToken.None);
        }
        await _auditLog.DidNotReceive().LogAsync(
            ContainersAuditActions.ContainerPlacementNotesUpdated, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task UpdatePlacementNotesAsync_RemoveImage_DeletesFile()
    {
        var container = await SeedPlacedContainerAsync();
        var withImage = (await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "keep me", Sketch(), removeImage: false)).Value!;

        var result = (await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "keep me", image: null, removeImage: true)).Value!;

        result.PlacementImageUrl.Should().BeNull();
        result.PlacementImageFileName.Should().BeNull();
        result.PlacementNotes.Should().Be("keep me");
        await _fileStorage.Received(1).DeleteAsync(withImage.PlacementImageUrl!.TrimStart('/'), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdatePlacementNotesAsync_RejectsAnImageOver10MB()
    {
        var container = await SeedPlacedContainerAsync();
        var tooBig = new ContainerImageUpload(Stream.Null, "image/jpeg", "big.jpg", 10 * 1024 * 1024 + 1);

        var act = async () => await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, null, tooBig, removeImage: false);

        (await act()).ErrorKey.Should().Be("Containers_Error_ImageTooLarge");
        await _fileStorage.DidNotReceive().SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ClearPlacementAsync_DeletesRow()
    {
        var container = await SeedPlacedContainerAsync();

        await _sut.ClearPlacementAsync(container.Id, TestEvents.Event.Id);

        var placements = await _sut.GetPlacementsForEventAsync(TestEvents.Event.Id);
        placements.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ClearPlacementAsync_PreservesRowWhenNotesPresent()
    {
        var container = await SeedPlacedContainerAsync();
        await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "under the shade tree", image: null, removeImage: false);

        await _sut.ClearPlacementAsync(container.Id, TestEvents.Event.Id);

        var placement = await GetPlacementAsync(container.Id);
        placement.LocationGeoJson.Should().BeNull();
        placement.PlacementNotes.Should().Be("under the shade tree");
    }

    [HumansFact]
    public async Task ClearPlacementAsync_PreservesRowWhenOnlyAnImageIsPresent()
    {
        var container = await SeedPlacedContainerAsync();
        await _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, null, Sketch(), removeImage: false);

        await _sut.ClearPlacementAsync(container.Id, TestEvents.Event.Id);

        var placement = await GetPlacementAsync(container.Id);
        placement.IsPlaced.Should().BeFalse();
        placement.HasPlacementInfo.Should().BeTrue();
        placement.PlacementImageUrl.Should().NotBeNull();
    }

    [HumansFact]
    public async Task ClearPlacementAsync_NoOpWhenContainerHasNoPlacement()
    {
        var container = await SeedContainerAsync();

        var act = async () => await _sut.ClearPlacementAsync(container.Id, TestEvents.Event.Id);

        await act.Should().NotThrowAsync();
    }

    private async Task SeedLegacyPlacementAsync(Guid containerId, int year)
    {
        await using var ctx = new ContainersDbContext(_containersOptions);
        ctx.ContainerPlacements.Add(new ContainerPlacement
        {
            ContainerId = containerId,
            Year = year,
            LocationGeoJson = GeoJson,
            CreatedAt = _clock.GetCurrentInstant(),
            UpdatedAt = _clock.GetCurrentInstant(),
        });
        await ctx.SaveChangesAsync();
    }

    [HumansFact]
    public async Task GetPlacementsForEventAsync_LegacyYearRow_IsRead()
    {
        var container = await SeedContainerAsync();
        await SeedLegacyPlacementAsync(container.Id, 2026);

        (await _sut.GetPlacementsForEventAsync(TestEvents.Event.Id)).Should().ContainSingle();
        (await _sut.GetPlacementsForEventAsync(TestEvents.NextEvent.Id)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task StampEventIdsAsync_StampsLegacyRowsWithTheirYearsEvent()
    {
        var container = await SeedContainerAsync();
        await SeedLegacyPlacementAsync(container.Id, 2026);
        await SeedLegacyPlacementAsync(container.Id, 2019);

        var stamped = await _sut.StampEventIdsAsync();

        stamped.Should().Be(1);
        await using var ctx = new ContainersDbContext(_containersOptions);
        var rows = await ctx.ContainerPlacements.AsNoTracking().ToListAsync();
        rows.Single(r => r.Year == 2026).EventSettingsId.Should().Be(TestEvents.Event.Id);
        rows.Single(r => r.Year == 2019).EventSettingsId.Should().BeNull();
    }

    [HumansFact]
    public async Task DeleteAsync_AlsoRemovesAssociatedPlacements()
    {
        var container = await SeedPlacedContainerAsync();
        await _sut.SavePlacementAsync(container.Id, TestEvents.NextEvent.Id, GeoJson);

        await _sut.DeleteAsync(container.Id);

        (await _sut.GetPlacementsForEventAsync(TestEvents.Event.Id)).Should().BeEmpty();
        (await _sut.GetPlacementsForEventAsync(TestEvents.NextEvent.Id)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task PlacementWrites_NoCaller_AreDenied()
    {
        var container = await SeedContainerAsync();
        _caller.AsNobody();
        Func<Task>[] writes =
        [
            () => _sut.SavePlacementAsync(container.Id, TestEvents.Event.Id, GeoJson),
            () => _sut.ClearPlacementAsync(container.Id, TestEvents.Event.Id),
            () => _sut.UpdatePlacementNotesAsync(container.Id, TestEvents.Event.Id, "notes", null, false),
            () => _sut.UpdateAsync(container.Id, new ContainerData(CampId, "Renamed", null)),
            () => _sut.DeleteAsync(container.Id),
        ];

        foreach (var write in writes)
            await write.Should().ThrowAsync<AccessDeniedException>();
        _auditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task ExportPlacementsAsGeoJsonAsync_Caller_GetsOnlyOwnCamps(bool isAdmin, bool isLead)
    {
        var ledCampId = Guid.NewGuid();
        var otherCampId = Guid.NewGuid();
        var mine = await SeedContainerAsync(ledCampId);
        var theirs = await SeedContainerAsync(otherCampId);
        await _sut.SavePlacementAsync(mine.Id, TestEvents.Event.Id, GeoJson);
        await _sut.SavePlacementAsync(theirs.Id, TestEvents.Event.Id, GeoJson);
        var camps = Substitute.For<ICampService>();
        camps.GetCampsForEventAsync(TestEvents.Event.Id, Arg.Any<CancellationToken>())
            .Returns([Camp(ledCampId, isLead), Camp(otherCampId, lead: false)]);
        var roles = Substitute.For<ISystemRoleService>();
        roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(isAdmin);
        var service = new Service(new Repository(new TestDbContextFactory<ContainersDbContext>(_containersOptions)),
            _fileStorage, camps, Substitute.For<ITeamService>(), TestEvents.Settings(), _auditLog, _clock,
            TestContainersCaller.Create(_caller, roles, camps),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Service>.Instance);

        var geoJson = await service.ExportPlacementsAsGeoJsonAsync(TestEvents.Event.Id);

        if (!isAdmin && !isLead)
        {
            geoJson.Should().BeNull();
            return;
        }
        using var json = System.Text.Json.JsonDocument.Parse(geoJson!);
        json.RootElement.GetProperty("features").EnumerateArray()
            .Select(feature => feature.GetProperty("properties").GetProperty("containerId").GetGuid())
            .Should().BeEquivalentTo(isAdmin ? new[] { mine.Id, theirs.Id } : new[] { mine.Id });
    }

    [HumansFact]
    public async Task UpdateAsync_CampLead_CannotChangeRegistration()
    {
        var container = await SeedPlacedContainerAsync();
        var camps = Substitute.For<ICampService>();
        camps.GetCampsForEventAsync(TestEvents.Event.Id, Arg.Any<CancellationToken>()).Returns([Camp(CampId, true)]);
        var lead = new Service(new Repository(new TestDbContextFactory<ContainersDbContext>(_containersOptions)),
            _fileStorage, camps, Substitute.For<ITeamService>(), TestEvents.Settings(), _auditLog, _clock,
            TestContainersCaller.Create(_caller, Substitute.For<ISystemRoleService>(), camps),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Service>.Instance);
        var data = new ContainerData(CampId, "Kitchen", null);
        (await lead.UpdateAsync(container.Id, data)).ErrorKey.Should().BeNull();
        var act = () => lead.UpdateAsync(container.Id, data with { Inventory = new(null, "BB73") });

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await _sut.GetByIdAsync(container.Id))!.RegistrationNumber.Should().BeNull();
        (await _sut.GetPlacementsForEventAsync(TestEvents.Event.Id)).Single().IsPlaced.Should().BeTrue();
    }

    private static CampInfo Camp(Guid campId, bool lead) =>
        new(campId, $"camp-{campId}", string.Empty, string.Empty, false, 0,
        [
            new CampSeasonInfo(Guid.NewGuid(), campId, TestEvents.Event.Year, null, "Camp", string.Empty, string.Empty,
                [], CampSeasonStatus.Active, YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
                0, null, null, null, 0, null, null)
            { LeadUserIds = lead ? [ActorUserId] : [], EventSettingsId = TestEvents.Event.Id },
        ]);
}
