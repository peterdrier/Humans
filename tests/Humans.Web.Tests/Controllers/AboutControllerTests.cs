using Humans.Auth.Contracts;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Users.Contracts;
using Humans.Web.Tests.Architecture.Ratchet;
using Humans.Web.Controllers;
using Humans.Web.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Web.Tests.Controllers;

public class AboutControllerTests
{
    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Index_UnavailableStatisticsKeepThePageUsable(bool failLookup, bool accessDenied)
    {
        Exception failure = accessDenied
            ? new UnauthorizedAccessException("Statistics file cannot be read")
            : new IOException("Statistics file unavailable");
        var file = Substitute.For<IFileInfo>();
        file.Exists.Returns(true);
        file.CreateReadStream().Returns(_ => throw failure);
        var files = Substitute.For<IFileProvider>();
        files.GetFileInfo("data/dev-stats.json").Returns(_ => failLookup ? throw failure : file);
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.WebRootFileProvider.Returns(files);
        var logger = Substitute.For<ILogger<AboutController>>();
        var controller = new AboutController(Substitute.For<IUserService>(), Substitute.For<ISystemRoleService>(),
            new RoleCatalog(Array.Empty<ISectionRoles>()), SystemClock.Instance, logger);

        var view = Assert.IsType<ViewResult>(controller.Index(environment));

        Assert.Null(view.Model);
        var log = Assert.Single(logger.ReceivedCalls(),
            call => string.Equals(call.GetMethodInfo().Name, "Log", StringComparison.Ordinal)).GetArguments();
        Assert.Equal(LogLevel.Error, log[0]);
        Assert.Same(failure, log[3]);
    }

    [HumansFact]
    public async Task Staff_AssignedRoles_UsesDirectoryOrder()
    {
        var catalog = new RoleCatalog(new RoleDefinition[]
        {
            new(RoleNames.Admin, "Administrators", "", ""),
            new("Zebra", "First", "", ""),
            new("Empty", "No holders", "", ""),
            new("Alpha", "Last", "", ""),
            new(RoleNames.Board, "Stewards", "", ""),
        });
        var amy = new User { Id = Guid.NewGuid(), BurnerName = "amy" };
        var zoe = new User { Id = Guid.NewGuid(), BurnerName = "Zoe" };
        var users = Substitute.For<IUserService>();
        var infos = new[] { amy, zoe }.ToDictionary(user => user.Id, user => UserInfo.Create(user, [], [], null));
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(infos));

        static SystemRoleSummarySnapshot Assignment(User user, string role) =>
            new(Guid.NewGuid(), user.Id, null, role, default, null, null, Guid.Empty);
        IReadOnlyList<SystemRoleSummarySnapshot> assignments =
        [
            Assignment(zoe, "Alpha"), Assignment(amy, RoleNames.Admin), Assignment(zoe, RoleNames.Board),
            Assignment(amy, "Zebra"), Assignment(amy, RoleNames.Board),
        ];
        var roles = Substitute.For<ISystemRoleService>();
        roles.GetFilteredAsync(null, true, 1, 500, Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns((assignments, assignments.Count));
        var controller = new AboutController(users, roles, catalog, SystemClock.Instance, NullLogger<AboutController>.Instance);

        var view = Assert.IsType<ViewResult>(await controller.Staff());
        var sections = Assert.IsType<StaffViewModel>(view.Model).RoleSections;

        Assert.Equal([RoleNames.Board, "Zebra", "Alpha", RoleNames.Admin],
            sections.Select(s => s.RoleName), StringComparer.Ordinal);
        Assert.Equal([amy.Id, zoe.Id], sections[0].Holders);
    }

    [HumansFact]
    public async Task Staff_UnrelatedDependencyCancellationKeepsEmptyPageFallback()
    {
        var roles = Substitute.For<ISystemRoleService>();
        roles.GetFilteredAsync(null, true, 1, 500, Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<(IReadOnlyList<SystemRoleSummarySnapshot>, int)>(new OperationCanceledException()));
        var controller = new AboutController(Substitute.For<IUserService>(), roles,
            new RoleCatalog(Array.Empty<ISectionRoles>()), SystemClock.Instance, NullLogger<AboutController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var view = Assert.IsType<ViewResult>(await controller.Staff());

        Assert.Empty(Assert.IsType<StaffViewModel>(view.Model).RoleSections);
    }

    [HumansFact]
    public void Logos_OrdersMuseumByReleaseThenEffort()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var library = Path.Combine(root.FullName, "img", "logo-library");
            void Entry(string slug, string? json)
            {
                var dir = Directory.CreateDirectory(Path.Combine(library, slug));
                if (json is not null)
                {
                    File.WriteAllText(Path.Combine(dir.FullName, "entry.json"), json);
                }
            }
            Entry("2026-11-opus-5.5-high", """{"date":"2026-11","family":"Claude","model":"Opus","version":"5.5","effort":"high"}""");
            Entry("2026-11-opus-5.5-low", """{"date":"2026-11","family":"Claude","model":"Opus","version":"5.5","effort":"low"}""");
            Entry("2026-11-haiku-5.5-medium", """{"date":"2026-11","family":"Claude","model":"Haiku","version":"5.5","effort":"medium"}""");
            Entry("2026-11-gpt-6-luna-low", """{"date":"2026-11","family":"GPT","model":"Luna","version":"6","effort":"low"}""");
            Entry("2026-11-unlisted-low", """{"date":"2026-11","family":"Claude","model":"Unlisted","version":"1","effort":"low"}""");
            Entry("2026-10-fable-5.1-high", """{"date":"2026-10","family":"Claude","model":"Fable","version":"5.1","effort":"high","live":"2026-10"}""");
            Entry("2026-02-opus-4.6-unrecorded", """{"date":"2026-02","family":"Claude","model":"Opus","version":"4.6","effort":null,"live":"2026-02"}""");
            Entry("2026-11-broken", "{not json");
            Entry("2026-11-unfinished", null);
            File.WriteAllText(Path.Combine(library, "models.json"), """
                [
                  {"family":"GPT","model":"Luna","version":"6","released":"2026-08-01"},
                  {"family":"Claude","model":"Haiku","version":"5.5","released":"2026-09-10"},
                  {"family":"Claude","model":"Opus","version":"5.5","released":"2026-09-10"}
                ]
                """);
            using var files = new PhysicalFileProvider(root.FullName);
            var environment = Substitute.For<IWebHostEnvironment>();
            environment.WebRootFileProvider.Returns(files);
            var controller = new AboutController(Substitute.For<IUserService>(), Substitute.For<ISystemRoleService>(),
                new RoleCatalog(Array.Empty<ISectionRoles>()), SystemClock.Instance, NullLogger<AboutController>.Instance);

            var model = Assert.IsType<LogoLibraryViewModel>(Assert.IsType<ViewResult>(controller.Logos(environment)).Model);

            Assert.Equal("2026-02-opus-4.6-unrecorded,2026-10-fable-5.1-high", string.Join(',', model.History.Select(e => e.Slug)));
            Assert.Equal(
                "2026-11-gpt-6-luna-low|2026-11-haiku-5.5-medium|2026-11-opus-5.5-low,2026-11-opus-5.5-high|2026-11-unlisted-low",
                string.Join('|', model.Museum.Select(r => string.Join(',', r.Entries.Select(e => e.Slug)))));
            Assert.Null(model.Museum[^1].Released);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [HumansFact]
    public void Logos_StatsFile_ReadsOntoEntry()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            void Entry(string slug, string? stats)
            {
                var dir = Directory.CreateDirectory(Path.Combine(root.FullName, "img", "logo-library", slug));
                File.WriteAllText(Path.Combine(dir.FullName, "entry.json"), """{"date":"2026-11","family":"Claude","model":"Opus","version":"5.5","effort":"low"}""");
                if (stats is not null)
                {
                    File.WriteAllText(Path.Combine(dir.FullName, "stats.json"), stats);
                }
            }
            Entry("2026-11-opus-5.5-low", """{"minutes":6.2,"inputTokens":100,"outputTokens":50,"cacheReadTokens":1000,"cacheWriteTokens":250,"costUsd":1.85,"source":"claude"}""");
            Entry("2026-11-opus-5.5-medium", """{"minutes":3.0,"inputTokens":10,"outputTokens":5,"cacheReadTokens":0,"cacheWriteTokens":0,"costUsd":null,"source":"codex"}""");
            Entry("2026-11-opus-5.5-high", null);
            Entry("2026-11-opus-5.5-xhigh", "{not json");
            using var files = new PhysicalFileProvider(root.FullName);
            var environment = Substitute.For<IWebHostEnvironment>();
            environment.WebRootFileProvider.Returns(files);
            var controller = new AboutController(Substitute.For<IUserService>(), Substitute.For<ISystemRoleService>(),
                new RoleCatalog(Array.Empty<ISectionRoles>()), SystemClock.Instance, NullLogger<AboutController>.Instance);

            var view = Assert.IsType<ViewResult>(controller.Logos(environment));

            var entries = Assert.IsType<LogoLibraryViewModel>(view.Model).Museum.SelectMany(r => r.Entries).ToDictionary(e => e.Slug, StringComparer.Ordinal);
            var priced = entries["2026-11-opus-5.5-low"].Stats!;
            Assert.Equal(6.2, priced.Minutes);
            Assert.Equal(50, priced.OutputTokens);
            Assert.Equal(1.85m, priced.CostUsd);
            Assert.Null(entries["2026-11-opus-5.5-medium"].Stats!.CostUsd);
            Assert.Null(entries["2026-11-opus-5.5-high"].Stats);
            Assert.Null(entries["2026-11-opus-5.5-xhigh"].Stats);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [HumansFact]
    public void LogoLibrary_CommittedEntriesAreComplete()
    {
        var library = Path.Combine(RatchetTestRunner.LocateRepoRoot(), "src", "Humans.Web", "wwwroot", "img", "logo-library");
        string?[] efforts = [null, "thinking", "low", "medium", "high", "xhigh", "max"];
        var releases = System.Text.Json.JsonSerializer.Deserialize<List<LogoModelRelease>>(
            File.ReadAllText(Path.Combine(library, "models.json")),
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var problems = releases
            .Where(r => !NodaTime.Text.LocalDatePattern.Iso.Parse(r.Released).Success)
            .Select(r => $"models.json: {r.Family} {r.Model} {r.Version} released '{r.Released}' is not yyyy-MM-dd")
            .ToList();
        foreach (var dir in Directory.GetDirectories(library))
        {
            var slug = Path.GetFileName(dir);
            var entry = System.Text.Json.JsonSerializer.Deserialize<LogoLibraryEntry>(
                File.ReadAllText(Path.Combine(dir, "entry.json")),
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            if (string.IsNullOrWhiteSpace(entry.Notes.GetValueOrDefault("en")))
            {
                problems.Add($"{slug}: English notes missing");
            }
            if (new[] { entry.Family, entry.Model, entry.Version }.Any(string.IsNullOrWhiteSpace))
            {
                problems.Add($"{slug}: family, model or version missing");
            }
            if (!efforts.Contains(entry.Effort, StringComparer.Ordinal))
            {
                problems.Add($"{slug}: effort '{entry.Effort}' has no localized label");
            }
            if (entry.Live is null && !releases.Any(r => string.Equals(r.Family, entry.Family, StringComparison.Ordinal)
                    && string.Equals(r.Model, entry.Model, StringComparison.Ordinal)
                    && string.Equals(r.Version, entry.Version, StringComparison.Ordinal)))
            {
                problems.Add($"{slug}: {entry.Family} {entry.Model} {entry.Version} has no release date in models.json");
            }
        }

        Assert.Empty(problems);
    }
}
