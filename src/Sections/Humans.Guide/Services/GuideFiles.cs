using System.Diagnostics.CodeAnalysis;

namespace Humans.Guide.Services;

/// <summary>Order mirrors docs/guide/README.md.</summary>
internal static class GuideFiles
{
    public const string Readme = "README";
    public const string GettingStarted = "GettingStarted";
    public const string Glossary = "Glossary";

    public static readonly IReadOnlyList<string> Sections =
    [
        "Profiles",
        "Onboarding",
        "LegalAndConsent",
        "Teams",
        "Shifts",
        "Tickets",
        "Camps",
        "Events",
        "Calendar",
        "Email",
        "Campaigns",
        "Issues",
        "Governance",
        "Budget",
        "Expenses",
        "Store",
        "CityPlanning",
        "Google",
        "Admin",
    ];

    /// <summary>The "Common questions" sidebar group; order mirrors docs/guide/README.md.</summary>
    public static readonly IReadOnlyList<string> CommonQuestions =
    [
        "EmailAccount",
        "TwoStepVerification",
        "AiHelper",
        "SigningIn",
        "YourData",
    ];

    private static readonly HashSet<string> AllStems = new(
        [Readme, GettingStarted, Glossary, .. Sections, .. CommonQuestions],
        StringComparer.OrdinalIgnoreCase);

    public static IReadOnlySet<string> All => AllStems;

    /// <summary>Maps any casing to the canonical stem. False when the stem is not one of ours.</summary>
    public static bool TryCanonical(string? requested, [NotNullWhen(true)] out string? canonical)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            canonical = null;
            return false;
        }

        return AllStems.TryGetValue(requested, out canonical);
    }

}
