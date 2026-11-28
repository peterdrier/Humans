using AwesomeAssertions;
using Humans.Base.Extensions;
using Microsoft.Extensions.Logging;

namespace Humans.Base.Tests.Extensions;

public class LoggerSwitchExtensionsTests
{
    private enum SampleEnum { Unknown }

    [HumansFact]
    public void SwitchDefaultWarn_Unmatched_LogsTypeValueSite()
    {
        var logger = new CapturingLogger<LoggerSwitchExtensionsTests>();

        logger.SwitchDefaultWarn(SampleEnum.Unknown, site: "SomeMethod");

        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain("SomeMethod")
            .And.Contain(nameof(SampleEnum))
            .And.Contain(nameof(SampleEnum.Unknown));
    }

    [HumansFact]
    public void SwitchDefaultWarn_NoSite_UsesCallerName()
    {
        var logger = new CapturingLogger<LoggerSwitchExtensionsTests>();

        logger.SwitchDefaultWarn(SampleEnum.Unknown);

        logger.Entries.Should().ContainSingle()
            .Which.Message.Should().Contain(nameof(SwitchDefaultWarn_NoSite_UsesCallerName));
    }
}
