using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Binders;

namespace Humans.Web.ModelBinders;

/// <summary>
/// Binds decimal, double and float without thousands separators. Forms bind in the invariant culture, where MVC's
/// default would read a Spanish "60,50" as 6050; refusing the comma turns that into an error naming the dot format.
/// Registered ahead of the default providers in Program.cs.
/// </summary>
public sealed class DotDecimalModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var type = context.Metadata.UnderlyingOrModelType;
        if (type != typeof(decimal) && type != typeof(double) && type != typeof(float))
            return null;

        var loggerFactory = context.Services.GetRequiredService<ILoggerFactory>();
        if (type == typeof(decimal)) return new DecimalModelBinder(NumberStyles.Float, loggerFactory);
        if (type == typeof(double)) return new DoubleModelBinder(NumberStyles.Float, loggerFactory);
        return new FloatModelBinder(NumberStyles.Float, loggerFactory);
    }
}
