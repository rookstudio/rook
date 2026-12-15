# FR-0155: Share apply did not compensate post-apply failures or reclaim checkpoints

- **Status:** fixed
- **Severity:** p1
- **Area:** module/sharing
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook/tests/Re.Sharing.Tests/ShareRobustnessTests.cs
- **Guard:** test: rook/tests/Re.Sharing.Tests/SharingModuleTests.cs
- **Guard:** test: rook-games/games/rimworld/tests/Re.Module.RimWorld.Tests/RimWorldShareTests.cs
- **Guard:** gate: rook/gate.sh
- **Guard:** gate: rook-games/gate.sh
- **Source:** `rook/src/Re.Sharing/ShareManager.cs`

## Symptom

A share import, sync or rollback could leave a target mutated when blob or record persistence failed
after `ApplyAsync` succeeded, and cancellation cleanup could skip restoration by reusing a canceled
token. History trimming and `share remove` dropped checkpoint references without deleting the
checkpoint snapshots, so disk state grew and a failed later store write could race deletion of a
still-referenced snapshot. A feed folder could also miss a renamed profile whose original document
name differed from the local display name, and a feed whose source changed could inherit prior
auto-apply/user-data/replace consent.

## Cause

Checkpoint compensation wrapped only the adapter call; fingerprinting, blob saves and record saves
sat outside the transaction. Append did not expose dropped checkpoint ids, and changed-feed consent
was resolved against the old record without checking the feed identity.

## Resolution

Blob persistence now happens before local mutation and checkpoints cover the whole apply through
record save, using `CancellationToken.None` for rollback and staged-target cleanup. Dropped
checkpoints are removed only after the new record is saved; `share remove` reclaims referenced
checkpoints. Feed lookup tries the document name before the display name, and a changed feed drops
inherited auto-apply, user-data and replace consent unless explicitly granted. The RimWorld adapter
now deletes a newly saved profile or restores the previous profile when applying the load order
fails, instead of leaving an orphan or overwritten profile behind.

## Prevention

`ShareRobustnessTests` covers post-apply store failure, cancellation after apply, changed-feed
consent and checkpoint trim/remove; `SharingModuleTests` locks the refusal code surfaced through
`share update`. The launcher gate runs both suites.
