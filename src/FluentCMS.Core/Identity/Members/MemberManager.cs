using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Core.Identity.Members;

// Identity's user manager for members, on the options of cms.Members and not on those of the admin users, which the
// container's IdentityOptions are. It adds deactivation, it spends a verification link when it is used, and its lockout
// runs on the host's clock.
internal sealed class MemberManager : UserManager<CmsMember>, IFailurePlaces<CmsMember>
{
    private readonly MemberOptions _members;
    private readonly TimeProvider _time;

    public MemberManager(
        MemberStore store,
        MemberIdentityOptions options,
        IPasswordHasher<CmsMember> passwordHasher,
        ILookupNormalizer keyNormalizer,
        IdentityErrorDescriber errors,
        IServiceProvider services,
        ILogger<UserManager<CmsMember>> logger,
        MemberOptions members,
        TimeProvider time)
        : base(store, options, passwordHasher, [new MemberValidator()], [new PasswordValidator<CmsMember>(errors)], keyNormalizer, errors, services, logger)
    {
        _members = members;
        _time = time;
    }

    private MemberStore MemberStore => (MemberStore)Store;

    // The policy of cms.Members on a password, before any member exists to set it on.
    public async Task<IdentityResult> ValidatePasswordAsync(string password)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(password);

        List<IdentityError> errors = [];
        foreach (var validator in PasswordValidators)
        {
            errors.AddRange((await validator.ValidateAsync(this, new CmsMember(), password)).Errors);
        }

        return errors.Count == 0 ? IdentityResult.Success : IdentityResult.Failed([.. errors]);
    }

    // Identity's confirmation keeps the security stamp, so the link would verify again. A new stamp spends it, in the save
    // that verifies the address.
    public override async Task<IdentityResult> ConfirmEmailAsync(CmsMember user, string token)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(token);

        if (user.EmailConfirmed || !await VerifyUserTokenAsync(user, Options.Tokens.EmailConfirmationTokenProvider, ConfirmEmailTokenPurpose, token))
        {
            return IdentityResult.Failed(ErrorDescriber.InvalidToken());
        }

        user.EmailConfirmed = true;
        var result = await UpdateSecurityStampAsync(user);
        if (!result.Succeeded)
        {
            user.EmailConfirmed = false;
        }

        return result;
    }

    // The link of a reset reached the member's mailbox, which is what a verification link shows, so a reset verifies the
    // address too. That is how a member an administrator created, who has no password yet, gets both.
    public override async Task<IdentityResult> ResetPasswordAsync(CmsMember user, string token, string newPassword)
    {
        ArgumentNullException.ThrowIfNull(user);

        // Checked here, since the token provider sees the address as verified already.
        if (!MemberTokenLifetime.Open(user, _members, _time))
        {
            return IdentityResult.Failed(ErrorDescriber.InvalidToken());
        }

        var verified = user.EmailConfirmed;
        user.EmailConfirmed = true;
        var result = await base.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
        {
            user.EmailConfirmed = verified;
        }

        return result;
    }

    // An address that is registered and not verified was registered again, and nobody has shown yet that it is theirs:
    // the password of neither registration is kept, nor an external login that a provider which does not verify
    // addresses brought, so whoever owns the mailbox chooses the password with a mailed link. One new security stamp
    // ends the links sent so far, and the member counts as made now, so that the job that removes members who never
    // verified leaves the new link its time. It happens once: a member with neither is not cleared again.
    public async Task<IdentityResult> ClearPendingAsync(CmsMember user, IList<UserLoginInfo> logins)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(logins);

        if (user.EmailConfirmed || (user.PasswordHash is null && logins.Count == 0))
        {
            throw new InvalidOperationException("Only a member whose address is not verified, with a password or an external login, is cleared.");
        }

        var (hash, createdAt) = (user.PasswordHash, user.CreatedAt);
        user.PasswordHash = null;
        user.CreatedAt = _time.GetUtcNow();
        var result = await RemoveLoginsAsync(user, logins);
        if (!result.Succeeded)
        {
            (user.PasswordHash, user.CreatedAt) = (hash, createdAt);
        }

        return result;
    }

    // The logins go in one save with one new security stamp, which ends the member's codes, refresh tokens and cookie.
    public async Task<IdentityResult> RemoveLoginsAsync(CmsMember user, IEnumerable<UserLoginInfo> logins)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(logins);

        foreach (var login in logins)
        {
            await MemberStore.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey, CancellationToken);
        }

        return await UpdateSecurityStampAsync(user);
    }

    // A change that gives a new security stamp, which ends the member's cookie, codes and refresh tokens, and ends its
    // sessions with their access tokens in the same transaction, under the reason (#4239).
    public async Task<IdentityResult> EndingSessionsAsync(string reason, Func<Task<IdentityResult>> change)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(change);

        MemberStore.EndingSessions = reason;
        try
        {
            return await change();
        }
        finally
        {
            MemberStore.EndingSessions = null;
        }
    }

    public async Task<IdentityResult> DeactivateAsync(CmsMember user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);

        if (user.DeactivatedAt is not null)
        {
            return IdentityResult.Success;
        }

        user.DeactivatedAt = _time.GetUtcNow();
        var result = await UpdateSecurityStampAsync(user);
        if (!result.Succeeded)
        {
            user.DeactivatedAt = null;
        }

        return result;
    }

    // A new security stamp and nothing else, which ends the member's cookie, codes, refresh tokens and mailed links. A save
    // that loses to another is made again on what is stored then (#4231).
    public async Task<IdentityResult> EndSignInsAsync(CmsMember user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);

        for (var attempt = 1; ; attempt++)
        {
            var result = await UpdateSecurityStampAsync(user);
            if (result.Succeeded || !await LostAsync(result, user) || attempt >= SaveAttempts)
            {
                return result;
            }
        }
    }

    public async Task<IdentityResult> ReactivateAsync(CmsMember user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);

        if (user.DeactivatedAt is not { } deactivated)
        {
            return IdentityResult.Success;
        }

        user.DeactivatedAt = null;
        var result = await UpdateUserAsync(user);
        if (!result.Succeeded)
        {
            user.DeactivatedAt = deactivated;
        }

        return result;
    }

    public override async Task<bool> IsLockedOutAsync(CmsMember user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);

        return await ClockedLockout.IsLockedOutAsync(MemberStore, user, _time, CancellationToken);
    }

    // The login page and the direct login grant count a password before they check it (MemberSignInManager), and so does
    // a password change.
    Task<FailurePlaceTake> IFailurePlaces<CmsMember>.TakeFailurePlaceAsync(CmsMember user) =>
        MemberStore.TakeFailurePlaceAsync(user, Options.Lockout, CancellationToken);

    Task IFailurePlaces<CmsMember>.GiveBackFailurePlaceAsync(CmsMember user, FailurePlace place, bool reset) =>
        MemberStore.GiveBackFailurePlaceAsync(user, place, reset, Options.Lockout, CancellationToken);

    // A failure counted once it is checked, which no password of a member is now. One that loses its save to another is
    // made again on what is stored then, unless the member is locked out by then (#3597).
    public override async Task<IdentityResult> AccessFailedAsync(CmsMember user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);

        for (var attempt = 1; ; attempt++)
        {
            if (attempt > 1 && await IsLockedOutAsync(user))
            {
                return IdentityResult.Success;
            }

            await ClockedLockout.CountFailureAsync(MemberStore, user, Options.Lockout, _time, CancellationToken);
            var result = await UpdateUserAsync(user);
            if (result.Succeeded || !await LostAsync(result, user) || attempt >= SaveAttempts)
            {
                return result;
            }
        }
    }

    // A wrong current password counts towards the lockout, as a wrong one at sign-in does, so that a token that leaked is no
    // way to guess it. The new password is checked against the policy first, so that what the policy answers never depends
    // on the current one, and the current one is checked only once it holds a place in the count, so that guesses sent at
    // once check no more than the lockout's limit, however many they are (#3597). A right one then takes the new password in
    // a save that gives the place back; one whose save keeps losing to other saves of the member is answered as a wrong one
    // would be, and gives its place back all the same, so that it locks nobody out (decision record 0012), as does one whose
    // save fails otherwise or finds the member deactivated. A member without a password, one of a provider only, has nothing
    // to guess, so nothing is counted, and a locked-out member gets the answer a wrong password gets, unchecked.
    public override async Task<IdentityResult> ChangePasswordAsync(CmsMember user, string currentPassword, string newPassword)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(currentPassword);

        var valid = await ValidatePasswordAsync(user, newPassword);
        if (!valid.Succeeded)
        {
            return valid;
        }

        if (!await HasPasswordAsync(user))
        {
            return IdentityResult.Failed(ErrorDescriber.PasswordMismatch());
        }

        if ((await MemberStore.TakeFailurePlaceAsync(user, Options.Lockout, CancellationToken)).Place is not { } place)
        {
            return IdentityResult.Failed(ErrorDescriber.PasswordMismatch());
        }

        // Hashed once for every try of the save, and the guess checked again only against another password a lost save
        // reloaded, so that a right guess and a wrong one each make one hash and one check, as for admin users (#3601).
        var hash = PasswordHasher.HashPassword(user, newPassword);
        string? verified = null;
        for (var attempt = 0; attempt < SaveAttempts; attempt++)
        {
            // A save that lost may have reloaded a member deactivated meanwhile, which changes no password (#3609). A current
            // password checked right against the hash still stored gives its place back; one never checked, or checked against
            // a hash the reload replaced, only undoes its own place.
            if (user.DeactivatedAt is not null)
            {
                var reset = verified is not null && string.Equals(user.PasswordHash, verified, StringComparison.Ordinal);
                await MemberStore.GiveBackFailurePlaceAsync(user, place, reset, Options.Lockout, CancellationToken);
                return IdentityResult.Failed(ErrorDescriber.ConcurrencyFailure());
            }

            var stored = user.PasswordHash;
            if (attempt == 0 || !string.Equals(stored, verified, StringComparison.Ordinal))
            {
                if (await VerifyPasswordAsync(MemberStore, user, currentPassword) == PasswordVerificationResult.Failed)
                {
                    return IdentityResult.Failed(ErrorDescriber.PasswordMismatch());
                }

                verified = stored;
            }

            // The place that reached the limit lifts its own lockout, and not one another request set since.
            user.AccessFailedCount = 0;
            if (place.Locked(user.LockoutEnd))
            {
                user.LockoutEnd = null;
            }

            // Identity's new security stamp, with no password to hash; the hash made once is set after it.
            IdentityResult result;
            try
            {
                result = await UpdatePasswordHash(user, null!, validatePassword: false);
                if (result.Succeeded)
                {
                    await MemberStore.SetPasswordHashAsync(user, hash, CancellationToken);
                    result = await UpdateUserAsync(user);
                }
            }
            catch
            {
                // The end of the sessions is part of the save, so where it fails the count is not started again either.
                await MemberStore.GiveBackFailurePlaceAsync(user, place, reset: true, Options.Lockout, CancellationToken);
                throw;
            }

            if (result.Succeeded)
            {
                return result;
            }

            if (!await LostAsync(result, user))
            {
                await MemberStore.GiveBackFailurePlaceAsync(user, place, reset: true, Options.Lockout, CancellationToken);
                return result;
            }
        }

        await MemberStore.GiveBackFailurePlaceAsync(user, place, reset: true, Options.Lockout, CancellationToken);
        return IdentityResult.Failed(ErrorDescriber.PasswordMismatch());
    }

    public override async Task<bool> CheckPasswordAsync(CmsMember user, string password)
    {
        MemberStore.Rehashing = true;
        try
        {
            return await base.CheckPasswordAsync(user, password);
        }
        finally
        {
            MemberStore.Rehashing = false;
        }
    }

    public Task TouchLastLoginAsync(CmsMember user) => MemberStore.TouchLastLoginAsync(user.Id, CancellationToken);

    // Each lost save is a save of the member by another request that went through, so the tries run out only while more of
    // them go through than the lockout lets pass before it refuses.
    private int SaveAttempts => 2 * Math.Max(Options.Lockout.MaxFailedAccessAttempts, 1);

    // Whether the save lost to another save of the member, which reloads it with what is stored so that the save can be made
    // again on that.
    private async Task<bool> LostAsync(IdentityResult result, CmsMember user) =>
        result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure))
        && await MemberStore.ReattachAsync(user, CancellationToken);
}

// The IdentityOptions of the member pool: the policy and lockout of cms.Members, sign-in with a verified address only,
// and the two token providers of member mail.
internal sealed class MemberIdentityOptions : IOptions<IdentityOptions>
{
    public MemberIdentityOptions(MemberOptions members)
    {
        members.Apply(Value);
        Value.Tokens.ProviderMap[MemberEmailTokenProvider.ProviderName] = new TokenProviderDescriptor(typeof(MemberEmailTokenProvider));
        Value.Tokens.ProviderMap[MemberPasswordResetTokenProvider.ProviderName] = new TokenProviderDescriptor(typeof(MemberPasswordResetTokenProvider));
        Value.Tokens.EmailConfirmationTokenProvider = MemberEmailTokenProvider.ProviderName;
        Value.Tokens.PasswordResetTokenProvider = MemberPasswordResetTokenProvider.ProviderName;
    }

    public IdentityOptions Value { get; } = new();
}

// An address is what a member is known by: it is there, it is an address, and no other member has it. Identity's own
// validator would also hold the address to the characters of a user name.
internal sealed class MemberValidator : IUserValidator<CmsMember>
{
    public const int MaxEmailLength = 256;
    public const int MaxDisplayNameLength = 128;

    public const string InvalidDisplayName = "InvalidDisplayName";

    public async Task<IdentityResult> ValidateAsync(UserManager<CmsMember> manager, CmsMember user)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(user);

        List<IdentityError> errors = [];
        if (!IsEmail(user.Email))
        {
            errors.Add(manager.ErrorDescriber.InvalidEmail(user.Email));
        }
        else if (await manager.FindByEmailAsync(user.Email!) is { } owner && owner.Id != user.Id)
        {
            errors.Add(manager.ErrorDescriber.DuplicateEmail(user.Email!));
        }

        if (!IsDisplayName(user.DisplayName))
        {
            errors.Add(new IdentityError { Code = InvalidDisplayName, Description = $"A display name has at most {MaxDisplayNameLength} characters and no control character." });
        }

        return errors.Count == 0 ? IdentityResult.Success : IdentityResult.Failed([.. errors]);
    }

    // One @ with something on both sides, and nothing a mail header could be broken with.
    public static bool IsEmail(string? email)
    {
        if (string.IsNullOrEmpty(email) || email.Length > MaxEmailLength || email.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            return false;
        }

        var at = email.IndexOf('@', StringComparison.Ordinal);
        return at > 0 && at == email.LastIndexOf('@') && at < email.Length - 1 && email.AsSpan().IndexOfAny("<>,;") < 0;
    }

    public static bool IsDisplayName(string? name) =>
        name is null || (name.Length <= MaxDisplayNameLength && !name.Any(char.IsControl));
}

// Identity's Data Protection tokens on the host's clock, with the lifetimes of cms.Members and a purpose of their own, so
// that a token of the admin pool is never one of a member. A token carries the member's security stamp, which verifying
// the address and resetting the password both change, so it is spent once it is used. A token of a member that is not
// verified also ends when the job may remove the member, as its mail says (MemberMail).
internal sealed class MemberEmailTokenProvider(
    IDataProtectionProvider dataProtectionProvider,
    IOptions<MemberEmailTokenProviderOptions> options,
    MemberOptions members,
    TimeProvider time,
    ILogger<DataProtectorTokenProvider<CmsMember>> logger)
    : ClockedTokenProvider<CmsMember>(dataProtectionProvider, options, time, logger)
{
    public const string ProviderName = "FluentCmsMemberEmail";

    public override async Task<bool> ValidateAsync(string purpose, string token, UserManager<CmsMember> manager, CmsMember user) =>
        MemberTokenLifetime.Open(user, members, Time) && await base.ValidateAsync(purpose, token, manager, user);
}

internal sealed class MemberEmailTokenProviderOptions : DataProtectionTokenProviderOptions;

internal sealed class MemberPasswordResetTokenProvider(
    IDataProtectionProvider dataProtectionProvider,
    IOptions<MemberPasswordResetTokenProviderOptions> options,
    MemberOptions members,
    TimeProvider time,
    ILogger<DataProtectorTokenProvider<CmsMember>> logger)
    : ClockedTokenProvider<CmsMember>(dataProtectionProvider, options, time, logger)
{
    public const string ProviderName = "FluentCmsMemberPasswordReset";

    public override async Task<bool> ValidateAsync(string purpose, string token, UserManager<CmsMember> manager, CmsMember user) =>
        MemberTokenLifetime.Open(user, members, Time) && await base.ValidateAsync(purpose, token, manager, user);
}

internal sealed class MemberPasswordResetTokenProviderOptions : DataProtectionTokenProviderOptions;

internal static class MemberTokenLifetime
{
    public static bool Open(CmsMember user, MemberOptions options, TimeProvider time) =>
        UnverifiedMembersJob.RemovableAt(user, options) is not { } removable || time.GetUtcNow() < removable;
}
