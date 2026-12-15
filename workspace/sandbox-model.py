"""Finite design checks for docs/module-sandbox.md. No package is loaded or executed."""

from dataclasses import dataclass, replace
from itertools import permutations, product


def check(condition, evidence):
    if not condition:
        raise AssertionError(evidence)


@dataclass(frozen=True)
class Evidence:
    origin: str
    valid: bool  # Includes structure, identity, signature claims and revocation policy.
    inventory_match: bool  # Exact release, RID, host role and dependency closure.
    publisher: bool
    disposable_profile: bool
    qualified: bool  # All controls required by this invocation are present.


def placement(e):
    if not e.valid:
        return "deny"
    if e.origin == "release":
        return "host" if e.inventory_match else "deny"
    if e.origin == "passive":
        return "data"
    if not e.qualified:
        return "deny"
    if e.origin == "installed" and e.publisher:
        return "guest"
    if e.origin == "dev" and e.disposable_profile:
        return "guest"
    return "deny"


def check_placement():
    count = 0
    observed = set()
    for origin in ("release", "installed", "dev", "passive", "unknown"):
        for bits in product((False, True), repeat=5):
            e = Evidence(origin, *bits)
            decision = placement(e)
            observed.add(decision)
            check((decision == "host") == (e.valid and origin == "release" and e.inventory_match), e)
            if origin != "release":
                check(placement(replace(e, inventory_match=not e.inventory_match)) == decision, e)
            if decision == "guest":
                check(e.valid and e.qualified, e)
                check((origin == "installed" and e.publisher)
                      or (origin == "dev" and e.disposable_profile), e)
            if origin == "passive":
                check(decision == ("data" if e.valid else "deny"), e)
            if not e.valid or origin == "unknown":
                check(decision == "deny", e)
            count += 1
    check(observed == {"deny", "host", "guest", "data"}, observed)
    check(placement(Evidence("dev", True, False, False, True, True)) == "guest", "dev")
    check(placement(Evidence("installed", True, False, True, False, True)) == "guest", "signed")
    return count


# Finite universe of (operation, object) pairs. No name or prefix implies another right.
RIGHTS = (("read", "selected"), ("read", "sibling"), ("send", "public-index"))
SCOPES = tuple(frozenset(r for r, keep in zip(RIGHTS, bits) if keep)
               for bits in product((False, True), repeat=len(RIGHTS)))


def delegated(parent, offer, provider, operation, private):
    effective = parent & offer & provider & operation
    return frozenset(r for r in effective if not private or r[0] != "send")


def check_delegation():
    count = 0
    for bounds in product(SCOPES, repeat=4):
        for private in (False, True):
            child = delegated(*bounds, private)
            for right in RIGHTS:
                expected = all(right in scope for scope in bounds)
                if private and right[0] == "send":
                    expected = False
                check((right in child) == expected, (bounds, private, right))
            check(delegated(child, *bounds[1:], private) == child, bounds)
            count += 1
    return count


@dataclass(frozen=True)
class Binding:
    principal: str = "profile-a/package-a/revision-1"
    generation: int = 1
    epoch: int = 1
    channel: str | None = "session-a"
    plan: str = "approved-hash"


def check_launch():
    # Two competing starts, one single-use approval. Crash can interrupt a durable
    # intent before dispatch. Recovery closes the intent without starting a process.
    issued = Binding()
    changes = [replace(issued, **{field: value}) for field, value in (
        ("principal", "profile-b/package-a/revision-1"), ("generation", 2),
        ("epoch", 2), ("channel", "session-b"), ("plan", "substituted-hash"))]
    count = 0
    events = ("request-a", "request-b", "commit-a", "commit-b", "revoke", "crash", "recover")
    for candidate in [issued, *changes]:
        for trace in permutations(events):
            if (trace.index("crash") > trace.index("recover")
                    or any(trace.index("request-" + i) > trace.index("commit-" + i)
                           for i in ("a", "b"))):
                continue
            current = issued
            state = "approved"
            dispatches = []
            for event in trace:
                if event == "revoke":
                    current = replace(current, epoch=current.epoch + 1)
                elif event == "crash":
                    current = replace(current, channel=None)
                elif event == "recover":
                    if state.startswith("intent-") or state == "dispatched":
                        state = "indeterminate"
                elif candidate == current == issued:
                    if event.startswith("request-") and state == "approved":
                        state = "intent-" + event[-1]
                    elif event.startswith("commit-") and state == "intent-" + event[-1]:
                        state = "dispatched"
                        dispatches.append(event)
            winner = next(e[-1] for e in trace if e.startswith("request-"))
            commit = "commit-" + winner
            fence = min(trace.index("revoke"), trace.index("crash"))
            expected = [commit] if candidate == issued and trace.index(commit) < fence else []
            check(dispatches == expected, (candidate, trace, dispatches))
            check(state in ("approved", "indeterminate"), (state, trace))
            count += 1
    return count


if __name__ == "__main__":
    print(f"Checked {check_placement()} placements, {check_delegation()} delegations, "
          f"{check_launch()} launch traces.")
