# 0012 Count a password failure before the check, and say when to retry a busy consent lock

## Status

Accepted. It settles [#4015](https://github.com/fluentcms/FluentCMS/issues/4015), split from [#3997](https://github.com/fluentcms/FluentCMS/issues/3997).

## Date

2026-12-12

## Context

The admin login page went through Identity's `CheckPasswordSignInAsync`, and so did the member login page and the direct login grant. That method checks the password first and counts a failure after it. Requests sent at once all read the same count before any of them saves it, so a burst of wrong passwords was bounded by the `auth` rate limit and not by the lockout's `MaxFailedAccessAttempts`. A member's password change already counted first, through saves that retry on a lost concurrency stamp. A right current password whose save of the new password kept losing was answered as a wrong one and stayed counted. When that place was the last one, it left the member locked out ("stays counted" in the notes of 1.0.0).

`ServiceUnavailableException` answers several 503s: the instance-wide access check, the system endpoints, the preview token issuer, and the end of an MCP consent whose lock is not free within 45 seconds. `ProblemMapper` maps it in one place, and no 503 carried `Retry-After`.

## Decision

1. **Count first, for both kinds of account.** A password at sign-in takes a place in the lockout's count before it is checked, whether the account is an admin user (`CmsSignInManager`) or a member (`MemberSignInManager`, the login page and the direct grant). A member's password change uses the same path. The place is taken by a conditional update of the user's own row, with no new column and no migration:
   - `UPDATE … SET AccessFailedCount = AccessFailedCount + 1 WHERE Id = @id AND <not locked out> AND AccessFailedCount < @limit - 1` takes a place before the last one.
   - Failing that, `UPDATE … SET AccessFailedCount = 0, LockoutEnd = @end WHERE Id = @id AND <not locked out> AND AccessFailedCount >= @limit - 1` takes the last place and sets the lockout, as Identity's count does when it reaches the limit. For an admin user whose lockout is off, the last place starts the count again and keeps `LockoutEnd` as it is, since Identity locks no such user out ([#4034](https://github.com/fluentcms/FluentCMS/issues/4034)).
   - When neither updates a row and the row read again shows the account locked out, the password is refused unchecked, though hashed so that the answer takes as long, and answered as a lockout.
   - When neither updates a row because the row changed between the two, the pair is tried again, up to three times. When every try misses and the account is still not locked out, the password is refused unchecked and hashed in the same way, but answered as a wrong password and never as a lockout ([#4035](https://github.com/fluentcms/FluentCMS/issues/4035)).

   "Not locked out" is the rule of `ClockedLockout`: `LockoutEnd` is null or before now, or lockout is off for the user (a member's is always on). Each update also writes a new concurrency stamp, so a save of the user that read it before loses and is made again on what is stored. A burst of wrong passwords therefore checks no more passwords than the limit, on every provider. A wrong password that was checked is answered as a lockout only when the user is locked out once it is checked, as Identity's `IsLockedOutAsync` says, whichever place it took.

   After each update, the caller's user is read again. When a failed save left it detached and the context tracks another instance of the same user, that instance is detached, with any change of it unsaved and logged (event 9027, `UnsavedCopyDropped`), and the caller's is tracked in its place and read again, so that a later save of the caller's user goes through ([#4036](https://github.com/fluentcms/FluentCMS/issues/4036), [#3997](https://github.com/fluentcms/FluentCMS/issues/3997)).
2. **A right password gives its place back.** At a sign-in that needs no second factor, a right password starts the count again; one with the second factor still to come only undoes its own place, as Identity's check does not reset the count then. When its place was the last one, it also lifts the lockout that place set, found by its exact end. A lockout another request set meanwhile has another end and stays. A member's password change whose saves keep losing gives its place back in the same way, so that a right password never locks the member out. It is still answered as a wrong one, so the answer does not tell a right password from a wrong one. So does a right one whose save is refused for another reason, and one whose lost save finds the member deactivated; a deactivated member's password that was never checked only undoes its own place.

   An admin user's own password change counts in the count of the user's sessions (`SignedInFailures`), which is taken first in the same way, by a save with the concurrency stamp. A right current password whose saves keep losing is answered as a wrong one and gives its place back: the count starts again, and the lockout of the sessions its own place set is lifted, but not one another request set since. Admin users accept the same trade as members, whose change gives its place back in the same way: one who can make the saves lose on purpose, twice the limit of times, could tell a right password from a wrong one by whether the lockout comes, and a right password makes one more save than a wrong one. Making saves lose needs writes of the user's row at the right moment, which only someone already able to change the user can do, and a right password that stayed counted locked the owner out.
3. **`Retry-After` only where the thrower knows.** `ServiceUnavailableException` takes an optional delay in seconds, none by default, and `ProblemMapper` writes `Retry-After` only when it is set. The end of an MCP consent whose lock was not free within 45 seconds sets 5 seconds. Every other 503 is unchanged.

## Not taken

- **Keeping Identity's check and its retrying count.** The count is right in the end, but every request of a burst is checked before any of them is counted.
- **Counting first through the change tracker.** A save with the concurrency stamp is bounded too, but under a burst most saves lose and run out of tries, which refuses requests that a single conditional update lets through.
- **A column or table for reservations.** It would need a migration on three providers for what the existing count already holds.
- **Leaving a right password counted.** It locked out an owner who typed the right password at the wrong moment, and gave an attacker who does not know the password nothing to gain from it.
- **`Retry-After` on every 503, with one value.** A 503 of the startup report or of a missing key ring says nothing about when it will be over, and one value would be wrong for most of them.

## Consequences

- `FailurePlaces` in `src/FluentCMS.Core/Identity` holds the two updates and the give-back, and `CountedPasswordCheck` the sign-in path that both sign-in managers use. Identity's `AccessFailedAsync` still counts a wrong recovery code and an admin user's wrong current password in the lockout's count, after the check; the current password is bounded by the sessions' count, taken before it. For a user whose lockout is off, that count also starts again at the limit and sets no lockout end, as the places do.
- No public API or migration changes. A 503 of the consent lock now carries `Retry-After: 5`, which a client can read through CORS, as `Retry-After` is already exposed.
- A request whose place was not the last one may still answer that the account is locked out, when the last place was taken before its own was read back. That is the answer a request that came after would get.
