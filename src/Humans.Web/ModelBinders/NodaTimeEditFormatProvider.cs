using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using NodaTime;

namespace Humans.Web.ModelBinders;

/// <summary>
/// Renders NodaTime editors in the ISO shape the browser inputs accept: <see cref="LocalDate"/> as
/// <c>yyyy-MM-dd</c> (<c>type="date"</c>), <see cref="LocalDateTime"/> as <c>yyyy-MM-ddTHH:mm</c>
/// (<c>type="datetime-local"</c>) and <see cref="LocalTime"/> as <c>HH:mm</c> (<c>type="time"</c>).
/// Without it <c>asp-for</c> writes the culture's long form and the browser shows an empty field.
/// </summary>
public sealed class NodaTimeEditFormatProvider : IDisplayMetadataProvider
{
    public const string DateEditFormat = "{0:yyyy'-'MM'-'dd}";
    public const string DateTimeEditFormat = "{0:yyyy'-'MM'-'dd'T'HH':'mm}";
    public const string TimeEditFormat = "{0:HH':'mm}";

    public void CreateDisplayMetadata(DisplayMetadataProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var type = context.Key.ModelType;
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        var format = underlying == typeof(LocalDate) ? DateEditFormat
            : underlying == typeof(LocalDateTime) ? DateTimeEditFormat
            : underlying == typeof(LocalTime) ? TimeEditFormat
            : null;
        if (format is not null)
            context.DisplayMetadata.EditFormatString ??= format;
    }
}
