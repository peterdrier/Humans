using Humans.Base.Authorization;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Campaigns.Contracts;
using Humans.Campaigns.Data;
using Humans.Campaigns.Domain;
using Humans.Campaigns.Models;
using Humans.Campaigns.Services;
using Humans.Campaigns.ViewComponents;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Campaigns.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Campaigns;

/// <summary>No caching decorator: the admin pages are the only readers and they are not hot.</summary>
public sealed class Section : SectionBase, ISectionAdminNav, IUserPart
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, CampaignsAuditActions>();
        services.AddSingleton<INotificationSourceContributor, CampaignsNotificationSources>();
        services.AddSectionDbContext<CampaignsDbContext>(sentinelTable: "campaigns");

        services.AddSingleton<ICampaignRepository, CampaignRepository>();
        services.AddScoped<CampaignsEmails>();
        services.AddScoped<IEmailPreviewContributor, CampaignsEmailPreviews>();

        services.AddScoped<CampaignsCaller>();
        services.AddScoped<CampaignService>();
        services.AddScoped<ICampaignManagement>(sp => sp.GetRequiredService<CampaignService>());
        services.AddScoped<ICampaignService>(sp => sp.GetRequiredService<CampaignService>());
        services.AddScoped<ICampaignWrite>(sp => sp.GetRequiredService<CampaignService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CampaignService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<CampaignService>());

        // Base cannot name an internal CampaignStatus, so the section registers its badge colours.
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [CampaignStatus.Draft] = "bg-secondary",
            [CampaignStatus.Active] = "bg-success",
            [CampaignStatus.Completed] = "bg-info",

            [CodeState.Redeemed] = "bg-success",
        });
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<CampaignController>("Campaigns", nameof(CampaignController.Index), "fa-solid fa-bullhorn", PolicyNames.AdminOnly),
        ]),
    ];

    IEnumerable<UserPart> IUserPart.Parts() =>
    [
        new(UserPartSlots.Profile, typeof(MyCodesViewComponent), Weight: 100),
        new(UserPartSlots.AdminDetail, typeof(CampaignCodesViewComponent), Weight: 100),
    ];
}
