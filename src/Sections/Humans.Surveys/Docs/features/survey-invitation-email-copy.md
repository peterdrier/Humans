<!-- freshness:triggers
  src/Sections/Humans.Surveys/Services/SurveysEmails.cs
  src/Sections/Humans.Surveys/Services/SurveyService.cs
  src/Sections/Humans.Surveys/Services/SurveyDefinitionValidation.cs
  src/Sections/Humans.Surveys/Services/SurveyPreviewEmailService.cs
  src/Sections/Humans.Surveys/Views/SurveyAdmin/Builder.cshtml
-->
<!-- freshness:flag-on-change
  Custom invitation copy, fallback/localization, rendering or preview behavior changed.
-->

# Custom survey invitation email copy

Survey authors explain why a survey matters using an optional localized subject and Markdown message. Standard wording remains available independently for either blank field.

## Author and Recipient Journeys

- Write initial-invitation copy in the builder's language tabs and translate missing versions without replacing authored translations.
- Preview the typed draft through the builder's composer, or save and inspect the complete invitation using Preview email. Send a preview to yourself to inspect its delivered form.
- A recipient receives localized copy with Humans' greeting, survey heading, secure answer button and branded frame. Reminder copy remains standard.

## Functional Contract

[Surveys invariants](../Surveys.md#invariants) owns field limits, normalization, culture fallback, sanitized content, fixed template elements and preview distinctions. Its [data model](../Surveys.md#data-model) owns the two localized fields. [Email's composition contract](../../../Humans.Email/Docs/Email.md#concepts) owns the canonical branded wrapper and shared composer.

## Related Features

- [Survey Preview](survey-preview.md)
- [Intro Markdown](survey-intro-markdown.md)
- [nobodies-collective/Humans#1110](https://github.com/nobodies-collective/Humans/issues/1110)
