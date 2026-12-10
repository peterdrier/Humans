using System.ComponentModel;
using Humans.Search.Services;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace Humans.Search.Mcp;

/// <summary>
/// <c>/Search</c> for agents. A hit carries only its name, id and score, never the match field or snippet: whatever mode
/// the search runs in, a person leaves as burner name and id, so no contact, legal or health data is exportable.
/// </summary>
[McpServerToolType]
[Authorize]
internal sealed class SearchTool(ISearchService search)
{
    [McpServerTool(Name = "search", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Searches humans (by burner name), teams, camps, shifts and events, as /Search does. A pasted id resolves to its entity.")]
    public async Task<IReadOnlyList<SearchToolHit>> SearchAsync(
        [Description("At least 2 characters, or an entity id.")]
        string query,
        [Description("Only this category: Human, Team, Camp, Shift or Event.")]
        string? category = null,
        CancellationToken ct = default)
    {
        var results = await search.SearchAsync(query, category, ct);
        return
        [
            .. results.Buckets
                .OrderBy(b => b.Weight).ThenBy(b => b.Key, StringComparer.Ordinal)
                .SelectMany(b => b.Hits
                    .OrderByDescending(h => h.Score).ThenBy(h => h.SortKey, StringComparer.OrdinalIgnoreCase)
                    .Select(h => new SearchToolHit(b.Key, h.SortKey, h.Key, h.Score)))
        ];
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record SearchToolHit(string Category, string Name, Guid Id, int Score);
