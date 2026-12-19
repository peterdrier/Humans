using System.Globalization;
using System.Resources;
using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Humans.Base.ViewComponents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Humans.Shifts.Tests.ViewComponents;

public class VolunteerSearchScriptTests
{
    [HumansTheory]
    [Xunit.MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public async Task SearchLabels_ScriptLiterals_RoundTrip(string language)
    {
        var resources = new ResourceManager(typeof(ShiftsResource));
        var culture = CultureInfo.GetCultureInfo(language);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["NoResultsText"] = resources.GetString("Shifts_ShiftDash_NoHumansFound", culture),
            ["ErrorText"] = resources.GetString("Shifts_ShiftDash_SearchFailed", culture),
            ["SearchUrl"] = "/search?a=1&b=2",
            ["VoluntellUrl"] = "/assign?a=1&b=2",
        };
        var script = await RenderAsync(values);
        foreach (var (key, value) in values)
        {
            var variable = char.ToLowerInvariant(key[0]) + key[1..];
            var literal = Regex.Match(script, $"var {variable} = (?<literal>.*);", RegexOptions.NonBacktracking).Groups["literal"].Value;
            JsonSerializer.Deserialize<string>(literal).Should().Be((string?)value);
        }
    }

    [HumansFact]
    public async Task OverlapBadge_ScriptLiteral_IsEncodedStatusBadge()
    {
        const string label = "l'heure \"du jour\"\n</script>\\";
        var script = await RenderAsync(new Dictionary<string, object?>(StringComparer.Ordinal) { ["OverlapLabel"] = label });
        var literal = Regex.Match(script, "var overlapBadge = (?<literal>.*);", RegexOptions.NonBacktracking).Groups["literal"].Value;
        JsonSerializer.Deserialize<string>(literal).Should().Be(
            $"<span class=\"badge bg-warning text-dark ms-2\">{System.Text.Encodings.Web.HtmlEncoder.Default.Encode(label)}</span>");
        script.Should().NotContain("</script>");
    }

    [HumansFact]
    public async Task SearchLabels_ScriptDelimiters_AreEscaped()
    {
        const string label = "l'heure \"du jour\"\n</script>\\suite";
        var script = await RenderAsync(new Dictionary<string, object?>(StringComparer.Ordinal) { ["ErrorText"] = label });
        var literal = Regex.Match(script, "var errorText = (?<literal>.*);", RegexOptions.NonBacktracking).Groups["literal"].Value;
        JsonSerializer.Deserialize<string>(literal).Should().Be(label);
        script.Should().NotContain("</script>");
    }

    private static async Task<string> RenderAsync(Dictionary<string, object?> values)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(VolunteerSearchScriptTests).Assembly.GetName().Name,
            EnvironmentName = "Testing",
        });
        builder.Services.AddLocalization();
        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(HumanViewComponent).Assembly);
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var result = services.GetRequiredService<IRazorViewEngine>()
            .GetView(null, "/Views/Shared/_VolunteerSearchScript.cshtml", isMainPage: false);
        result.Success.Should().BeTrue();
        var http = new DefaultHttpContext { RequestServices = services };
        var action = new ActionContext(http, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var data = new ViewDataDictionary(services.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary());
        foreach (var (key, value) in values) data[key] = value;
        using var writer = new StringWriter();
        var context = new ViewContext(action, result.View!, data,
            new TempDataDictionary(http, Substitute.For<ITempDataProvider>()), writer, new HtmlHelperOptions());
        await result.View!.RenderAsync(context);
        return writer.ToString();
    }
}
