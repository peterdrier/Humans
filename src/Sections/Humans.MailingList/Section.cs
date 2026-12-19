using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Email.Contracts;
using Humans.MailingList.Contracts;
using Humans.MailingList.Controllers;
using Humans.MailingList.Services;
using Humans.MailingList.Services.Audiences;
using Humans.Shifts.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.MailingList;

/// <summary>Vendor-neutral mailing-list audiences; <c>Humans.MailerLite</c> is the provider adapter. Owns no tables.</summary>
public sealed class Section : SectionBase, ISectionAdminNav
{
    public override string DisplayName => "Mailing List";

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IAudienceSegmentationService, AudienceSegmentationService>();
        services.AddScoped<IMailingListService, MailingListService>();

        // Registration order is the order providers list and push them. Scoped because their dependencies are.
        services.AddScoped<AudienceBase, TicketNoShiftsAudience>();
        foreach (var period in new ShiftPeriod?[] { null, ShiftPeriod.Build, ShiftPeriod.Event, ShiftPeriod.Strike })
        {
            services.AddScoped<AudienceBase>(sp => new HasShiftAudience(
                sp.GetRequiredService<IShiftView>(), sp.GetRequiredService<IUserService>(),
                sp.GetRequiredService<ICommunicationPreferenceService>(), period));
        }
        services.AddScoped<AudienceBase, HasTicketAudience>();
        services.AddScoped<AudienceBase, MarketingAudience>();
        services.AddScoped<AudienceBase, MarketingNoTicketAudience>();
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<MailingListAdminController>("Audience segmentation", nameof(MailingListAdminController.Audience), "fa-solid fa-chart-pie", PolicyNames.AdminOnly),
        ]),
    ];
}
