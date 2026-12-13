namespace Humans.Budget.Contracts;

/// <summary>
/// For Development's <c>/Development/Seed/budget</c> only. One method on purpose: exposing the section's write methods to serve
/// a dev button is what the Contracts rule forbids.
/// </summary>
public interface IBudgetDemoSeeder
{
    /// <summary>Seeds as the caller, who must be Finance Admin. Returns the operator-facing success message.</summary>
    Task<string> SeedAsync(CancellationToken cancellationToken = default);
}
