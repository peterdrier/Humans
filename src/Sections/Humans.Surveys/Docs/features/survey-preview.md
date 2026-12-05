<!-- freshness:triggers
  src/Sections/Humans.Surveys/Controllers/SurveyAdminController.cs
  src/Sections/Humans.Surveys/Authorization/SurveyAuthorizationHandler.cs
  src/Sections/Humans.Surveys/Services/SurveyPreviewEmailService.cs
  src/Sections/Humans.Surveys/Services/SurveyPreviewTokenProvider.cs
  src/Sections/Humans.Surveys/Views/SurveyAdmin/_SurveyPreviewMenu.cshtml
  src/Sections/Humans.Surveys/Views/Shared/_PreviewNotice.cshtml
-->
<!-- freshness:flag-on-change
  Protected preview access, read-only rendering, signed links or preview email side effects changed.
-->

# Survey preview and preview email

Authors rehearse the respondent experience and initial invitation without sending to a real audience or creating misleading participation data. Requested in nobodies-collective/Humans#1108.

## Author Journeys

### Preview a survey
Open Preview from the list, builder or Send page in a new tab. Inspect the intro, all authored questions (including conditional ones) and thank-you screen without recording answers. The survey's author may preview it, as may Surveys Admin, Board and Admin; this is not limited to Board/Admin authors.

### Preview the invitation email
Choose Preview email to inspect the saved survey's invitation subject and complete branded body for your notification address and resolved culture. This rendering creates no outbox message.

### Send a preview email to myself
Queue the invitation to your own notification address and follow its protected preview link. It uses the real invitation template and Email transport while leaving Surveys' invitation, response and participation ledgers untouched.

## Functional Contract

[Surveys invariants](../Surveys.md#invariants) owns status-independent preview access, conditional-question inspection, disabled submission, culture resolution, signed-token lifetime and side effects. [Routing](../Surveys.md#routing) lists the Preview GETs and email POST; signed links still require ordinary Preview authorization after redirect.

## Related Features

- [Invitation Email Copy](survey-invitation-email-copy.md)
- [Information Blocks](survey-information-blocks.md)
- [Grid Questions](grid-questions.md)
