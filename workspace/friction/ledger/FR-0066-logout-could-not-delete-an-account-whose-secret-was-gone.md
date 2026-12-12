# FR-0066: Logout could not delete an account whose secret was gone

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/accounts
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@718e988
- **Guard:** test: rook-modules/tests/Re.Module.Accounts.Tests/AccountCleanupTests.cs
- **Source:** `src/Re.Accounts/AccountService.cs`

## Symptom

After a keyring reset, or after a first logout removed the secret but failed to delete the account
row, every later logout threw from the vault delete and never reached the metadata delete. The
account and its bindings became permanently undeletable.

## Cause

Logout treated credential deletion as a precondition for metadata deletion and let every vault
exception escape. The refresh path already models a failed compensating delete as pending cleanup;
logout did not.

## Resolution

A missing credential is treated as already deleted. Any other cleanup failure is queued for the
existing pending-cleanup sweep, and metadata deletion always runs. Re-login also drains that queue
and records a failed replacement delete instead of dropping the reference.

## Prevention

`LogoutRemovesMetadataWhenTheCredentialIsAlreadyGone` uses a vault whose delete throws
`KeyNotFoundException` and requires the account row to disappear.
