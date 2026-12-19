using AwesomeAssertions;
using Humans.Base.Configuration;
using Humans.Base.Data;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Admin;
using Humans.Base.Logging;
using Humans.Debug.Controllers;
using Humans.Debug.Models;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;
using Serilog.Events;
using Serilog.Parsing;

namespace Humans.Debug.Tests;

/// <summary>
/// The three things a diagnostics page can get wrong for real: leaking a secret, reading an
/// unbounded buffer, and clearing infrastructure state without a trace in production logs.
/// </summary>
public class DebugControllerTests
{
    private readonly ICacheStatsProvider _cache = Substitute.For<ICacheStatsProvider>();
    private readonly IClientStatsTracker _clientStats = Substitute.For<IClientStatsTracker>();
    private readonly IAdminDatabaseDiagnosticsService _diagnostics = Substitute.For<IAdminDatabaseDiagnosticsService>();
    private readonly CapturingLogger<DebugController> _logger = new();
    private readonly ConfigurationRegistry _configuration = new();
    private readonly InMemoryLogSink _logSink = new();
    private readonly ISectionCatalog _sectionCatalog = Substitute.For<ISectionCatalog>();

    public DebugControllerTests()
    {
        _clientStats.GetErrorsSnapshot(Arg.Any<int>())
            .Returns(new ClientErrorsSnapshot(0, new Dictionary<int, long>(), []));
    }

    [HumansFact]
    public void Configuration_SensitiveValue_IsMasked()
    {
        _configuration.Register(Entry("Email:Password", isSensitive: true, value: "abcdefgh"));
        _configuration.Register(Entry("Email:Pin", isSensitive: true, value: "abcd"));
        _configuration.Register(Entry("Email:Host", isSensitive: false, value: "smtp.example.org"));
        _configuration.Register(Entry("Email:Unset", isSensitive: true, value: null));

        var model = BuildSut().Configuration().Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeAssignableTo<IReadOnlyList<ConfigurationItemViewModel>>().Subject;

        model.Select(i => (i.Key, i.DisplayValue)).Should().BeEquivalentTo(
        [
            ("Email:Password", "abcd******"),
            ("Email:Pin", "******"),
            ("Email:Host", "smtp.example.org"),
            ("Email:Unset", "(not set)"),
        ]);
    }

    [HumansFact]
    public void Configuration_Key_ShowsEnvironmentVariable()
    {
        _configuration.Register(Entry("Stripe:MirrorAccounts:0:Id", isSensitive: false, value: "acct_1"));
        _configuration.RegisterEnvironmentVariable("HUMANS_TEST_UNSET_KEY", "Email");

        ConfigurationRows().Select(i => i.EnvironmentVariable).Should().BeEquivalentTo(
            "Stripe__MirrorAccounts__0__Id", "HUMANS_TEST_UNSET_KEY");
    }

    /// <summary>Controllers read a key again without restating its instructions.</summary>
    [HumansFact]
    public void Configuration_KeyReadAgainWithoutSetup_KeepsSetup()
    {
        var setup = new CredentialSetup { Name = "Relay login", CreateAt = "Console", Steps = ["Make it"], Environments = "Production", Verify = "None" };
        var declared = Entry("Email:Password", isSensitive: true, value: "abcdefgh");
        declared.Setup = setup;
        _configuration.Register(declared);
        _configuration.Register(Entry("Email:Password", isSensitive: true, value: "abcdefgh"));

        ConfigurationRows().Should().ContainSingle().Which.Setup.Should().BeSameAs(setup);
    }

    [HumansFact]
    public void HttpErrors_CountOutOfRange_IsClamped()
    {
        var sut = BuildSut();

        sut.HttpErrors(count: 99_999);
        sut.HttpErrors(count: -5);

        _clientStats.Received(1).GetErrorsSnapshot(1000);
        _clientStats.Received(1).GetErrorsSnapshot(1);
    }

    [HumansFact]
    public void Logs_CountOutOfRange_IsClamped()
    {
        for (var i = 0; i < 3; i++)
            _logSink.Emit(new LogEvent(DateTimeOffset.UtcNow.AddSeconds(i), LogEventLevel.Warning, null,
                new MessageTemplateParser().Parse("warning {N}"), []));

        var sut = BuildSut();

        var floor = sut.Logs(count: -5).Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeAssignableTo<IReadOnlyList<LogEvent>>().Subject;
        var ceiling = sut.Logs(count: 99_999).Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeAssignableTo<IReadOnlyList<LogEvent>>().Subject;

        floor.Should().HaveCount(1);
        ceiling.Should().HaveCount(3);
    }

    [HumansFact]
    public void CacheStats_AfterReset_ShowsLiveEntries()
    {
        _cache.GetSnapshot().Returns([]);
        _cache.GetActiveEntryCounts().Returns(new Dictionary<string, int>(StringComparer.Ordinal) { ["Guide"] = 2 });
        _cache.TotalActiveEntries.Returns(2);

        var model = BuildSut().CacheStats().Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeOfType<CacheStatsViewModel>().Subject;

        var row = model.Entries.Should().ContainSingle().Which;
        row.KeyType.Should().Be("Guide");
        row.ActiveEntries.Should().Be(2);
        row.Hits.Should().Be(0);
        row.Misses.Should().Be(0);
    }

    private DebugController BuildSut()
    {
        var controller = new DebugController(
            Substitute.For<IUserService>(),
            _clientStats,
            Substitute.For<IHttpStatusTracker>(),
            _logger,
            _configuration,
            new QueryStatistics(),
            _cache,
            [],
            _diagnostics,
            _sectionCatalog,
            _logSink);

        var http = new DefaultHttpContext();
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private IReadOnlyList<ConfigurationItemViewModel> ConfigurationRows() =>
        BuildSut().Configuration().Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeAssignableTo<IReadOnlyList<ConfigurationItemViewModel>>().Subject;

    private static ConfigurationEntry Entry(string key, bool isSensitive, string? value) => new()
    {
        Section = "Email",
        Key = key,
        IsSensitive = isSensitive,
        Importance = ConfigurationImportance.Recommended,
        IsSet = value is not null,
        Value = value,
    };
}
