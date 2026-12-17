using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Humans.Debug.Controllers;
using Humans.Debug.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Debug.Tests;

/// <summary>
/// The Backfills host: <c>/Debug/Backfills</c> lists and applies every section's
/// backfills (admin-only, audited, idempotent), and <c>/api/backfills</c> publishes their
/// progress anonymously — counts only, never row data.
/// </summary>
public class BackfillsTests
{
    private const string Key = "fake.copy";
    private const string PendingEmail = "pending-member@example.org";

    private readonly List<string> _pending = [PendingEmail, "second@example.org"];
    private readonly FakeBackfills _backfills;
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly IServiceProvider _services;
    private readonly Guid _actorId = Guid.NewGuid();

    public BackfillsTests()
    {
        _backfills = new FakeBackfills(_pending);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_audit);
        services.AddSingleton<ISectionBackfills>(_backfills);
        services.AddScoped<BackfillService>();
        _services = services.BuildServiceProvider().CreateScope().ServiceProvider;
    }

    private BackfillService Service => _services.GetRequiredService<BackfillService>();

    [HumansFact]
    public async Task Reports_CarryEveryPendingRow()
    {
        var report = (await Service.GetReportsAsync()).Should().ContainSingle().Subject;

        report.Backfill.Key.Should().Be(Key);
        report.Status.Pending.Should().Be(2);
        report.Status.Done.Should().BeFalse();
        report.Status.PendingRows.Select(r => r[0]).Should().Equal(PendingEmail, "second@example.org");
    }

    [HumansFact]
    public async Task Apply_KnownKey_RunsWithAudit()
    {
        var rows = await Service.ApplyAsync(Key, _actorId);

        rows.Should().Be(2);
        _backfills.LastActor.Should().Be(_actorId);
        await _audit.Received(1).LogAsync(
            DebugAuditActions.BackfillApplied, "DataMigration", Guid.Empty,
            Arg.Is<string>(s => s.Contains(Key) && s.Contains("2 row(s)")),
            _actorId);
    }

    [HumansFact]
    public void All_RetiredHandover_LeavesTheScreen()
    {
        var open = new Handover("fake.open", "Fake", "Open", "Nothing", "select 1", [], [], []);
        var handovers = Substitute.For<ISectionHandovers>();
        handovers.Handovers().Returns([open, open with { Key = "fake.retired", Retired = true }]);
        var service = new BackfillService(
            [_backfills], [handovers], _services, _audit, NullLogger<BackfillService>.Instance);

        service.All().Select(m => m.Key).Should().Equal(Key, "fake.open");
    }

    [HumansFact]
    public async Task Apply_SecondTime_FindsNothingPending()
    {
        await Service.ApplyAsync(Key, _actorId);

        (await Service.ApplyAsync(Key, _actorId)).Should().Be(0);
        (await Service.GetReportsAsync()).Single().Status.Done.Should().BeTrue();
    }

    [HumansFact]
    public async Task Apply_UnknownKey_RunsNothing()
    {
        (await Service.ApplyAsync("nope.missing", _actorId)).Should().BeNull();

        _backfills.ApplyCalls.Should().Be(0);
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Screen_ListsReports()
    {
        var original = _backfills.Backfills().Single();
        _backfills.Additional = [original with { Key = "zz.alpha", Section = "Alpha" }, original with { Key = "aa.fake" }];
        var result = await Controller(_actorId).Index();

        var reports = result.Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeAssignableTo<IReadOnlyList<BackfillReport>>().Which;
        reports.Select(report => report.Backfill.Key).Should().Equal("zz.alpha", "aa.fake", Key);
        reports.Should().ContainSingle(r => string.Equals(r.Backfill.Key, Key, StringComparison.Ordinal) && r.Status.Pending == 2);
    }

    [HumansFact]
    public async Task Apply_NoActor_IsRefused()
    {
        (await Controller(actorId: null).Apply(Key)).Should().BeOfType<UnauthorizedResult>();

        _backfills.ApplyCalls.Should().Be(0);
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Apply_UnknownKey_IsNotFound()
    {
        (await Controller(_actorId).Apply("nope.missing")).Should().BeOfType<NotFoundResult>();
    }

    [HumansFact]
    public async Task Apply_Success_RedirectsToBackfillsTab()
    {
        var result = await Controller(_actorId).Apply(Key);

        var redirect = result.Should().BeOfType<RedirectToActionResult>().Subject;
        redirect.ActionName.Should().Be(nameof(BackfillsController.Index));
        redirect.Fragment.Should().Be(Key);
        _backfills.ApplyCalls.Should().Be(1);
    }

    [HumansFact]
    public async Task Endpoint_NeverPublishesRowData()
    {
        var original = _backfills.Backfills().Single();
        _backfills.Additional = [original with { Key = "zz.alpha", Section = "Alpha" }, original with { Key = "aa.fake" }];
        var http = new DefaultHttpContext { RequestServices = _services };
        http.Response.Body = new MemoryStream();

        await MapStatusEndpoint().RequestDelegate!(http);

        http.Response.Body.Position = 0;
        var body = await new StreamReader(http.Response.Body).ReadToEndAsync();
        body.Should().NotContain(PendingEmail);

        using var json = JsonDocument.Parse(body);
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("version", "backfills");
        var migrations = json.RootElement.GetProperty("backfills").EnumerateArray().ToList();
        migrations.Select(migration => migration.GetProperty("key").GetString()).Should().Equal("zz.alpha", "aa.fake", Key);
        foreach (var item in migrations)
            item.EnumerateObject().Select(property => property.Name).Should().Equal("key", "pending", "done");
        var migration = migrations.Single(item => string.Equals(item.GetProperty("key").GetString(), Key, StringComparison.Ordinal));
        migration.EnumerateObject().Select(p => p.Name).Should().Equal("key", "pending", "done");
        migration.GetProperty("key").GetString().Should().Be(Key);
        migration.GetProperty("pending").GetInt32().Should().Be(2);
        migration.GetProperty("done").GetBoolean().Should().BeFalse();
    }

    private static RouteEndpoint MapStatusEndpoint()
    {
        var app = WebApplication.CreateSlimBuilder().Build();
        ((ISectionEndpoints)new Section()).MapEndpoints(app);
        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(d => d.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(e => string.Equals(e.RoutePattern.RawText, "/api/backfills", StringComparison.Ordinal));
    }

    private BackfillsController Controller(Guid? actorId, IUserService? users = null)
    {
        var claims = actorId is { } id ? [new Claim(ClaimTypes.NameIdentifier, id.ToString())] : Array.Empty<Claim>();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")),
            RequestServices = _services,
        };
        if (users is null)
        {
            users = Substitute.For<IUserService>();
            if (actorId is { } knownId)
                users.GetUserInfoAsync(knownId, Arg.Any<CancellationToken>())
                    .Returns(UserInfo.Create(new User { Id = knownId }, [], [], null));
        }
        return new BackfillsController(users, Service)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>(),
        };
    }

    /// <summary>One backfill over an in-memory pending list: apply copies everything and clears it.</summary>
    private sealed class FakeBackfills(List<string> pending) : ISectionBackfills
    {
        public int ApplyCalls { get; private set; }
        public Guid? LastActor { get; private set; }
        public IReadOnlyList<Backfill> Additional { get; set; } = [];

        public IEnumerable<Backfill> Backfills() =>
        [
            new(Key, "Fake", "Copy the fake rows", "Nothing",
                (_, _) => Task.FromResult(new BackfillStatus(
                    ["Email"], [.. pending.Select(p => (IReadOnlyList<string>)[p])])),
                (_, actor, _) =>
                {
                    ApplyCalls++;
                    LastActor = actor;
                    var written = pending.Count;
                    pending.Clear();
                    return Task.FromResult(written);
                }),
            .. Additional,
        ];
    }
}
