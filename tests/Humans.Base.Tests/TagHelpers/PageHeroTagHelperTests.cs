using System.Text.Encodings.Web;
using AwesomeAssertions;
using Humans.Base.TagHelpers;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Humans.Base.Tests.TagHelpers;

public class PageHeroTagHelperTests
{
    private static string Render(TagHelper helper, string tag, string content, params TagHelperAttribute[] attributes)
    {
        var context = new TagHelperContext(tag, [], new Dictionary<object, object>(), Guid.NewGuid().ToString("N"));
        var output = new TagHelperOutput(tag, [.. attributes], (_, _) =>
            Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        output.Content.SetHtmlContent(content);
        helper.Process(context, output);

        using var writer = new StringWriter();
        output.WriteTo(writer, HtmlEncoder.Default);
        return writer.ToString();
    }

    [HumansFact]
    public void Process_ExtraClass_KeptOnSection()
    {
        var html = Render(new PageHeroTagHelper(), "page-hero", "<p>x</p>", new TagHelperAttribute("class", "mb-5"));

        html.Should().Be("<section class=\"mb-5 page-hero\"><p>x</p></section>");
    }

    [HumansFact]
    public void ProcessTitle_Plain_RendersH1()
    {
        var html = Render(new PageHeroTitleTagHelper(), "page-hero-title", "About");

        html.Should().Be("<h1 class=\"page-hero-title\">About</h1>");
    }

    [HumansFact]
    public void ProcessTitle_Icon_RendersHiddenIconFirst()
    {
        var html = Render(new PageHeroTitleTagHelper { Icon = "fa-solid fa-scroll" }, "page-hero-title", "Staff");

        html.Should().Be(
            "<h1 class=\"page-hero-title\"><i aria-hidden=\"true\" class=\"fa-solid fa-scroll page-hero-icon\"></i>Staff</h1>");
    }
}
