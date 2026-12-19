using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Humans.Settings.Contracts;
using Humans.Settings.Jobs;
using Humans.Settings.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Humans.Settings.Tests;

public sealed class RetentionPeriodJobTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 11, 26, 3, 40);

    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly IAuditLogService _auditLog = Substitute.For<IAuditLogService>();
    private readonly IClock _clock = Substitute.For<IClock>();

    public RetentionPeriodJobTests() => _clock.GetCurrentInstant().Returns(Now);

    private RetentionPeriodJob Job(params IRetentionPeriodContributor[] contributors) =>
        new(_settings, contributors, _auditLog, _clock, NullLogger<RetentionPeriodJob>.Instance);

    private static IRetentionPeriodContributor Contributor(string label, int deletes)
    {
        var contributor = Substitute.For<IRetentionPeriodContributor>();
        contributor.Label.Returns(label);
        contributor.DeleteOlderThanAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>()).Returns(deletes);
        return contributor;
    }

    [HumansFact]
    public async Task ExecuteAsync_ConfiguredPeriod_DeletesOlderThanCutoff()
    {
        _settings.GetRetentionDaysAsync(Arg.Any<CancellationToken>()).Returns(365);
        var contributor = Contributor("temporary audit entries", 3);

        await Job(contributor).ExecuteAsync();

        await contributor.Received(1).DeleteOlderThanAsync(Now - Duration.FromDays(365), Arg.Any<CancellationToken>());
        await _auditLog.Received(1).LogAsync(SettingsAuditActions.RetentionPeriodDeleted, SettingsAuditSubjectTypes.RetentionPeriod,
            Guid.Empty, "Deleted 3 temporary audit entries older than 365 days.", RetentionPeriodJob.JobName);
    }

    [HumansFact]
    public async Task ExecuteAsync_OneContributorFails_OthersStillRunThenThrows()
    {
        _settings.GetRetentionDaysAsync(Arg.Any<CancellationToken>()).Returns(30);
        var failing = Contributor("broken rows", 0);
        failing.DeleteOlderThanAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("down"));
        var working = Contributor("old rows", 0);

        var act = () => Job(failing, working).ExecuteAsync();

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*retention period deletion failed*");
        await working.Received(1).DeleteOlderThanAsync(Now - Duration.FromDays(30), Arg.Any<CancellationToken>());
        await _auditLog.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, default(string)!);
    }
}
