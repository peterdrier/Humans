using System.Globalization;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Options;

namespace Humans.Web.Localization;

/// <summary>
/// Writes text and hidden form values in the invariant culture, the one forms bind in
/// (<see cref="InvariantFormValueProviderFactory"/>). MVC formats them in <see cref="CultureInfo.CurrentCulture"/>,
/// so a Spanish member's hidden latitude would render <c>40,4168</c> and post back as 404168.
/// MVC already writes number and date inputs invariant; this covers the rest of <c>asp-for</c> and <c>Html.*For</c>.
/// </summary>
internal sealed class InvariantFormHtmlGenerator(
    IAntiforgery antiforgery,
    IOptions<MvcViewOptions> optionsAccessor,
    IModelMetadataProvider metadataProvider,
    IUrlHelperFactory urlHelperFactory,
    HtmlEncoder htmlEncoder,
    ValidationHtmlAttributeProvider validationAttributeProvider)
    : DefaultHtmlGenerator(antiforgery, optionsAccessor, metadataProvider, urlHelperFactory, htmlEncoder,
        validationAttributeProvider)
{
    public override TagBuilder GenerateHidden(ViewContext viewContext, ModelExplorer modelExplorer, string expression,
        object value, bool useViewData, object htmlAttributes) =>
        base.GenerateHidden(viewContext, modelExplorer, expression, Invariant(value, format: null), useViewData,
            htmlAttributes);

    public override TagBuilder GenerateTextBox(ViewContext viewContext, ModelExplorer modelExplorer, string expression,
        object value, string format, object htmlAttributes) =>
        value is IFormattable
            ? base.GenerateTextBox(viewContext, modelExplorer, expression, Invariant(value, format), format: null,
                htmlAttributes)
            : base.GenerateTextBox(viewContext, modelExplorer, expression, value, format, htmlAttributes);

    private static object Invariant(object value, string? format) =>
        value switch
        {
            IFormattable formattable when string.IsNullOrEmpty(format) => formattable.ToString(null, CultureInfo.InvariantCulture),
            IFormattable => string.Format(CultureInfo.InvariantCulture, format, value),
            _ => value,
        };
}
