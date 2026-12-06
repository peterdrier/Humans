using System.Globalization;
using Humans.Base;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Web.ModelBinders;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Primitives;
using NodaTime;
using Xunit;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Humans.Web.Tests.Infrastructure;

/// <summary>
/// Email and form-binding infrastructure registrations. Captive dependencies and cycles across the whole
/// container are <see cref="SectionServiceResolutionTests"/>.
/// </summary>
public sealed class ServiceProviderValidationTests
{
    [HumansTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void EmailRegistration_BlankSmtp_IsAllowed(string? host)
    {
        var configuration = BuildMinimalConfiguration();
        configuration["Email:SmtpHost"] = host;
        var registrations = new ServiceCollection();
        Extensions.Infrastructure.EmailInfrastructureExtensions.AddEmailInfrastructure(registrations, configuration);
        using var services = registrations.BuildServiceProvider();

        services.GetRequiredService<IOptions<EmailSettings>>().Value.SmtpHost.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("https://example.com/", "/Account/SignInLinkConfirm")]
    [InlineData("https://example.com", "/Account/SignInLinkConfirm")]
    [InlineData("https://example.com/humans/", "/humans/Account/SignInLinkConfirm")]
    public void EmailLinkBase_Built_HasSingleSeparators(string baseUrl, string expectedPath)
    {
        var configuration = BuildMinimalConfiguration();
        configuration["Email:BaseUrl"] = baseUrl;
        var registrations = new ServiceCollection();
        Extensions.Infrastructure.EmailInfrastructureExtensions.AddEmailInfrastructure(
            registrations, configuration);
        using var services = registrations.BuildServiceProvider();
        var settings = services.GetRequiredService<IOptions<EmailSettings>>().Value;

        new Uri($"{settings.BaseUrl}/Account/SignInLinkConfirm").AbsolutePath.Should().Be(expectedPath);
    }

    [HumansFact]
    public async Task FormBindingErrors_NameFormatInRequestCulture()
    {
        var originalCulture = CultureInfo.CurrentUICulture;
        try
        {
            var registrations = new ServiceCollection().AddLogging().AddLocalization();
            Extensions.InfrastructureServiceCollectionExtensions.AddHumansInfrastructure(
                registrations, BuildMinimalConfiguration(), new StubHostEnvironment());
            registrations.AddMvcCore(options =>
                {
                    options.ModelBinderProviders.Insert(0, new LocalDateTimeModelBinderProvider());
                    options.ModelBinderProviders.Insert(0, new DotDecimalModelBinderProvider());
                })
                .AddViews().AddDataAnnotations();
            using var services = registrations.BuildServiceProvider();
            var metadataProvider = services.GetRequiredService<IModelMetadataProvider>();
            var binderFactory = services.GetRequiredService<IModelBinderFactory>();
            var localizer = services.GetRequiredService<IStringLocalizer<SharedResource>>();

            // Resolve MVC once, then change culture as successive requests do. Messages
            // must be localized when binding happens, not when options are constructed.
            foreach (var requestCulture in new[] { CultureCatalog.DefaultCultureCode, CultureCatalog.CanonicalLegalCultureCode })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(requestCulture);
                var viewData = new ViewDataDictionary(metadataProvider, new ModelStateDictionary());
                var viewContext = new ViewContext
                {
                    HttpContext = new DefaultHttpContext { RequestServices = services },
                    ViewData = viewData,
                    ClientValidationEnabled = true,
                    FormContext = new FormContext(),
                };
                var numericInput = services.GetRequiredService<IHtmlGenerator>().GenerateTextBox(
                    viewContext, metadataProvider.GetModelExplorerForType(typeof(double), 1.5),
                    "Value", value: 1.5, format: null, htmlAttributes: null);
                var numberMessage = localizer["Validation_Format_Decimal"];
                numberMessage.ResourceNotFound.Should().BeFalse();
                numericInput.Attributes["data-val-number"].Should().Be(numberMessage.Value);

                foreach (var (type, value, key) in new[]
                {
                    (typeof(int), "not-a-number", "Validation_Format_WholeNumber"),
                    (typeof(int), "", "Validation_Required"),
                    (typeof(decimal), "60,50", "Validation_Format_Decimal"),
                    (typeof(double?), "1.234,5", "Validation_Format_Decimal"),
                    (typeof(LocalDate?), "not-a-date", "Validation_Format_Date"),
                    (typeof(LocalDateTime?), "not-a-date", "Validation_Format_DateTime"),
                    (typeof(Guid), "not-an-id", "Validation_InvalidValue"),
                })
                {
                    var metadata = metadataProvider.GetMetadataForType(type);
                    var form = new FormCollection(new Dictionary<string, StringValues>(StringComparer.Ordinal)
                    {
                        ["Value"] = value,
                    });
                    var context = DefaultModelBindingContext.CreateBindingContext(
                        new ActionContext { HttpContext = new DefaultHttpContext { RequestServices = services } },
                        new FormValueProvider(BindingSource.Form, form, CultureInfo.InvariantCulture),
                        metadata, bindingInfo: null, modelName: "Value");
                    var binder = binderFactory.CreateBinder(new ModelBinderFactoryContext
                    {
                        Metadata = metadata,
                        CacheToken = type,
                    });

                    await binder.BindModelAsync(context);

                    context.Result.IsModelSet.Should().BeFalse();
                    var expected = localizer[key];
                    expected.ResourceNotFound.Should().BeFalse();
                    var message = key.StartsWith("Validation_Format_", StringComparison.Ordinal)
                        ? localizer["Validation_Format_Unreadable", value] + " " + expected
                        : expected.Value;
                    context.ModelState["Value"]!.Errors.Should().ContainSingle()
                        .Which.ErrorMessage.Should().Be(message);
                }
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    private static IConfiguration BuildMinimalConfiguration()
    {
        var inMemory = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=stub;Username=stub;Password=stub",
            ["Email:FromAddress"] = "humans@nobodies.team",
            ["Email:BaseUrl"] = "https://localhost",
            ["Email:SmtpHost"] = "localhost",
            ["GitHub:Owner"] = "stub",
            ["GitHub:Repository"] = "stub",
            ["GitHub:AccessToken"] = "stub",
            ["GoogleMaps:ApiKey"] = "stub",
            ["TicketVendor:EventId"] = "stub-event",
            ["TicketVendor:Provider"] = "stub"
        };

        var builder = new ConfigurationBuilder();
        builder.Add(new MemoryConfigurationSource { InitialData = inMemory });
        return builder.Build();
    }

    private sealed class StubHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Humans.Web";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
