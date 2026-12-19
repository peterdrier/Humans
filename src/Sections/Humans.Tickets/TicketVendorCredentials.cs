using Humans.Base.Configuration;

namespace Humans.Tickets;

internal static class TicketVendorCredentials
{
    internal static readonly CredentialSetup ApiKey = new()
    {
        Name = "Ticket Tailor API key",
        CreateAt = "Ticket Tailor → **Box office settings** → **API** → **Generate a new key**.",
        Permissions =
        [
            new("Events: read", "The health check reads the event named in `TicketVendor:EventId`.", IsVerified: false),
            new("Discounts: write", "Generate a campaign's discount codes.", IsVerified: false),
        ],
        PermissionsNote = "Ticket Tailor asks which endpoints the key may reach. Humans makes two calls: read one event, create discount codes.",
        Steps =
        [
            "Sign in to the box office that owns the event: a key belongs to one box office.",
            "Name the key and choose the endpoints above.",
            "Copy the key.",
            "Check `TicketVendor__EventId` is the live event's id (`ev_…`).",
        ],
        Environments = "Production only. Every other environment uses a stub whatever the key.",
        Verify = "`/health` shows `ticket-vendor`: a refused key reads \"authentication failed\". It proves the event read; "
            + "discount codes are proven only by generating a campaign's codes, which creates live codes.",
        Unverified =
        [
            "The names Ticket Tailor gives the endpoint choices. Its public documentation does not list them.",
            "Whether the key is shown only once.",
        ],
    };
}
