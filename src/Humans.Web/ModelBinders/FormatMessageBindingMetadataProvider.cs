using Humans.Base;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Web.ModelBinders;

/// <summary>
/// Gives each number, date and time field a binding error that names the format it reads and an example, so a
/// member who types "60,50" learns the form wants "60.50" instead of seeing "Enter a valid value."
/// (peterdrier/Humans#2581). Other types keep the generic messages set on <c>MvcOptions</c>.
/// </summary>
public sealed class FormatMessageBindingMetadataProvider(IStringLocalizer<SharedResource> localizer)
    : IBindingMetadataProvider
{
    public void CreateBindingMetadata(BindingMetadataProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var type = Nullable.GetUnderlyingType(context.Key.ModelType) ?? context.Key.ModelType;
        if (FormatKey(type) is not { } key || context.BindingMetadata.ModelBindingMessageProvider is not { } messages)
            return;

        // Resolved per call, so each request's UI culture picks the language.
        messages.SetAttemptedValueIsInvalidAccessor((value, _) => Unreadable(value, key));
        messages.SetNonPropertyAttemptedValueIsInvalidAccessor(value => Unreadable(value, key));
        messages.SetValueMustBeANumberAccessor(_ => localizer[key]);
        messages.SetNonPropertyValueMustBeANumberAccessor(() => localizer[key]);
    }

    private string Unreadable(string value, string key) =>
        localizer["Validation_Format_Unreadable", value] + " " + localizer[key];

    private static string? FormatKey(Type type)
    {
        if (type == typeof(decimal) || type == typeof(double) || type == typeof(float))
            return "Validation_Format_Decimal";
        if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
            return "Validation_Format_WholeNumber";
        if (type == typeof(DateOnly) || type == typeof(LocalDate))
            return "Validation_Format_Date";
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(LocalDateTime) || type == typeof(Instant))
            return "Validation_Format_DateTime";
        if (type == typeof(TimeOnly) || type == typeof(LocalTime))
            return "Validation_Format_Time";
        return null;
    }
}
