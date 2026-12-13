# Mailing List — Data Access

## MailingList

Folder: `src/Sections/Humans.MailingList/Services/`. **DbContext:** none. Owns no tables.

### MailingListService (Scoped, implements `IMailingListService`)

No repository, no cache. Lists the registered audiences (`AudienceBase` subclasses under
`Services/Audiences/`) and computes one audience's members on demand. Audiences read
`IUserService`, `ITicketService` (via `CurrentEventTicketHolders`), `IShiftView` and Email's
`ICommunicationPreferenceService`. No direct DB access.

### AudienceSegmentationService (Scoped, implements `IAudienceSegmentationService`)

No repository. Pure read orchestration over `IUserService` (`GetAllUserInfosAsync`) and Tickets'
`ITicketService` (`GetTicketOrdersAsync`) to segment accounts by profile and ticket-purchase status
for `/MailingList/Admin/Audience`. No direct DB access, no cache.
