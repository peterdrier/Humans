namespace Humans.Base.Models;

/// <summary>
/// The one help block Base still owns: the cross-section FAQ. Per-section Guide and
/// Glossary markdown is contributed by the owning section through
/// <see cref="Humans.Base.Interfaces.ISectionHelp"/> and lives in that section's
/// <c>Docs/help/</c> folder. Content is updated via code releases — no admin editing.
/// </summary>
public static class SectionHelpContent
{
    /// <summary>
    /// Curated answers, distinct from the community FAQ. Check event-specific answers
    /// against the sale in question and general advice against the owning section.
    /// </summary>
    public const string Faq = """
        ## Tickets

        **Q: Can I transfer my ticket to my partner / someone else?**
        Not by handing the ticket over. For a ticket bought in Humans, once resale is open, offer it
        for resale at /Tickets/Buy/Mine and invite the person by email: they get a link to buy it in
        their own name. Otherwise email tickets@nobodies.team.

        **Q: I bought a ticket under a different email address.**
        Check the event and where you bought it. For imported tickets, verify the attendee email at
        /Profile/Me/Emails and contact the ticket team if the order is missing. For a Humans purchase, check the named
        holder at /Tickets/Buy/Mine. Buying for someone else does not give you their ticket.

        **Q: My ticket sold in resale. When will I get my money?**
        The evening run can request a refund to the original payment method once at least 12 hours
        have passed and payment checks succeed. A payment issue can delay it or require team review.

        **Q: I'm working shifts — when do I get my early-entry ticket?**
        Early entry is automatic for people working shifts — generally from the day before your first
        shift. For specifics, contact the volunteer coordinators.

        **Q: How many shifts do I need to work to get a ticket?**
        Working shifts does not earn you an entry ticket (for 2026). What it gets you is early-entry
        access and cantina food. You still need your own event ticket.

        **Q: How do I get a low-income / discount ticket?**
        The March 2026 low-income application period closed. For another event, check the current
        sale and available prices at /Tickets/Buy.

        **Q: Can I request an acompañante / companion ticket?**
        If the event offers this option, open your valid adult ticket at /Tickets/Buy/Mine. Enter your
        companion’s verified Humans email and a short explanation. The ticketing team reviews it.
        For other accessibility needs, email tickets@nobodies.team.

        ## Shifts

        **Q: Where do I see my shifts?**
        /Shifts/Mine — your personal shift list. The main /Shifts page is for browsing and signing up.

        **Q: How do I sign up for a shift?**
        Browse open shifts at /Shifts, hit Sign Up on the slot (or "Sign up for N dates" for a
        multi-day block). You will get a confirmation showing the phase, dates, and when you are
        expected on site. Most shifts confirm immediately; some need coordinator approval. A coordinator
        can also "voluntell" (directly assign) you.

        **Q: How do I cancel / decline / withdraw from a shift? (I signed up by mistake)**
        Open /Shifts/Mine and confirm Bail or Withdraw. A multi-day block goes together.
        Once early entry closes, ask a shift administrator about changing an early-entry shift.

        **Q: My shifts aren't showing up.**
        Check /Shifts/Mine directly. If a confirmed shift is genuinely missing there, report it via
        /Issues.

        **Q: Which shifts need help / are understaffed?**
        Browse /Shifts and look for slots with open spots — you can filter by department, dates, and
        phase.

        ## Profile

        **Q: What's missing to complete my profile?**
        Complete your profile’s burner name and legal first and last names to open the main app.
        Check /Consent for required signatures. Eligible humans join the Volunteers team on sync.
        The profile completion bar tracks optional details like your picture, bio and birthday.

        **Q: How do I change my email / add a new one?**
        Go to /Profile/Me/Emails, add the new address (you will get a verification link sent to it),
        then set it as your primary. Your sign-in is tied to your Google login / magic-link, which is
        separate from the addresses listed here.

        **Q: How do I read messages sent to me / where is my inbox?**
        Profile messages go to your email. Check /Profile/Me/Emails for the address. You can
        reply by email only when the sender includes contact info. In-app notifications are
        separate and appear at /Notifications.

        **Q: Why does the "Send <name> a message" button appear on some profiles but not others?**
        It shows only when all three are true: it is not your own profile; the person has no email
        address set to "all active profiles" visibility (if their address is already visible to you,
        you can just email them directly); and they have not switched off facilitated messages in
        their communication preferences. Messages are capped at 2000 characters.

        **Q: How do I find a specific person?**
        Use the magnifying glass in the top nav, or go to /Search, and type at least two characters.
        For people it matches the display name plus whatever they have chosen to make public — city,
        bio, what they'd like to contribute, pronouns, and contact details set to "all active
        profiles" visibility — so a city name does work as a search term. It does not search
        languages, and it never matches anything someone has kept private. A common first name is
        still hard to pin down: if the person has shared little, you may get many matches or none.
        Search does not look people up by id — if you have their profile id, go straight to
        /Profile/<id> instead. /Teams lists people you share a team with, and the community channels
        linked in the footer at https://nobodies.team/ are the way to reach someone otherwise.

        ## Account & privacy

        **Q: How do I delete my account / download my data?**
        At /Consent/MyData download your account data (some fields are masked) or request deletion.
        Your roles and team memberships end immediately and cancelling won’t restore them automatically.
        Erasure can start after 21 days. A ticket, even one you get later, can delay it.
        Cancel before the scheduled date on My Data or the pending deletion page.

        ## Travel

        **Q: Where can I offer a lift or ask for a ride?**
        If Rideshare is enabled and you have app access, use /Rideshare to offer a trip or request a seat.

        ## About the assistant / out of scope

        **Q: Are you an AI? What can you do?**
        Yes — I'm an AI helper built into the app. I answer questions about how the Humans system works
        (shifts, teams, camps, profiles, governance, tickets) and can look up your own teams, roles, and
        history. I can't act for you (sign you up, edit your profile) or see other people's data.

        **Q: Forum / external community / other comms channels?**
        That's outside the Humans app. The main site is https://nobodies.team/ — links for the community
        channels (Discord, Telegram, WhatsApp) are in the footer there.
        """;
}
