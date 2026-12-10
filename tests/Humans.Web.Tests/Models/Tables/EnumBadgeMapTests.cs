using Humans.Governance.Contracts;
using AwesomeAssertions;
using Humans.Base.Enums;
using Humans.Base.Models.Tables;
using NSubstitute;
using Serilog;

namespace Humans.Web.Tests.Models.Tables;

public class EnumBadgeMapTests
{
    [HumansFact]
    public void BadgeFor_Mapped_ReturnsRegisteredClass()
    {
        // Base enums only: a section's rows come from its Section.Register, which a unit test doesn't run.
        EnumBadgeMap.For(EmailOutboxStatus.Queued).Should().Be("bg-warning text-dark");
        EnumBadgeMap.For(EmailOutboxStatus.Sent).Should().Be("bg-success");
        EnumBadgeMap.For(EmailOutboxStatus.Failed).Should().Be("bg-danger");
    }

    [HumansFact]
    public void BadgeFor_Unmapped_FallsBackToSecondary()
    {
        EnumBadgeMap.For(MembershipTier.Asociado).Should().Be("bg-secondary");
    }

    [HumansFact]
    public void BadgeFor_Unmapped_LogsTypeValue()
    {
        var logger = Substitute.For<ILogger>();
        EnumBadgeMap.SetLoggerForTests(logger);
        try
        {
            EnumBadgeMap.For(MembershipTier.Colaborador);

            logger.Received(1).Warning(
                Arg.Is<string>(m => m.Contains("EnumBadgeMap.For") && m.Contains("{EnumType}") && m.Contains("{Value}")),
                Arg.Is<object[]>(a => a.Length == 2
                    && (string)a[0] == nameof(MembershipTier)
                    && Equals(a[1], MembershipTier.Colaborador)));
        }
        finally
        {
            EnumBadgeMap.SetLoggerForTests(Log.ForContext(typeof(EnumBadgeMap)));
        }
    }

    [HumansFact]
    public void BadgeFor_Mapped_LogsNoWarning()
    {
        var logger = Substitute.For<ILogger>();
        EnumBadgeMap.SetLoggerForTests(logger);
        try
        {
            EnumBadgeMap.For(EmailOutboxStatus.Queued);

            logger.DidNotReceiveWithAnyArgs().Warning(default!, default(object[]));
        }
        finally
        {
            EnumBadgeMap.SetLoggerForTests(Log.ForContext(typeof(EnumBadgeMap)));
        }
    }

    private enum Sample
    {
        First,
        Second,
    }

    [HumansFact]
    public void Register_ValueLeftOut_Throws()
    {
        var register = () => EnumBadgeMap.Register(new Dictionary<Enum, string> { [Sample.First] = "bg-success" });

        register.Should().Throw<ArgumentException>().WithMessage("*Second*");
    }
}
