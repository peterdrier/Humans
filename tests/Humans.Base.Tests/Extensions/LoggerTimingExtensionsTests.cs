using AwesomeAssertions;
using Humans.Base.Diagnostics;
using Humans.Base.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Humans.Base.Tests.Extensions;

public class LoggerTimingExtensionsTests
{
    [HumansTheory]
    [InlineData(0, LogLevel.None)]
    [InlineData(999, LogLevel.None)]
    [InlineData(1000, LogLevel.Debug)]
    [InlineData(4999, LogLevel.Debug)]
    [InlineData(5000, LogLevel.Information)]
    [InlineData(14999, LogLevel.Information)]
    [InlineData(15000, LogLevel.Warning)]
    [InlineData(29999, LogLevel.Warning)]
    [InlineData(30000, LogLevel.Error)]
    [InlineData(60000, LogLevel.Error)]
    public void SelectLogLevel_Elapsed_MapsToLevel(double ms, LogLevel expected)
    {
        LoggerTimingExtensions.SelectLogLevel(ms).Should().Be(expected);
    }

    [HumansFact]
    public void TimeOperation_Called_RecordsUnderDerivedKey()
    {
        var logger = NullLogger.Instance;
        var registry = OperationTimingRegistry.Instance;

        // Use the extension with an explicit operation + filePath to get a
        // deterministic key without relying on CallerMemberName.
        using (logger.TimeOperation(operation: "RecordingTestMethod", filePath: "/path/to/TestClass.cs"))
        {
            // body executes here
        }

        var timings = registry.GetTimings();
        timings.Should().Contain(t => t.Key == "TestClass.RecordingTestMethod");
    }

    [HumansFact]
    public void TimeOperation_RepeatedCalls_IncrementCount()
    {
        var logger = NullLogger.Instance;
        var registry = OperationTimingRegistry.Instance;
        const string op = "RepeatOp";
        const string file = "/src/RepeatClass.cs";

        using (logger.TimeOperation(operation: op, filePath: file))
        {
        }
        using (logger.TimeOperation(operation: op, filePath: file))
        {
        }

        var snapshot = registry.GetTimings()
            .FirstOrDefault(t => string.Equals(t.Key, "RepeatClass.RepeatOp", StringComparison.Ordinal));
        snapshot.Should().NotBeNull();
        snapshot.Count.Should().BeGreaterThanOrEqualTo(2);
    }

    [HumansFact]
    public void OperationTimer_DoubleDispose_IsSafe()
    {
        var logger = NullLogger.Instance;
        var timer = logger.TimeOperation(operation: "DoubleDispose", filePath: "/src/SafeClass.cs");
        timer.Dispose();
        var act = timer.Dispose; // second dispose
        act.Should().NotThrow();
    }
}
