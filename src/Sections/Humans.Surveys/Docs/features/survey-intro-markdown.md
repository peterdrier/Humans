<!-- freshness:triggers
  src/Sections/Humans.Surveys/Views/SurveyAdmin/Builder.cshtml
  src/Sections/Humans.Surveys/Views/Survey/Intro.cshtml
  src/Sections/Humans.Surveys/Controllers/SurveyAdminController.cs
  src/Sections/Humans.Surveys/Services/SurveyService.cs
-->
<!-- freshness:flag-on-change
  Intro authoring, localized editor refresh, translation or sanitized rendering changed.
-->

# Survey intro Markdown

Authors use paragraphs, emphasis, links and lists to make introductory copy readable before respondents start answering.

## Author and Respondent Journeys

- Write the localized intro through the shared Markdown editor and switch languages to review each version.
- Use Save + translate missing to fill blank translations, then review the generated Markdown, especially links.
- Inspect the intro in protected preview and in the respondent flow. Existing plain-text intros continue to read as ordinary paragraphs.

## Functional Contract

[Surveys invariants](../Surveys.md#invariants) owns raw-Markdown storage, rendering and translation behavior. Titles, prompts, answer labels and thank-you copy do not acquire Markdown formatting through this feature; ordinary question help text has its separately documented Markdown contract.

## Related Features

- [Information Blocks](survey-information-blocks.md)
- [Invitation Email Copy](survey-invitation-email-copy.md)
- [Survey Preview](survey-preview.md)
