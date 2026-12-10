using System.Reflection;
using AwesomeAssertions;
using Humans.Base;
using Microsoft.Extensions.Localization;

namespace Humans.Debug.Tests;

/// <summary>Verifies shared resource binding for Debug galleries.</summary>
public class DebugArchitectureTests
{
    [HumansFact]
    public void Localizers_BindOnlySharedResource()
    {
        // Debug carries no resource set: every string is English developer copy, and the one
        // localizer it touches is the shared set read as data by /Debug/Translations.
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        var boundLocalizers = typeof(Section).Assembly.GetTypes()
            .SelectMany(t =>
                t.GetConstructors(all).SelectMany(c => c.GetParameters().Select(p => p.ParameterType))
                    .Concat(t.GetMethods(all).SelectMany(m => m.GetParameters().Select(p => p.ParameterType)))
                    .Concat(t.GetProperties(all).Select(p => p.PropertyType))
                    .Concat(t.GetFields(all).Select(f => f.FieldType)))
            .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IStringLocalizer<>))
            .Select(type => type.GetGenericArguments()[0])
            .Distinct()
            .ToList();

        boundLocalizers.Should().Equal([typeof(SharedResource)]);
    }
}
