using System.ComponentModel;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace Humans.Camps.Mcp;

/// <summary>The public camp list, the same camps and fields <c>/api/camps/{year}</c> gives anyone, trimmed for agents.</summary>
[McpServerToolType]
[Authorize]
internal sealed class CampsTool(ICampService camps)
{
    [McpServerTool(Name = "camps", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("This year's public camps: name, short blurb, vibes, and whether they take members or welcome kids.")]
    public async Task<IReadOnlyList<CampSummary>> ListAsync(
        [Description("Event year. Default: the current one.")]
        int? year = null,
        CancellationToken ct = default)
    {
        var target = year ?? (await camps.GetSettingsAsync(ct)).PublicYear;
        return
        [
            .. (await camps.GetCampsForYearAsync(target, ct))
            .Select(c => (Camp: c, Season: c.Seasons.FirstOrDefault(s => s.Year == target && s.IsPublic)))
            .Where(r => r.Season is not null)
            .Select(r => new CampSummary(
                r.Season!.Name,
                r.Camp.Slug,
                r.Season.BlurbShort,
                [.. r.Season.Vibes.Select(v => v.ToString())],
                r.Season.AcceptingMembers.ToString(),
                r.Season.KidsWelcome.ToString(),
                r.Season.SoundZone?.ToString()))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
        ];
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record CampSummary(
    string Name, string Slug, string Blurb, IReadOnlyList<string> Vibes, string AcceptingMembers, string KidsWelcome,
    string? SoundZone);
