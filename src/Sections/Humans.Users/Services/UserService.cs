using System.Globalization;
using Humans.Audit.Contracts;
using Humans.Base.Extensions;
using Humans.Base.Interfaces;
using Humans.Onboarding.Contracts;
using Humans.Users.Data.Repositories;
using Humans.Users.Contracts;
using Humans.Base.Helpers;
using Humans.Users.Helpers;
using Humans.Gdpr.Contracts;
using NodaTime;
using System.ComponentModel.DataAnnotations;
using Humans.Base.Threading;

namespace Humans.Users.Services;

internal sealed class UserService(
    IUserRepository repo,
    IFileStorage fileStorage,
    IClock clock,
    ILogger<UserService> logger,
    IAuditLogService audit) : IUserManagement, IUserDataContributor
{
    /// <summary>The account's state has no edge to the one asked for.</summary>
    internal const string TransitionRefused = "TransitionRefused";

    /// <summary>
    /// Only <c>CachingUserService</c> sees the whole graph, so here raw and redirecting reads are
    /// the same; the redirect is tested through the decorator.
    /// </summary>
    public ValueTask<UserInfo?> GetRawUserInfoAsync(Guid userId, CancellationToken ct = default) =>
        GetUserInfoAsync(userId, ct);

    /// <inheritdoc cref="GetRawUserInfoAsync" />
    public Task<IReadOnlyCollection<UserInfo>> GetAllRawUserInfosAsync(CancellationToken ct = default) =>
        GetAllUserInfosAsync(ct);

    public Task<IReadOnlyList<HumanSearchResult>> SearchUsersAsync(
        string query, PersonSearchFields fields, int limit = 10, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "SearchUsersAsync runs against the cached UserInfo snapshot in " +
            "CachingUserService. If this is being called on the inner UserService " +
            "it indicates a DI registration mistake — IUserManagement should resolve " +
            "to CachingUserService.");

    public async Task<bool> ApplyExpiredDeletionAnonymizationAsync(
        Guid userId, CancellationToken ct = default)
    {
        // Own data only; the cross-section cascade is IAccountDeletionService's.
        var user = await repo.GetByIdAsync(userId, ct);
        if (user is null)
            return false;

        await repo.EraseUserEmailsAsync(userId, await ErasedFingerprintsAsync(user, ct),
            clock.GetCurrentInstant().InUtc().Date, ct);
        return await repo.ApplyExpiredDeletionAnonymizationAsync(userId, ct);
    }

    /// <summary>
    /// Verified addresses and the legacy <c>users.Email</c>, which provisioning still matches on. Unverified rows
    /// stay out (anyone can type someone else's address), and so do fake accounts, whose demo addresses come back.
    /// </summary>
    private async Task<IReadOnlyCollection<byte[]>> ErasedFingerprintsAsync(User user, CancellationToken ct)
    {
        if (user.MarkedFakeAt is not null)
            return [];

        var addresses = (await repo.GetUserEmailsByUserIdAsync(user.Id, ct))
            .Where(e => e.IsVerified)
            .Select(e => e.Email)
            .Append(user.IdentityEmailColumn);
        return addresses
            .Where(ErasedAddressFingerprint.IsRecordable)
            .Select(a => ErasedAddressFingerprint.Normalize(a!))
            .Distinct(StringComparer.Ordinal)
            .Select(ErasedAddressFingerprint.Compute)
            .ToList();
    }

    public Task<IReadOnlyList<Guid>> GetAccountsDueForAnonymizationAsync(
        Instant now, CancellationToken ct = default) =>
        repo.GetAccountsDueForAnonymizationAsync(now, ct);

    public async Task SetPreferredLanguageAsync(Guid userId, string preferredLanguage, CancellationToken ct = default)
    {
        await repo.SetPreferredLanguageAsync(userId, preferredLanguage, ct);
    }

    public async Task SetHighContrastAsync(Guid userId, bool? highContrast, CancellationToken ct = default)
    {
        await repo.SetHighContrastAsync(userId, highContrast, ct);
    }

    public async Task RecordSignInAsync(Guid userId, CancellationToken ct = default)
    {
        try
        {
            await repo.SetLastSignInAsync(userId, clock.GetCurrentInstant(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Failed to record login for user {UserId}; sign-in continues", userId);
        }
    }

    public async Task MarkFakeAsync(Guid userId, Guid actorUserId, string reason, CancellationToken ct = default)
    {
        if (await repo.SetMarkedFakeAsync(userId, clock.GetCurrentInstant(), ct))
            await audit.LogAsync(UsersAuditActions.AccountMarkedFake, AuditSubjectTypes.User, userId, reason, actorUserId);
    }

    public Task<bool> SetDeletionPendingAsync(
        Guid userId, Instant requestedAt, Instant scheduledFor, Instant? eligibleAfter,
        CancellationToken ct = default) =>
        repo.SetDeletionPendingAsync(userId, requestedAt, scheduledFor, eligibleAfter, ct);

    public Task<bool> ClearDeletionAsync(Guid userId, CancellationToken ct = default) =>
        repo.ClearDeletionAsync(userId, ct);

    public async Task<OnboardingResult> SetSuspensionAsync(
        Guid userId, bool suspended, bool adminSuspension = false, CancellationToken ct = default)
    {
        if (await repo.GetByUserIdAsync(userId, ct) is null)
            return new OnboardingResult(false, "NotFound");

        // users.State alone: the reason goes to the audit log and the notification, not the row.
        return await repo.SetSuspensionAsync(userId, suspended, adminSuspension, ct)
            ? new OnboardingResult(true)
            : new OnboardingResult(false, TransitionRefused);
    }

    public async Task<OnboardingResult> SetRejectedAsync(Guid userId, CancellationToken ct = default)
    {
        if (await repo.GetByUserIdAsync(userId, ct) is null)
            return new OnboardingResult(false, "NotFound");

        // users.State alone: the reason, time and reviewer are Consent's review.
        return await repo.SetRejectedAsync(userId, ct)
            ? new OnboardingResult(true)
            : new OnboardingResult(false, TransitionRefused);
    }

    internal async Task<UserProfileAnonymizeResult> AnonymizeProfileForDeletionAsync(
        Guid userId,
        CancellationToken ct = default)
    {
        return new UserProfileAnonymizeResult(await repo.AnonymizeForDeletionByUserIdAsync(userId, ct));
    }

    public Task<IReadOnlySet<Guid>> SuspendProfilesForMissingConsentAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken ct = default) =>
        repo.SuspendManyAsync(userIds, ct);

    public async Task<UserEmailReconcilePlanResult> ApplyUserEmailReconcilePlanAsync(
        Guid userId,
        UserEmailReconcilePlanCommand command,
        CancellationToken ct = default)
    {
        var user = await repo.GetByIdAsync(userId, ct)
            ?? throw new InvalidOperationException("User not found.");
        if (UserStateTransitions.IsTombstone(user))
            throw new InvalidOperationException(
                $"Cannot reconcile email addresses for a {(user.State == UserState.Merged ? "merged" : "deleted")} account.");

        await repo.ApplyUserEmailReconcilePlanAsync(
            rowToDelete: command.RowToDelete,
            rowToUpdate: command.RowToUpdate,
            rowToInsert: command.RowToInsert,
            ct);

        await EnsurePrimaryInvariantAsync(userId, ct);

        return new UserEmailReconcilePlanResult(new HashSet<Guid> { userId });
    }

    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [Account] =
                "Partially retained: the User row survives as a tombstone (its id, the display " +
                "name \"Deleted User\" and a deleted-<id>@deleted.local address) so every other " +
                "section's user-id reference stays resolvable and the erasure itself remains " +
                "provable — GDPR Art. 5(2) accountability. Every identity field on it is " +
                "overwritten and the account is locked out permanently.",
            [Profile] = null,
            [MergedProfiles] = null,
            [ContactFields] = null,
            [UserEmails] =
                "Erased. A one-way fingerprint of each confirmed address and the day it was erased stay on the " +
                "erased list, with no link to the account, so imports and sign-ups never bring the person back " +
                "(legitimate interest, Art. 6(1)(f)). An Admin removes one on request.",
            [VolunteerHistory] = null,
            [Languages] = null
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    /// <summary>Owns the account record: erased after every other contributor.</summary>
    public bool ErasesLast => true;

    public async Task EraseForUserAsync(Guid userId, CancellationToken ct)
    {
        var profile = await repo.GetByUserIdReadOnlyAsync(userId, ct);
        if (profile is not null && ProfilePictureKeys.Resolve(
                profile.Id, profile.ProfilePictureContentType, profile.ProfilePictureStorageKey) is { } pictureKey)
        {
            // Retain the only retryable file reference until deletion succeeds.
            await fileStorage.DeleteAsync(pictureKey, ct);
        }

        await AnonymizeProfileForDeletionAsync(userId, ct);
        await repo.EraseProfileExtrasForUserAsync(userId, ct);
        await ApplyExpiredDeletionAnonymizationAsync(userId, ct);
    }

    public Task<bool> AnonymizeForMergeAsync(
        Guid sourceUserId, Guid targetUserId, Instant now,
        CancellationToken ct = default) =>
        repo.AnonymizeForMergeAsync(sourceUserId, targetUserId, now, ct);

    public async Task ReassignAsync(Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now,
        CancellationToken ct)
    {
        _ = actorUserId;
        await repo.ReassignLoginsToUserAsync(mergedFromUserId, mergedToUserId, ct);
        var sourceProfile = await repo.GetByUserIdReadOnlyAsync(mergedFromUserId, ct);
        var previousKey = sourceProfile is null ? null : ProfilePictureKeys.Resolve(
            sourceProfile.Id, sourceProfile.ProfilePictureContentType, sourceProfile.ProfilePictureStorageKey);
        var keptProfile = await repo.GetByUserIdReadOnlyAsync(mergedToUserId, ct);
        var keptNames = sourceProfile is null || keptProfile is null ? null : KeepProfileDetails(
            keptProfile, await repo.GetByIdAsync(mergedToUserId, ct),
            sourceProfile, await repo.GetByIdAsync(mergedFromUserId, ct), now);
        try
        {
            await repo.ReassignSubAggregatesToUserAsync(
                mergedFromUserId, mergedToUserId, now, keptProfile, keptNames, ct);
        }
        finally
        {
            // A picture the kept profile took over is still in use.
            var kept = await repo.GetByUserIdReadOnlyAsync(mergedToUserId, CancellationToken.None);
            var keptKey = kept is null ? null : ProfilePictureKeys.Resolve(
                kept.Id, kept.ProfilePictureContentType, kept.ProfilePictureStorageKey);
            if (sourceProfile is not null && previousKey is not null
                && !string.Equals(previousKey, keptKey, StringComparison.Ordinal))
                await DeleteSupersededPictureAsync(sourceProfile.Id, previousKey);
        }
    }

    /// <summary>
    /// A merge loses nothing: <paramref name="kept"/> takes every detail it has blank from
    /// <paramref name="archived"/>, and the notes of both. What the kept profile already has wins, so
    /// re-running is a no-op.
    /// </summary>
    /// <returns>The names the kept account takes over, when nobody filled it in; otherwise null.</returns>
    internal static UserNames? KeepProfileDetails(
        Profile kept, User? keptUser, Profile archived, User? archivedUser, Instant now)
    {
        kept.Bio = Blank(kept.Bio) ? archived.Bio : kept.Bio;
        kept.Pronouns = Blank(kept.Pronouns) ? archived.Pronouns : kept.Pronouns;
        kept.ContributionInterests = Blank(kept.ContributionInterests) ? archived.ContributionInterests : kept.ContributionInterests;
        kept.MedicalConditions = Blank(kept.MedicalConditions) ? archived.MedicalConditions : kept.MedicalConditions;
        kept.DateOfBirth ??= archived.DateOfBirth;
        kept.AdminNotes = BothNotes(kept.AdminNotes, archived.AdminNotes);
        kept.BoardNotes = BothNotes(kept.BoardNotes, archived.BoardNotes);

        // A place is one unit: never a city from one account on the other's coordinates.
        if (Blank(kept.City) && Blank(kept.CountryCode) && kept.PlaceId is null)
        {
            kept.City = archived.City;
            kept.CountryCode = archived.CountryCode;
            kept.Latitude = archived.Latitude;
            kept.Longitude = archived.Longitude;
            kept.PlaceId = archived.PlaceId;
        }

        if (Blank(kept.EmergencyContactName) && Blank(kept.EmergencyContactPhone))
        {
            kept.EmergencyContactName = archived.EmergencyContactName;
            kept.EmergencyContactPhone = archived.EmergencyContactPhone;
            kept.EmergencyContactRelationship = archived.EmergencyContactRelationship;
        }

        // The file stays where it is; the kept profile points at it by its stored key.
        if (kept.ProfilePictureContentType is null && archived.ProfilePictureContentType is not null)
        {
            kept.ProfilePictureContentType = archived.ProfilePictureContentType;
            kept.ProfilePictureStorageKey = ProfilePictureKeys.Resolve(
                archived.Id, archived.ProfilePictureContentType, archived.ProfilePictureStorageKey);
        }

        kept.UpdatedAt = now;

        // An account nobody filled in takes the whole name, burner name included, from the one that was.
        return keptUser is not null && archivedUser is not null
            && (Blank(keptUser.FirstName) || Blank(keptUser.LastName))
            && !Blank(archivedUser.FirstName) && !Blank(archivedUser.LastName)
                ? new UserNames(archivedUser.BurnerName ?? archivedUser.FirstName!, archivedUser.FirstName!, archivedUser.LastName!)
                : null;

        static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);

        static string? BothNotes(string? keptNotes, string? archivedNotes) =>
            Blank(archivedNotes) || string.Equals(keptNotes, archivedNotes, StringComparison.Ordinal) ? keptNotes
            : Blank(keptNotes) ? archivedNotes
            : keptNotes!.Contains(archivedNotes!, StringComparison.Ordinal) ? keptNotes
            : $"{keptNotes}\n\n[From merged account]\n{archivedNotes}";
    }

    public async Task<IReadOnlyList<Guid>> GetLoginUsersWithoutEmailsAsync(CancellationToken ct = default)
    {
        var loginUserIds = await repo.GetUserIdsWithExternalLoginsAsync(ct);
        if (loginUserIds.Count == 0)
            return [];

        var withEmail = await repo.GetUserIdsWithEmailsAsync(loginUserIds, ct);
        var withEmailSet = withEmail.ToHashSet();
        return loginUserIds.Where(id => !withEmailSet.Contains(id)).ToList();
    }

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<(string Provider, string ProviderKey)>>>
        GetExternalLoginsByUserIdsAsync(
            IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        repo.GetExternalLoginsByUserIdsAsync(userIds, ct);

    internal const string Account = "Account";
    internal const string Profile = "Profile";
    internal const string MergedProfiles = "MergedProfiles";
    internal const string ContactFields = "ContactFields";
    internal const string UserEmails = "UserEmails";
    internal const string VolunteerHistory = "VolunteerHistory";
    internal const string Languages = "Languages";

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        var allUsers = (await repo.GetAllAsync(ct)).ToDictionary(u => u.Id);
        if (!allUsers.TryGetValue(userId, out var user))
        {
            return [
                new UserDataSlice(Account, null),
                new UserDataSlice(Profile, null)
            ];
        }

        var visited = new HashSet<Guid> { userId };
        while (user.MergedToUserId is { } next && visited.Add(next) &&
               allUsers.TryGetValue(next, out var target))
        {
            user = target;
        }
        userId = user.Id;

        // The Workspace identity is Google's export slice; the legacy per-row flags stay here.
        var userEmails = await repo.GetUserEmailsByUserIdAsync(userId, ct);
        var effectiveEmail = userEmails
            .Where(e => e.IsVerified)
            .MaxBy(e => e.IsPrimary)?.Email ?? user.IdentityEmailColumn;

        var shaped = new
        {
            user.Id,
            Email = effectiveEmail,
            user.DisplayName,
            user.PreferredLanguage,
            user.HighContrast,
            ContactSource = user.ContactSource?.ToString(),
            State = user.State.ToString(),
            DeletionRequestedAt = user.DeletionRequestedAt.ToIso8601(),
            DeletionScheduledFor = user.DeletionScheduledFor.ToIso8601(),
            DeletionEligibleAfter = user.DeletionEligibleAfter.ToIso8601(),
            CreatedAt = user.CreatedAt.ToIso8601(),
            LastSignInAt = user.LastSignInAt.ToIso8601()
        };

        var profile = await repo.GetByUserIdReadOnlyAsync(userId, ct);

        var contactFields = await repo.GetContactFieldsByUserIdAsync(userId, ct);

        var volunteerHistory = profile?.VolunteerHistory
            .OrderByDescending(v => v.Date)
            .ThenByDescending(v => v.CreatedAt)
            .ToList() ?? (IReadOnlyList<VolunteerHistoryEntry>)[];

        var profileLanguages = await repo.GetLanguagesAsync(userId, ct);

        var profileSlice = profile is null
            ? new UserDataSlice(Profile, null)
            : new UserDataSlice(Profile, ShapeProfileForExport(user, profile));

        // Folds keep health data on archived rows, so walk back from the survivor and export every
        // retained profile.
        var sourcesByTarget = allUsers.Values.Where(u => u.MergedToUserId is not null)
            .ToLookup(u => u.MergedToUserId!.Value);
        var mergedIds = new HashSet<Guid> { userId };
        var pending = new Queue<Guid>([userId]);
        while (pending.TryDequeue(out var targetId))
        {
            foreach (var source in sourcesByTarget[targetId])
            {
                if (mergedIds.Add(source.Id))
                    pending.Enqueue(source.Id);
            }
        }
        mergedIds.Remove(userId);

        var mergedProfiles = mergedIds.Count == 0 ? [] : await repo.GetAllProfilesAsync(ct);
        var mergedProfileSlice = new UserDataSlice(MergedProfiles, mergedProfiles
            .Where(p => mergedIds.Contains(p.UserId))
            .Select(p => new
            {
                p.UserId,
                Profile = ShapeProfileForExport(allUsers[p.UserId], p)
            }).ToList());

        var contactFieldSlice = new UserDataSlice(ContactFields, contactFields.Select(cf => new
        {
            cf.FieldType,
            Label = cf.DisplayLabel,
            cf.Value,
            cf.Visibility
        }).ToList());

        var userEmailsSlice = new UserDataSlice(UserEmails, userEmails.Select(e => new
        {
            e.Email,
            e.IsVerified,
            // JSON keys pinned: GDPR export stability.
            IsOAuth = e.Provider != null,
            IsNotificationTarget = e.IsPrimary,
            VerificationSentAt = e.VerificationSentAt.ToIso8601(),
            CreatedAt = e.CreatedAt.ToIso8601(),
            UpdatedAt = e.UpdatedAt.ToIso8601(),
            e.Visibility
        }).ToList());

        var volunteerHistorySlice = new UserDataSlice(VolunteerHistory, volunteerHistory.Select(vh => new
        {
            Date = vh.Date.ToInvariantDate(),
            vh.EventName,
            vh.Description,
            CreatedAt = vh.CreatedAt.ToIso8601()
        }).ToList());

        var languagesSlice = new UserDataSlice(Languages, profileLanguages.Select(pl => new
        {
            pl.LanguageCode,
            pl.Proficiency
        }).ToList());

        return
        [
            new UserDataSlice(Account, shaped),
            profileSlice,
            mergedProfileSlice,
            contactFieldSlice,
            userEmailsSlice,
            volunteerHistorySlice,
            languagesSlice
        ];
    }

    private static object ShapeProfileForExport(User user, Profile profile) =>
        new
        {
            // JSON keys pinned: GDPR export stability. The names live on the users row.
            BurnerName = user.BurnerName ?? string.Empty,
            FirstName = user.FirstName ?? string.Empty,
            LastName = user.LastName ?? string.Empty,
            Birthday = profile.DateOfBirth is not null
                ? string.Create(CultureInfo.InvariantCulture, $"{profile.DateOfBirth.Value.Month:D2}-{profile.DateOfBirth.Value.Day:D2}")
                : null,
            profile.City,
            profile.CountryCode,
            profile.Latitude,
            profile.Longitude,
            profile.Bio,
            profile.Pronouns,
            profile.ContributionInterests,
            profile.BoardNotes,
            // JSON key pinned: GDPR export stability.
            IsSuspended = user.State is UserState.Suspended or UserState.AdminSuspended,
            profile.NoPriorBurnExperience,
            profile.EmergencyContactName,
            profile.EmergencyContactPhone,
            profile.EmergencyContactRelationship,
            profile.MedicalConditions,
            profile.HasCustomProfilePicture,
            CreatedAt = profile.CreatedAt.ToIso8601(),
            UpdatedAt = profile.UpdatedAt.ToIso8601()
        };

    /// <summary>The address belongs to an erased account; only an Admin can take it off the list.</summary>
    internal const string ErasedErrorKey = "Users_Email_Erased";

    private async Task<bool> IsErasedAsync(string email, CancellationToken ct) =>
        await repo.GetErasedOnAsync(ErasedAddressFingerprint.Compute(email), ct) is not null;

    private static readonly TrackedLock EmailAdditionLock = new("UserService.EmailAddition");

    public async Task<UserEmailAddResult> AddUserEmailAsync(
        Guid userId,
        UserEmailAddCommand command,
        CancellationToken ct = default)
    {
        var email = command.Email.Trim();
        var normalizedEmail = EmailNormalization.NormalizeForComparison(email);
        var alternateEmail = EmailLookupAliases.GetAlternate(normalizedEmail);

        if (email.Length > 256 || !new EmailAddressAttribute().IsValid(email))
            return Refuse("Validation_EmailAddress");

        // An unverified add proves nothing and stays allowed; its confirmation is refused instead.
        if (command.IsVerified && await IsErasedAsync(email, ct))
            return Refuse(ErasedErrorKey);

        using var addition = await EmailAdditionLock.AcquireAsync(logger, ct);
        var rows = await repo.GetUserEmailsByAddressAsync(normalizedEmail, alternateEmail, ct);
        var existing = rows.FirstOrDefault(e => e.UserId == userId);
        if (existing is not null)
        {
            if (command.IgnoreExisting)
                return new UserEmailAddResult(existing.Id, Added: false, IsConflict: false);

            return Refuse("Users_Profile_EmailAlreadyAdded");
        }

        var isConflict = rows.Any(e => e.UserId != userId && e.IsVerified);
        // A verified insert has no merge flow to hand the conflict to.
        if (isConflict && command.IsVerified)
            return Refuse("Users_Profile_EmailVerifiedOnAnotherAccount");

        var user = await repo.GetByIdAsync(userId, ct);
        if (user is null || UserStateTransitions.IsTombstone(user))
            return Refuse("Users_EmailUpdate_AccountUnavailable");

        var now = clock.GetCurrentInstant();
        var row = new UserEmail
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Email = email,
            IsVerified = command.IsVerified,
            IsPrimary = false,
            Visibility = command.Visibility,
            Provider = command.Provider,
            ProviderKey = command.ProviderKey,
            VerificationSentAt = command.VerificationSentAt,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await repo.AddUserEmailAsync(row, ct);
        // The row has committed; finish its required invariant repairs after a browser disconnect.
        await EnsurePrimaryInvariantAsync(row.UserId, CancellationToken.None);
        return new UserEmailAddResult(row.Id, Added: true, isConflict);

        UserEmailAddResult Refuse(string key)
        {
            logger.LogWarning("Email addition refused for user {UserId}: {ErrorKey}", userId, key);
            return new UserEmailAddResult(Guid.Empty, Added: false, IsConflict: false, ErrorKey: key);
        }
    }

    public async Task<UpdateEmailResult> UpdateUserEmailAsync(
        Guid userId,
        Guid emailId,
        UserEmailUpdateCommand command,
        CancellationToken ct = default)
    {
        var changed = false;

        if (command.MarkVerified)
        {
            var email = await repo.GetUserEmailForUserAsync(emailId, userId, ct);
            if (email is null) return new UpdateEmailResult(false, "Users_EmailUpdate_NotFound");

            if (email.IsVerified || email.Provider is not null)
                return new UpdateEmailResult(false, "Users_Profile_InvalidVerificationLink");

            if (await IsErasedAsync(email.Email, ct))
            {
                // Not left behind in clear on an account it can never be confirmed on.
                await repo.RemoveUserEmailAsync(email, ct);
                logger.LogWarning("Verification refused for user {UserId}, email row {EmailId}: address was erased",
                    userId, emailId);
                return new UpdateEmailResult(false, ErasedErrorKey);
            }

            email.IsVerified = true;
            email.UpdatedAt = clock.GetCurrentInstant();
            await repo.UpdateUserEmailAsync(email, ct);
            // Verification has committed; primary repair is part of completing it.
            await EnsurePrimaryInvariantAsync(userId, CancellationToken.None);
            changed = true;
        }

        if (command.Primary == UserEmailPrimaryChange.MakePrimary)
        {
            var primary = await SetPrimaryEmailAsync(userId, emailId, ct);
            if (!primary.Succeeded) return primary;
            changed = true;
        }
        else if (command.Primary == UserEmailPrimaryChange.ClearDuplicatePrimary)
        {
            changed |= await ClearDuplicatePrimaryAsync(userId, emailId, ct);
        }

        if (command.ChangeVisibility)
        {
            var row = await repo.GetUserEmailForUserAsync(emailId, userId, ct);
            if (row is null) return new UpdateEmailResult(false, "Users_EmailUpdate_NotFound");
            row.Visibility = command.Visibility;
            row.UpdatedAt = clock.GetCurrentInstant();
            await repo.UpdateUserEmailAsync(row, ct);
            changed = true;
        }

        return new UpdateEmailResult(changed);
    }

    public async Task<bool> RemoveUserEmailAsync(
        Guid userId,
        Guid emailId,
        UserEmailRemoveCommand command,
        CancellationToken ct = default)
    {
        var email = await repo.GetUserEmailForUserAsync(emailId, userId, ct)
            ?? throw new InvalidOperationException("Email not found.");

        var hasProvider = !string.IsNullOrEmpty(email.Provider);
        if (command.Mode == UserEmailRemovalMode.PlainEmail && hasProvider)
            return false;
        if (command.Mode == UserEmailRemovalMode.ProviderLinkedEmail && !hasProvider)
            return false;

        if (command.PreserveLastVerifiedEmail && email.IsVerified)
        {
            var allEmails = await repo.GetUserEmailsByUserIdAsync(userId, ct);
            var verifiedRemaining = allEmails.Count(e => e.IsVerified && e.Id != emailId);

            if (verifiedRemaining == 0)
            {
                throw new ValidationException(
                    "Cannot remove your last verified email. Add another verified email first " +
                    "so you can still receive system notifications.");
            }
        }

        await repo.RemoveUserEmailAsync(email, ct);

        if (command.RepairInvariants)
        {
            // Removal has committed; leave the remaining verified addresses usable.
            await EnsurePrimaryInvariantAsync(userId, CancellationToken.None);
        }

        return true;
    }

    private async Task<UpdateEmailResult> SetPrimaryEmailAsync(Guid userId, Guid emailId, CancellationToken ct)
    {
        var emails = (await repo.GetUserEmailsByUserIdAsync(userId, ct)).ToList();

        var target = emails.FirstOrDefault(e => e.Id == emailId);
        if (target is null) return new UpdateEmailResult(false, "Users_EmailUpdate_NotFound");

        if (!target.IsVerified)
            return new UpdateEmailResult(false, "Users_EmailUpdate_UnverifiedTarget");

        var now = clock.GetCurrentInstant();
        var changed = new List<UserEmail>();
        foreach (var email in emails)
        {
            var shouldBePrimary = email.Id == emailId;
            if (email.IsPrimary != shouldBePrimary)
            {
                email.IsPrimary = shouldBePrimary;
                email.UpdatedAt = now;
                changed.Add(email);
            }
        }

        if (changed.Count > 0)
            await repo.UpdateUserEmailsAsync(changed, ct);
        return new UpdateEmailResult(true);
    }

    private async Task<bool> ClearDuplicatePrimaryAsync(Guid userId, Guid emailId, CancellationToken ct)
    {
        var row = await repo.GetUserEmailForUserAsync(emailId, userId, ct);
        if (row is null || !row.IsPrimary) return false;

        var allEmails = await repo.GetUserEmailsByUserIdAsync(userId, ct);
        if (allEmails.Count(e => e.IsPrimary && e.IsVerified) <= 1) return false;

        row.IsPrimary = false;
        row.UpdatedAt = clock.GetCurrentInstant();
        await repo.UpdateUserEmailAsync(row, ct);
        return true;
    }

    internal async Task EnsurePrimaryInvariantAsync(Guid userId, CancellationToken ct)
    {
        var emails = (await repo.GetUserEmailsByUserIdAsync(userId, ct)).ToList();
        var verified = emails.Where(e => e.IsVerified).ToList();
        if (verified.Count == 0)
            return;

        var currentPrimaries = verified.Where(e => e.IsPrimary).ToList();

        var winner =
            verified.FirstOrDefault(e => e.Email.EndsWith("@nobodies.team", StringComparison.OrdinalIgnoreCase))
            ?? currentPrimaries.MinBy(e => e.Id)
            ?? verified.OrderByDescending(e => e.UpdatedAt).ThenBy(e => e.Id).First();

        if (currentPrimaries.Count == 1 && currentPrimaries[0].Id == winner.Id)
            return;

        var now = clock.GetCurrentInstant();
        var changed = new List<UserEmail>();
        foreach (var row in verified)
        {
            var shouldBePrimary = row.Id == winner.Id;
            if (row.IsPrimary != shouldBePrimary)
            {
                row.IsPrimary = shouldBePrimary;
                row.UpdatedAt = now;
                changed.Add(row);
            }
        }

        if (changed.Count > 0)
            await repo.UpdateUserEmailsAsync(changed, ct);
    }

    private static readonly TrackedLock[] ProfileStubLocks = Enumerable
        .Range(0, 32)
        .Select(i => new TrackedLock($"UserService.ProfileStub[{i}]"))
        .ToArray();

    private static TrackedLock ProfileStubLockFor(Guid userId) =>
        ProfileStubLocks[(uint)userId.GetHashCode() % (uint)ProfileStubLocks.Length];

    public async Task<bool> EnsureStubProfileAsync(
        Guid userId,
        string? burnerName = null,
        string? firstName = null,
        string? lastName = null,
        CancellationToken ct = default,
        Guid? actorUserId = null)
    {
        using var _ = await ProfileStubLockFor(userId).AcquireAsync(logger, ct);

        var existing = await repo.GetByUserIdAsync(userId, ct);
        if (existing is not null) return false;

        var info = await GetUserInfoAsync(userId, ct);
        if (info is null)
            return false;

        if (info.IsTombstone)
        {
            logger.LogError(
                "EnsureStubProfileAsync called for tombstone user {UserId} (MergedAt={MergedAt}) - refusing to create Stub Profile",
                userId, info.MergedAt);
            return false;
        }

        // OAuth/import creation seeds User.BurnerName before any Profile exists; keep it when the
        // caller gives none.
        var user = await repo.GetByIdAsync(userId, ct);
        var resolvedBurnerName = burnerName ?? user?.BurnerName;

        var now = clock.GetCurrentInstant();
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var names = new UserNames(
            (resolvedBurnerName ?? string.Empty).Trim(),
            (firstName ?? string.Empty).Trim(),
            (lastName ?? string.Empty).Trim());

        // Seeded names (magic-link signup) promote straight to Active; import/OAuth stubs carry no
        // legal names and stay Bare. The repository derives User.State.
        await repo.AddAsync(profile, ct, names);
        if (actorUserId.HasValue)
            await audit.LogAsync(UsersAuditActions.StubProfileBackfilled, AuditSubjectTypes.User, userId,
                "Created missing profile.", actorUserId.Value);
        return true;
    }

    public async Task SaveProfileAsync(
        Guid userId,
        UserProfileSaveCommand command,
        byte[]? profilePictureData = null,
        CancellationToken ct = default,
        IReadOnlyList<CvEntry>? volunteerHistory = null)
    {
        using var _ = await ProfileStubLockFor(userId).AcquireAsync(logger, ct);

        var now = clock.GetCurrentInstant();
        var profile = await repo.GetByUserIdAsync(userId, ct);

        if (profile is null)
        {
            profile = new Profile
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                CreatedAt = now,
                UpdatedAt = now,
            };
            await repo.AddAsync(profile, ct);
        }

        var previousPictureKey = ProfilePictureKeys.Resolve(
            profile.Id, profile.ProfilePictureContentType, profile.ProfilePictureStorageKey);

        profile.City = command.City;
        profile.CountryCode = command.CountryCode;
        profile.Latitude = command.Latitude;
        profile.Longitude = command.Longitude;
        profile.PlaceId = command.PlaceId;
        profile.Bio = command.Bio?.TrimEnd();
        profile.Pronouns = command.Pronouns;
        profile.ContributionInterests = command.ContributionInterests?.TrimEnd();
        profile.BoardNotes = command.BoardNotes?.TrimEnd();
        profile.EmergencyContactName = command.EmergencyContactName;
        profile.EmergencyContactPhone = command.EmergencyContactPhone;
        profile.EmergencyContactRelationship = command.EmergencyContactRelationship;
        profile.NoPriorBurnExperience = command.NoPriorBurnExperience;

        profile.UpdatedAt = now;

        // Year 4 is a leap year, so Feb 29 validates.
        if (command.BirthdayMonth is >= 1 and <= 12 && command.BirthdayDay is >= 1 and <= 31)
        {
            try
            {
                profile.DateOfBirth = new LocalDate(4, command.BirthdayMonth.Value, command.BirthdayDay.Value);
            }
            catch (ArgumentOutOfRangeException)
            {
                profile.DateOfBirth = null;
            }
        }
        else
        {
            profile.DateOfBirth = null;
        }

        // Every upload lands on a fresh key, so the previous bytes survive until the metadata save commits.
        var pictureMutation = command.PictureMutation;
        string? newPictureKey = null;
        if (pictureMutation == UserProfilePictureMutation.Set
            && profilePictureData is not null && command.ProfilePictureContentType is not null)
        {
            try
            {
                newPictureKey = ProfilePictureKeys.NewVersioned(profile.UserId, command.ProfilePictureContentType);
                await fileStorage.SaveAsync(newPictureKey, profilePictureData, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex,
                    "Failed to write profile picture for {ProfileId}; preserving the previous picture metadata",
                    profile.Id);
                newPictureKey = null;
                pictureMutation = UserProfilePictureMutation.None;
            }
        }

        switch (pictureMutation)
        {
            case UserProfilePictureMutation.Remove:
                profile.ProfilePictureContentType = null;
                profile.ProfilePictureStorageKey = null;
                break;
            case UserProfilePictureMutation.Set:
                profile.ProfilePictureContentType = command.ProfilePictureContentType;
                profile.ProfilePictureStorageKey = newPictureKey;
                break;
        }

        var currentPictureKey = ProfilePictureKeys.Resolve(
            profile.Id, profile.ProfilePictureContentType, profile.ProfilePictureStorageKey);
        try
        {
            await repo.UpdateAsync(profile, ct, volunteerHistory,
                new UserNames(command.BurnerName, command.FirstName, command.LastName));
        }
        finally
        {
            if (newPictureKey is not null || !string.Equals(previousPictureKey, currentPictureKey, StringComparison.Ordinal))
                await DeleteSupersededPictureAsync(profile.Id, previousPictureKey, newPictureKey);
        }
    }

    internal async Task DeleteSupersededPictureAsync(Guid profileId, params string?[] keys)
    {
        var candidates = keys.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (candidates.Count == 0) return;
        try
        {
            var picture = await repo.GetProfilePictureLocationAsync(profileId, CancellationToken.None);
            var currentKey = picture is { } current
                ? ProfilePictureKeys.Resolve(profileId, current.ContentType, current.StorageKey)
                : null;
            foreach (var key in candidates.Where(key => !string.Equals(key, currentKey, StringComparison.Ordinal)))
            {
                try
                {
                    await fileStorage.DeleteAsync(key, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to delete superseded profile picture for {ProfileId}", profileId);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to verify profile picture references for {ProfileId}; retaining files", profileId);
        }
    }

    /// <summary>
    /// Every picture whose file is still named by a profile id (<c>users.profile-pictures-by-user-id</c>);
    /// <c>Stored</c> is false when the file is missing.
    /// </summary>
    internal async Task<IReadOnlyList<(Guid UserId, string Key, bool Stored)>> GetProfileKeyedPicturesAsync(
        CancellationToken ct)
    {
        var profiles = await repo.GetAllProfilesAsync(ct);
        var stored = (await fileStorage.ListAsync(ProfilePictureKeys.Prefix, ct))
            .Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        return [.. ProfileKeyed(profiles).Select(p => (p.Profile.UserId, p.Key, stored.Contains(p.Key)))];
    }

    /// <summary>
    /// Copies each profile-keyed picture to a fresh user-id key and points the profile at it. Moves
    /// nothing while any of their files is missing: a missing file means the storage needs looking at
    /// first. The old files go once every move has committed and nothing references them.
    /// <paramref name="refreshCache"/> runs for each moved user once its profile row commits. Returns
    /// the pictures moved.
    /// </summary>
    internal async Task<int> RekeyProfilePicturesAsync(
        Guid actorUserId, Func<Guid, Task> refreshCache, CancellationToken ct)
    {
        var pending = await GetProfileKeyedPicturesAsync(ct);
        if (pending.Count(p => !p.Stored) is var missing and > 0)
        {
            logger.LogWarning("Profile pictures not moved: {Missing} picture file(s) missing", missing);
            return 0;
        }

        var movedFrom = new List<string>();
        try
        {
            foreach (var (userId, oldKey, _) in pending)
            {
                var profile = await repo.GetByUserIdAsync(userId, ct);
                if (profile?.ProfilePictureContentType is not { } contentType
                    || !string.Equals(oldKey, ProfilePictureKeys.Resolve(
                        profile.Id, contentType, profile.ProfilePictureStorageKey), StringComparison.Ordinal))
                    continue; // Changed since the scan; the status shows what is still pending.

                var bytes = await fileStorage.TryReadAsync(oldKey, ct)
                    ?? throw new InvalidOperationException($"Profile picture file {oldKey} disappeared during the move");
                var newKey = ProfilePictureKeys.NewVersioned(profile.UserId, contentType);
                await fileStorage.SaveAsync(newKey, bytes, ct);
                profile.ProfilePictureStorageKey = newKey;
                // Whichever key the row committed survives: the cleanup below and the one at the end
                // each delete only a key no profile references.
                movedFrom.Add(oldKey);
                try
                {
                    await repo.UpdateAsync(profile, ct);
                }
                finally
                {
                    await DeleteSupersededPictureAsync(profile.Id, newKey);
                    await refreshCache(profile.UserId);
                }

                await audit.LogAsync(UsersAuditActions.ProfilePictureRekeyed, AuditSubjectTypes.User, profile.UserId,
                    $"Profile picture moved from {oldKey} to {newKey}", actorUserId);
            }
        }
        finally
        {
            await DeleteUnreferencedPicturesAsync(movedFrom);
        }

        return movedFrom.Count;
    }

    private async Task DeleteUnreferencedPicturesAsync(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) return;
        var referenced = (await repo.GetAllProfilesAsync(CancellationToken.None))
            .Select(p => ProfilePictureKeys.Resolve(p.Id, p.ProfilePictureContentType, p.ProfilePictureStorageKey))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var key in keys.Distinct(StringComparer.Ordinal).Where(k => !referenced.Contains(k)))
        {
            try
            {
                await fileStorage.DeleteAsync(key, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete moved profile picture {Key}", key);
            }
        }
    }

    // A merged profile can point at another user's picture; only a file named by a profile id is legacy.
    private static IEnumerable<(Profile Profile, string Key)> ProfileKeyed(IReadOnlyList<Profile> profiles)
    {
        var profileIds = profiles.Select(p => p.Id).ToHashSet();
        foreach (var profile in profiles)
        {
            if (ProfilePictureKeys.Resolve(profile.Id, profile.ProfilePictureContentType, profile.ProfilePictureStorageKey)
                    is { } key
                && ProfilePictureKeys.NamedId(key) is { } id && id != profile.UserId && profileIds.Contains(id))
                yield return (profile, key);
        }
    }

    public async Task SaveMedicalConditionsAsync(
        Guid userId,
        string? medicalConditions,
        CancellationToken ct = default)
    {
        using var _ = await ProfileStubLockFor(userId).AcquireAsync(logger, ct);

        var now = clock.GetCurrentInstant();
        var profile = await repo.GetByUserIdAsync(userId, ct);
        if (profile is null)
        {
            profile = new Profile
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                CreatedAt = now,
                UpdatedAt = now,
            };
            await repo.AddAsync(profile, ct);
        }

        profile.MedicalConditions = medicalConditions;
        profile.UpdatedAt = now;

        await repo.UpdateAsync(profile, ct);
    }

    public async Task<UserProfileLanguagesSaveResult> SaveProfileLanguagesAsync(
        Guid userId,
        IReadOnlyList<ProfileLanguageInfo> languages,
        CancellationToken ct = default)
    {
        var rows = languages
            .Select(l => new ProfileLanguage
            {
                Id = l.Id == Guid.Empty ? Guid.NewGuid() : l.Id,
                UserId = userId,
                LanguageCode = l.LanguageCode,
                Proficiency = l.Proficiency,
            })
            .ToList();

        await repo.ReplaceLanguagesAsync(userId, rows, ct);
        return new UserProfileLanguagesSaveResult(true, userId);
    }

    public async ValueTask<UserInfo?> GetUserInfoAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await repo.GetByIdAsync(userId, ct);
        if (user is null) return null;

        var userEmails = await repo.GetUserEmailsByUserIdAsync(userId, ct);
        var externalLoginsMap = await repo.GetExternalLoginsByUserIdsAsync([userId], ct);
        var externalLogins = externalLoginsMap.TryGetValue(userId, out var logins)
            ? logins
            : [];

        var profile = await repo.GetByUserIdReadOnlyAsync(userId, ct);
        IReadOnlyList<ContactField> contactFields = [];
        IReadOnlyList<ProfileLanguage> languages = [];
        IReadOnlyList<VolunteerHistoryEntry> volunteerHistory = [];
        if (profile is not null)
        {
            contactFields = await repo.GetContactFieldsByUserIdAsync(userId, ct);
            languages = profile.Languages.ToList();
            volunteerHistory = profile.VolunteerHistory.ToList();
        }

        var info = UserInfoFactory.Create(
            user, userEmails, externalLogins,
            profile, contactFields, languages, volunteerHistory);

        return info;
    }

    public async Task<IReadOnlyCollection<UserInfo>> GetAllUserInfosAsync(CancellationToken ct = default)
    {
        var users = await repo.GetAllAsync(ct);
        if (users.Count == 0) return [];

        var userIds = users.Select(u => u.Id).ToList();

        var allEmails = await repo.GetAllUserEmailsAsync(ct);
        var emailsByUser = allEmails
            .GroupBy(e => e.UserId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<UserEmail>)g.ToList());

        var loginsByUser = await repo.GetExternalLoginsByUserIdsAsync(userIds, ct);

        var profiles = await repo.GetAllProfilesAsync(ct);
        var profileByUser = profiles.ToDictionary(p => p.UserId);

        var allContactFields = await repo.GetAllContactFieldsAsync(ct);
        var contactFieldsByUser = allContactFields
            .GroupBy(c => c.UserId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ContactField>)g.ToList());

        return users.Select(user =>
        {
            var emails = emailsByUser.TryGetValue(user.Id, out var es) ? es : [];
            var logins = loginsByUser.TryGetValue(user.Id, out var ls) ? ls : [];
            profileByUser.TryGetValue(user.Id, out var profile);
            IReadOnlyList<ContactField> contactFields = [];
            IReadOnlyList<ProfileLanguage> languages = [];
            IReadOnlyList<VolunteerHistoryEntry> volunteerHistory = [];
            if (profile is not null)
            {
                contactFields = contactFieldsByUser.TryGetValue(user.Id, out var cf) ? cf : [];
                languages = profile.Languages.ToList();
                volunteerHistory = profile.VolunteerHistory.ToList();
            }

            return UserInfoFactory.Create(
                user, emails, logins,
                profile, contactFields, languages, volunteerHistory);
        }).ToList();
    }

    public async ValueTask<IReadOnlyDictionary<Guid, UserInfo>> GetUserInfosAsync(
        IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var requested = userIds as IReadOnlySet<Guid> ?? new HashSet<Guid>(userIds);
        if (requested.Count == 0)
            return new Dictionary<Guid, UserInfo>();

        var all = await GetAllUserInfosAsync(ct);
        return all
            .Where(u => requested.Contains(u.Id))
            .ToDictionary(u => u.Id);
    }

    /// <summary>Verified rows only, matching the address or its gmail/googlemail alternate.</summary>
    /// <remarks>
    /// Verified-only is load-bearing: Google sync asks which account owns an address, and an
    /// unverified address must never resolve. The snapshot match is <c>CachingUserService</c>'s;
    /// repeating it here would re-derive the whole snapshot on every miss.
    /// </remarks>
    public async Task<UserInfo?> GetByEmailOrAlternateAsync(string email, CancellationToken ct = default)
    {
        var normalized = EmailNormalization.NormalizeForComparison(email);
        var alternate = EmailLookupAliases.GetAlternate(normalized);

        // The query needs the alternate (ILIKE matches the literal string); the in-memory re-check
        // doesn't, since EmailsMatch folds gmail/googlemail on both sides.
        var rows = await repo.GetUserEmailsByAddressAsync(normalized, alternate, ct);

        var match = rows
            .Where(r => r.IsVerified && EmailNormalization.EmailsMatch(r.Email, normalized))
            .MaxBy(r => r.IsPrimary);

        return match is null ? null : await GetUserInfoAsync(match.UserId, ct);
    }
}
