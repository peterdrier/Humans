<!-- freshness:triggers
  src/Sections/Humans.YoungAdult/**
  src/Sections/Humans.Didit/**
-->
<!-- freshness:flag-on-change
  The age rule, the flow from /Tickets/Buy, or what is kept about the ID may have shifted; verify against the invariants doc.
-->

# Young adult price

2027 ticketing has a cheaper price for people under 26 (peterdrier/Humans#2899). A member proves their age once through an outside vendor, Didit, and a pass gives them a grant that unlocks the price. Humans never keeps their ID, birth date or the name read from it. [YoungAdult.md](../YoungAdult.md) owns the rule, outcomes and access; [Didit.md](../../../Humans.Didit/Docs/Didit.md) owns the vendor calls.

## Use cases

- A member without the grant sees "Under 26?" on `/Tickets/Buy`, shows Didit their ID and a selfie, and comes back to an answer at once: they qualify, or why not (too young by the event, 26 or older, name doesn't match, check failed). A failed member can try again.
- A member who qualifies gets the grant's email and in-app notice, and the buy page now prices their own ticket at the young-adult class price.
- The ticketing team maps the young-adult program to the price with a `ClassPrice` rule in the event's ticketing settings; nothing new in checkout.
- The Board sees each young-adult grant in Grants, with the Didit session id as its reference and the member as the actor.

## Flow

1. `/Tickets/Buy` → banner → `POST /YoungAdult/Start`.
2. Humans creates a Didit session (ID document and selfie workflow) carrying the member's user id, their legal name as the expected name, the return URL and their language, and redirects to Didit.
3. Didit returns the member to `/YoungAdult/Result?verificationSessionId=…`. Humans fetches the decision from Didit's API and checks that the session carries this member's user id.
4. Humans applies the rule to the birth date in memory and shows the answer. On a pass it issues the grant through `IGrantWrite` with source key `young-adult`.

## Data and GDPR

- Stored: the grant and the Didit session id on it. Birth date and ID name are never stored or logged; the ID name never reaches Humans.
- Didit is a processor (DPA, retention set in its console to at most a month after the event). The privacy policy names it before the first member uses the check.
- API key and workflow id are server configuration (`Didit:ApiKey`, `Didit:WorkflowId`).

## Related

[Grants](../../../Humans.Grants/Docs/features/grants.md) · [Ticket checkout](../../../Humans.Tickets/Docs/features/checkout.md)
