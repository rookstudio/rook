# FR-0005: Credentials had to travel through the environment

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/accounts
- **Found:** 2026-12-05
- **Fixed:** 2026-12-05
- **Guard:** test: rook/tests/Re.Cli.Tests/JsonPromptTests.cs
- **Guard:** contract: rook-core/contracts.lock.json
- **Commit:** rook-core@37f4dc8
- **Commit:** rook@5dac8e1
- **Source:** `reports/ss14-integration-2026-12-05.md` §1.1

## Symptom

The account login contract carried a device-code presenter and a name only. SS14 needs username,
password and TOTP, so the first pass grew `rl ss14 account add`, a credential-bearing environment
variable and casts to the concrete `AccountService` and `AccountRepository`.

## Cause

The login request was shaped around one provider's flow. There was no generic secret prompt and no
public write seam for adding an account.

## Resolution

`IPrompt.AskSecretAsync` masks terminal input and sends a `secret` frame to a GUI.
`AccountLoginRequest.AskCredentials` lets any provider ask for username/password/TFA through the
account surface. `IAccountRegistrar` is the public add/refresh/logout contract; SS14 no longer reads
a credential from the environment.

## Prevention

`JsonPromptTests` asserts the secret frame names the request and never carries the value. The
terminal path masks input in `TerminalPrompt`; that path has no dedicated automated test yet, so the
contract and the JSON frame are the enforced guards.
