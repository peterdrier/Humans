using AwesomeAssertions;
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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Humans.Containers.Tests.Services;

public sealed class ServiceImageTests
{
    private readonly IFileStorage _fileStorage;
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly ICampService _camps = Substitute.For<ICampService>();
    private readonly Microsoft.Extensions.Logging.ILogger<Service> _logger = Substitute.For<Microsoft.Extensions.Logging.ILogger<Service>>();
    private readonly IAuditLogService _auditLog = Substitute.For<IAuditLogService>();
    internal static readonly IStringLocalizer<ContainersResource> Localizer =
        new StringLocalizer<ContainersResource>(new ResourceManagerStringLocalizerFactory(
            Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance));
    private readonly FakeCurrentUserContext _caller = new FakeCurrentUserContext().AsUser(Guid.NewGuid());
    private readonly Service _sut;
    private static readonly Instant StartTime = Instant.FromUtc(2026, 5, 8, 10, 0, 0);
    private static readonly Guid CampId = Guid.Parse("00000000-0000-0000-0099-000000000001");

    private readonly DbContextOptions<ContainersDbContext> _containersOptions =
        TestDbOptions.InMemory<ContainersDbContext>();

    public ServiceImageTests()
    {
        _fileStorage = Substitute.For<IFileStorage>();
        _camps.GetCampByIdAsync(CampId, Arg.Any<CancellationToken>())
            .Returns(new CampInfo(CampId, "camp", string.Empty, string.Empty, false, 0, []));
        var repo = new Repository(new TestDbContextFactory<ContainersDbContext>(_containersOptions));
        _sut = new Service(
            repo,
            _fileStorage,
            _camps,
            _teams,
            TestEvents.Settings(),
            _auditLog,
            new FakeClock(StartTime), TestContainersCaller.Create(_caller), _logger);
    }

    private static ContainerImageUpload FakeImage(string kind = "main") =>
        new(Stream.Null, "image/jpeg", $"{kind}-sketch.jpg", 1024);

    private static IReadOnlyList<ContainerImageUpload> FakeImages(int count) =>
        [.. Enumerable.Range(0, count).Select(i => FakeImage($"img{i}"))];

    private async Task<Container> SeedContainerAsync(string? legacyImagePath = null, int galleryImages = 0)
    {
        await using var ctx = new ContainersDbContext(_containersOptions);
        var container = new Container
        {
            Id = Guid.NewGuid(),
            CampId = CampId,
            Name = "Container A",
            ImageStoragePath = legacyImagePath,
            ImageContentType = legacyImagePath is not null ? "image/jpeg" : null,
            ImageFileName = legacyImagePath is not null ? "main.jpg" : null,
            CreatedAt = StartTime,
            UpdatedAt = StartTime,
        };
        ctx.Containers.Add(container);
        for (var i = 0; i < galleryImages; i++)
        {
            ctx.ContainerImages.Add(new ContainerImage
            {
                Id = Guid.NewGuid(),
                ContainerId = container.Id,
                StoragePath = $"uploads/containers/{container.Id}/seed-{i}.jpg",
                ContentType = "image/jpeg",
                FileName = $"seed-{i}.jpg",
                SortOrder = i,
                CreatedAt = StartTime,
            });
        }
        await ctx.SaveChangesAsync();
        return container;
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAsync_MissingCamp_RefusesBeforeSavingFilesOrRows(bool emptyId)
    {
        var missingCamp = emptyId ? Guid.Empty : Guid.NewGuid();

        var result = await _sut.CreateAsync(new ContainerData(missingCamp, "Container", null, FakeImages(1)));

        result.ErrorKey.Should().Be("Containers_Error_CampNotFound");
        result.Value.Should().BeNull();
        await using var ctx = new ContainersDbContext(_containersOptions);
        (await ctx.Containers.AnyAsync()).Should().BeFalse();
        (await ctx.ContainerImages.AnyAsync()).Should().BeFalse();
        _fileStorage.ReceivedCalls().Should().BeEmpty();
        _auditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateAsync_ExistingContainerKeepsIdentityAcrossInventoryEdits()
    {
        var existing = await SeedContainerAsync(legacyImagePath: "uploads/containers/old.jpg", galleryImages: 1);
        var inventory = new ContainerData(CampId, "Kitchen", null) { Inventory = new(null, " bb73 ") };

        var saved = await _sut.UpdateAsync(existing.Id, inventory);
        saved.Value!.RegistrationNumber.Should().Be("BB73");
        var campEdit = await _sut.UpdateAsync(existing.Id, new ContainerData(CampId, "Kitchen gear", null));
        campEdit.Value!.RegistrationNumber.Should().Be("BB73");
        var roster = await _sut.GetAllAsync();
        var row = roster.Should().ContainSingle().Which;
        row.Id.Should().Be(existing.Id);
        row.OwnerName.Should().Be("camp");
        row.Images.Should().HaveCount(2);
        row.RegistrationNumber.Should().Be("BB73");
    }

    [HumansFact]
    public async Task CreateAsync_DuplicateNumber_RefusesBeforeUpload()
    {
        var first = new ContainerData(CampId, "One", null) { Inventory = new(null, "BB73") };
        var created = (await _sut.CreateAsync(first)).Value!;
        (await _sut.UpdateAsync(created.Id, first)).ErrorKey.Should().BeNull();

        var duplicate = await _sut.CreateAsync(new ContainerData(CampId, "Two", null, FakeImages(1))
        { Inventory = new(null, " bb73 ") });

        duplicate.ErrorKey.Should().Contain("already");
        duplicate.ErrorField.Should().Be(nameof(ContainerDto.RegistrationNumber));
        (await _sut.GetAllAsync()).Should().ContainSingle();
        _fileStorage.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateAsync_TransferToDepartment_ReplacesCampOwner()
    {
        var container = await SeedContainerAsync();
        var department = new TeamInfo(Guid.NewGuid(), "Site", null, "site", true, false,
            SystemTeamType.None, false, false, false, false, StartTime, []);
        _teams.GetTeamAsync(department.Id, Arg.Any<CancellationToken>()).Returns(department);
        _teams.GetTeamsWithParentsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo> { [department.Id] = department });

        var moved = await _sut.UpdateAsync(container.Id, new ContainerData(null, "Tools", null)
        { Inventory = new(department.Id, "DP04") });

        moved.Value!.CampId.Should().BeNull();
        moved.Value.DepartmentId.Should().Be(department.Id);
        (await _sut.GetByCampAsync(CampId)).Should().BeEmpty();
        (await _sut.GetAllAsync()).Single().OwnerName.Should().Be("Site");
        await _auditLog.Received().LogAsync(ContainersAuditActions.ContainerUpdated, "Container", container.Id,
            Arg.Is<string>(s => s.Contains("DP04") && s.Contains(CampId.ToString())), Arg.Any<Guid>(), department.Id, "Team");
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task CreateAsync_InvalidOwner_Refuses(bool camp, bool department)
    {
        var data = new ContainerData(camp ? CampId : null, "Kitchen", null)
        { Inventory = new(department ? Guid.NewGuid() : null, null) };

        (await _sut.CreateAsync(data)).ErrorKey.Should().NotBeNull();
        (await _sut.GetAllAsync()).Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GalleryCompletion_ReturnsSavedImagesAfterRequestCancellation(bool update)
    {
        using var request = new CancellationTokenSource();
        var container = update ? await SeedContainerAsync(galleryImages: 1) : null;
        _auditLog.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(),
                Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(async _ => await request.CancelAsync());
        var data = new ContainerData(CampId, "Completed", null, NewImages: FakeImages(1));

        var result = update
            ? await _sut.UpdateAsync(container!.Id, data, request.Token)
            : await _sut.CreateAsync(data, request.Token);

        request.IsCancellationRequested.Should().BeTrue();
        result.ErrorKey.Should().BeNull();
        result.Value!.Images.Should().HaveCount(update ? 2 : 1);
        await using var db = new ContainersDbContext(_containersOptions);
        (await db.Containers.SingleAsync()).Name.Should().Be("Completed");
    }

    [HumansFact]
    public async Task CreateAsync_WithImages_SavesEachUnderContainersPrefix()
    {
        var result = (await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: "Test",
            Description: null,
            NewImages: FakeImages(3)))).Value!;

        result.CampId.Should().Be(CampId);
        result.Images.Should().HaveCount(3);
        result.Images.Select(image => image.SortOrder).Should().BeEquivalentTo([0, 1, 2]);
        result.Images.Should().AllSatisfy(i =>
        {
            i.Url.Should().StartWith($"/uploads/containers/{result.Id}/");
            i.Url.Should().EndWith(".jpg");
        });
        await _fileStorage.Received(3).SaveAsync(
            Arg.Is<string>(k => k.StartsWith($"uploads/containers/{result.Id}/") && k.EndsWith(".jpg")),
            Arg.Any<Stream>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_ImageRuleMessage_CarriesTheImageLimit()
    {
        using var culture = new Base.Extensions.CultureScope("en");
        var refusal = await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: "Test",
            Description: null,
            NewImages: FakeImages(6)));

        refusal.ErrorKey.Should().Be("Containers_Error_TooManyImages");
        Localizer[refusal.ErrorKey!, refusal.ErrorArgs ?? []].Value.Should().Be("A container can have at most 5 images.");
    }

    [HumansFact]
    public async Task CreateAsync_RejectsMoreThanFiveImages()
    {
        var act = async () => await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: "Test",
            Description: null,
            NewImages: FakeImages(6)));

        (await act()).ErrorKey.Should().Be("Containers_Error_TooManyImages");
    }

    [HumansFact]
    public async Task CreateAsync_RejectsAnOverlongImageFilenameBeforeWriting()
    {
        var image = new ContainerImageUpload(
            Stream.Null, "image/jpeg", new string('a', 253) + ".jpg", 1024);

        var act = async () => await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: "Test",
            Description: null,
            NewImages: [image]));

        (await act()).ErrorKey.Should().Be("Containers_Error_ImageFileNameLength");
        await _fileStorage.DidNotReceive().SaveAsync(
            Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_StoresOnlyTheImageBasename()
    {
        var image = new ContainerImageUpload(Stream.Null, "image/jpeg", @"C:\fakepath\gallery.jpg", 1024);

        var result = (await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: "Test",
            Description: null,
            NewImages: [image]))).Value!;

        result.Images.Should().ContainSingle().Which.FileName.Should().Be("gallery.jpg");
    }

    [HumansFact]
    public async Task UpdateAsync_RejectsWhenAddedImagesWouldExceedFive()
    {
        var container = await SeedContainerAsync(galleryImages: 4);

        var act = async () => await _sut.UpdateAsync(container.Id, new ContainerData(
            CampId: container.CampId,
            Name: container.Name,
            Description: null,
            NewImages: FakeImages(2)));

        (await act()).ErrorKey.Should().Be("Containers_Error_TooManyImages");
    }

    [HumansFact]
    public async Task UpdateAsync_CountsTheLegacyImageAgainstTheCap()
    {
        var container = await SeedContainerAsync(legacyImagePath: "uploads/containers/id/main.jpg", galleryImages: 4);

        var act = async () => await _sut.UpdateAsync(container.Id, new ContainerData(
            CampId: container.CampId,
            Name: container.Name,
            Description: null,
            NewImages: FakeImages(1)));

        (await act()).ErrorKey.Should().Be("Containers_Error_TooManyImages");
    }

    [HumansFact]
    public async Task UpdateAsync_RemovingFreesRoomForNewImages()
    {
        var container = await SeedContainerAsync(galleryImages: 5);
        var existing = await _sut.GetByIdAsync(container.Id);

        var updated = (await _sut.UpdateAsync(container.Id, new ContainerData(
            CampId: container.CampId,
            Name: container.Name,
            Description: null,
            NewImages: FakeImages(2),
            RemoveImageIds: [existing!.Images[0].Id, existing.Images[1].Id]))).Value!;

        updated.Images.Should().HaveCount(5);
        updated.Images.Select(i => i.Id).Should().NotContain(existing.Images[0].Id);
    }

    [HumansTheory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task UpdateAsync_UploadFails_KeepsGallery(bool legacy, int failedUpload)
    {
        var container = await SeedContainerAsync(legacy ? "uploads/containers/legacy.jpg" : null, galleryImages: 2);
        var before = await _sut.GetByIdAsync(container.Id);
        var attemptedKeys = new List<string>();
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                attemptedKeys.Add(call.ArgAt<string>(0));
                return attemptedKeys.Count == failedUpload
                    ? Task.FromException(new IOException("Disk full")) : Task.CompletedTask;
            });

        var act = () => _sut.UpdateAsync(container.Id, new ContainerData(container.CampId, "Changed", "New description",
            NewImages: FakeImages(2), RemoveImageIds: [.. before!.Images.Select(i => i.Id)]));

        await act.Should().ThrowAsync<IOException>();
        (await _sut.GetByIdAsync(container.Id)).Should().BeEquivalentTo(before);
        await _fileStorage.Received(failedUpload - 1).DeleteAsync(Arg.Any<string>(), CancellationToken.None);
        foreach (var key in attemptedKeys.Take(failedUpload - 1))
            await _fileStorage.Received(1).DeleteAsync(key, CancellationToken.None);
        await _auditLog.DidNotReceive().LogAsync(ContainersAuditActions.ContainerUpdated, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task CreateAsync_FailedUploadDoesNotLeaveAnUnauditedContainer(int failedUpload, bool cleanupFails)
    {
        var attemptedKeys = new List<string>();
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                attemptedKeys.Add(call.ArgAt<string>(0));
                return attemptedKeys.Count == failedUpload
                    ? Task.FromException(new IOException("Disk full")) : Task.CompletedTask;
            });
        if (cleanupFails)
            _fileStorage.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(call => string.Equals(call.ArgAt<string>(0), attemptedKeys[0], StringComparison.Ordinal)
                    ? Task.FromException(new IOException("File locked")) : Task.CompletedTask);

        var act = () => _sut.CreateAsync(new ContainerData(CampId, "New container", null, NewImages: FakeImages(Math.Max(2, failedUpload))));

        await act.Should().ThrowAsync<IOException>().WithMessage("Disk full");
        await _fileStorage.Received(failedUpload - 1).DeleteAsync(Arg.Any<string>(), CancellationToken.None);
        foreach (var key in attemptedKeys.Take(failedUpload - 1))
            await _fileStorage.Received(1).DeleteAsync(key, CancellationToken.None);
        (await _sut.GetAllAsync()).Should().BeEmpty();
        await _auditLog.DidNotReceive().LogAsync(ContainersAuditActions.ContainerCreated, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MetadataFailure_DeletesOnlyNewFilesConfirmedUnlinked(bool updating, bool afterCommit)
    {
        var existing = updating ? await SeedContainerAsync("uploads/containers/legacy.jpg", galleryImages: 2) : null;
        var before = existing is not null ? await _sut.GetByIdAsync(existing.Id) : null;
        var uploaded = new List<string>();
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call => { uploaded.Add(call.Arg<string>()); return Task.CompletedTask; });
        var failure = new IOException("Metadata save failed");
        var options = new DbContextOptionsBuilder<ContainersDbContext>(_containersOptions)
            .AddInterceptors(new FailImageMetadataSave(afterCommit, failure)).Options;
        var service = new Service(new Repository(new TestDbContextFactory<ContainersDbContext>(options)),
            _fileStorage, _camps, _teams, TestEvents.Settings(), _auditLog, new FakeClock(StartTime), TestContainersCaller.Create(_caller), _logger);
        var data = new ContainerData(CampId, "Changed", "New description", NewImages: FakeImages(2),
            RemoveImageIds: before?.Images.Select(image => image.Id).ToList());

        Func<Task> save = updating
            ? () => service.UpdateAsync(existing!.Id, data)
            : () => service.CreateAsync(data);

        (await save.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
        uploaded.Should().HaveCount(2);
        var saved = await _sut.GetAllAsync();
        var linked = saved.SelectMany(container => container.Images).Select(image => image.Url.TrimStart('/')).ToList();
        await _fileStorage.Received(afterCommit ? before?.Images.Count ?? 0 : 2).DeleteAsync(Arg.Any<string>(), CancellationToken.None);
        foreach (var key in uploaded)
        {
            if (afterCommit) linked.Should().Contain(key);
            else
            {
                linked.Should().NotContain(key);
                await _fileStorage.Received(1).DeleteAsync(key, CancellationToken.None);
            }
        }
        foreach (var image in before?.Images ?? [])
        {
            if (afterCommit) await _fileStorage.Received(1).DeleteAsync(image.Url.TrimStart('/'), CancellationToken.None);
            else await _fileStorage.DidNotReceive().DeleteAsync(image.Url.TrimStart('/'), Arg.Any<CancellationToken>());
        }
        if (!afterCommit && updating) saved.Should().ContainSingle().Which.Should().BeEquivalentTo(before);
        else if (!afterCommit) saved.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImageWrite_MetadataUnverifiable_KeepsNewFiles(bool placement)
    {
        var id = Guid.NewGuid();
        var failure = new IOException("Metadata write failed");
        var repo = Substitute.For<IContainerRepository>();
        repo.AddAsync(Arg.Any<Container>(), Arg.Any<IReadOnlyCollection<ContainerImage>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(failure);
        repo.GetImagesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("Verification unavailable"));
        repo.GetPlacementAsync(id, TestEvents.Key, Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromResult<ContainerPlacement?>(new ContainerPlacement { ContainerId = id, Year = 2026 }),
            _ => Task.FromException<ContainerPlacement?>(new IOException("Verification unavailable")));
        repo.UpsertPlacementAsync(Arg.Any<ContainerPlacement>(), Arg.Any<CancellationToken>()).ThrowsAsync(failure);
        repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(new Container { Id = id, CampId = CampId, Name = "Container" });
        var service = new Service(repo, _fileStorage, _camps, _teams, TestEvents.Settings(), _auditLog, new FakeClock(StartTime), TestContainersCaller.Create(_caller), _logger);

        Func<Task> save = placement
            ? () => service.UpdatePlacementNotesAsync(id, TestEvents.Event.Id, null, FakeImage(), false)
            : () => service.CreateAsync(new ContainerData(CampId, "New", null, NewImages: FakeImages(2)));

        (await save.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
        await _fileStorage.Received(placement ? 1 : 2).SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>());
        await _fileStorage.DidNotReceiveWithAnyArgs().DeleteAsync(default!);
    }

    internal sealed class FailImageMetadataSave(bool afterCommit, Exception failure) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            => afterCommit ? base.SavingChangesAsync(eventData, result, cancellationToken) : throw failure;

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
            => throw failure;
    }

    [HumansFact]
    public async Task UpdateAsync_CleanupFails_KeepsCommittedGallery()
    {
        var container = await SeedContainerAsync("uploads/containers/legacy.jpg", galleryImages: 2);
        var before = await _sut.GetByIdAsync(container.Id);
        var paths = before!.Images.Select(i => i.Url.TrimStart('/')).ToList();
        _fileStorage.DeleteAsync(paths[1], Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("File locked"));

        var updated = (await _sut.UpdateAsync(container.Id, new ContainerData(container.CampId, "Changed", "New description",
            NewImages: FakeImages(1), RemoveImageIds: [.. before.Images.Select(i => i.Id)]))).Value!;

        updated.Name.Should().Be("Changed");
        updated.Images.Should().ContainSingle();
        updated.Images.Select(i => i.Id).Should().NotIntersectWith(before.Images.Select(i => i.Id));
        (await _sut.GetByIdAsync(container.Id)).Should().BeEquivalentTo(updated);
        foreach (var path in paths)
            await _fileStorage.Received(1).DeleteAsync(path, CancellationToken.None);
        await _auditLog.Received(1).LogAsync(ContainersAuditActions.ContainerUpdated, Arg.Any<string>(), container.Id,
            Arg.Any<string>(), Arg.Any<Guid>(), container.CampId, Arg.Any<string?>());
    }

    [HumansFact]
    public async Task UpdateAsync_RemoveOneImage_DeletesItsFile()
    {
        var container = await SeedContainerAsync(galleryImages: 3);
        var existing = await _sut.GetByIdAsync(container.Id);
        var doomed = existing!.Images[1];

        var updated = (await _sut.UpdateAsync(container.Id, new ContainerData(
            CampId: container.CampId,
            Name: container.Name,
            Description: null,
            RemoveImageIds: [doomed.Id]))).Value!;

        await _fileStorage.Received(1).DeleteAsync(
            doomed.Url.TrimStart('/'), Arg.Any<CancellationToken>());
        updated.Images.Should().HaveCount(2);
        updated.Images.Select(i => i.Id).Should().NotContain(doomed.Id);
    }

    [HumansFact]
    public async Task GetByIdAsync_LegacyImage_KeepsGalleryPositions()
    {
        var container = await SeedContainerAsync(
            legacyImagePath: "uploads/containers/id/main.jpg", galleryImages: 2);

        var dto = await _sut.GetByIdAsync(container.Id);

        dto!.Images.Should().HaveCount(3);
        var legacy = dto.Images.Should().ContainSingle(image => image.Id == Guid.Empty).Which;
        legacy.Url.Should().Be("/uploads/containers/id/main.jpg");
        legacy.SortOrder.Should().Be(int.MinValue);
        dto.Images.Where(image => image.Id != Guid.Empty).Select(image => image.SortOrder)
            .Should().BeEquivalentTo([0, 1]);
    }

    [HumansFact]
    public async Task UpdateAsync_RemovingGuidEmpty_ClearsTheLegacyImage()
    {
        var container = await SeedContainerAsync(legacyImagePath: "uploads/containers/id/main-guid.jpg");

        var updated = (await _sut.UpdateAsync(container.Id, new ContainerData(
            CampId: container.CampId,
            Name: container.Name,
            Description: null,
            RemoveImageIds: [Guid.Empty]))).Value!;

        await _fileStorage.Received(1).DeleteAsync("uploads/containers/id/main-guid.jpg", Arg.Any<CancellationToken>());
        updated.Images.Should().BeEmpty();
    }

    private static readonly Dictionary<string, Func<Service, Guid, Guid, Task>> ImageWriteOperations = new(StringComparer.Ordinal)
    {
        ["update"] = (service, containerId, imageId) =>
            service.UpdateAsync(containerId, new ContainerData(CampId, "Updated", null, FakeImages(1), [Guid.Empty, imageId])),
        ["delete"] = (service, containerId, _) => service.DeleteAsync(containerId),
        ["replace-placement"] = (service, containerId, _) =>
            service.UpdatePlacementNotesAsync(containerId, TestEvents.Event.Id, "Updated", FakeImages(1)[0], false),
        ["remove-placement"] = (service, containerId, _) =>
            service.UpdatePlacementNotesAsync(containerId, TestEvents.Event.Id, "Updated", null, true),
    };

    [HumansTheory]
    [InlineData("update", "before")]
    [InlineData("update", "after")]
    [InlineData("update", "audit")]
    [InlineData("update", "verification")]
    [InlineData("delete", "before")]
    [InlineData("delete", "after")]
    [InlineData("delete", "audit")]
    [InlineData("delete", "verification")]
    [InlineData("remove-placement", "before")]
    [InlineData("remove-placement", "after")]
    [InlineData("remove-placement", "audit")]
    [InlineData("remove-placement", "verification")]
    [InlineData("replace-placement", "before")]
    [InlineData("replace-placement", "after")]
    [InlineData("replace-placement", "audit")]
    [InlineData("replace-placement", "verification")]
    public async Task ImageWrite_Fails_CleansOnlyUnreferencedFiles(string operation, string failureStage)
    {
        var container = await SeedContainerAsync("uploads/containers/legacy.jpg", galleryImages: 2);
        var other = await SeedContainerAsync();
        var images = await new Repository(new TestDbContextFactory<ContainersDbContext>(_containersOptions)).GetImagesAsync([container.Id]);
        await using (var seed = new ContainersDbContext(_containersOptions))
        {
            foreach (var year in new[] { 2025, 2026 })
                seed.ContainerPlacements.Add(new ContainerPlacement
                {
                    ContainerId = container.Id,
                    Year = year,
                    EventSettingsId = year == TestEvents.Event.Year ? TestEvents.Event.Id : null,
                    PlacementImageStoragePath = $"uploads/containers/placement-{year}.jpg",
                });
            seed.ContainerPlacements.Add(new ContainerPlacement
            {
                ContainerId = other.Id,
                Year = 2026,
                EventSettingsId = TestEvents.Event.Id,
                PlacementImageStoragePath = "uploads/containers/other.jpg",
            });
            await seed.SaveChangesAsync();
        }
        var files = images.Select(image => image.StoragePath).Concat(
        [
            container.ImageStoragePath!, "uploads/containers/placement-2025.jpg", "uploads/containers/placement-2026.jpg", "uploads/containers/other.jpg",
        ]).ToHashSet(StringComparer.Ordinal);
        var originalFiles = files.ToList();
        var uploads = new List<string>();
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            files.Add(call.Arg<string>()); uploads.Add(call.Arg<string>()); return Task.CompletedTask;
        });
        _fileStorage.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            files.Remove(call.Arg<string>()); return Task.CompletedTask;
        });
        var failure = new IOException("Image mutation failed");
        var options = new DbContextOptionsBuilder<ContainersDbContext>(_containersOptions);
        if (failureStage is "before" or "after" or "verification")
            options.AddInterceptors(new FailImageMetadataSave(!string.Equals(failureStage, "before", StringComparison.Ordinal), failure));
        var inner = new Repository(new TestDbContextFactory<ContainersDbContext>(options.Options));
        var repo = Substitute.For<IContainerRepository>();
        var containerReads = 0;
        var galleryReads = 0;
        var placementReads = 0;
        repo.GetByIdAsync(container.Id, Arg.Any<CancellationToken>()).Returns(call =>
            ++containerReads > 1 && string.Equals(failureStage, "verification", StringComparison.Ordinal)
                ? Task.FromException<Container?>(new IOException("Verification unavailable"))
                : inner.GetByIdAsync(container.Id, call.Arg<CancellationToken>()));
        repo.GetImagesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(call =>
            ++galleryReads > 1 && string.Equals(failureStage, "verification", StringComparison.Ordinal)
                ? Task.FromException<IReadOnlyList<ContainerImage>>(new IOException("Verification unavailable"))
                : inner.GetImagesAsync(call.Arg<IReadOnlyCollection<Guid>>(), call.Arg<CancellationToken>()));
        repo.GetPlacementAsync(container.Id, TestEvents.Key, Arg.Any<CancellationToken>()).Returns(call =>
            ++placementReads > 1 && string.Equals(failureStage, "verification", StringComparison.Ordinal)
                ? Task.FromException<ContainerPlacement?>(new IOException("Verification unavailable"))
                : inner.GetPlacementAsync(container.Id, TestEvents.Key, call.Arg<CancellationToken>()));
        repo.GetPlacementsAsync(Arg.Any<PlacementEventKey?>(), Arg.Any<CancellationToken>()).Returns(call =>
            inner.GetPlacementsAsync(call.Arg<PlacementEventKey?>(), call.Arg<CancellationToken>()));
        repo.UpdateAsync(Arg.Any<Container>(), Arg.Any<IReadOnlyCollection<ContainerImage>>(), Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => inner.UpdateAsync(call.Arg<Container>(), call.Arg<IReadOnlyCollection<ContainerImage>>(), call.Arg<IReadOnlyCollection<Guid>>(), call.Arg<CancellationToken>()));
        repo.DeleteAsync(container.Id, Arg.Any<CancellationToken>()).Returns(call => inner.DeleteAsync(container.Id, call.Arg<CancellationToken>()));
        repo.UpsertPlacementAsync(Arg.Any<ContainerPlacement>(), Arg.Any<CancellationToken>()).Returns(call => inner.UpsertPlacementAsync(call.Arg<ContainerPlacement>(), call.Arg<CancellationToken>()));
        if (string.Equals(failureStage, "audit", StringComparison.Ordinal))
            _auditLog.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
                Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>()).Returns(Task.FromException(failure));
        var service = new Service(repo, _fileStorage, _camps, _teams, TestEvents.Settings(), _auditLog, new FakeClock(StartTime), TestContainersCaller.Create(_caller), _logger);

        Func<Task> action = () => ImageWriteOperations[operation](service, container.Id, images[0].Id);
        (await action.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);

        await using var verify = new ContainersDbContext(_containersOptions);
        var references = (await verify.Containers.ToListAsync()).Select(c => c.ImageStoragePath)
            .Concat((await verify.ContainerImages.ToListAsync()).Select(i => i.StoragePath))
            .Concat((await verify.ContainerPlacements.ToListAsync()).Select(p => p.PlacementImageStoragePath))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (string.Equals(failureStage, "verification", StringComparison.Ordinal))
            files.Should().BeEquivalentTo(originalFiles.Concat(uploads));
        else
            files.Should().BeEquivalentTo(references);
        files.Should().Contain("uploads/containers/other.jpg");
    }

    [HumansFact]
    public async Task DeleteAsync_DatabaseDeleteFails_KeepsImageFiles()
    {
        var container = await SeedContainerAsync(legacyImagePath: "uploads/containers/legacy.jpg");
        var repo = Substitute.For<IContainerRepository>();
        repo.GetByIdAsync(container.Id, Arg.Any<CancellationToken>()).Returns(container);
        repo.GetImagesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns([]);
        repo.GetPlacementsAsync(null, Arg.Any<CancellationToken>()).Returns([]);
        var original = new IOException("Database delete failed");
        repo.DeleteAsync(container.Id, Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<string>>(original));
        var service = new Service(repo, _fileStorage, Substitute.For<ICampService>(), Substitute.For<ITeamService>(), TestEvents.Settings(), _auditLog, new FakeClock(StartTime), TestContainersCaller.Create(_caller), _logger);

        var act = () => service.DeleteAsync(container.Id);

        var thrown = await act.Should().ThrowAsync<IOException>();
        thrown.Which.Should().BeSameAs(original);
        await _fileStorage.DidNotReceiveWithAnyArgs().DeleteAsync(default!);
    }

    [HumansFact]
    public async Task DeleteAsync_CleanupFails_StillCommitsWithAudit()
    {
        var container = await SeedContainerAsync(legacyImagePath: "uploads/containers/legacy.jpg", galleryImages: 2);
        var placementPath = $"uploads/containers/{container.Id}/placement.jpg";
        await using (var db = new ContainersDbContext(_containersOptions))
        {
            db.ContainerPlacements.Add(new ContainerPlacement
            {
                ContainerId = container.Id,
                Year = 2026,
                PlacementImageStoragePath = placementPath,
                CreatedAt = StartTime,
                UpdatedAt = StartTime,
            });
            await db.SaveChangesAsync();
        }
        var actorId = Guid.NewGuid();
        var metadataDeletedBeforeCleanup = false;
        var auditedBeforeCleanup = false;
        var cleanupFailure = new IOException("Image file cannot be deleted");
        _fileStorage.DeleteAsync($"uploads/containers/{container.Id}/seed-0.jpg", Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await using var db = new ContainersDbContext(_containersOptions);
                metadataDeletedBeforeCleanup = await db.Containers.CountAsync() == 0
                    && await db.ContainerPlacements.CountAsync() == 0;
                auditedBeforeCleanup = _auditLog.ReceivedCalls().Any(call =>
                    call.GetArguments()[0] is AuditActionDefinition action && action == ContainersAuditActions.ContainerDeleted);
                await Task.FromException(cleanupFailure);
            });

        var act = () => _sut.As(_caller, actorId).DeleteAsync(container.Id);

        await act.Should().NotThrowAsync();
        await using var ctx = new ContainersDbContext(_containersOptions);
        (await ctx.Containers.CountAsync()).Should().Be(0);
        (await ctx.ContainerImages.CountAsync()).Should().Be(0);
        metadataDeletedBeforeCleanup.Should().BeTrue();
        auditedBeforeCleanup.Should().BeTrue();
        await _auditLog.Received(1).LogAsync(ContainersAuditActions.ContainerDeleted, ContainersAuditSubjectTypes.Container, container.Id,
            Arg.Any<string>(), actorId, CampId, ContainersAuditSubjectTypes.Camp);
        _logger.ReceivedCalls().Where(call =>
            call.GetArguments()[0] is Microsoft.Extensions.Logging.LogLevel level && level == Microsoft.Extensions.Logging.LogLevel.Error
            && ReferenceEquals(call.GetArguments()[3], cleanupFailure)).Should().ContainSingle();
        await _fileStorage.Received(1).DeleteAsync("uploads/containers/legacy.jpg", Arg.Any<CancellationToken>());
        await _fileStorage.Received(1).DeleteAsync(placementPath, CancellationToken.None);
        for (var i = 0; i < 2; i++)
            await _fileStorage.Received(1).DeleteAsync($"uploads/containers/{container.Id}/seed-{i}.jpg", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DeleteAsync_RemovesAllOwnedImageFilesAcrossPlacementYears()
    {
        var container = await SeedContainerAsync(
            legacyImagePath: "uploads/containers/id/main.jpg", galleryImages: 2);

        var other = await SeedContainerAsync();
        await using (var db = new ContainersDbContext(_containersOptions))
        {
            foreach (var year in new[] { 2025, 2026 })
                db.ContainerPlacements.Add(new ContainerPlacement
                {
                    ContainerId = container.Id,
                    Year = year,
                    PlacementImageStoragePath = $"uploads/containers/{container.Id}/placement-{year}.jpg",
                    CreatedAt = StartTime,
                    UpdatedAt = StartTime,
                });
            db.ContainerPlacements.Add(new ContainerPlacement
            {
                ContainerId = other.Id,
                Year = 2026,
                PlacementImageStoragePath = $"uploads/containers/{other.Id}/placement.jpg",
                CreatedAt = StartTime,
                UpdatedAt = StartTime,
            });
            await db.SaveChangesAsync();
        }

        await _sut.DeleteAsync(container.Id);

        await _fileStorage.Received(1).DeleteAsync("uploads/containers/id/main.jpg", Arg.Any<CancellationToken>());
        await _fileStorage.Received(1).DeleteAsync(
            $"uploads/containers/{container.Id}/seed-0.jpg", Arg.Any<CancellationToken>());
        await _fileStorage.Received(1).DeleteAsync(
            $"uploads/containers/{container.Id}/seed-1.jpg", Arg.Any<CancellationToken>());
        foreach (var year in new[] { 2025, 2026 })
            await _fileStorage.Received(1).DeleteAsync(
                $"uploads/containers/{container.Id}/placement-{year}.jpg", CancellationToken.None);
        await _fileStorage.DidNotReceive().DeleteAsync(
            $"uploads/containers/{other.Id}/placement.jpg", Arg.Any<CancellationToken>());
        await using var saved = new ContainersDbContext(_containersOptions);
        (await saved.ContainerPlacements.ToListAsync())
            .Should().ContainSingle().Which.ContainerId.Should().Be(other.Id);
    }

    [HumansTheory]
    [InlineData("Dollar $ name")]
    [InlineData("<script>")]
    [InlineData("a > b")]
    public async Task CreateAsync_RejectsNameWithTokenSignificantCharacters(string name)
    {
        var act = async () => await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: name,
            Description: null));

        (await act()).ErrorKey.Should().Be("Containers_Error_InvalidName");
    }

    [HumansFact]
    public async Task CreateAsync_RejectsImageWithUnsupportedExtension()
    {
        var act = async () => await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: "Bad",
            Description: null,
            NewImages: [new(Stream.Null, "image/jpeg", "trojan.html", 1024)]));

        (await act()).ErrorKey.Should().Be("Containers_Error_ImageExtension");
    }

    [HumansFact]
    public async Task CreateAsync_NonImageContentType_IsRejected()
    {
        var act = async () => await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: "Bad",
            Description: null,
            NewImages: [new(Stream.Null, "text/html", "page.png", 1024)]));

        (await act()).ErrorKey.Should().Be("Containers_Error_ImageType");
        await _fileStorage.DidNotReceive().SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_RejectsImageOver10MB()
    {
        var act = async () => await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: "Big",
            Description: null,
            NewImages: [new(Stream.Null, "image/jpeg", "big.jpg", 10 * 1024 * 1024 + 1)]));

        (await act()).ErrorKey.Should().Be("Containers_Error_ImageTooLarge");
        await _fileStorage.DidNotReceive().SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_ValidatesEveryImage_NotJustTheFirst()
    {
        var act = async () => await _sut.CreateAsync(data: new ContainerData(
            CampId: CampId,
            Name: "Bad",
            Description: null,
            NewImages: [FakeImage(), new(Stream.Null, "image/gif", "anim.gif", 1024)]));

        (await act()).ErrorKey.Should().Be("Containers_Error_ImageType");
    }
}
