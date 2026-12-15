"""Finite design checks for docs/module-sandbox.md. No package is loaded or executed."""

from dataclasses import dataclass, replace
from itertools import permutations, product


def check(condition, evidence):
    if not condition:
        raise AssertionError(evidence)


@dataclass(frozen=True)
class Evidence:
    origin: str
    payload: str
    inventory_role: str  # From the protected release inventory, never the descriptor.
    valid: bool  # Structure, identity, signature claims, revocation and accepted origin.
    inventory_match: bool  # Exact release, RID, bytes and dependency closure.
    publisher: bool
    disposable_profile: bool
    qualified: bool  # Controls required for this invocation.


def placement(e):
    if not e.valid or e.origin not in ("release", "installed", "dev"):
        return "deny"
    if e.origin == "release":
        if not e.inventory_match:
            return "deny"
        if e.inventory_role == "data":
            return "data" if e.payload == "passive" else "deny"
        if e.inventory_role == "host":
            return "host" if e.payload == "code" else "deny"
        if e.inventory_role != "guest" or e.payload != "code":
            return "deny"
    if e.origin == "dev" and not e.disposable_profile:
        return "deny"
    if e.payload == "passive":
        return "data"
    if e.payload == "code" and e.qualified and (e.publisher or e.origin == "dev"):
        return "guest"
    return "deny"


def check_placement():
    count = 0
    observed = set()
    for origin, payload, role in product(("release", "installed", "dev", "unknown"),
                                         ("code", "passive", "unknown"),
                                         ("host", "guest", "data", "missing")):
        for bits in product((False, True), repeat=5):
            e = Evidence(origin, payload, role, *bits)
            decision = placement(e)
            observed.add((origin, decision))
            release = origin == "release" and e.inventory_match
            local = origin == "dev" and e.disposable_profile
            external = origin == "installed"
            permitted = {
                "data": payload == "passive" and (local or external or (release and role == "data")),
                "host": payload == "code" and release and role == "host",
                "guest": payload == "code" and e.qualified and (
                    local or (e.publisher and (external or (release and role == "guest")))),
            }
            expected = [name for name, allowed in permitted.items() if allowed and e.valid]
            check(expected == ([] if decision == "deny" else [decision]), (e, decision))
            if origin != "release":
                check(placement(replace(e, inventory_match=not e.inventory_match)) == decision, e)
            count += 1
    for positive in (("release", "guest"), ("release", "host"), ("release", "data"),
                     ("installed", "guest"), ("dev", "guest")):
        check(positive in observed, positive)
    return count


def route(request, target, visible, view, current):
    if not visible:
        return "hidden"
    if request in ("home", "help", "completion", "list", "library", "status", "settings"):
        return view
    if request == "invoke" and current and target in ("guest", "host"):
        return target
    return "deny"


def check_routes():
    count = 0
    for request, target, visible, view, current in product(
            ("home", "help", "completion", "list", "library", "status", "settings", "invoke", "unknown"),
            ("host", "guest", "data", "deny"), (False, True),
            ("fresh", "stale", "unavailable"), (False, True)):
        result = route(request, target, visible, view, current)
        active = result in ("guest", "host")
        check(active == (visible and current and request == "invoke" and target in ("guest", "host")),
              (request, target, visible, view, current, result))
        if not visible:
            check(result == "hidden", result)
        elif request not in ("invoke", "unknown"):
            check(result == view, result)
        count += 1
    return count


def check_workers():
    # A supervisor serializes assignments. A failed claim also retires the reservation.
    count = 0
    for trace in permutations(("claim-a", "claim-b", "invalidate", "exit")):
        for qualified in (False, True):
            state = "reserved"
            owners = []
            for event in trace:
                if event in ("invalidate", "exit"):
                    state = "dead"
                elif event.startswith("claim-") and state == "reserved":
                    state = "assigned" if qualified else "dead"
                    if qualified:
                        owners.append(event)
            expected = [trace[0]] if qualified and trace[0].startswith("claim-") else []
            check(owners == expected and state == "dead", (trace, owners, state))
            count += 1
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
    ancestor_epoch: int = 1
    channel: str | None = "session-a"
    plan: str = "approved-hash"


def check_launch():
    # Two competing starts, one single-use approval. Crash can interrupt a durable
    # intent before dispatch. Recovery closes the intent without starting a process.
    issued = Binding()
    changes = [replace(issued, **{field: value}) for field, value in (
        ("principal", "profile-b/package-a/revision-1"), ("generation", 2),
        ("epoch", 2), ("ancestor_epoch", 2), ("channel", "session-b"),
        ("plan", "substituted-hash"))]
    count = 0
    events = ("request-a", "request-b", "commit-a", "commit-b", "revoke", "crash", "recover")
    for candidate, epoch in product([issued, *changes], ("epoch", "ancestor_epoch")):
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
                    current = replace(current, **{epoch: getattr(current, epoch) + 1})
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


def commit(journal, key, approved, current, predecessor, dispatched, crash_at):
    # The durable claim survives channels. A restart may race an authorized duplicate.
    if key in journal or approved != current:
        return
    if predecessor and journal.get(predecessor) != "success":
        return
    journal[key] = "intent"
    if crash_at == "intent":
        return
    dispatched.append(key)
    if crash_at != "dispatch":
        journal[key] = "success"


def check_recovery():
    steps = [("play-1", name) for name in ("pre", "main", "post")]
    count = 0
    for index, crash_at, change in product(
            range(len(steps)), ("intent", "dispatch", "outcome"),
            ("none", "ancestor_epoch", "epoch", "plan")):
        journal = {}
        dispatched = []
        issued = Binding()
        current = issued if change == "none" else replace(
            issued, **{change: "changed" if change == "plan" else 2})
        for i, key in enumerate(steps[:index + 1]):
            commit(journal, key, issued, current if i == index else issued,
                   steps[i - 1] if i else None, dispatched, crash_at if i == index else "outcome")
        started = change == "none" and crash_at != "intent"
        expected = steps[:index + 1] if started else steps[:index]
        check(dispatched == expected, (index, crash_at, change, dispatched))
        # Recover, then retry with a fresh valid channel. Only the durable ledger prevents replay.
        for key in journal:
            if journal[key] == "intent":
                journal[key] = "indeterminate"
        fresh = replace(issued, channel="session-b")
        for i, key in enumerate(steps):
            if key in journal or (i and journal.get(steps[i - 1]) == "indeterminate"):
                commit(journal, key, fresh, fresh, steps[i - 1] if i else None, dispatched, None)
        check(dispatched == expected, (index, crash_at, change, dispatched))
        if change == "none":
            outcome = "success" if crash_at == "outcome" else "indeterminate"
            check(journal[steps[index]] == outcome, journal)
        count += 1
    return count


if __name__ == "__main__":
    print(f"Checked {check_placement()} placements, {check_routes()} routes, "
          f"{check_workers()} worker traces, {check_delegation()} delegations, "
          f"{check_launch()} launch traces, {check_recovery()} restart cases.")
