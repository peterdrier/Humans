using Humans.Base.Configuration;

namespace Humans.Rideshare;

internal static class RideshareCredentials
{
    internal static readonly CredentialSetup OpenRouteServiceKey = new()
    {
        Name = "OpenRouteService API key",
        CreateAt = "[HeiGIT account](https://account.heigit.org) → request an OpenRouteService token on the free Standard plan.",
        PermissionsNote = "Nothing to pick that we know of. Humans calls place search (geocoding) and driving directions.",
        Steps =
        [
            "Sign in or sign up at the HeiGIT account page.",
            "Create an OpenRouteService token on the Standard plan and copy it.",
        ],
        Environments = "Without a key the rideshare board works, without routes or place search. Which environments carry one is not verified.",
        Verify = "No check in the app. Save a rideshare offer at `/Rideshare/Offer` with a typed place: a route on the board proves it. A refusal is logged as \"OpenRouteService … returned …\".",
        Unverified =
        [
            "The menu names in the HeiGIT account, whether tokens have scopes, and the daily limits.",
        ],
    };
}
