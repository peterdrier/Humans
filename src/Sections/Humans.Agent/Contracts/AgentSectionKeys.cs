using System.Diagnostics.CodeAnalysis;

namespace Humans.Agent.Contracts;

/// <summary>
/// Pure data, so the guide reader and the Web preload renderer can both depend on it instead of on each other.
/// </summary>
public static class AgentSectionKeys
{
    // Only these sections are exposed to section lookup. Feature specs and the shared FAQ
    // are separate. Keep operator-only keys out and review evidence of user need before adding one.
    private static readonly Dictionary<string, string> Summaries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Onboarding"] = "Set up a profile, sign required documents and get started.",
        ["Teams"] = "Find departments, join teams and manage team pages and roles.",
        ["Consent"] = "Read and sign agreements, review signatures and open My Data.",
        ["Governance"] = "Apply for Colaborador or Asociado status and follow Board and assembly votes.",
        ["Shifts"] = "Find shifts, sign up, manage a rota or check your commitments.",
        ["Tickets"] = "Buy named tickets, find imported tickets, request a companion ticket or use resale.",
        ["Users"] = "Edit your profile, manage email addresses and control account privacy.",
        ["Auth"] = "Sign in, recover access and understand system roles.",
        ["Budget"] = "Plan budgets and track changes to categories and line items.",
        ["Camps"] = "Find a barrio, register a camp and manage its roster.",
        ["CityPlanning"] = "Explore the site map and manage camp placements.",
        ["Campaigns"] = "Distribute codes to eligible humans and follow delivery.",
        ["Google"] = "Understand Workspace accounts, Groups and shared drive access.",
        ["Events"] = "Submit, browse and manage events in the programme.",
        ["Guide"] = "Find walkthroughs and answers to common questions.",
        ["Store"] = "Order camp supplies and track payments and invoices.",
        ["Scanner"] = "Read barcodes and look up tickets without checking anyone in.",
        ["Gate"] = "Check tickets at the gate and record entry.",
        ["Calendar"] = "Find team dates and manage recurring calendar events.",
        ["Cantina"] = "Plan meals using on-site rosters and dietary needs.",
        ["Containers"] = "Locate containers on the site and prepare delivery sheets.",
        ["Issues"] = "Report problems, ask questions and follow replies.",
    };

    private static readonly HashSet<string> Canonical = new(Summaries.Keys, StringComparer.OrdinalIgnoreCase);

    internal static string Summary(string key) => Summaries[key];

    // Names the model meets in its own preload corpus and in user jargon, mapped onto the section they are about.
    // Without them it names the right section in prose and still dead-ends the tool call. Every value must be a
    // canonical key.
    private static readonly Dictionary<string, string> Aliases =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // The canonical key follows the project name because the reader probes
            // src/Sections/Humans.{key}/Docs — there is no Humans.Profiles project —
            // but users and the model still say "profile".
            ["Profiles"] = "Users",
            ["Profile"] = "Users",
            ["ConsentReview"] = "Consent",
            // Kept as an alias because the model still meets the old name in its own
            // context: docs/guide/ has not been renamed (GuideFiles.Sections still lists
            // "LegalAndConsent"), and stored conversations emit it.
            ["LegalAndConsent"] = "Consent",
            ["Board"] = "Governance",
            ["UsersAdmin"] = "Users",
            ["SystemRoles"] = "Auth",
            ["LegalDocuments"] = "Consent",
            ["GoogleSync"] = "Google",
            // A barrio is a camp — Camps.md defines them; CityPlanning.md only places them.
            ["Barrios"] = "Camps",
            ["CityPlanningOverview"] = "CityPlanning",
            ["CityPlanningBarrioMap"] = "CityPlanning",
            ["ContainerMap"] = "Containers",
            // The section's former name; stored conversations still emit it.
            ["GoogleIntegration"] = "Google",
        };

    /// <summary>Every key a section doc can be fetched under, in canonical casing.</summary>
    public static IReadOnlySet<string> All => Canonical;

    /// <summary>
    /// Accepts a canonical key in any casing, or an alias. Casing matters: GitHub paths are case-sensitive and models
    /// routinely lowercase the key.
    /// </summary>
    public static bool TryResolve(string key, [NotNullWhen(true)] out string? canonicalKey) =>
        Canonical.TryGetValue(key, out canonicalKey) || Aliases.TryGetValue(key, out canonicalKey);
}
