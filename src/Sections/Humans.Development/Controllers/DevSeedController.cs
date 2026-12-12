using Humans.Finance.Contracts;
using Humans.Camps.Contracts;
using Humans.Base.Configuration;
using Humans.Budget.Contracts;
using Humans.Development.Services;
using Humans.Base.Controllers;
using Humans.Base.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Development.Jobs;
using Humans.Development.Services.Demo;

using Humans.Base.Authorization;
using Humans.Users.Contracts;

namespace Humans.Development.Controllers;

// "Index"/"Admin" redirects are literals: AdminController is Shell's and a section cannot name it.
// AdminNavTreeRoutingTests walks the admin table against the running app.
[Authorize]
[Route("dev/seed")]
internal sealed class DevSeedController(
    IWebHostEnvironment environment,
    IConfiguration configuration,
    ConfigurationRegistry configRegistry,
    IServiceProvider serviceProvider,
    ICronRunNow cron,
    IUserService userService) : HumansControllerBase(userService)
{
    // The admin nav's landing page for the seed buttons below: the seeds are POST-only.
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [HttpGet("")]
    public IActionResult Index()
    {
        if (!IsDevSeedEnabled())
        {
            return NotFound();
        }

        return View(serviceProvider.GetRequiredService<DemoRunStatus>());
    }

    /// <summary>Builds or tops up the demo world, or with <paramref name="reset"/> retires it first; in the background.</summary>
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [HttpPost("demo")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunDemo(bool reset)
    {
        if (!IsDevSeedEnabled())
        {
            return NotFound();
        }

        if (GetCurrentUserId() is not { } userId)
        {
            return NotFound();
        }

        if (!serviceProvider.GetRequiredService<DemoRunStatus>().TryStart())
        {
            SetError("A demo run is already going.");
        }
        else
        {
            var actorId = userId;
            cron.Run<DemoWorldJob>(DemoWorldJob.JobId, (job, ct) => job.ExecuteAsync(reset, actorId, ct));
            SetSuccess(reset ? "Demo reset started." : "Demo build started.");
        }

        return RedirectToAction(nameof(Index));
    }

    [Authorize(Policy = FinancePolicies.Manage)]
    [HttpPost("budget")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SeedBudget()
    {
        if (!IsDevSeedEnabled())
        {
            return NotFound();
        }

        var seeder = serviceProvider.GetRequiredService<IBudgetDemoSeeder>();
        SetSuccess(await seeder.SeedAsync());

        return RedirectToAction("Index", "Admin");
    }

    [Authorize(Policy = CampsPolicies.Manage)]
    [HttpPost("camp-roles")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SeedCampRoles()
    {
        if (!IsDevSeedEnabled())
        {
            return NotFound();
        }

        if (GetCurrentUserId() is not { } userId)
        {
            return NotFound();
        }

        var seeder = serviceProvider.GetRequiredService<DevelopmentCampRoleSeeder>();
        SetSuccess(await seeder.SeedAsync(userId));

        return RedirectToAction("Index", "Admin");
    }

    /// <summary>Blanks the contact details real people left on this host. Accounts, names and sign-in stay.</summary>
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [HttpPost("scrub-contacts")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ScrubContacts(CancellationToken ct)
    {
        if (!IsDevSeedEnabled())
        {
            return NotFound();
        }

        if (GetCurrentUserId() is not { } userId)
        {
            return NotFound();
        }

        var scrubber = serviceProvider.GetRequiredService<ContactScrubber>();
        SetSuccess(await scrubber.ScrubAsync(userId, ct));

        return RedirectToAction(nameof(Index));
    }

    private bool IsDevSeedEnabled()
    {
        if (environment.IsProduction())
        {
            return false;
        }

        return configuration.GetSettingValue(
            configRegistry, "DevAuth:Enabled", "Development", defaultValue: false);
    }
}
