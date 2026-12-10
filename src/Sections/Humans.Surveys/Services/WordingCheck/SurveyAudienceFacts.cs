namespace Humans.Surveys.Services.WordingCheck;

/// <summary>
/// What the wording check tells the model about who answers and who reads, worked out from data the system holds.
/// Counts and facts only, never a name. A null count means the system cannot know it.
/// </summary>
internal sealed record SurveyAudienceFacts(
    string Audience,
    int? RecipientCount,
    bool HasPublicLink,
    int? RecipientTeamCount,
    string Anonymity,
    int NamedAnswerReaders,
    bool AuthorReadsAfterClose,
    bool WorkGroupCoordinatorsReadAfterClose,
    int? RecipientsCoordinatedByAuthor,
    int ReadersWhoCoordinateRecipients,
    int? RecipientsCoordinatedByReaders,
    IReadOnlyDictionary<string, int> RecipientLanguages);
