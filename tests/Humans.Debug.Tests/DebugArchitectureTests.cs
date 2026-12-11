using System.Reflection;
using AwesomeAssertions;
using Humans.Base;
using Humans.Base.Authorization;
using Humans.Debug.Controllers;
using Humans.Debug.Mcp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Debug.Tests;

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

    [HumansFact]
    public void Controllers_ExceptColorPalette_RequireBoardOrAdmin()
    {
        var gated = typeof(Section).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && t != typeof(ColorPaletteController))
            .Append(typeof(LogsTool))
            .ToList();

        gated.Should().NotBeEmpty();
        gated.Should().AllSatisfy(t =>
            (t.GetCustomAttribute<AuthorizeAttribute>(inherit: false)?.Policy)
                .Should().Be(PolicyNames.BoardOrAdmin, t.Name));
    }

    [HumansFact]
    public void Posts_RequireAdminOnly()
    {
        var posts = typeof(Section).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        posts.Should().NotBeEmpty();
        posts.Should().AllSatisfy(m =>
            (m.GetCustomAttribute<AuthorizeAttribute>(inherit: false)?.Policy)
                .Should().Be(PolicyNames.AdminOnly, $"{m.DeclaringType!.Name}.{m.Name}"));
    }
}
