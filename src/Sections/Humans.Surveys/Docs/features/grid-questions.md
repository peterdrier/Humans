<!-- freshness:triggers
  src/Sections/Humans.Surveys/Services/SurveyDefinitionValidation.cs
  src/Sections/Humans.Surveys/Services/SurveyAnswerNormalization.cs
  src/Sections/Humans.Surveys/Services/SurveyQuestionResults.cs
  src/Sections/Humans.Surveys/Services/SurveyAnswerProjection.cs
  src/Sections/Humans.Surveys/Views/Shared/_SurveyQuestions.cshtml
  src/Sections/Humans.Surveys/Views/SurveyAdmin/Builder.cshtml
-->
<!-- freshness:flag-on-change
  Grid authoring, normalization, row-level requiredness, result counts or export projection changed.
-->

# Grid Survey Questions

Authors ask the same compact question across labelled rows, such as possible date ranges, with shared columns. Requested in nobodies-collective/Humans#1093.

## Author and Respondent Journeys

### Author a Grid
Add localized rows and columns, choose one or multiple selections per row, and reorder the matrix in the builder. Stable values let translations change labels without changing stored selections.

### Answer a Grid
Use the row/column table to make selections. Required matrices need an answer on every visible row; optional matrices may be partial. The table scrolls on narrow screens. Identified respondents can resume the same structured answer through draft autosave.

### Branching
Show a Grid conditionally after an earlier choice question. A Grid cannot itself supply the choice value for a later branch.

### Results and exports
Inspect row/column counts and row-local percentages. Download raw stable selections and resolved labels; historical values remain available even when the current definition no longer names them.

## Functional Contract

[Surveys invariants](../Surveys.md#invariants) owns matrix bounds, stable-value validation, normalization, branching, requiredness, result denominators and historical export behavior. Its [data model](../Surveys.md#data-model) owns question rows, reused option columns and structured answer storage. The existing anonymity and GDPR rules apply to Grid answers too.

## Related Features

- [Information Blocks](survey-information-blocks.md)
- [Survey Preview](survey-preview.md)
