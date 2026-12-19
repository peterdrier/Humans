using Humans.Base.Configuration;

namespace Humans.Users;

internal static class GoogleMapsCredentials
{
    internal static readonly CredentialSetup ApiKey = new()
    {
        Name = "Google Maps browser key",
        CreateAt = "[Google Cloud Console](https://console.cloud.google.com/apis/credentials) → **APIs & Services** → **Credentials** → **Create credentials** → **API key**.",
        Permissions =
        [
            new("API restriction: Maps JavaScript API", "The volunteer map at `/Users/Map`."),
            new("API restriction: Places API (New)", "The city search on the profile editor. Not the older \"Places API\"."),
            new("Website restriction: `https://humans.nobodies.team`", "Production."),
            new("Website restriction: `https://*.n.burn.camp`", "QA and every PR preview."),
        ],
        PermissionsNote = "The key is sent to every browser, so the restrictions are its only protection: exactly these two APIs, and only our sites.",
        Steps =
        [
            "In the Cloud project enable **Maps JavaScript API** and **Places API (New)**, with billing linked.",
            "Create the API key.",
            "Application restriction: **Websites**, with the sites above.",
            "API restriction: **Restrict key**, with the two APIs above and nothing else.",
            "Copy the key. It can be shown again and its restrictions edited at any time.",
        ],
        Environments = "Every environment reads the same setting. A separate key per environment keeps a leaked preview key away from production.",
        Verify = "No check in the app. Open `/Users/Map` and the city field on `/Profile/Me/Edit`; a refused key shows in the browser console as `RefererNotAllowedMapError` or `ApiNotActivatedMapError`.",
        Unverified =
        [
            "The volunteer map passes the map id `volunteer-map`, which is not a Google-issued map id. Whether its markers need a real one is not confirmed.",
        ],
    };
}
