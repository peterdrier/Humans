using System.Reflection;
using AwesomeAssertions;
using Humans.MailerLite.Domain;
using Humans.MailerLite.Services;

namespace Humans.MailerLite.Tests.Architecture;

public class MailerLiteArchitectureTests
{
    private static Assembly SectionAssembly => typeof(MailerLiteImportService).Assembly;

    [HumansFact]
    public void AllAudiences_UseHumansPrefix()
    {
        var impls = AudienceInstances();

        impls.Should().NotBeEmpty("at least one IMailerLiteAudience implementation is expected.");

        foreach (var instance in impls)
        {
            instance.MailerLiteGroupName.Should().StartWith("Humans - ",
                $"every IMailerLiteAudience must target a Humans-prefixed group; {instance.GetType().Name} does not.");
        }
    }

    [HumansFact]
    public void Audiences_GroupNames_AreUnique()
    {
        var impls = AudienceInstances();

        impls.Select(a => a.Key).Distinct(StringComparer.Ordinal).Count().Should().Be(impls.Count,
            "audience keys collide");
        impls.Select(a => a.MailerLiteGroupName).Distinct(StringComparer.Ordinal).Count().Should().Be(impls.Count,
            "audience group names collide");
        impls.Select(a => a.Key).Should().NotContain(MailerLiteSyncKeys.Reconciliation,
            "the import's sync-state row owns that key");
    }

    private static IReadOnlyList<IMailerLiteAudience> AudienceInstances()
    {
        var audienceType = typeof(IMailerLiteAudience);
        return SectionAssembly
            .GetTypes()
            .Where(t => audienceType.IsAssignableFrom(t) && t is { IsInterface: false, IsAbstract: false })
            .Select(t => (IMailerLiteAudience)Activator.CreateInstance(t, NonPublicConstructorBypass(t))!)
            .ToList();
    }

    // Reflection helper — passes null/default args to allow constructing audiences
    // that take service dependencies. The arch test only inspects metadata properties.
    private static object?[] NonPublicConstructorBypass(Type t)
    {
        var ctor = t.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        return ctor.GetParameters().Select(p =>
            p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
    }
}
