<!-- freshness:triggers
  src/Sections/Humans.Surveys/Services/SurveyService.cs
  src/Sections/Humans.Surveys/Services/SurveyDefinitionValidation.cs
  src/Sections/Humans.Surveys/Views/SurveyAdmin/Builder.cshtml
  src/Sections/Humans.Surveys/Views/Shared/_SurveyQuestions.cshtml
  src/Sections/Humans.Surveys/Domain/SurveyInformationImage.cs
-->
<!-- freshness:flag-on-change
  Information authoring, public image lifecycle or respondent/preview rendering changed.
-->

# Survey Information Blocks

Authors place evidence immediately before a question, such as forecasts before an event-date choice, rather than relying on an introduction shown on an earlier screen. Requested in nobodies-collective/Humans#1119.

## Author and Respondent Journeys

- Insert an Information item among the questions, place it on the appropriate page and move it within that page.
- Write a localized heading and Markdown, add labelled images with alt text, and review the public-URL warning before uploading.
- A respondent reads the context and switches among images before continuing. Without JavaScript, the images remain available as a vertical list.
- Rehearse the same content through protected preview. Information items follow visibility/navigation rules while asking for no answer.

## Functional Contract

[Surveys invariants](../Surveys.md#invariants) owns validation, conditional visibility, Markdown rendering, public storage, upload limits and cleanup. The [data model](../Surveys.md#data-model) owns the bounded image collection. Information is included in definition snapshots but omitted from answer aggregates and response-export columns.

## Related Features

- [Intro Markdown](survey-intro-markdown.md)
- [Survey Preview](survey-preview.md)
