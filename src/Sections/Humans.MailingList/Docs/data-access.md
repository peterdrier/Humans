# Mailing List — Data Access

## MailingList

Folder: `src/Sections/Humans.MailingList/Services/`. **DbContext:** none. Owns no tables.

### AudienceSegmentationService (Scoped, implements `IAudienceSegmentationService`)

No repository. Pure read orchestration over `IUserService` (`GetAllUserInfosAsync`) and Tickets'
`ITicketService` (`GetTicketOrdersAsync`) to segment accounts by profile and ticket-purchase status
for `/MailingList/Admin/Audience`. No direct DB access, no cache.
