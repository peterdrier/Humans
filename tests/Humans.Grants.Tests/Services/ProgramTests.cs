using AwesomeAssertions;
using Humans.Users.Contracts;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Grants.Data;
using Humans.Grants.Domain;
using Humans.Grants.Services;
using Humans.Grants.Tests.Infrastructure;
using Humans.Settings.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NodaTime;
using NSubstitute;

namespace Humans.Grants.Tests.Services;

/// <summary>Creating and editing programs: validation, managers, audit.</summary>
public sealed class ProgramTests : GrantsTestHarness
{
    private static ProgramSave Save(
        string name = "Build crew 2027", GrantIssuer issuedBy = GrantIssuer.Managers, string? sourceKey = null,
        params Guid[] managers) =>
        new(name, "a ticket at the build-crew price", null, Event2027.Id, issuedBy, sourceKey, null,
            GrantProgramStatus.Open, managers);

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ProgramSave_RefusesUnavailableManagersWithoutPersistingAnything(bool update)
    {
        var actor = SeedUser();
        var current = SeedUser();
        var valid = SeedUser();
        var unavailable = SeedUser();
        Users.GetUserInfoAsync(unavailable, Arg.Any<CancellationToken>())
            .Returns((UserInfo?)null);
        var program = update ? await SeedProgramAsync(managers: current) : null;
        var save = Save("Changed", managers: [valid, unavailable]);

        ActAs(actor);
        var result = update
            ? await NewService().UpdateProgramAsync(program!.Id, save)
            : await NewService().CreateProgramAsync(save);

        result.Refusal.Should().NotBeNull();
        await using var db = OpenContext();
        var stored = await db.Programs.Include(p => p.Managers).ToListAsync();
        if (update)
        {
            var unchanged = stored.Should().ContainSingle().Which;
            unchanged.Name.Should().Be(program!.Name);
            unchanged.Managers.Select(m => m.UserId).Should().Equal(current);
        }
        else
            stored.Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ProgramSave_DuplicateManagers_AreDeduplicated(bool update)
    {
        var actor = SeedUser();
        var archived = Guid.NewGuid();
        var survivor = SeedUser(mergedIds: [archived]);
        AliasMergedId(archived, survivor);
        var program = update ? await SeedProgramAsync() : null;
        var save = Save(managers: [archived, survivor]);

        ActAs(actor);
        var result = update
            ? await NewService().UpdateProgramAsync(program!.Id, save)
            : await NewService().CreateProgramAsync(save);

        result.Refusal.Should().BeNull();
        await using var db = OpenContext();
        var stored = await db.Programs.Include(p => p.Managers).SingleAsync();
        stored.Managers.Select(m => m.UserId).Should().Equal(survivor);
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantProgramManagerAdded,
            GrantsAuditSubjectTypes.Program, stored.Id, Arg.Any<string>(), actor, survivor, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task ProgramWrites_Manager_AreDenied()
    {
        var manager = SeedUser("Manager");
        var program = await SeedProgramAsync(managers: manager);
        ActAs(manager, admin: false);
        var service = NewService();

        await FluentActions.Awaiting(() => service.CreateProgramAsync(Save()))
            .Should().ThrowAsync<AccessDeniedException>();
        await FluentActions.Awaiting(() => service.UpdateProgramAsync(program.Id, Save("Renamed")))
            .Should().ThrowAsync<AccessDeniedException>();
        await using var db = OpenContext();
        (await db.Programs.SingleAsync()).Name.Should().Be(program.Name);
    }

    [HumansFact]
    public async Task Create_WithManagers_StoresBoth()
    {
        var actor = SeedUser("Board");
        var manager = SeedUser("Manager");

        ActAs(actor);
        var result = await NewService().CreateProgramAsync(Save(managers: manager));

        result.Refusal.Should().BeNull();
        await using var db = OpenContext();
        var program = await db.Programs.Include(p => p.Managers).SingleAsync();
        program.Id.Should().Be(result.Value);
        program.Managers.Select(m => m.UserId).Should().Equal(manager);
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantProgramCreated, GrantsAuditSubjectTypes.Program, program.Id,
            Arg.Any<string>(), actor, Arg.Any<Guid?>(), Arg.Any<string?>());
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantProgramManagerAdded, GrantsAuditSubjectTypes.Program, program.Id,
            Arg.Any<string>(), actor, manager, AuditSubjectTypes.User);
    }

    [HumansTheory]
    [Xunit.InlineData("", false, null)]
    [Xunit.InlineData("Name", true, null)]
    [Xunit.InlineData("Name", true, "  ")]
    public async Task Create_RefusesMissingNameOrSourceKey(string name, bool fromSource, string? sourceKey)
    {
        var issuer = fromSource ? GrantIssuer.Source : GrantIssuer.Managers;
        ActAs(SeedUser());
        var result = await NewService().CreateProgramAsync(Save(name, issuer, sourceKey));

        result.Refusal.Should().NotBeNull();
        await using var db = OpenContext();
        (await db.Programs.CountAsync()).Should().Be(0);
    }

    [HumansTheory]
    [Xunit.InlineData(2, 0)]
    [Xunit.InlineData(0, 2)]
    public async Task CreateAndUpdate_RefuseUndefinedIssuerOrStatus(int issuer, int status)
    {
        var save = Save() with { IssuedBy = (GrantIssuer)issuer, Status = (GrantProgramStatus)status };
        var program = await SeedProgramAsync();
        var service = NewService();

        ActAs(SeedUser());
        (await service.CreateProgramAsync(save)).Refusal.Should().NotBeNull();
        ActAs(SeedUser());
        (await service.UpdateProgramAsync(program.Id, save)).Refusal.Should().NotBeNull();

        await using var db = OpenContext();
        var stored = await db.Programs.SingleAsync();
        stored.IssuedBy.Should().Be(GrantIssuer.Managers);
        stored.Status.Should().Be(GrantProgramStatus.Open);
    }

    [HumansFact]
    public async Task Create_ManagersProgram_DropsAnySourceKey()
    {
        ActAs(SeedUser());
        var result = await NewService().CreateProgramAsync(Save(sourceKey: "low-income"));

        await using var db = OpenContext();
        (await db.Programs.SingleAsync(p => p.Id == result.Value)).SourceKey.Should().BeNull();
    }

    [HumansFact]
    public async Task Update_ManagersSwapped_AuditsEach()
    {
        var actor = SeedUser("Board");
        var oldManager = SeedUser("Old");
        var newManager = SeedUser("New");
        var program = await SeedProgramAsync(managers: oldManager);

        ActAs(actor);
        var result = await NewService().UpdateProgramAsync(program.Id, Save("Renamed", managers: newManager));

        result.Refusal.Should().BeNull();
        await using var db = OpenContext();
        var saved = await db.Programs.Include(p => p.Managers).SingleAsync();
        saved.Name.Should().Be("Renamed");
        saved.Managers.Select(m => m.UserId).Should().Equal(newManager);
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantProgramEdited, GrantsAuditSubjectTypes.Program, program.Id,
            Arg.Is<string>(s => s.Contains("Renamed")), actor, Arg.Any<Guid?>(), Arg.Any<string?>());
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantProgramManagerAdded, GrantsAuditSubjectTypes.Program, program.Id,
            Arg.Any<string>(), actor, newManager, AuditSubjectTypes.User);
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantProgramManagerRemoved, GrantsAuditSubjectTypes.Program, program.Id,
            Arg.Any<string>(), actor, oldManager, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task Update_ManagerSaveFails_CommitsNothing()
    {
        var actor = SeedUser("Board");
        var oldManager = SeedUser("Old");
        var newManager = SeedUser("New");
        var program = await SeedProgramAsync(managers: oldManager);
        var options = new DbContextOptionsBuilder<GrantsDbContext>(
                (DbContextOptions<GrantsDbContext>)Db.GetService<IDbContextOptions>())
            .AddInterceptors(new FailManagerSave())
            .Options;
        var service = new GrantService(
            FixedOrgTimeZone.Madrid, new GrantRepository(new TestDbContextFactory<GrantsDbContext>(options)),
            Users, Notifications, Email, EmailFactory, AuditLog, Settings, NewCaller(), Clock, Logger);

        ActAs(actor);
        Func<Task> update = () => service.UpdateProgramAsync(
            program.Id, Save("Renamed", managers: newManager));

        await update.Should().ThrowAsync<IOException>();
        await using var db = OpenContext();
        var saved = await db.Programs.Include(p => p.Managers).SingleAsync();
        saved.Name.Should().Be(program.Name);
        saved.Managers.Select(m => m.UserId).Should().Equal(oldManager);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    private sealed class FailManagerSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<GrantProgramManager>()
                .Any(e => e.State is EntityState.Added or EntityState.Deleted))
                throw new IOException("Manager persistence failed.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [HumansFact]
    public async Task Create_SourceKeyAlreadyOpen_IsRefused()
    {
        var actor = SeedUser("Admin");
        await SeedProgramAsync(GrantIssuer.Source, "low-income");
        var closed = await SeedProgramAsync(GrantIssuer.Source, "low-income", status: GrantProgramStatus.Closed, name: "Old");
        var service = NewService();

        ActAs(actor);
        (await service.CreateProgramAsync(Save("Second", GrantIssuer.Source, "low-income"))).Refusal
            .Should().Contain("already the open program");
        (await service.UpdateProgramAsync(closed.Id, Save("Old", GrantIssuer.Source, "low-income"))).Refusal
            .Should().Contain("already the open program");
        (await service.CreateProgramAsync(Save("Other key", GrantIssuer.Source, "workers"))).Refusal
            .Should().BeNull();
    }

    [HumansFact]
    public async Task Summaries_SourceProgram_CarriesItsFacts()
    {
        var open = await SeedProgramAsync(GrantIssuer.Source, "young-adult");
        var closed = await SeedProgramAsync(GrantIssuer.Source, "young-adult", status: GrantProgramStatus.Closed, name: "Old");

        var summaries = await NewService().GetProgramSummariesAsync();

        summaries.Should().ContainEquivalentOf(new { ProgramId = open.Id, SourceKey = "young-adult", EventSettingsId = (Guid?)Event2027.Id, IsOpen = true });
        summaries.Should().ContainEquivalentOf(new { ProgramId = closed.Id, IsOpen = false });
    }

    [HumansFact]
    public async Task Create_TakesTheYearFromTheChosenEvent()
    {
        ActAs(SeedUser());
        var result = await NewService().CreateProgramAsync(Save());

        await using var db = OpenContext();
        var program = await db.Programs.SingleAsync(p => p.Id == result.Value);
        program.EventSettingsId.Should().Be(Event2027.Id);
        program.Year.Should().Be(2027);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Create_RefusesAnUnknownOrDeletedEvent(bool deleted)
    {
        var withdrawn = BurnFixtures.Burn(eventName: "Withdrawn", year: 2028) with { Status = EventSettingsStatus.Deleted };
        Settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([Event2027, withdrawn]);

        ActAs(SeedUser());
        var result = await NewService().CreateProgramAsync(
            Save() with { EventSettingsId = deleted ? withdrawn.Id : Guid.NewGuid() });

        result.Refusal.Should().Be("Pick an event.");
        await using var db = OpenContext();
        (await db.Programs.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task Update_NewEvent_MovesProgram()
    {
        var autumn = BurnFixtures.Burn(eventName: "Autumn 2027", year: 2027, gateOpeningDate: new LocalDate(2027, 10, 1));
        Settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([Event2027, autumn]);
        var program = await SeedProgramAsync();
        var actor = SeedUser();

        ActAs(actor);
        (await NewService().UpdateProgramAsync(program.Id, Save() with { EventSettingsId = autumn.Id }))
            .Refusal.Should().BeNull();

        await using var db = OpenContext();
        (await db.Programs.SingleAsync()).EventSettingsId.Should().Be(autumn.Id);
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantProgramEdited, GrantsAuditSubjectTypes.Program, program.Id,
            Arg.Is<string>(d => d.Contains("event Nowhere 2027 → Autumn 2027")), actor, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Program_NoEvent_InfersNone()
    {
        var autumn = BurnFixtures.Burn(eventName: "Autumn 2027", year: 2027, gateOpeningDate: new LocalDate(2027, 10, 1));
        Settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([autumn, Event2027]);
        var program = await SeedProgramAsync();
        (await Db.Programs.SingleAsync()).EventSettingsId = null;
        await Db.SaveChangesAsync();
        var service = NewService();

        var info = (await service.GetProgramAsync(program.Id))!;
        info.EventSettingsId.Should().BeNull();
        info.EventName.Should().Be("2027");
        info.Year.Should().Be(2027);

        await using var db = OpenContext();
        (await db.Programs.SingleAsync()).EventSettingsId.Should().BeNull();
    }

    [HumansFact]
    public async Task Update_MoveBetweenSameNameEvents_IsAudited()
    {
        var twin = BurnFixtures.Burn(eventName: Event2027.EventName, year: 2027, gateOpeningDate: new LocalDate(2027, 10, 1));
        Settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([Event2027, twin]);
        var program = await SeedProgramAsync();
        var actor = SeedUser();

        ActAs(actor);
        await NewService().UpdateProgramAsync(program.Id, Save() with { EventSettingsId = twin.Id });

        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantProgramEdited, GrantsAuditSubjectTypes.Program, program.Id,
            Arg.Any<string>(), actor, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Year_EventMoves_FollowsEvent()
    {
        var program = await SeedProgramAsync();
        var moved = Event2027 with { Year = 2028, GateOpeningDate = new LocalDate(2028, 1, 5) };
        Settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([moved]);

        (await NewService().GetProgramAsync(program.Id))!.Year.Should().Be(2028);
    }
}
