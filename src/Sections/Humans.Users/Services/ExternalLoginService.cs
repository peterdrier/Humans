using Humans.Base.Extensions;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Identity;
using NodaTime;

namespace Humans.Users.Services;

// UserManager allowed per design-rules.md, *Service ownership*: AspNetUserLogins is the authoritative
// (Provider, ProviderKey) → UserId store. HUM0005 pins ReconcileOAuthIdentityAsync to this class
// as its sole caller, so keep this service to the OAuth callback alone.
internal sealed class ExternalLoginService(
    UserManager<User> userManager,
    IUserManagement userService,
    IUserEmailService userEmailService,
    ErasedAddressService erasedAddresses,
    IClock clock,
    ILogger<ExternalLoginService> logger) : IExternalLoginService
{
    public async Task<ExternalLoginCompletionResult> CompleteExternalLoginAsync(
        ExternalLoginAttempt attempt,
        CancellationToken ct = default)
    {
        // Link-while-signed-in must precede known-login/lockout/email-match/create — otherwise
        // an authenticated link either switches sessions or spawns a duplicate.
        var currentUserLink = await TryLinkToCurrentUserAsync(attempt, ct);
        if (currentUserLink is not null)
            return currentUserLink;

        if (attempt.ProviderSignInSucceeded)
            return await CompleteKnownLoginAsync(attempt, ct);

        if (attempt.ProviderSignInLockedOut)
        {
            return await TryRelinkLockedOutAsync(attempt, ct)
                   ?? new ExternalLoginCompletionResult(ExternalLoginOutcome.LockedOut);
        }

        if (string.IsNullOrEmpty(attempt.Email))
        {
            logger.LogWarning("Email not provided by external provider");
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.ProviderError);
        }

        return await TryLinkByVerifiedEmailAsync(attempt, ct)
               ?? await CreateUserAsync(attempt, ct);
    }

    private async Task<ExternalLoginCompletionResult> CompleteKnownLoginAsync(
        ExternalLoginAttempt attempt,
        CancellationToken ct)
    {
        var existingUser = await userManager.FindByLoginAsync(
            attempt.Login.LoginProvider,
            attempt.Login.ProviderKey);
        if (existingUser is not null)
        {
            await userService.RecordSignInAsync(existingUser.Id, ct);
            await TryEnsureStubProfileAsync(existingUser.Id, actorUserId: existingUser.Id, ct);
            await TryReconcileAsync(existingUser.Id, attempt, ct);
        }

        logger.LogInformation("User logged in with {Provider}", attempt.Login.LoginProvider);

        // Identity's ExternalLoginSignInAsync already issued the cookie.
        return new ExternalLoginCompletionResult(ExternalLoginOutcome.SignedIn);
    }

    private async Task<ExternalLoginCompletionResult?> TryLinkToCurrentUserAsync(
        ExternalLoginAttempt attempt,
        CancellationToken ct)
    {
        if (attempt.CurrentUserId is not { } currentUserId)
            return null;

        var currentUser = await userManager.FindByIdAsync(currentUserId.ToString());
        if (currentUser is null)
        {
            logger.LogWarning(
                "Refused to link {Provider} login: authenticated user {UserId} not found",
                attempt.Login.LoginProvider,
                currentUserId);
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.LinkToCurrentUserFailed);
        }

        if (UserStateTransitions.IsTombstone(currentUser))
        {
            logger.LogWarning("Refused OAuth linking to terminal account {UserId}", currentUser.Id);
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.LockedOut);
        }

        var existingOwner = await userManager.FindByLoginAsync(
            attempt.Login.LoginProvider,
            attempt.Login.ProviderKey);
        if (existingOwner is not null)
        {
            if (existingOwner.Id != currentUser.Id)
            {
                logger.LogWarning(
                    "Refused to link {Provider} login to authenticated user {UserId}: already linked to user {ExistingOwnerId}",
                    attempt.Login.LoginProvider,
                    currentUser.Id,
                    existingOwner.Id);
                return new ExternalLoginCompletionResult(ExternalLoginOutcome.LinkToCurrentUserFailed);
            }

            await FinishCurrentUserLinkAsync(currentUser.Id, attempt, ct);

            logger.LogInformation(
                "{Provider} login already linked to currently-authenticated user {UserId}; reconciled",
                attempt.Login.LoginProvider,
                currentUser.Id);

            // Their session already exists — no cookie to re-issue.
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.SignedIn);
        }

        // The provider's address is confirmed on another account: one person, two accounts. A login never
        // moves an address between accounts; they merge by adding the address and confirming the mailed link.
        if (!string.IsNullOrEmpty(attempt.Email)
            && (await userEmailService.FindByAddressAsync(attempt.Email, aliased: true, verifiedOnly: true, ct))
                .Any(e => e.UserId != currentUser.Id))
        {
            logger.LogWarning(
                "Refused to link {Provider} login to authenticated user {UserId}: its address is confirmed on another account",
                attempt.Login.LoginProvider,
                currentUser.Id);
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.LinkToCurrentUserFailed);
        }

        if (await IsErasedAsync(attempt, ct))
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.ErasedAddress);

        var addLinkResult = await userManager.AddLoginAsync(currentUser, attempt.Login);
        if (addLinkResult.Succeeded)
        {
            await FinishCurrentUserLinkAsync(currentUser.Id, attempt, ct);

            logger.LogInformation(
                "Linked {Provider} login to currently-authenticated user {UserId}",
                attempt.Login.LoginProvider,
                currentUser.Id);

            // Their session already exists — no cookie to re-issue.
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.SignedIn);
        }

        logger.LogWarning(
            "Failed to link {Provider} to authenticated user {UserId}: {Errors}",
            attempt.Login.LoginProvider,
            currentUser.Id,
            string.Join(", ", addLinkResult.Errors.Select(e => e.Description)));

        return new ExternalLoginCompletionResult(ExternalLoginOutcome.LinkToCurrentUserFailed);
    }

    private async Task FinishCurrentUserLinkAsync(Guid userId, ExternalLoginAttempt attempt, CancellationToken ct)
    {
        await userService.RecordSignInAsync(userId, ct);
        await TryEnsureStubProfileAsync(userId, actorUserId: userId, ct);
        await TryReconcileAsync(userId, attempt, ct);
    }

    private async Task<ExternalLoginCompletionResult?> TryRelinkLockedOutAsync(
        ExternalLoginAttempt attempt,
        CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrEmpty(attempt.Email))
                return null;

            if (!attempt.EmailVerified)
            {
                logger.LogWarning("Refused {Provider} lockout relink without a verified provider email", attempt.Login.LoginProvider);
                return null;
            }

            var lockedSource = await userManager.FindByLoginAsync(
                attempt.Login.LoginProvider,
                attempt.Login.ProviderKey);
            var activeTarget = await FindUserByVerifiedEmailAsync(attempt.Email, ct);
            if (lockedSource is null || activeTarget is null || lockedSource.Id == activeTarget.Id)
                return null;

            if (UserStateTransitions.IsTombstone(activeTarget))
            {
                logger.LogWarning("Refused OAuth relinking to terminal account {UserId}", activeTarget.Id);
                return null;
            }

            var removeResult = await userManager.RemoveLoginAsync(
                lockedSource,
                attempt.Login.LoginProvider,
                attempt.Login.ProviderKey);
            if (!removeResult.Succeeded)
            {
                logger.LogWarning(
                    "Lockout-relink: RemoveLoginAsync from {SourceId} failed: {Errors}",
                    lockedSource.Id,
                    string.Join(", ", removeResult.Errors.Select(e => e.Description)));
                return null;
            }

            var relinkResult = await userManager.AddLoginAsync(activeTarget, attempt.Login);
            if (!relinkResult.Succeeded)
            {
                logger.LogWarning(
                    "Lockout-relink: AddLoginAsync to {TargetId} failed: {Errors}",
                    activeTarget.Id,
                    string.Join(", ", relinkResult.Errors.Select(e => e.Description)));
                return null;
            }

            await userService.RecordSignInAsync(activeTarget.Id, ct);
            await TryEnsureStubProfileAsync(activeTarget.Id, actorUserId: activeTarget.Id, ct);
            await TryReconcileAsync(activeTarget.Id, attempt, ct);

            logger.LogInformation(
                "Relinked {Provider} login from locked source {SourceId} to active target {TargetId}",
                attempt.Login.LoginProvider,
                lockedSource.Id,
                activeTarget.Id);
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.SignedIn, activeTarget.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex,
                "Error during lockout-relink for {Provider}; falling through to lockedout redirect",
                attempt.Login.LoginProvider);
            return null;
        }
    }

    private async Task<ExternalLoginCompletionResult?> TryLinkByVerifiedEmailAsync(
        ExternalLoginAttempt attempt,
        CancellationToken ct)
    {
        var existingByEmail = await FindUserByVerifiedEmailAsync(attempt.Email, ct);
        if (existingByEmail is null)
            return null;

        if (!attempt.EmailVerified)
        {
            logger.LogWarning("Refused {Provider} email-match sign-in without a verified provider email", attempt.Login.LoginProvider);
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.ProviderError);
        }

        if (UserStateTransitions.IsTombstone(existingByEmail))
        {
            logger.LogWarning("Refused OAuth email matching to terminal account {UserId}", existingByEmail.Id);
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.LockedOut);
        }

        try
        {
            var linkResult = await userManager.AddLoginAsync(existingByEmail, attempt.Login);
            if (linkResult.Succeeded)
            {
                await userService.RecordSignInAsync(existingByEmail.Id, ct);
                await TryEnsureStubProfileAsync(existingByEmail.Id, actorUserId: existingByEmail.Id, ct);
                await TryReconcileAsync(existingByEmail.Id, attempt, ct);

                logger.LogInformation(
                    "Linked {Provider} login to existing user {UserId} via email match",
                    attempt.Login.LoginProvider,
                    existingByEmail.Id);
                return new ExternalLoginCompletionResult(ExternalLoginOutcome.SignedIn, existingByEmail.Id);
            }

            logger.LogWarning(
                "Failed to link {Provider} to existing user {UserId}: {Errors}",
                attempt.Login.LoginProvider,
                existingByEmail.Id,
                string.Join(", ", linkResult.Errors.Select(e => e.Description)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex,
                "Error linking {Provider} to existing user {UserId}, falling through to create new account",
                attempt.Login.LoginProvider,
                existingByEmail.Id);
        }

        return null;
    }

    private async Task<ExternalLoginCompletionResult> CreateUserAsync(
        ExternalLoginAttempt attempt,
        CancellationToken ct)
    {
        if (await IsErasedAsync(attempt, ct))
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.ErasedAddress);

        var now = clock.GetCurrentInstant();
        var user = new User
        {
            Id = Guid.NewGuid(),
            BurnerName = attempt.DisplayName ?? attempt.Email,
            PreferredLanguage = attempt.Language.IsSupportedCultureCode()
                ? attempt.Language
                : CultureCatalog.DefaultCultureCode,
            CreatedAt = now,
            LastSignInAt = now
        };

        var createResult = await userManager.CreateAsync(user);
        if (!createResult.Succeeded)
            return CreateFailed(createResult.Errors);

        var oauthLinkResult = await userManager.AddLoginAsync(user, attempt.Login);
        if (!oauthLinkResult.Succeeded)
        {
            await TryDeleteOrphanUserAsync(user);
            return CreateFailed(oauthLinkResult.Errors);
        }

        var reconcileFailure = await TryReconcileNewUserAsync(user, attempt, ct);
        if (reconcileFailure is not null)
            return reconcileFailure;

        await TryEnsureStubProfileAsync(user.Id, actorUserId: null, ct);

        logger.LogInformation("User created an account using {Provider}", attempt.Login.LoginProvider);
        return new ExternalLoginCompletionResult(ExternalLoginOutcome.SignedIn, user.Id);
    }

    // Reconcile for a just-created account: unlike the sign-in paths this one
    // decides the outcome, because a half-provisioned account must not survive.
    private async Task<ExternalLoginCompletionResult?> TryReconcileNewUserAsync(
        User user,
        ExternalLoginAttempt attempt,
        CancellationToken ct)
    {
        try
        {
            var reconcile = await userEmailService.ReconcileOAuthIdentityAsync(
                user.Id,
                attempt.Login.LoginProvider,
                attempt.Login.ProviderKey,
                attempt.Email,
                claimEmailVerified: attempt.EmailVerified,
                ct);

            if (reconcile.Outcome != ReconcileOutcome.CrossUserBlocked)
                return null;

            await TryDeleteOrphanUserAsync(user);
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.SetupFailed);
        }
        catch (OAuthReconcileConcurrencyException race)
        {
            logger.LogError(race,
                "OAuth signup race on UserEmail unique index for new user " +
                "{UserId} (provider={Provider}, sub={Sub}, claimEmail={Email}); " +
                "rolling back user + login. The verified-email partial unique " +
                "index caught a concurrent insert past the reconcile pre-check " +
                "- investigate via /Profile/Admin/EmailProblems.",
                user.Id,
                attempt.Login.LoginProvider,
                attempt.Login.ProviderKey,
                attempt.Email);
            await TryDeleteOrphanUserAsync(user);
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.SetupFailed);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Failed to reconcile OAuth identity for new user {UserId} ({Email}); rolling back user + login",
                user.Id,
                attempt.Email);
            await TryDeleteOrphanUserAsync(user);
            return new ExternalLoginCompletionResult(ExternalLoginOutcome.SetupFailed);
        }
    }

    private async Task<bool> IsErasedAsync(ExternalLoginAttempt attempt, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(attempt.Email) || !await erasedAddresses.IsErasedAsync(attempt.Email, ct))
            return false;

        logger.LogWarning("Refused {Provider} sign-in: its address belongs to an erased account", attempt.Login.LoginProvider);
        return true;
    }

    // Owner of the verified UserEmail row (gmail/googlemail aliased), loaded as the Identity entity for AddLoginAsync.
    private async Task<User?> FindUserByVerifiedEmailAsync(string email, CancellationToken ct)
    {
        var userEmail = (await userEmailService.FindByAddressAsync(email, aliased: true, verifiedOnly: true, ct))
            .FirstOrDefault();
        return userEmail is null ? null : await userManager.FindByIdAsync(userEmail.UserId.ToString());
    }

    // A null actor marks account creation, which is not a repair and records no StubProfileBackfilled.
    private async Task TryEnsureStubProfileAsync(Guid userId, Guid? actorUserId, CancellationToken ct)
    {
        try
        {
            await userService.EnsureStubProfileAsync(userId, ct: ct, actorUserId: actorUserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex,
                "Could not ensure profile for user {UserId}; sign-in continues and a later OAuth login will retry",
                userId);
        }
    }

    // Reconcile wrapper for OAuth-success paths - sign-in never blocks on failure (swallow + log).
    private async Task TryReconcileAsync(Guid userId, ExternalLoginAttempt attempt, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(attempt.Email))
            return;

        try
        {
            await userEmailService.ReconcileOAuthIdentityAsync(
                userId,
                attempt.Login.LoginProvider,
                attempt.Login.ProviderKey,
                attempt.Email,
                claimEmailVerified: attempt.EmailVerified,
                ct);
        }
        catch (OAuthReconcileConcurrencyException race)
        {
            // Verified-email partial unique index caught a concurrent insert (rare race). Log; sign-in continues.
            logger.LogError(race,
                "OAuth reconcile race for user {UserId} " +
                "(provider={Provider}, sub={Sub}, claimEmail={Email}); " +
                "sign-in continues — investigate via /Profile/Admin/EmailProblems.",
                userId, attempt.Login.LoginProvider, attempt.Login.ProviderKey, attempt.Email);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex,
                "OAuth reconcile failed for user {UserId} {Provider} sub={Sub}; sign-in continues",
                userId, attempt.Login.LoginProvider, attempt.Login.ProviderKey);
        }
    }

    // Best-effort rollback after OAuth signup fails post-CreateAsync; orphan logged at Error for manual cleanup.
    private async Task TryDeleteOrphanUserAsync(User user)
    {
        try
        {
            await userManager.DeleteAsync(user);
        }
        catch (Exception deleteEx)
        {
            logger.LogError(deleteEx,
                "Failed to clean up orphan user {UserId} after reconcile failure",
                user.Id);
        }
    }

    private static ExternalLoginCompletionResult CreateFailed(IEnumerable<IdentityError> errors) =>
        new(ExternalLoginOutcome.CreateFailed)
        {
            Errors = errors.Select(e => e.Description).ToList()
        };
}
