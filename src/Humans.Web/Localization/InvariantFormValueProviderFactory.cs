using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Humans.Web.Localization;

/// <summary>
/// Reads posted forms in the invariant culture while <see cref="CultureInfo.CurrentCulture"/> follows the member:
/// browsers post <c>60.50</c> and <c>2026-06-05</c> whatever the page language, and <c>decimal.Parse("60.50", es)</c>
/// is 6000 (peterdrier/Humans#2581). Query, route and JSON values are already invariant.
/// </summary>
/// <remarks>
/// Wraps MVC's own form factories, which capture <see cref="CultureInfo.CurrentCulture"/> when they build the value
/// provider. The culture set here stays inside this async call, so the rest of the request keeps the member's.
/// </remarks>
internal sealed class InvariantFormValueProviderFactory(IValueProviderFactory inner) : IValueProviderFactory
{
    public async Task CreateValueProviderAsync(ValueProviderFactoryContext context)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        await inner.CreateValueProviderAsync(context);
    }
}
