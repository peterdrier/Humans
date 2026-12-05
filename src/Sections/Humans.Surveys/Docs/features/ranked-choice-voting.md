<!-- freshness:triggers
  src/Sections/Humans.Surveys/Services/RankedChoiceCounter.cs
  src/Sections/Humans.Surveys/Services/SurveyDefinitionValidation.cs
  src/Sections/Humans.Surveys/Services/SurveyAnswerNormalization.cs
  src/Sections/Humans.Surveys/Services/SurveyService.cs
  src/Sections/Humans.Surveys/Services/SurveyResponseService.cs
  src/Sections/Humans.Surveys/Services/SurveyResultsService.cs
  src/Sections/Humans.Surveys/Views/SurveyAdmin/Results.cshtml
  src/Sections/Humans.Surveys/Domain/RankedQuestionSettings.cs
-->
<!-- freshness:flag-on-change
  Ranked counting precommitment, authoring locks, availability recounts or ballot privacy changed.
-->

# Ranked-choice voting

The 2027 event-date decision needs one authenticated ballot per eligible Asociado, with tied preferences, optional rejection and recounts when dates become unavailable. RankedChoice also works in ordinary surveys and may coexist with other question types. This is Surveys' ballot, separate from [Governance's assembly votes](../../../Humans.Governance/Docs/features/assembly-votes.md).

## Voter and Operator Journeys

- An eligible Asociado ranks dates, tying them when allowed and optionally marking unacceptable choices. Reject means unacceptable, not a veto.
- Operators inspect participation while an Asociado vote is open, then inspect unlinkable ballots and results after close.
- After close, an authorized operator excludes an unavailable option or restores it, comparing the original and available-only outcomes without altering ballots.

## Counting Precommitment

Ranked Pairs (Tideman) is the official method; Condorcet check and Borda are sensitivity analysis. Authored option order is the disclosed final exact tie-break. IRV, Baldwin and Coombs remain deferred.

## Counting

Pairwise comparison records strict preferences only. Equal-ranked, equally
unranked, and equally rejected options contribute no preference; indifference
is not half a vote.

Ranked Pairs sorts victories by:

1. descending margin;
2. descending winning votes;
3. winning option authored position;
4. losing option authored position.

It locks each victory unless the edge creates a cycle. Condorcet check reports a
candidate that strictly defeats every other active candidate, or the smallest
visible cycle. Borda assigns `m-1` through `0` points and averages the occupied
positions for every tied tier, including distinct unranked and rejected tiers.
Exact Borda totals use rational arithmetic.

## Availability and Preference Cycles

Excluding an unavailable option removes it for the recount and compresses the remaining ranks; the stored ballot is unchanged. The results page names a head-to-head preference cycle and explains why removing an unavailable option can change the winner even when the previous winner remains available. It links to the [published voting-method note](https://nobodies.team/event-dates-2027-voting-method.html#preference-cycles-and-availability).

## Functional Contract

[Surveys invariants](../Surveys.md#invariants) owns active-Asociado eligibility, completion-tracked storage, whole-definition locks, embargoes, no-reopen behavior, post-close availability changes and identity-free result disclosure. The counting contract above is canonical for the algorithm; the invariant doc links here rather than repeating it.

[The data model](../Surveys.md#data-model) owns ranked settings, unavailable options and rank-group/rejected-set answer storage.

## Related

- nobodies-collective/Humans#1151
- [Grid Questions](grid-questions.md)
