using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.TagHelpers;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Humans.Base.TagHelpers;

/// <summary>
/// The centred hero of a landing page (home, about, welcome) in place of a <c>&lt;page-header&gt;</c>: its
/// <c>&lt;page-hero-title&gt;</c> is the page's one &lt;h1&gt;, sized by the component, and every other child
/// (a mark, the lead, a call to action) renders where it is written.
///
/// Usage:
///   <page-hero>
///       <page-hero-title icon="fa-solid fa-scroll">@Localizer["About_Staff_Title"]</page-hero-title>
///       <p class="lead">@Localizer["About_Staff_Intro"]</p>
///   </page-hero>
/// </summary>
[HtmlTargetElement("page-hero")]
public class PageHeroTagHelper : TagHelper
{
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(output);

        output.TagName = "section";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.AddClass("page-hero", HtmlEncoder.Default);
    }
}

/// <summary>
/// The &lt;h1&gt; of a <c>&lt;page-hero&gt;</c>; <c>icon</c> puts a Font Awesome icon before the text, sized with it.
/// </summary>
[HtmlTargetElement("page-hero-title", ParentTag = "page-hero")]
public class PageHeroTitleTagHelper : TagHelper
{
    /// <summary>Font Awesome classes for an icon before the title (<c>fa-solid fa-scroll</c>).</summary>
    [HtmlAttributeName("icon")]
    public string? Icon { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(output);

        output.TagName = "h1";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Attributes.SetAttribute("class", "page-hero-title");
        if (!string.IsNullOrWhiteSpace(Icon))
        {
            var icon = new TagBuilder("i");
            icon.AddCssClass(Icon.Trim() + " page-hero-icon");
            icon.Attributes["aria-hidden"] = "true";
            output.PreContent.SetHtmlContent(icon);
        }
    }
}
