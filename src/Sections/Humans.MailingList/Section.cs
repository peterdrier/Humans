using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.MailingList.Controllers;
using Humans.MailingList.Services;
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
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<MailingListAdminController>("Audience segmentation", nameof(MailingListAdminController.Audience), "fa-solid fa-chart-pie", PolicyNames.AdminOnly)
        ])
    ];
}
