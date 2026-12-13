using System.Globalization;
using AwesomeAssertions;
using Humans.Web.ModelBinders;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using NodaTime;
using Xunit;

namespace Humans.Web.Tests.Infrastructure;

public class NodaTimeEditFormatProviderTests
{
    public static TheoryData<Type, object, string> Editors => new()
    {
        { typeof(LocalDate), new LocalDate(2026, 10, 19), "2026-10-19" },
        { typeof(LocalDate?), new LocalDate(2026, 10, 19), "2026-10-19" },
        { typeof(LocalDateTime), new LocalDateTime(2026, 10, 19, 7, 5), "2026-10-19T07:05" },
        { typeof(LocalTime?), new LocalTime(7, 5), "07:05" },
    };

    [HumansTheory]
    [MemberData(nameof(Editors))]
    public void Editor_AnyCulture_UsesIso(Type modelType, object value, string expected)
    {
        var context = new DisplayMetadataProviderContext(
            ModelMetadataIdentity.ForType(modelType), ModelAttributes.GetAttributesForType(modelType));
        new NodaTimeEditFormatProvider().CreateDisplayMetadata(context);
        var format = context.DisplayMetadata.EditFormatString!;

        // What DefaultHtmlGenerator.FormatValue does for asp-for inputs.
        var rendered = string.Format(CultureInfo.GetCultureInfo("es-ES"), format, value);

        rendered.Should().Be(expected);
    }
}
