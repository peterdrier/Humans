using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using Humans.Web.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Humans.Web.Tests.Architecture;

/// <summary>
/// The MCP tool list sits in every connected agent's context for the whole conversation, so its size is a budget, not
/// an accident. Raising a budget is a decision for Peter. Tokens are estimated at four characters each.
/// </summary>
public sealed class McpToolBudgetTests
{
    private const int MemberBudget = 800;
    private const int AllToolsBudget = 1000;

    [HumansFact]
    public void ToolList_PlainMember_StaysUnderBudget() =>
        Tokens(ToolTypes().Where(IsForAnyMember)).Should().BeLessThanOrEqualTo(MemberBudget);

    [HumansFact]
    public void ToolList_AllTools_StaysUnderBudget() =>
        Tokens(ToolTypes()).Should().BeLessThanOrEqualTo(AllToolsBudget);

    /// <summary>
    /// The MCP library serializes results with its own options, which know no NodaTime or <see cref="DateTime"/> and
    /// write an <c>Instant</c> as <c>{}</c>. Tools give dates as ISO text instead.
    /// </summary>
    [HumansFact]
    public void ToolResults_AnyTool_HoldNoDateTypes()
    {
        var dateTypes = ToolTypes()
            .SelectMany(t => t.GetMethods())
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .SelectMany(m => Reachable(m.ReturnType, []))
            .Where(t => string.Equals(t.Namespace, "NodaTime", StringComparison.Ordinal) || t == typeof(DateTime) || t == typeof(DateTimeOffset))
            .Distinct();

        dateTypes.Should().BeEmpty();
    }

    private static IEnumerable<Type> Reachable(Type type, HashSet<Type> seen)
    {
        if (!seen.Add(type)) yield break;
        yield return type;
        var next = type.IsGenericType ? type.GetGenericArguments()
            : type.Assembly == typeof(string).Assembly ? []
            : type.GetProperties().Select(p => p.PropertyType).ToArray();
        foreach (var t in next.SelectMany(n => Reachable(n, seen)))
            yield return t;
    }

    private static IEnumerable<Type> ToolTypes() =>
        SectionDiscoveryExtensions.SectionAssemblies()
            .SelectMany(a => a.GetTypes())
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null);

    /// <summary>A bare <c>[Authorize]</c>, with no policy or role, is what every member who may connect sees.</summary>
    private static bool IsForAnyMember(Type type) =>
        type.GetCustomAttributes<AuthorizeAttribute>().Any()
        && type.GetCustomAttributes<AuthorizeAttribute>().All(a => a.Policy is null && a.Roles is null);

    private static int Tokens(IEnumerable<Type> types)
    {
        using var provider = new ServiceCollection().AddMcpServer().WithTools(types).Services.BuildServiceProvider();
        var tools = provider.GetServices<McpServerTool>().Select(t => t.ProtocolTool).ToList();
        return JsonSerializer.Serialize(tools, McpJsonUtilities.DefaultOptions).Length / 4;
    }
}
