using System.Text.Json;
using Humans.Auth.Contracts;
using Humans.Base.Constants;
using Humans.Base.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using NodaTime;
using NodaTime.Text;
using Humans.Web.Models;
using Humans.Users.Contracts;

namespace Humans.Web.Controllers;

[Route("[controller]")]
public class AboutController(
    IUserService userService,
    ISystemRoleService systemRoleService,
    RoleCatalog catalog,
    IClock clock,
    ILogger<AboutController> logger) : HumansControllerBase(userService)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [AllowAnonymous]
    [HttpGet("")]
    public IActionResult Index([FromServices] IWebHostEnvironment env)
    {
        // Committed snapshot, not a live API: demo must work on playa connectivity.
        DevStatsViewModel? stats = null;
        try
        {
            var file = env.WebRootFileProvider.GetFileInfo("data/dev-stats.json");
            if (file.Exists)
            {
                using var stream = file.CreateReadStream();
                stats = JsonSerializer.Deserialize<DevStatsViewModel>(stream, JsonOptions);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Failed to read dev-stats.json");
            stats = null;
        }

        return View(stats?.Contributors is null ? null : stats);
    }

    [AllowAnonymous]
    // Top-level on purpose: /accessibility is where accessibility statements conventionally live.
    [HttpGet("/Accessibility")]
    public IActionResult Accessibility() => View();

    private static readonly string[] EffortOrder = ["low", "medium", "high", "xhigh", "max"];

    [AllowAnonymous]
    [HttpGet("Logos")]
    public IActionResult Logos([FromServices] IWebHostEnvironment env)
    {
        // Committed files, one folder per drawing; no index file so parallel entries never conflict.
        var files = env.WebRootFileProvider;
        var entries = new List<LogoLibraryEntry>();
        foreach (var dir in files.GetDirectoryContents("img/logo-library").Where(d => d.IsDirectory))
        {
            var file = files.GetFileInfo($"img/logo-library/{dir.Name}/entry.json");
            if (!file.Exists)
            {
                continue;
            }
            try
            {
                using var stream = file.CreateReadStream();
                var entry = JsonSerializer.Deserialize<LogoLibraryEntry>(stream, JsonOptions);
                if (entry is not null)
                {
                    var stats = ReadLogoFile<LogoRunStats>(files, $"img/logo-library/{dir.Name}/stats.json");
                    entries.Add(entry with { Slug = dir.Name, Stats = stats });
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Failed to read logo library entry {Slug}", dir.Name);
            }
        }

        string? brief = null;
        var briefFile = files.GetFileInfo("img/logo-library/brief-v1.md");
        if (briefFile.Exists)
        {
            using var reader = new StreamReader(briefFile.CreateReadStream());
            brief = reader.ReadToEnd();
        }

        var releases = ReadLogoFile<List<LogoModelRelease>>(files, "img/logo-library/models.json") ?? [];
        int ReleaseIndex(LogoLibraryEntry e) => releases.FindIndex(r =>
            string.Equals(r.Family, e.Family, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Model, e.Model, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Version, e.Version, StringComparison.OrdinalIgnoreCase));

        var history = entries
            .Where(e => e.LiveMonth is not null)
            .OrderBy(e => e.LiveMonth)
            .ToList();

        // Released date, then models.json order (smallest first on a shared day); unlisted models last.
        var museum = entries
            .Where(e => e.LiveMonth is null)
            .GroupBy(e => (e.Family, e.Model, e.Version))
            .Select(g =>
            {
                var index = ReleaseIndex(g.First());
                var row = new LogoMuseumRow(g.Key.Family, g.Key.Model, g.Key.Version,
                    index >= 0 && LocalDatePattern.Iso.Parse(releases[index].Released) is { Success: true } released ? released.Value : null,
                    g.OrderBy(e => Array.IndexOf(EffortOrder, e.Effort?.ToLowerInvariant()))
                        .ThenBy(e => e.Date, StringComparer.Ordinal)
                        .ToList());
                return (Row: row, Index: index < 0 ? int.MaxValue : index);
            })
            .OrderBy(x => x.Row.Released ?? LocalDate.MaxIsoValue)
            .ThenBy(x => x.Index)
            .ThenBy(x => x.Row.Family, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Row.Model, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => VersionKey(x.Row.Version))
            .Select(x => x.Row)
            .ToList();

        return View(new LogoLibraryViewModel(history, museum, brief));
    }

    private T? ReadLogoFile<T>(IFileProvider files, string path) where T : class
    {
        var file = files.GetFileInfo(path);
        if (!file.Exists)
        {
            return null;
        }
        try
        {
            using var stream = file.CreateReadStream();
            return JsonSerializer.Deserialize<T>(stream, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Failed to read logo library file {Path}", path);
            return null;
        }
    }

    private static Version VersionKey(string version) =>
        Version.TryParse(version.Contains('.', StringComparison.Ordinal) ? version : version + ".0", out var parsed)
            ? parsed
            : new Version(0, 0);

    [Authorize]
    [HttpGet("Staff")]
    public async Task<IActionResult> Staff()
    {
        try
        {
            var now = clock.GetCurrentInstant();

            var (assignments, _) = await systemRoleService.GetFilteredAsync(
                roleFilter: null, activeOnly: true, page: 1, pageSize: 500, now);

            var assigneeInfos = await UserService.GetUserInfosAsync(
                assignments.Select(ra => ra.UserId));

            // Board first, Admin last, the section roles between them by title.
            var roleDefinitions = catalog.Roles
                .OrderBy(r => string.Equals(r.Name, RoleNames.Board, StringComparison.Ordinal) ? 0
                    : string.Equals(r.Name, RoleNames.Admin, StringComparison.Ordinal) ? 2 : 1)
                .ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase);

            var assignees = assignments.ToLookup(ra => ra.RoleName, ra => ra.UserId, StringComparer.Ordinal);
            var roleSections = new List<StaffRoleSectionViewModel>();

            foreach (var roleDef in roleDefinitions)
            {
                var holders = assignees[roleDef.Name]
                    .OrderBy(id => assigneeInfos.GetValueOrDefault(id)?.BurnerName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (holders.Count > 0)
                {
                    roleSections.Add(new StaffRoleSectionViewModel
                    {
                        DisplayTitle = roleDef.Title,
                        RoleName = roleDef.Name,
                        Icon = roleDef.Icon,
                        Holders = holders
                    });
                }
            }

            return View(new StaffViewModel { RoleSections = roleSections });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load staff page");
            return View(new StaffViewModel());
        }
    }
}
