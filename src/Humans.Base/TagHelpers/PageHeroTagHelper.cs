using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.TagHelpers;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Humans.Base.TagHelpers;

/// <summary>
/// The centred hero of a landing page (home, about, welcome) or a message page (not found, access denied, link
/// expired, thank you) in place of a <c>&lt;page-header&gt;</c>: its <c>&lt;page-hero-title&gt;</c> is the page's
/// one &lt;h1&gt;, sized by the component, and every other child (the lead, a call to action) renders where it is
/// written. A message page puts a big <c>icon</c> or <c>code</c> above the title; <c>tone</c> colours it, or the
/// title when there is neither.
///
/// Usage:
///   <page-hero>
///       <page-hero-title icon="fa-solid fa-scroll">@Localizer["About_Staff_Title"]</page-hero-title>
///       <p class="lead">@Localizer["About_Staff_Intro"]</p>
///   </page-hero>
///   <page-hero code="404" tone="muted">
///       <page-hero-title>@Localizer["Error404_Title"]</page-hero-title>
///       <p class="lead text-muted">@Localizer["Error404_Description"]</p>
///       <a asp-controller="Home" asp-action="Index" class="btn btn-primary">@Localizer["Common_ReturnHome"]</a>
///   </page-hero>
/// </summary>
[HtmlTargetElement("page-hero")]
public class PageHeroTagHelper : TagHelper
{
    private static readonly string[] Tones = ["danger", "warning", "success", "muted"];

    /// <summary>Font Awesome classes for a message page's big icon above the title (<c>fa-solid fa-clock-rotate-left</c>).</summary>
    [HtmlAttributeName("icon")]
    public string? Icon { get; set; }

    /// <summary>A message page's big code above the title (<c>404</c>).</summary>
    [HtmlAttributeName("code")]
    public string? Code { get; set; }

    /// <summary><c>danger</c>, <c>warning</c>, <c>success</c> or <c>muted</c>: the colour of the icon or code, else of the title.</summary>
    [HtmlAttributeName("tone")]
    public string? Tone { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(output);

        output.TagName = "section";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.AddClass("page-hero", HtmlEncoder.Default);
        if (!string.IsNullOrWhiteSpace(Tone))
        {
            if (!Tones.Contains(Tone, StringComparer.Ordinal))
                throw new InvalidOperationException($"<page-hero tone=\"{Tone}\">: the tone is one of {string.Join(", ", Tones)}.");
            output.AddClass("page-hero-" + Tone, HtmlEncoder.Default);
        }

        if (!string.IsNullOrWhiteSpace(Icon))
        {
            var icon = new TagBuilder("i");
            icon.AddCssClass(Icon.Trim() + " page-hero-mark");
            icon.Attributes["aria-hidden"] = "true";
            output.PreContent.AppendHtml(icon);
        }

        if (!string.IsNullOrWhiteSpace(Code))
        {
            var code = new TagBuilder("div");
            code.AddCssClass("page-hero-mark page-hero-code");
            code.InnerHtml.Append(Code);
            output.PreContent.AppendHtml(code);
        }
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
