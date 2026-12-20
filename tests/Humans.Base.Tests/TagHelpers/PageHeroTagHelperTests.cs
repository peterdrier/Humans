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
    public void Process_IconWithTone_RendersTonedHiddenMark()
    {
        var html = Render(new PageHeroTagHelper { Icon = "fa-solid fa-trash-can", Tone = "danger" }, "page-hero", "<h1>x</h1>");

        html.Should().Be(
            "<section class=\"page-hero page-hero-danger\"><i aria-hidden=\"true\" class=\"fa-solid fa-trash-can page-hero-mark\"></i><h1>x</h1></section>");
    }

    [HumansFact]
    public void Process_Code_RendersEncodedCodeFirst()
    {
        var html = Render(new PageHeroTagHelper { Code = "<404>" }, "page-hero", "<h1>x</h1>");

        html.Should().Be("<section class=\"page-hero\"><div class=\"page-hero-mark page-hero-code\">&lt;404&gt;</div><h1>x</h1></section>");
    }

    [HumansFact]
    public void Process_UnknownTone_Throws()
    {
        var act = () => Render(new PageHeroTagHelper { Tone = "red" }, "page-hero", "");

        act.Should().Throw<InvalidOperationException>().WithMessage("*tone=\"red\"*");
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
