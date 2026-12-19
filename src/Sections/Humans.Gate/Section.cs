using System.Globalization;
using Humans.Tickets.Contracts;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Gate.Contracts;
using Humans.Gate.Data;
using Humans.Gate.Domain;
using Humans.Gate.Services;
using Humans.Gate.Services.Stores;
using Humans.Gate.ViewComponents;
using Humans.Gdpr.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Base.Models.Tables;
using Humans.Gate.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Gate;

/// <summary>No caching decorator: a stale gate read admits or blocks the wrong person.</summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionAdminTiles, ISectionSettings
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, GateAuditActions>();
        services.AddSectionDbContext<GateDbContext>(sentinelTable: "gate_settings");

        services.AddSingleton<IGateRepository, GateRepository>();

        services.AddSingleton<GatePinThrottle>();

        services.AddScoped<GateCaller>();
        services.AddScoped<GateService>();
        services.AddScoped<IGateService>(sp => sp.GetRequiredService<GateService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<GateService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<GateService>());
        services.AddScoped<IRetentionPeriodContributor>(sp => sp.GetRequiredService<GateService>());
        services.AddScoped<IGateAdmissions, GateAdmissionReads>();

        // Only admit verdicts reach the arrivals report's badge column today; the map must still cover every verdict.
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [GateVerdict.Admitted] = "bg-success",
            [GateVerdict.AdmittedEarly] = "bg-success",
            [GateVerdict.AdmittedEarlyOverride] = "bg-warning text-dark",
            [GateVerdict.AdmittedChildWithAdult] = "bg-warning text-dark",
            [GateVerdict.RejectedInvalid] = "bg-danger",
            [GateVerdict.RejectedDuplicate] = "bg-danger",
            [GateVerdict.RejectedTooEarly] = "bg-danger",
            [GateVerdict.RejectedNameMismatch] = "bg-danger",
            [GateVerdict.Unresolved] = "bg-secondary",
        });

    }

    private static readonly AdminNavItem TerminalLink =
        new("Terminal", "TicketsGateAdmin", "Index", null, null, "fa-solid fa-key", TicketsPolicies.Read);

    private static readonly AdminNavItem ArrivalsLink =
        AdminLink<GateReportController>("Arrivals", nameof(GateReportController.Index), "fa-solid fa-person-walking-arrow-right", TicketsPolicies.Read);

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() => [AdminGroup([TerminalLink, ArrivalsLink])];

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new("gate.report", "Arrivals", null, TicketsPolicies.Read, Weight: 20)
        {
            Tools = [ArrivalsLink],
        },
        new("gate.arrivals", "Gate", ArrivalsAsync, TicketsPolicies.Read, Weight: 25)
        {
            Tools = [TerminalLink with { Label = "Gate terminal" }],
        },
    ];

    private static async ValueTask<AdminTileValue?> ArrivalsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var report = await sp.GetRequiredService<IGateService>().GetArrivalsReportAsync(ct);
        return report is null ? null
            : new AdminTileValue(report.Arrived.ToString("N0", CultureInfo.CurrentCulture), Detail: "arrived");
    }

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("gate", "Settings_TabGate", typeof(GateSettingsTabViewComponent), TicketsPolicies.Manage),
    ];
}
