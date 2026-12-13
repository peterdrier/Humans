using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using NodaTime;
using Humans.Audit.Contracts;
using Humans.Users.Data.Repositories;
using Humans.Users.Contracts;
using Humans.Base.Helpers;
using Humans.Base.Threading;
using Humans.Users.Helpers;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace Humans.Users.Services;

internal sealed class UserEmailService(
    IUserRepository repository,
    IUserManagement userService,
    UserManager<User> userManager,
    IClock clock,
    IAuditLogService auditLogService,
    IEnumerable<IUserEmailLock> emailLocks,
    IEnumerable<IUserEmailRemovalListener> removalListeners,
    IDataProtectionProvider dataProtection,
    UsersEmails usersEmails,
    IOptions<EmailSettings> emailSettings,
    IEmailService emailService,
    UsersCaller usersCaller,
    ILogger<UserEmailService> logger) : IUserEmailService, IUserMerge
{
    // Keep the last-sign-in check and removal together across request scopes.
    private static readonly ConcurrentDictionary<Guid, TrackedLock> RemovalLocks = new();

    public async Task<UpdateEmailResult> SetPrimaryAsync(
        Guid userId, Guid emailId, CancellationToken cancellationToken = default)
    {
        var actorUserId = await usersCaller.RequireSelfOrUsersAdminAsync(userId, cancellationToken);
        var result = await userService.UpdateUserEmailAsync(
            userId,
            emailId,
            new UserEmailUpdateCommand(Primary: UserEmailPrimaryChange.MakePrimary),
            cancellationToken);
        if (result.Succeeded)
            await LogEmailChangeAsync(UsersAuditActions.UserEmailPrimarySet, userId, emailId,
                $"Set primary email row {emailId}", actorUserId);
        return result;
    }

    public async Task<UpdateEmailResult> SetVisibilityAsync(
        Guid userId, Guid emailId, ContactFieldVisibility? visibility,
        CancellationToken cancellationToken = default)
    {
        var actorUserId = await usersCaller.RequireSelfOrUsersAdminAsync(userId, cancellationToken);
        var result = await userService.UpdateUserEmailAsync(
            userId,
            emailId,
            new UserEmailUpdateCommand(ChangeVisibility: true, Visibility: visibility),
            cancellationToken);
        if (result.Succeeded)
            await LogEmailChangeAsync(UsersAuditActions.UserEmailVisibilityChanged, userId, emailId,
                $"Changed visibility on email row {emailId} to {(visibility?.ToString() ?? "hidden")}", actorUserId);
        return result;
    }

    public async Task<DeleteEmailResult> DeleteEmailAsync(
        Guid userId, Guid emailId, CancellationToken cancellationToken = default) =>
        await DeleteEmailCoreAsync(userId, emailId,
            await usersCaller.RequireSelfOrUsersAdminAsync(userId, cancellationToken), cancellationToken);

    public Task<DeleteEmailResult> DeletePlainEmailAsync(
        Guid userId, Guid emailId, CancellationToken cancellationToken = default) =>
        DeleteEmailCoreAsync(userId, emailId, actorUserId: null, cancellationToken);

    private async Task<DeleteEmailResult> DeleteEmailCoreAsync(
        Guid userId, Guid emailId, Guid? actorUserId, CancellationToken cancellationToken)
    {
        using var removal = await RemovalLocks.GetOrAdd(userId,
            static id => new TrackedLock($"Users.EmailRemoval[{id}]")).AcquireAsync(logger, cancellationToken);
        var email = await repository.GetUserEmailForUserAsync(emailId, userId, cancellationToken);
        if (email is null)
            return new DeleteEmailResult(false, "Users_EmailUpdate_NotFound");

        if (!string.IsNullOrEmpty(email.Provider))
        {
            // Provider-attached rows must go through UnlinkAsync; this guards non-UI callers.
            return new DeleteEmailResult(false, "Users_EmailGrid_DeleteRejectedHasProvider");
        }

        // Block removing the primary: the user must promote another verified email first, or
        // they can delete their own sign-in/notification target.
        if (email.IsPrimary)
        {
            return new DeleteEmailResult(false, "Users_EmailGrid_DeletePrimaryBlocked");
        }

        // Block deleting the last verified row: the user would silently lose all notifications.
        if (email.IsVerified)
        {
            var allEmails = await repository.GetUserEmailsByUserIdAsync(userId, cancellationToken);
            var verifiedRemaining = allEmails.Count(e => e.IsVerified && e.Id != emailId);

            if (verifiedRemaining == 0)
            {
                return new DeleteEmailResult(false, "Users_EmailDelete_LastVerifiedBlocked");
            }
        }

        // Block removing a ticket-linked email: the next vendor re-sync could un-match the ticket.
        if (await IsAddressLockedAsync(userId, email.Email, cancellationToken))
        {
            return new DeleteEmailResult(false, "Users_EmailGrid_DeleteTicketLinkedBlocked");
        }

        var removed = await userService.RemoveUserEmailAsync(
            userId,
            emailId,
            new UserEmailRemoveCommand(UserEmailRemovalMode.PlainEmail),
            cancellationToken);
        if (removed)
        {
            await AddressRemovedAsync(userId, email.Email, CancellationToken.None);
            // Without an actor the caller is transactional provisioning, which audits after its commit.
            if (actorUserId is { } actor)
                await LogEmailChangeAsync(UsersAuditActions.UserEmailDeleted, userId, emailId,
                    $"Deleted email row {emailId}", actor);
        }
        return new DeleteEmailResult(removed);
    }

    /// <inheritdoc />
    // Caller invalidates the cache after this completes.
    public Task ReassignAsync(Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now,
        CancellationToken ct) =>
        repository.ReassignUserEmailsToUserAsync(
            mergedFromUserId, mergedToUserId, now, ct);

    public Task<UserEmailAddResult> AddVerifiedEmailAsync(
        Guid userId, string email, CancellationToken cancellationToken = default) =>
        AddVerifiedEmailCoreAsync(userId, email, actorUserId: null, cancellationToken);

    public async Task<UserEmailAddResult> AdminAddVerifiedEmailAsync(
        Guid userId, string email, CancellationToken cancellationToken = default) =>
        await AddVerifiedEmailCoreAsync(userId, email,
            await usersCaller.RequireAdminAsync(cancellationToken), cancellationToken);

    private async Task<UserEmailAddResult> AddVerifiedEmailCoreAsync(
        Guid userId, string email, Guid? actorUserId, CancellationToken cancellationToken)
    {
        var result = await userService.AddUserEmailAsync(
            userId,
            new UserEmailAddCommand(
                email,
                IsVerified: true,
                Visibility: ContactFieldVisibility.BoardOnly,
                IgnoreExisting: true),
            cancellationToken);

        if (result.Added && result.ErrorKey is null && actorUserId is { } actor)
            await LogEmailChangeAsync(UsersAuditActions.UserEmailAdded, userId, result.EmailId,
                $"Added pre-verified email {email.Trim()} (no verification flow)", actor);
        return result;
    }

    private async Task<bool> IsAddressLockedAsync(
        Guid userId, string address, CancellationToken cancellationToken)
    {
        foreach (var emailLock in emailLocks)
        {
            if ((await emailLock.GetLockedAddressesAsync(userId, cancellationToken))
                .Any(locked => EmailNormalization.EmailsMatch(address, locked)))
                return true;
        }

        return false;
    }

    private async Task AddressRemovedAsync(Guid userId, string email, CancellationToken cancellationToken)
    {
        foreach (var listener in removalListeners)
            await listener.AddressRemovedAsync(userId, email, cancellationToken);
    }
    /// <inheritdoc />
    public async Task AddProvisionedEmailAsync(
        Guid userId, string email, CancellationToken cancellationToken = default)
    {
        // Idempotent: retried imports must not re-add the row.
        var result = await userService.AddUserEmailAsync(
            userId,
            new UserEmailAddCommand(
                email,
                IsVerified: true,
                IgnoreExisting: true),
            cancellationToken);
        if (result.ErrorKey is not null)
            throw new InvalidOperationException("Could not add the provisioned email address.");
    }

    /// <inheritdoc />
    public async Task<UpdateEmailResult> ClearPrimaryAsync(
        Guid userId, Guid userEmailId,
        CancellationToken cancellationToken = default)
    {
        var actorUserId = await usersCaller.RequireSelfOrUsersAdminAsync(userId, cancellationToken);
        var row = await repository.GetUserEmailForUserAsync(userEmailId, userId, cancellationToken);
        if (row is null) return new(false, "Users_EmailUpdate_NotFound");
        if (!row.IsPrimary) return new(false, "Users_EmailGrid_ClearPrimaryNotPrimary");

        // Duplicate verified rows only, mirroring the scanner's filter, so this can't cause ZeroIsPrimary.
        var allEmails = await repository.GetUserEmailsByUserIdAsync(userId, cancellationToken);
        if (allEmails.Count(e => e.IsPrimary && e.IsVerified) <= 1)
            return new(false, "Users_EmailGrid_ClearPrimaryOnlyOne");

        var updated = await userService.UpdateUserEmailAsync(
            userId,
            row.Id,
            new UserEmailUpdateCommand(Primary: UserEmailPrimaryChange.ClearDuplicatePrimary),
            cancellationToken);
        if (!updated.Succeeded) return new(false, updated.ErrorKey ?? "Users_EmailGrid_ClearPrimaryChanged");
        // No auto-promote: the admin picks the new primary deliberately.
        await auditLogService.LogAsync(
            UsersAuditActions.UserEmailPrimaryCleared,
            AuditSubjectTypes.User, userId,
            $"Cleared primary flag from {row.Email}",
            actorUserId,
            targetId: row.Id, targetType: AuditSubjectTypes.UserEmail);

        return new(true);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteByIdAsync(Guid emailId, CancellationToken ct = default)
    {
        var actorUserId = await usersCaller.RequireAdminAsync(ct);
        var row = await repository.GetUserEmailByIdAsync(emailId, ct);
        if (row is null) return false;

        var removed = await userService.RemoveUserEmailAsync(
            row.UserId,
            emailId,
            new UserEmailRemoveCommand(
                UserEmailRemovalMode.AnyEmail,
                PreserveLastVerifiedEmail: false),
            ct);
        if (removed)
        {
            await AddressRemovedAsync(row.UserId, row.Email, CancellationToken.None);
            await auditLogService.LogAsync(UsersAuditActions.OrphanUserEmailDeleted, AuditSubjectTypes.UserEmail,
                emailId, "Orphan UserEmail row deleted by EmailProblems action", actorUserId);
        }
        return removed;
    }

    /// <inheritdoc />
    public async Task<UnlinkEmailResult> UnlinkAsync(
        Guid userId, Guid? userEmailId,
        CancellationToken cancellationToken = default,
        string? provider = null, string? providerKey = null)
    {
        var actorUserId = await usersCaller.RequireSelfOrUsersAdminAsync(userId, cancellationToken);
        using var removal = await RemovalLocks.GetOrAdd(userId,
            static id => new TrackedLock($"Users.EmailRemoval[{id}]")).AcquireAsync(logger, cancellationToken);
        var allEmails = await repository.GetUserEmailsByUserIdAsync(userId, cancellationToken);
        UserEmail? row;
        if (userEmailId.HasValue)
        {
            row = await repository.GetUserEmailForUserAsync(userEmailId.Value, userId, cancellationToken);
            if (row is null) return new(false, "Users_EmailUpdate_NotFound");
            provider = row.Provider;
            providerKey = row.ProviderKey;
        }
        else
        {
            row = allEmails.FirstOrDefault(e =>
                string.Equals(e.Provider, provider, StringComparison.Ordinal)
                && string.Equals(e.ProviderKey, providerKey, StringComparison.Ordinal));
        }
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(providerKey))
            return new(false, "Users_EmailGrid_UnlinkNoProvider");

        // An orphan or unverified row can still carry the only OAuth login; magic link needs a verified email.
        if (!CanUnlink(allEmails.Count(e => e.IsVerified), row?.IsVerified == true))
        {
            logger.LogWarning(
                "Refused unlink of email {EmailId} for user {UserId}: no other verified sign-in method remains",
                row?.Id, userId);
            return new(false, "Users_LinkedAccounts_UnlinkBlockedLastSignInMethod");
        }

        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null) return new(false, "Users_EmailGrid_UnlinkAccountNotFound");
        if (!userEmailId.HasValue)
        {
            var logins = await userManager.GetLoginsAsync(user);
            if (!logins.Any(l => string.Equals(l.LoginProvider, provider, StringComparison.Ordinal)
                && string.Equals(l.ProviderKey, providerKey, StringComparison.Ordinal)))
                return new(false, "Users_EmailGrid_UnlinkLoginNotFound");
        }

        var removeLogin = await userManager.RemoveLoginAsync(user, provider, providerKey);
        if (!removeLogin.Succeeded)
        {
            logger.LogError(
                "UnlinkAsync: UserManager.RemoveLoginAsync failed for user {UserId} provider {Provider}; aborting unlink to preserve consistency between AspNetUserLogins and user_emails. Errors: {Errors}",
                userId, provider,
                string.Join("; ", removeLogin.Errors.Select(e => $"{e.Code}:{e.Description}")));
            return new(false, "Users_EmailGrid_UnlinkLoginRemovalFailed");
        }

        // Identity removal committed; finish row, invariants, cache and audit even after a disconnect.
        cancellationToken = CancellationToken.None;
        if (row is not null)
        {
            var removed = await userService.RemoveUserEmailAsync(
                userId,
                row.Id,
                new UserEmailRemoveCommand(
                    UserEmailRemovalMode.ProviderLinkedEmail,
                    PreserveLastVerifiedEmail: false),
                cancellationToken);
            if (!removed) return new(false, "Users_EmailGrid_UnlinkRowNotRemoved");
            await AddressRemovedAsync(userId, row.Email, cancellationToken);
        }

        await auditLogService.LogAsync(
            UsersAuditActions.UserEmailUnlinked,
            AuditSubjectTypes.User, userId,
            row is null
                ? $"Unlinked orphan {provider} login (no matching UserEmail row)"
                : $"Unlinked {provider} (key {ShortProviderKeyHash(providerKey)}) from {row.Email}",
            actorUserId,
            targetId: row?.Id, targetType: row is null ? null : AuditSubjectTypes.UserEmail);

        return new(true);
    }

    private Task LogEmailChangeAsync(AuditActionDefinition action, Guid userId, Guid emailId,
        string description, Guid actorUserId) =>
        auditLogService.LogAsync(action, AuditSubjectTypes.User, userId, description, actorUserId,
            targetId: emailId, targetType: AuditSubjectTypes.UserEmail);

    internal static bool CanUnlink(int verifiedEmailCount, bool removesVerifiedEmail) =>
        verifiedEmailCount - (removesVerifiedEmail ? 1 : 0) >= 1;

    internal static string ShortProviderKeyHash(string providerKey)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(providerKey));
        return Convert.ToHexString(bytes.AsSpan(0, 8));
    }

    /// <inheritdoc />
    public Task<OAuthReconcileResult> ReconcileOAuthIdentityAsync(
        Guid userId,
        string provider,
        string providerKey,
        string claimEmail,
        bool claimEmailVerified,
        CancellationToken cancellationToken = default) =>
        ReconcileAsync(userId, provider, providerKey, claimEmail, claimEmailVerified, cancellationToken);

    public async Task<IReadOnlyList<UserEmailEditDto>> GetUserEmailsAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var info = await userService.GetUserInfoAsync(userId, cancellationToken);
        if (info is null) return [];

        var verifiedCount = info.UserEmails.Count(e => e.IsVerified);

        return info.UserEmails.Select(e => new UserEmailEditDto(
            e.Id,
            e.Email,
            e.IsVerified,
            e.Provider,
            e.ProviderKey,
            e.IsPrimary,
            e.Visibility,
            IsPendingVerification: !e.IsVerified && e.VerificationSentAt.HasValue,
            CanUnlink: !string.IsNullOrEmpty(e.Provider) && !string.IsNullOrEmpty(e.ProviderKey)
                && UserEmailService.CanUnlink(verifiedCount, e.IsVerified)
        )).ToList();
    }

    public async Task<(bool CanAdd, int MinutesUntilResend, Guid? PendingEmailId)>
        GetEmailCooldownInfoAsync(Guid pendingEmailId, CancellationToken ct = default)
    {
        var pendingRecord = await repository.GetUserEmailByIdAsync(pendingEmailId, ct);

        if (pendingRecord?.VerificationSentAt.HasValue == true)
        {
            var now = clock.GetCurrentInstant();
            var cooldownEnd = pendingRecord.VerificationSentAt.Value.Plus(Duration.FromMinutes(5));
            if (now < cooldownEnd)
            {
                var minutesUntilResend = (int)Math.Ceiling((cooldownEnd - now).TotalMinutes);
                return (false, minutesUntilResend, pendingEmailId);
            }
        }

        return (true, 0, null);
    }

    public async Task<IReadOnlyList<UserEmailDto>> GetVisibleEmailsAsync(
        Guid userId, ContactFieldVisibility accessLevel,
        CancellationToken cancellationToken = default)
    {
        var info = await userService.GetUserInfoAsync(userId, cancellationToken);
        if (info is null) return [];

        var allowed = ContactFieldVisibilityRules.GetAllowedVisibilities(accessLevel);

        return info.UserEmails
            .Where(e => e.IsVerified && e.Visibility != null && allowed.Contains(e.Visibility.Value))
            .Select(e => new UserEmailDto(
                e.Email,
                e.IsPrimary,
                e.Visibility))
            .ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetNotificationTargetEmailsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0)
            return new Dictionary<Guid, string>();

        // Resolve first: a tombstone's own address is a sentinel that bounces, and its
        // notification rows moved to the survivor. The key stays the requested id.
        var resolved = await userService.GetUserInfosAsync(userIds, cancellationToken);

        var result = new Dictionary<Guid, string>(userIds.Count);
        foreach (var userId in userIds)
        {
            if (!resolved.TryGetValue(userId, out var user))
                continue;

            if (!string.IsNullOrWhiteSpace(user.Email))
                result[userId] = user.Email;
        }

        return result;
    }

    public async Task<IReadOnlyList<UserEmailRowSnapshot>> FindByAddressAsync(
        string email, bool aliased, bool verifiedOnly, CancellationToken cancellationToken = default)
    {
        // EmailsMatch folds gmail/googlemail on both sides, so the aliased form needs no
        // separate alternate-address pass.
        email = email.Trim();
        var infos = await userService.GetAllUserInfosAsync(cancellationToken);
        return infos
            .SelectMany(i => i.UserEmails
                .Where(e => (!verifiedOnly || e.IsVerified) &&
                            (aliased
                                ? EmailNormalization.EmailsMatch(e.Email, email)
                                : string.Equals(e.Email, email, StringComparison.OrdinalIgnoreCase)))
                .Select(e => ToSnapshot(i.Id, e)))
            .ToList();
    }

    public async Task<IReadOnlyList<UserEmailRowSnapshot>> GetEntitiesByUserIdAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        // Raw: callers edit and delete rows by the owner id stamped on them, so a resolving read
        // would hand a tombstone's caller the survivor's rows stamped with the archived id.
        var info = await userService.GetRawUserInfoAsync(userId, cancellationToken);
        if (info is null) return [];
        return info.UserEmails.Select(e => ToSnapshot(userId, e)).ToList();
    }

    private static UserEmailRowSnapshot ToSnapshot(Guid userId, UserEmailInfo email) =>
        new(
            email.Id,
            userId,
            email.Email,
            email.IsVerified,
            email.Provider,
            email.ProviderKey,
            email.IsPrimary,
            email.Visibility,
            email.VerificationSentAt,
            email.CreatedAt,
            email.UpdatedAt);

    public async Task<IReadOnlyDictionary<Guid, string>> GetNotificationEmailsByUserIdsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0)
            return new Dictionary<Guid, string>();

        var requestedIds = userIds.ToHashSet();
        var users = await userService.GetAllRawUserInfosAsync(cancellationToken);
        return users
            .Where(user => requestedIds.Contains(user.Id) && user.PrimaryEmail != null)
            .ToDictionary(user => user.Id, user => user.PrimaryEmail!);
    }

    public async Task<IReadOnlyList<UserEmailMatch>> MatchByEmailsAsync(
        IReadOnlyCollection<string> emails, CancellationToken cancellationToken = default)
    {
        var rows = await repository.GetUserEmailsByEmailsAsync(emails, cancellationToken);
        return rows
            .Select(r => new UserEmailMatch(
                r.Email, r.UserId, r.IsPrimary, r.IsVerified, r.UpdatedAt))
            .ToList();
    }
    public async Task<IReadOnlyList<UserEmailFlagViolation>> GetEmailFlagViolationsAsync(
        CancellationToken cancellationToken = default)
    {
        var infos = await userService.GetAllUserInfosAsync(cancellationToken);

        var violations = new List<UserEmailFlagViolation>();
        foreach (var info in infos)
        {
            if (info.UserEmails.Count == 0) continue;

            var verified = info.UserEmails.Where(e => e.IsVerified).ToList();
            var verifiedPrimaryCount = verified.Count(e => e.IsPrimary);
            var hasPrimaryProblem = verified.Count > 0 && verifiedPrimaryCount != 1;

            if (!hasPrimaryProblem) continue;

            violations.Add(new UserEmailFlagViolation(
                info.Id,
                verified.Count,
                verifiedPrimaryCount,
                hasPrimaryProblem));
        }

        return violations;
    }

    public async Task<IReadOnlyList<UserEmailOrphan>> GetOrphanUserEmailsAsync(CancellationToken ct = default)
    {
        // Iterating UserInfo can't find rows for missing users, so this needs the full-table scan.
        var allEmails = await repository.GetAllUserEmailsAsync(ct);
        var liveUserIds = (await userService.GetAllUserInfosAsync(ct).ConfigureAwait(false))
            .Select(u => u.Id)
            .ToHashSet();

        return allEmails
            .Where(e => !liveUserIds.Contains(e.UserId))
            .Select(e => new UserEmailOrphan(e.UserId, e.Id, e.Email))
            .ToList();
    }

    // Lazy: Google's identity service reads IUserService.

    public async Task<OAuthReconcileResult> ReconcileAsync(
        Guid userId,
        string provider,
        string providerKey,
        string claimEmail,
        bool claimEmailVerified,
        CancellationToken cancellationToken = default)
    {
        var now = clock.GetCurrentInstant();
        var rows = (await repository.GetUserEmailsByUserIdAsync(userId, cancellationToken)).ToList();

        var tagged = rows.FirstOrDefault(r =>
            string.Equals(r.Provider, provider, StringComparison.Ordinal) &&
            string.Equals(r.ProviderKey, providerKey, StringComparison.Ordinal));

        // 1. NoChange
        if (tagged is not null &&
            string.Equals(tagged.Email, claimEmail, StringComparison.OrdinalIgnoreCase))
        {
            return new OAuthReconcileResult(
                ReconcileOutcome.NoChange, null, tagged.Id, null, null, null);
        }

        var siblingAtClaim = rows.FirstOrDefault(r =>
            !ReferenceEquals(r, tagged) &&
            string.Equals(r.Email, claimEmail, StringComparison.OrdinalIgnoreCase));

        // Cross-user check before any mutation, normalized so dot-aliases can't bypass the gate.
        var normalizedClaim = EmailNormalization.NormalizeForComparison(claimEmail);
        var alternateClaim = EmailLookupAliases.GetAlternate(normalizedClaim);
        var blocker = (await repository.GetUserEmailsByAddressAsync(
                normalizedClaim, alternateClaim, cancellationToken))
            .FirstOrDefault(e => e.IsVerified && e.UserId != userId);

        // 2. CrossUserBlocked: another account has the claim address confirmed. A sign-in never moves an
        //    address between accounts, whatever the provider asserts; the two accounts merge through the
        //    emailed confirmation link instead.
        if (blocker is not null)
        {
            var blockerRows = await repository.GetUserEmailsByUserIdAsync(
                blocker.UserId, cancellationToken);

            var blockedDescription = await BuildCrossUserDiagnosticAsync(
                userId, signingRows: rows,
                provider, providerKey, claimEmail, claimEmailVerified,
                previousEmail: tagged?.Email,
                holder: blocker,
                holderRows: blockerRows,
                cancellationToken);

            logger.LogWarning("OAuth cross-user collision blocked: {Description}", blockedDescription);

            await auditLogService.LogAsync(
                UsersAuditActions.OAuthRenameCollisionBlocked,
                AuditSubjectTypes.User, userId,
                blockedDescription,
                actorUserId: userId,
                targetId: blocker.Id, targetType: AuditSubjectTypes.UserEmail);

            return new OAuthReconcileResult(
                ReconcileOutcome.CrossUserBlocked,
                PreviousEmail: tagged?.Email,
                AffectedRowId: null,
                BlockingUserId: blocker.UserId,
                BlockingRowId: blocker.Id,
                BlockingEmail: blocker.Email);
        }

        // An erased person's address never comes back verified, not even onto an account they made since.
        if (siblingAtClaim is not { IsVerified: true }
            && await repository.GetErasedOnAsync(ErasedAddressFingerprint.Compute(claimEmail), cancellationToken) is not null)
        {
            logger.LogWarning("OAuth reconcile for user {UserId} left unchanged: the provider's address was erased", userId);
            return new OAuthReconcileResult(ReconcileOutcome.NoChange, tagged?.Email, tagged?.Id, null, null, null);
        }

        // 3. Build the signing user's mutation plan (in memory).
        ReconcileOutcome outcome;
        Guid affectedRowId;
        string? previousEmail = tagged?.Email;
        AuditActionDefinition signingAction;
        string signingDescription;

        UserEmail? rowToUpdate = null;
        UserEmail? rowToDelete = null;
        UserEmail? rowToInsert = null;

        if (tagged is not null && siblingAtClaim is not null)
        {
            // Tag-move: old-tagged row + sibling holds claim email.
            siblingAtClaim.Provider = provider;
            siblingAtClaim.ProviderKey = providerKey;
            siblingAtClaim.IsVerified = true;
            siblingAtClaim.IsPrimary = siblingAtClaim.IsPrimary || tagged.IsPrimary;
            siblingAtClaim.UpdatedAt = now;
            tagged.IsPrimary = false;

            rowToUpdate = siblingAtClaim;
            rowToDelete = tagged;

            outcome = ReconcileOutcome.TagMoved;
            affectedRowId = siblingAtClaim.Id;
            signingAction = UsersAuditActions.GoogleEmailRenamed;
            signingDescription =
                $"OAuth tag moved from `{previousEmail}` to `{siblingAtClaim.Email}` " +
                $"(sub={providerKey}); old row deleted, flags unioned onto matching row.";
        }
        else if (tagged is not null)
        {
            // Rewrite in place — no sibling at claim email.
            tagged.Email = claimEmail;
            tagged.IsVerified = true;
            tagged.UpdatedAt = now;

            rowToUpdate = tagged;

            outcome = ReconcileOutcome.EmailRewritten;
            affectedRowId = tagged.Id;
            signingAction = UsersAuditActions.GoogleEmailRenamed;
            signingDescription =
                $"OAuth email renamed `{previousEmail}` -> `{claimEmail}` " +
                $"(sub={providerKey}).";
        }
        else if (siblingAtClaim is not null)
        {
            // Attach tag to existing row (legacy backfill / first OAuth on plain-email account).
            siblingAtClaim.Provider = provider;
            siblingAtClaim.ProviderKey = providerKey;
            siblingAtClaim.IsVerified = true;
            siblingAtClaim.UpdatedAt = now;

            rowToUpdate = siblingAtClaim;

            outcome = ReconcileOutcome.TagMoved;
            affectedRowId = siblingAtClaim.Id;
            signingAction = UsersAuditActions.GoogleEmailRenamed;
            signingDescription =
                $"OAuth tag attached to existing row `{siblingAtClaim.Email}` " +
                $"(sub={providerKey}).";
        }
        else
        {
            rowToInsert = new UserEmail
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Email = claimEmail,
                IsVerified = true,
                IsPrimary = false,
                Provider = provider,
                ProviderKey = providerKey,
                CreatedAt = now,
                UpdatedAt = now,
            };

            outcome = ReconcileOutcome.NewRowCreated;
            affectedRowId = rowToInsert.Id;
            signingAction = UsersAuditActions.UserEmailLinked;
            signingDescription =
                $"OAuth callback: created UserEmail row " +
                $"(provider={provider}, sub={providerKey}, email={claimEmail}).";
        }

        // 4. Apply the mutation atomically and repair UserEmail invariants.
        await userService.ApplyUserEmailReconcilePlanAsync(
            userId,
            new UserEmailReconcilePlanCommand(
                RowToDelete: rowToDelete,
                RowToUpdate: rowToUpdate,
                RowToInsert: rowToInsert),
            cancellationToken);

        // An address that left the account (a tag-move deletes the old row, a rewrite renames it in
        // place) stops being a Google identity.
        if (previousEmail is not null && outcome is ReconcileOutcome.TagMoved or ReconcileOutcome.EmailRewritten
            && !string.Equals(previousEmail, claimEmail, StringComparison.OrdinalIgnoreCase))
            await AddressRemovedAsync(userId, previousEmail, cancellationToken);

        // 5. Audit.
        await auditLogService.LogAsync(
            signingAction,
            AuditSubjectTypes.User, userId,
            signingDescription,
            actorUserId: userId,
            targetId: affectedRowId, targetType: AuditSubjectTypes.UserEmail);

        return new OAuthReconcileResult(outcome, previousEmail, affectedRowId, null, null, null);
    }

    private async Task<string> BuildCrossUserDiagnosticAsync(
        Guid signingUserId,
        IReadOnlyList<UserEmail> signingRows,
        string provider,
        string providerKey,
        string claimEmail,
        bool claimEmailVerified,
        string? previousEmail,
        UserEmail holder,
        IReadOnlyList<UserEmail> holderRows,
        CancellationToken ct)
    {
        var loginsByUser = await userService.GetExternalLoginsByUserIdsAsync([signingUserId, holder.UserId], ct);
        var signingLogins = loginsByUser.TryGetValue(signingUserId, out var sl) ? sl : [];
        var holderLogins = loginsByUser.TryGetValue(holder.UserId, out var hl) ? hl : [];

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder();
        sb.Append(inv, $"OAuth cross-user BLOCKED (address is confirmed on another account): provider={provider} sub={providerKey} ");
        sb.Append(inv, $"claimEmail={claimEmail} claimEmailVerified={claimEmailVerified} ");
        sb.Append(inv, $"previousEmail={previousEmail ?? "(none)"} attemptedAt={clock.GetCurrentInstant()}. ");
        sb.Append(inv, $"SigningUser={signingUserId} rows=[");
        sb.Append(string.Join(", ", signingRows.Select(FormatRow)));
        sb.Append("] logins=[");
        sb.Append(string.Join(", ", signingLogins.Select(l => $"{l.Provider}/{l.ProviderKey}")));
        sb.Append(inv, $"]. HolderUser={holder.UserId} holderRowId={holder.Id} holderEmail={holder.Email} rows=[");
        sb.Append(string.Join(", ", holderRows.Select(FormatRow)));
        sb.Append("] logins=[");
        sb.Append(string.Join(", ", holderLogins.Select(l => $"{l.Provider}/{l.ProviderKey}")));
        sb.Append("].");
        return sb.ToString();

        static string FormatRow(UserEmail r) =>
            $"{{Id={r.Id} Email={r.Email} V={r.IsVerified} P={r.IsPrimary} " +
            $"Provider={r.Provider ?? "(none)"} Key={r.ProviderKey ?? "(none)"}}}";
    }

    public async Task<AddEmailResult> AddEmailAsync(
        Guid userId, string email, CancellationToken cancellationToken = default)
    {
        var actorUserId = await usersCaller.RequireSelfOrUsersAdminAsync(userId, cancellationToken);
        email = email.Trim();
        var normalizedEmail = EmailNormalization.NormalizeForComparison(email);
        var alternateEmail = EmailLookupAliases.GetAlternate(normalizedEmail);

        if (!new EmailAddressAttribute().IsValid(email))
            return Refuse("Validation_EmailAddress");

        var held = await repository.GetUserEmailsByAddressAsync(normalizedEmail, alternateEmail, cancellationToken);
        if (held.Any(e => e.UserId == userId))
            return Refuse("Users_Profile_EmailAlreadyAdded");

        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null)
            return Refuse("Users_EmailUpdate_AccountUnavailable");

        // Through IUserManagement so its caching decorator refreshes UserInfo.
        var addResult = await userService.AddUserEmailAsync(
            userId,
            new UserEmailAddCommand(
                email,
                IsVerified: false,
                VerificationSentAt: clock.GetCurrentInstant(),
                IgnoreExisting: true),
            cancellationToken);

        if (addResult.ErrorKey is { } errorKey)
            return new AddEmailResult(Guid.Empty, string.Empty, errorKey);

        if (!addResult.Added)
            return Refuse("Users_Profile_EmailAlreadyAdded");

        // The row committed: finish its audit and verification queue even after a disconnect.
        cancellationToken = CancellationToken.None;
        await LogEmailChangeAsync(UsersAuditActions.UserEmailAdded, userId, addResult.EmailId,
            $"Added pending email {email} (conflict: {addResult.IsConflict})", actorUserId);

        var token = EmailConfirmationService.CreateToken(dataProtection, userId, addResult.EmailId);

        var baseUrl = emailSettings.Value.BaseUrl;
        var verificationUrl = QueryHelpers.AddQueryString(
            $"{baseUrl.TrimEnd('/')}/Users/Emails/Confirm", "token", token);
        var info = await userService.GetUserInfoAsync(userId, cancellationToken);
        var message = usersEmails.EmailVerification(
            userId, email, info?.BurnerName ?? string.Empty, verificationUrl, addResult.IsConflict,
            user.PreferredLanguage.IsSupportedCultureCode()
                ? user.PreferredLanguage : CultureCatalog.DefaultCultureCode);
        await emailService.SendAsync(message, cancellationToken);

        return new AddEmailResult(addResult.EmailId, token);

        AddEmailResult Refuse(string key)
        {
            logger.LogWarning("Email addition refused for user {UserId}: {ErrorKey}", userId, key);
            return new AddEmailResult(Guid.Empty, string.Empty, key);
        }
    }

    public async Task<VerifyEmailResult> AdminMarkVerifiedAsync(
        Guid userId, Guid emailId, CancellationToken cancellationToken = default) =>
        await MarkVerifiedAsync(userId, emailId, await usersCaller.RequireAdminAsync(cancellationToken),
            cancellationToken);

    public async Task<VerifyEmailResult> MarkVerifiedAsync(
        Guid userId, Guid emailId, Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var pendingEmail = await repository.GetUserEmailForUserAsync(emailId, userId, cancellationToken);
        if (pendingEmail is null || pendingEmail.IsVerified || pendingEmail.Provider is not null)
        {
            return new VerifyEmailResult(string.Empty) { NoPendingVerification = true };
        }

        // The table, not the cache: the decision must see this call's row state. An address confirmed on
        // another account is two accounts of one person: they are merged, never verified twice.
        var normalized = EmailNormalization.NormalizeForComparison(pendingEmail.Email);
        var held = await repository.GetUserEmailsByAddressAsync(
            normalized, EmailLookupAliases.GetAlternate(normalized), cancellationToken);
        if (held.Any(e => e.IsVerified && e.Id != pendingEmail.Id))
        {
            logger.LogWarning("Admin verification refused for user {UserId}, email row {EmailId}: confirmed on another account",
                userId, emailId);
            return new VerifyEmailResult(string.Empty, "Users_Profile_EmailVerifiedOnAnotherAccount");
        }

        var update = await userService.UpdateUserEmailAsync(
            userId,
            pendingEmail.Id,
            new UserEmailUpdateCommand(MarkVerified: true),
            cancellationToken);
        if (!update.Succeeded) return new VerifyEmailResult(string.Empty, update.ErrorKey);

        await auditLogService.LogAsync(
            UsersAuditActions.UserEmailManuallyVerified,
            AuditSubjectTypes.User, userId,
            $"Admin manually verified email {pendingEmail.Email}",
            actorUserId,
            targetId: pendingEmail.Id, targetType: AuditSubjectTypes.UserEmail);

        return new VerifyEmailResult(pendingEmail.Email);
    }
}
