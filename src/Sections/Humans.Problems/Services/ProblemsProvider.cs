using Humans.Base.Interfaces;
using Humans.Problems.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Logging;

namespace Humans.Problems.Services;

internal sealed class ProblemsProvider(
    IEnumerable<IProblemsFanout> contributors,
    ILogger<ProblemsProvider> logger) : IOrchestrator
{
    public async Task<ProblemsResult> GetProblemsAsync(CancellationToken ct)
    {
        var problems = new Dictionary<string, Problem>(StringComparer.Ordinal);
        var incomplete = false;
        var urls = new UrlHelper(new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()));
        foreach (var contributor in contributors)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var rows = await contributor.GetProblemsAsync(ct);
                ct.ThrowIfCancellationRequested();
                foreach (var problem in rows)
                {
                    if (string.IsNullOrWhiteSpace(problem.Key) || !problem.Key.Contains("/", StringComparison.Ordinal)
                        || !urls.IsLocalUrl(problem.ActionUrl))
                    {
                        incomplete = true;
                        logger.LogWarning("Invalid problem from {Contributor}", contributor.GetType().Name);
                        continue;
                    }
                    if (!problems.TryAdd(problem.Key, problem))
                        logger.LogWarning("Duplicate problem key {Key}", problem.Key);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                incomplete = true;
                logger.LogError(ex, "Problem check failed for {Contributor}", contributor.GetType().Name);
            }
        }
        return new(problems.Values.OrderByDescending(p => p.Severity)
            .ThenBy(p => p.Key, StringComparer.Ordinal).ToList(), incomplete);
    }
}

internal sealed record ProblemsResult(IReadOnlyList<Problem> Problems, bool Incomplete);
