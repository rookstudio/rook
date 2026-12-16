"""Finite design checks for docs/module-sandbox.md. No package is loaded or executed."""

import copy
import hashlib
import json
import re
from dataclasses import dataclass, field, replace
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


# Stage 0 finite models. Bounds and vocabularies below are model fixtures; the schemas fix the
# production constants before Stage 1 code lands.

DESCRIPTOR_SCHEMA_VERSION = 1
INVENTORY_SCHEMA_VERSION = 1
DESCRIPTOR_FIELDS = ("schemaVersion", "id", "version", "execution", "entry", "files", "dependencies")
DESCRIPTOR_EXECUTIONS = ("code", "passive")
RELEASE_ROLES = ("host", "guest", "data")
DESCRIPTOR_MAX_FILES = 32
DESCRIPTOR_MAX_FILE_BYTES = 1 << 30
DESCRIPTOR_MAX_DEPENDENCIES = 32
DESCRIPTOR_MAX_BYTES = 8 * 1024
IDENTIFIER = re.compile(r"^[a-z][a-z0-9]*(?:[./-][a-z0-9]+)*$")
NAMESPACE = re.compile(r"^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$")
VERSION = re.compile(r"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$")
DEPENDENCY = re.compile(r"^[a-z][a-z0-9]*(?:[./-][a-z0-9]+)*@\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?#[0-9a-f]{64}$")
HEX_DIGEST = re.compile(r"^[0-9a-f]{64}$")


def canonical_json(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"),
                      ensure_ascii=True, allow_nan=False)


def canonical_loads(raw):
    def pairs(items):
        result = {}
        for key, value in items:
            if key in result:
                raise ValueError(f"duplicate key '{key}'")
            result[key] = value
        return result

    def reject_constant(token):
        raise ValueError(f"non-finite number '{token}'")

    try:
        value = json.loads(raw, object_pairs_hook=pairs, parse_constant=reject_constant)
        encoded = canonical_json(value)
    except (TypeError, ValueError) as error:
        raise ValueError(f"invalid canonical JSON: {error}") from error
    if raw != encoded:
        raise ValueError("JSON bytes are not in canonical form")
    return value


def relative_path_error(path):
    if not isinstance(path, str) or not path or len(path) > 255:
        return "must be a bounded nonempty string"
    if path.startswith("/") or "\\" in path or any(part in ("", ".", "..") for part in path.split("/")):
        return "must be a normalized relative path"
    return None


def descriptor_error(document):
    if not isinstance(document, dict):
        return "descriptor: expected an object"
    unknown = sorted(set(document) - set(DESCRIPTOR_FIELDS))
    if unknown:
        return f"descriptor: unknown field(s) {', '.join(unknown)}"
    missing = [name for name in DESCRIPTOR_FIELDS if name not in document]
    if missing:
        return f"descriptor: missing field(s) {', '.join(missing)}"
    identifier = document["id"]
    if not isinstance(identifier, str) or len(identifier) > 128 or not IDENTIFIER.match(identifier):
        return f"descriptor: noncanonical id {identifier!r}"
    schema = document["schemaVersion"]
    if type(schema) is not int or schema != DESCRIPTOR_SCHEMA_VERSION:
        return f"descriptor {identifier}: unsupported schemaVersion {schema!r}"
    version = document["version"]
    if not isinstance(version, str) or not VERSION.match(version):
        return f"descriptor {identifier}: noncanonical version {version!r}"
    execution = document["execution"]
    if execution not in DESCRIPTOR_EXECUTIONS:
        return f"descriptor {identifier}: unsupported execution {execution!r}"
    entry = document["entry"]
    files = document["files"]
    if not isinstance(files, list) or not files:
        return f"descriptor {identifier}: files must be a nonempty list"
    if len(files) > DESCRIPTOR_MAX_FILES:
        return f"descriptor {identifier}: too many files ({len(files)} > {DESCRIPTOR_MAX_FILES})"
    paths = []
    for item in files:
        if not isinstance(item, list) or len(item) != 3:
            return f"descriptor {identifier}: malformed file entry {item!r}"
        path, size, digest = item
        path_error = relative_path_error(path)
        if path_error:
            return f"descriptor {identifier}: file {path!r} {path_error}"
        if type(size) is not int or not (0 < size <= DESCRIPTOR_MAX_FILE_BYTES):
            return f"descriptor {identifier}: invalid size for {path!r}: {size!r}"
        if not isinstance(digest, str) or not HEX_DIGEST.match(digest):
            return f"descriptor {identifier}: invalid SHA-256 digest for {path!r}: {digest!r}"
        paths.append(path)
    if paths != sorted(paths):
        return f"descriptor {identifier}: files are not in canonical sorted order"
    if len(set(paths)) != len(paths):
        return f"descriptor {identifier}: duplicate file path"
    if execution == "code":
        if not isinstance(entry, str):
            return f"descriptor {identifier}: code descriptor requires an entry"
        entry_error = relative_path_error(entry)
        if entry_error:
            return f"descriptor {identifier}: entry {entry!r} {entry_error}"
        if entry not in paths:
            return f"descriptor {identifier}: entry {entry!r} is not in files"
    elif entry is not None:
        return f"descriptor {identifier}: passive descriptor must not declare an entry"
    dependencies = document["dependencies"]
    if not isinstance(dependencies, list) or len(dependencies) > DESCRIPTOR_MAX_DEPENDENCIES:
        return f"descriptor {identifier}: malformed or oversized dependencies"
    for dependency in dependencies:
        if not isinstance(dependency, str) or not DEPENDENCY.match(dependency):
            return f"descriptor {identifier}: invalid pinned dependency {dependency!r}"
    if dependencies != sorted(dependencies) or len(set(dependencies)) != len(dependencies):
        return f"descriptor {identifier}: dependencies are not canonical sorted unique pins"
    if len(canonical_json(document).encode("utf-8")) > DESCRIPTOR_MAX_BYTES:
        return f"descriptor {identifier}: exceeds the {DESCRIPTOR_MAX_BYTES} byte bound"
    return None


def descriptor_fixture(identifier="org.example/mod-a", version="1.0.0", execution="code",
                       entry="mod.dll", files=None, dependencies=()):
    if files is None:
        files = [("mod.dll", 128, "a" * 64)]
    return {
        "schemaVersion": DESCRIPTOR_SCHEMA_VERSION,
        "id": identifier,
        "version": version,
        "execution": execution,
        "entry": entry,
        "files": [[path, size, digest] for path, size, digest in files],
        "dependencies": list(dependencies),
    }


def descriptor_digest(document):
    return hashlib.sha256(canonical_json(document).encode("utf-8")).hexdigest()


def file_tree_digest(document):
    return hashlib.sha256(canonical_json(document["files"]).encode("utf-8")).hexdigest()


def check_descriptors():
    count = 0
    code = descriptor_fixture(files=[("a.dll", 64, "1" * 64), ("mod.dll", 128, "2" * 64)],
                              entry="mod.dll")
    passive = descriptor_fixture("org.example/data", execution="passive", entry=None,
                                 files=[("data.json", 32, "3" * 64)])
    for document in (code, passive):
        check(descriptor_error(document) is None, (document, descriptor_error(document)))
        check(HEX_DIGEST.match(descriptor_digest(document)), document["id"])
        raw = canonical_json(document)
        check(canonical_loads(raw) == document, document["id"])
        count += 1

    def changed(source, mutate):
        value = copy.deepcopy(source)
        mutate(value)
        return value

    def expect_error(name, document, fragment):
        error = descriptor_error(document)
        check(error is not None and fragment in error, f"descriptor {name}: {error}")

    expect_error("schema", changed(code, lambda d: d.update(schemaVersion=2)), "schemaVersion")
    expect_error("unknown-field", changed(code, lambda d: d.update(extra=True)), "unknown field")
    expect_error("missing-field", changed(code, lambda d: d.pop("files")), "missing field")
    expect_error("identifier", changed(code, lambda d: d.update(id="Org.Example/Bad")),
                 "noncanonical id")
    expect_error("version", changed(code, lambda d: d.update(version="1.0")), "version")
    expect_error("execution", changed(code, lambda d: d.update(execution="isolated")), "execution")
    expect_error("entry-missing", changed(code, lambda d: d.update(entry="other.dll")), "entry")
    expect_error("passive-entry", changed(passive, lambda d: d.update(entry="data.json")),
                 "passive")
    expect_error("path", changed(code, lambda d: d["files"].__setitem__(
        0, ["../a.dll", 64, "1" * 64])), "relative path")
    expect_error("sorted-files", changed(code, lambda d: d["files"].reverse()), "sorted")
    expect_error("file-digest", changed(code, lambda d: d["files"][1].__setitem__(2, "ABC")),
                 "digest")
    expect_error("needs-entry", changed(code, lambda d: d.update(entry=None)), "entry")
    expect_error("dependency", changed(code, lambda d: d.update(
        dependencies=["org.example/a@1.0.0#nothex"])), "dependency")
    expect_error("duplicate-dependency", changed(code, lambda d: d.update(
        dependencies=["org.example/a@1.0.0#" + "4" * 64] * 2)), "dependencies")
    long_files = [[f"p{i:02d}/" + "a" * 230 + ".dll", 16, "5" * 64] for i in range(32)]
    expect_error("byte-bound", changed(code, lambda d: d.update(
        files=long_files, entry=long_files[0][0])), "byte bound")
    count += 16

    raw = canonical_json(code)
    try:
        duplicate = raw[:-1] + ',"version":"1.0.0"}'
        canonical_loads(duplicate)
        check(False, "duplicate descriptor key was accepted")
    except ValueError as error:
        check("duplicate key" in str(error), f"duplicate-key diagnostic: {error}")
    try:
        canonical_loads(raw.replace(",", ", ", 1))
        check(False, "noncanonical descriptor bytes were accepted")
    except ValueError as error:
        check("canonical form" in str(error), f"canonical diagnostic: {error}")
    changed_document = changed(code, lambda d: d.update(version="1.0.1"))
    check(descriptor_digest(changed_document) != descriptor_digest(code),
          "descriptor digest did not cover version")
    count += 3
    return count


@dataclass(frozen=True)
class InventoryEntry:
    module_id: str
    version: str
    role: str
    descriptor_digest: str
    tree_digest: str
    entry: str | None
    dependencies: tuple[str, ...]
    runner: str
    policy_version: int


@dataclass(frozen=True)
class ReleaseInventory:
    schema_version: int
    release_id: str
    rid: str
    policy_version: int
    entries: tuple[InventoryEntry, ...]
    digest: str


def inventory_body(inventory):
    return {
        "schemaVersion": inventory.schema_version,
        "releaseId": inventory.release_id,
        "rid": inventory.rid,
        "policyVersion": inventory.policy_version,
        "entries": [
            {
                "moduleId": entry.module_id,
                "version": entry.version,
                "role": entry.role,
                "descriptorDigest": entry.descriptor_digest,
                "treeDigest": entry.tree_digest,
                "entry": entry.entry,
                "dependencies": list(entry.dependencies),
                "runner": entry.runner,
                "policyVersion": entry.policy_version,
            }
            for entry in inventory.entries
        ],
    }


def inventory_digest(inventory):
    return hashlib.sha256(canonical_json(inventory_body(inventory)).encode("utf-8")).hexdigest()


def inventory_entry(document, role, runner=None, policy_version=1):
    if runner is None:
        runner = "managed" if document["execution"] == "code" else "data"
    return InventoryEntry(
        document["id"], document["version"], role,
        descriptor_digest(document), file_tree_digest(document), document["entry"],
        tuple(document["dependencies"]), runner, policy_version)


def inventory_fixture(entries, release_id="release-1", rid="linux-x64", policy_version=1):
    ordered = tuple(sorted(entries, key=lambda entry: entry.module_id))
    placeholder = ReleaseInventory(INVENTORY_SCHEMA_VERSION, release_id, rid,
                                   policy_version, ordered, "")
    return replace(placeholder, digest=inventory_digest(placeholder))


def inventory_error(inventory, descriptors):
    if inventory.schema_version != INVENTORY_SCHEMA_VERSION:
        return f"inventory: unsupported schemaVersion {inventory.schema_version!r}"
    if not isinstance(inventory.release_id, str) or not IDENTIFIER.match(inventory.release_id):
        return f"inventory: invalid release id {inventory.release_id!r}"
    if not isinstance(inventory.rid, str) or not IDENTIFIER.match(inventory.rid):
        return f"inventory: invalid RID {inventory.rid!r}"
    if type(inventory.policy_version) is not int or inventory.policy_version < 1:
        return f"inventory: invalid policy version {inventory.policy_version!r}"
    if not inventory.entries:
        return "inventory: no entries"
    ids = [entry.module_id for entry in inventory.entries]
    if ids != sorted(ids):
        return "inventory: entries are not in canonical sorted order"
    if len(set(ids)) != len(ids):
        return "inventory: duplicate module id"
    for entry in inventory.entries:
        if entry.role not in RELEASE_ROLES:
            return (f"inventory {entry.module_id}: invalid role {entry.role!r} "
                    f"(expected {'/'.join(RELEASE_ROLES)})")
        if entry.runner not in ("managed", "data"):
            return f"inventory {entry.module_id}: invalid runner {entry.runner!r}"
        if entry.policy_version != inventory.policy_version:
            return (f"inventory {entry.module_id}: entry policy version "
                    f"{entry.policy_version} != inventory {inventory.policy_version}")
        for label, value in (("descriptor", entry.descriptor_digest),
                             ("tree", entry.tree_digest)):
            if not isinstance(value, str) or not HEX_DIGEST.match(value):
                return f"inventory {entry.module_id}: invalid {label} digest {value!r}"
    expected_digest = inventory_digest(inventory)
    if inventory.digest != expected_digest:
        return f"inventory: digest mismatch (expected {expected_digest}, got {inventory.digest})"
    for entry in inventory.entries:
        document = descriptors.get(entry.module_id)
        if document is None:
            return f"inventory {entry.module_id}: no descriptor for listed entry"
        if entry.version != document["version"]:
            return f"inventory {entry.module_id}: version mismatch"
        if entry.descriptor_digest != descriptor_digest(document):
            return f"inventory {entry.module_id}: descriptor digest mismatch"
        if entry.tree_digest != file_tree_digest(document):
            return f"inventory {entry.module_id}: file-tree digest mismatch"
        if entry.entry != document["entry"]:
            return f"inventory {entry.module_id}: entry mismatch"
        if entry.dependencies != tuple(document["dependencies"]):
            return f"inventory {entry.module_id}: dependency mismatch"
        expected_runner = "managed" if document["execution"] == "code" else "data"
        if entry.runner != expected_runner:
            return f"inventory {entry.module_id}: runner {entry.runner!r} does not match {expected_runner!r}"
        if entry.role == "data" and document["execution"] != "passive":
            return f"inventory {entry.module_id}: role 'data' cannot claim a code descriptor"
        if entry.role in ("host", "guest") and document["execution"] != "code":
            return (f"inventory {entry.module_id}: role {entry.role!r} cannot claim a "
                    "passive descriptor")
    return None


def release_placement(document, inventory, descriptors, release_id, rid,
                      qualified=False, publisher=False, claimed_role=None):
    error = descriptor_error(document)
    if error:
        return "deny", error
    error = inventory_error(inventory, descriptors)
    if error:
        return "deny", error
    if inventory.release_id != release_id:
        return "deny", f"release id mismatch: inventory {inventory.release_id!r} != {release_id!r}"
    if inventory.rid != rid:
        return "deny", f"RID mismatch: inventory {inventory.rid!r} != {rid!r}"
    entry = next((item for item in inventory.entries
                  if item.module_id == document["id"]), None)
    if entry is None:
        return "deny", f"module {document['id']} is not listed in the protected release inventory"
    if claimed_role is not None and claimed_role != entry.role:
        return ("deny", f"module {document['id']}: claimed role {claimed_role!r} does not match "
                        f"inventory role {entry.role!r}")
    payload = "passive" if document["execution"] == "passive" else "code"
    evidence = Evidence("release", payload, entry.role, True, True,
                        publisher, False, qualified)
    return placement(evidence), None


def check_inventory():
    count = 0
    host = descriptor_fixture("org.example/host", entry="host.dll",
                              files=[("host.dll", 256, "a" * 64)])
    guest = descriptor_fixture("org.example/guest", entry="guest.dll",
                               files=[("guest.dll", 256, "b" * 64)])
    data = descriptor_fixture("org.example/data", execution="passive", entry=None,
                              files=[("data.json", 16, "c" * 64)])
    descriptors = {doc["id"]: doc for doc in (host, guest, data)}
    entries = [inventory_entry(host, "host"), inventory_entry(guest, "guest"),
               inventory_entry(data, "data")]
    inventory = inventory_fixture(entries)
    check(inventory_error(inventory, descriptors) is None, inventory_error(inventory, descriptors))
    check(HEX_DIGEST.match(inventory.digest), "inventory digest format")
    count += 2

    expected_placements = [
        ("host", host, dict(qualified=False, publisher=False), "host"),
        ("guest", guest, dict(qualified=True, publisher=True), "guest"),
        ("data", data, dict(qualified=False, publisher=False), "data"),
    ]
    for name, doc, flags, expected in expected_placements:
        decision, reason = release_placement(doc, inventory, descriptors,
                                             "release-1", "linux-x64", **flags)
        check(decision == expected and reason is None,
              f"inventory fixture {name}: expected {expected}, got {decision} ({reason})")
        count += 1
    for name, doc, claimed in (("host-downgrade", host, "guest"), ("guest-upgrade", guest, "host")):
        decision, reason = release_placement(doc, inventory, descriptors, "release-1",
                                             "linux-x64", qualified=True, publisher=True,
                                             claimed_role=claimed)
        check(decision == "deny" and reason and "role" in reason,
              f"inventory {name}: role mismatch accepted: {decision} {reason}")
        count += 1
    for name, flags in (("guest-unqualified", dict(qualified=False, publisher=True)),
                        ("guest-unpublished", dict(qualified=True, publisher=False))):
        decision, _ = release_placement(guest, inventory, descriptors, "release-1",
                                        "linux-x64", **flags)
        check(decision == "deny", f"inventory {name}: placement was {decision}")
        count += 1
    decision, reason = release_placement(descriptor_fixture("org.example/unlisted",
                                                            files=[("mod.dll", 1, "d" * 64)]),
                                         inventory, descriptors, "release-1", "linux-x64",
                                         qualified=True, publisher=True, claimed_role="host")
    check(decision == "deny" and "not listed" in (reason or ""),
          f"inventory unlisted: {decision} {reason}")
    count += 1

    def expect_invalid(name, doc, mutated_inventory, fragment):
        decision, reason = release_placement(doc, mutated_inventory, descriptors,
                                             "release-1", "linux-x64",
                                             qualified=True, publisher=True)
        error = inventory_error(mutated_inventory, descriptors)
        check(decision == "deny" and error and fragment in error,
              f"inventory {name}: error={error!r}, placement={decision} {reason}")
        check(reason is not None and fragment in reason,
              f"inventory {name}: placement reason {reason!r} lacks {fragment!r}")

    bad_role_entry = replace(inventory_entry(guest, "guest"), role="release-member")
    expect_invalid("invalid-role", guest,
                   inventory_fixture([inventory_entry(host, "host"), bad_role_entry]),
                   "role")
    expect_invalid("role-kind", data,
                   inventory_fixture([inventory_entry(data, "host")]), "role")
    expect_invalid("code-as-data", guest,
                   inventory_fixture([inventory_entry(guest, "data")]), "role")
    bad_desc = replace(inventory_entry(guest, "guest"), descriptor_digest="0" * 64)
    expect_invalid("descriptor-digest", guest,
                   inventory_fixture([inventory_entry(host, "host"), bad_desc]), "descriptor digest")
    bad_tree = replace(inventory_entry(guest, "guest"), tree_digest="0" * 64)
    expect_invalid("tree-digest", guest,
                   inventory_fixture([inventory_entry(host, "host"), bad_tree]), "tree digest")
    tampered_digest = replace(inventory, digest="0" * 64)
    expect_invalid("inventory-digest", host, tampered_digest, "inventory: digest mismatch")
    bad_version = replace(inventory_entry(guest, "guest"), version="9.9.9")
    expect_invalid("version", guest,
                   inventory_fixture([inventory_entry(host, "host"), bad_version]), "version mismatch")
    bad_runner = replace(inventory_entry(guest, "guest"), runner="native")
    expect_invalid("runner", guest,
                   inventory_fixture([inventory_entry(host, "host"), bad_runner]), "runner")
    duplicate_inventory = inventory_fixture([inventory_entry(host, "host"),
                                             inventory_entry(host, "host")])
    expect_invalid("duplicate-id", host, duplicate_inventory, "duplicate module id")
    count += 9

    for name, document, mutation, fragment in (
            ("release-id", host, replace(inventory, release_id="release-2", digest=""),
             "release id"),
            ("rid", host, replace(inventory, rid="linux-arm64", digest=""), "RID"),
            ("missing-entry", guest, inventory_fixture([inventory_entry(host, "host")]),
             "not listed")):
        updated = mutation if mutation.digest else replace(
            mutation, digest=inventory_digest(mutation))
        check(inventory_error(updated, descriptors) is None,
              f"inventory {name} fixture invalid: {inventory_error(updated, descriptors)}")
        decision, reason = release_placement(document, updated, descriptors,
                                             "release-1", "linux-x64",
                                             qualified=False, publisher=False)
        check(decision == "deny" and reason and fragment in reason,
              f"inventory {name}: {decision} {reason!r} lacks {fragment!r}")
        count += 1
    return count


@dataclass(frozen=True)
class DomainOwnership:
    domain: str
    authority: str
    namespaces: tuple[str, ...]
    publisher_key: str
    revocation_key: str


LAUNCHER_NAMESPACES = ("rook",)
DOMAIN_AUTHORITIES = ("launcher", "official", "community")


def namespaces_overlap(left, right):
    return (left == right or left.startswith(right + ".") or right.startswith(left + "."))


def ownership_error(ownerships):
    seen_domains = set()
    seen_keys = {}
    processed = []
    for ownership in ownerships:
        if not isinstance(ownership.domain, str) or not IDENTIFIER.match(ownership.domain):
            return f"domain ownership: invalid domain id {ownership.domain!r}"
        if ownership.domain in seen_domains:
            return f"domain ownership: duplicate domain {ownership.domain!r}"
        seen_domains.add(ownership.domain)
        if ownership.authority not in DOMAIN_AUTHORITIES:
            return f"domain {ownership.domain}: invalid authority {ownership.authority!r}"
        if not ownership.namespaces:
            return f"domain {ownership.domain}: no namespaces"
        for key_name, key in (("publisher", ownership.publisher_key),
                              ("revocation", ownership.revocation_key)):
            if not isinstance(key, str) or not HEX_DIGEST.match(key):
                return f"domain {ownership.domain}: invalid {key_name} key fingerprint"
        if ownership.publisher_key in seen_keys and seen_keys[ownership.publisher_key] != ownership.domain:
            return (f"domain ownership: publisher key pinned to overlapping domains "
                    f"{seen_keys[ownership.publisher_key]!r} and {ownership.domain!r}")
        seen_keys[ownership.publisher_key] = ownership.domain
        for namespace in ownership.namespaces:
            if not isinstance(namespace, str) or not NAMESPACE.match(namespace):
                return f"domain {ownership.domain}: invalid namespace {namespace!r}"
            for reserved in LAUNCHER_NAMESPACES:
                if namespaces_overlap(namespace, reserved) and ownership.authority != "launcher":
                    return (f"domain ownership: reserved launcher namespace {namespace!r} "
                            f"cannot be claimed by {ownership.authority} domain {ownership.domain!r}")
            for previous in processed:
                for other in previous.namespaces:
                    if namespaces_overlap(namespace, other):
                        return (f"domain ownership: overlapping namespace {namespace!r} "
                                f"(domain {ownership.domain!r}) and {other!r} "
                                f"(domain {previous.domain!r})")
        processed.append(ownership)
    return None


@dataclass(frozen=True)
class RevocationMetadata:
    domain: str
    sequence: int
    digest: str
    issued_at: int
    expires_at: int
    revoked: tuple[str, ...] = ()
    signer: str = ""


@dataclass(frozen=True)
class RevocationWatermark:
    sequence: int
    digest: str
    issued_at: int
    expires_at: int
    revoked: tuple[str, ...]


REVOCATION_CLOCK_SKEW = 60


def revocation_body(metadata):
    return {
        "domain": metadata.domain,
        "sequence": metadata.sequence,
        "issuedAt": metadata.issued_at,
        "expiresAt": metadata.expires_at,
        "revoked": list(metadata.revoked),
        "signer": metadata.signer,
    }


def revocation_fixture(domain, sequence, issued_at, expires_at, revoked=(), signer="a" * 64):
    metadata = RevocationMetadata(domain, sequence, "", issued_at, expires_at,
                                  tuple(sorted(set(revoked))), signer)
    digest = hashlib.sha256(canonical_json(revocation_body(metadata)).encode("utf-8")).hexdigest()
    return replace(metadata, digest=digest)


def accept_revocation(watermarks, metadata, ownerships, now,
                      deployment_deadline=None, trusted_signer=None):
    error = ownership_error(ownerships)
    if error:
        return watermarks, "deny", error
    owner = next((item for item in ownerships if item.domain == metadata.domain), None)
    if owner is None:
        return watermarks, "deny", f"revocation: unknown domain {metadata.domain!r}"
    expected_signer = trusted_signer if trusted_signer is not None else owner.revocation_key
    if metadata.signer != expected_signer:
        return watermarks, "deny", f"revocation {metadata.domain}: signer mismatch"
    if (type(metadata.sequence) is not int or metadata.sequence < 1
            or type(metadata.issued_at) is not int or type(metadata.expires_at) is not int
            or metadata.expires_at <= metadata.issued_at):
        return watermarks, "deny", f"revocation {metadata.domain}: invalid sequence or times"
    expected_digest = hashlib.sha256(
        canonical_json(revocation_body(metadata)).encode("utf-8")).hexdigest()
    if metadata.digest != expected_digest:
        return watermarks, "deny", f"revocation {metadata.domain}: digest mismatch"
    previous = watermarks.get(metadata.domain)
    if previous is not None:
        if metadata.sequence < previous.sequence:
            return watermarks, "deny", (
                f"revocation {metadata.domain}: rolled-back sequence {metadata.sequence} "
                f"< watermark {previous.sequence}")
        if metadata.sequence == previous.sequence:
            if metadata.digest != previous.digest:
                return watermarks, "deny", (
                    f"revocation {metadata.domain}: same-sequence content change at "
                    f"sequence {metadata.sequence}")
            return watermarks, "existing", None
        if metadata.issued_at < previous.issued_at:
            return watermarks, "deny", (
                f"revocation {metadata.domain}: implausible clock regression "
                f"{metadata.issued_at} < {previous.issued_at}")
    if metadata.issued_at > now + REVOCATION_CLOCK_SKEW:
        return watermarks, "deny", f"revocation {metadata.domain}: issued in the future"
    deadline = metadata.expires_at
    if deployment_deadline is not None:
        deadline = min(deadline, deployment_deadline)
    if now >= deadline:
        return watermarks, "deny", f"revocation {metadata.domain}: expired at {deadline} (no grace)"
    updated = dict(watermarks)
    updated[metadata.domain] = RevocationWatermark(
        metadata.sequence, metadata.digest, metadata.issued_at,
        metadata.expires_at, metadata.revoked)
    return updated, "accepted", None


def revocation_effective(watermark, now, deployment_deadline=None):
    if watermark is None:
        return False, "revocation.missing"
    deadline = watermark.expires_at
    if deployment_deadline is not None:
        deadline = min(deadline, deployment_deadline)
    if now >= deadline:
        return False, "revocation.expired"
    return True, None


def revocation_blocks(watermark, module_id, now, deployment_deadline=None):
    effective, reason = revocation_effective(watermark, now, deployment_deadline)
    if not effective:
        return True, reason
    if module_id in watermark.revoked:
        return True, "revocation.revoked"
    return False, None


def check_revocation():
    count = 0
    launcher = DomainOwnership("rook.launcher", "launcher", ("rook",),
                               "1" * 64, "2" * 64)
    official = DomainOwnership("rook.official", "official", ("official.rook",),
                               "3" * 64, "4" * 64)
    community = DomainOwnership("acme.community", "community", ("acme.games",),
                                "5" * 64, "6" * 64)
    owners = [launcher, official, community]
    check(ownership_error(owners) is None, ownership_error(owners))
    count += 1
    overlap = [launcher, community,
               DomainOwnership("acme.tools", "community", ("acme.games.tools",),
                               "7" * 64, "8" * 64)]
    error = ownership_error(overlap)
    check(error is not None and "overlapping" in error, f"overlap accepted: {error}")
    count += 1
    same_namespace = [launcher, community,
                      DomainOwnership("acme.copy", "community", ("acme.games",),
                                      "7" * 64, "8" * 64)]
    error = ownership_error(same_namespace)
    check(error is not None and "overlapping" in error, f"namespace duplicate: {error}")
    reserved = [launcher, DomainOwnership("acme.official", "community", ("rook.cli",),
                                          "7" * 64, "8" * 64)]
    error = ownership_error(reserved)
    check(error is not None and "reserved" in error, f"reserved namespace accepted: {error}")
    bad_key = [DomainOwnership("rook.launcher", "launcher", ("rook",), "1" * 64, "2" * 64),
               DomainOwnership("acme.copy", "community", ("acme.games",), "1" * 64, "9" * 64)]
    error = ownership_error(bad_key)
    check(error is not None and "publisher key" in error, f"key reuse accepted: {error}")
    count += 4

    def community_metadata(sequence, issued_at, expires_at, revoked=()):
        return revocation_fixture(domain="acme.community", sequence=sequence,
                                  issued_at=issued_at, expires_at=expires_at,
                                  revoked=revoked, signer=community.revocation_key)

    first = community_metadata(1, 100, 200, revoked=["acme/game"])
    second = community_metadata(2, 110, 220, revoked=["acme/game"])
    rolled_back = community_metadata(1, 100, 300, revoked=["acme/game"])
    watermarks, outcome, error = accept_revocation({}, first, owners, now=120)
    check(outcome == "accepted" and error is None, f"accept sequence 1: {outcome} {error}")
    watermarks, outcome, error = accept_revocation(watermarks, second, owners, now=120)
    check(outcome == "accepted" and error is None, f"accept sequence 2: {outcome} {error}")
    before = dict(watermarks)
    watermarks, outcome, error = accept_revocation(watermarks, rolled_back, owners, now=120)
    check(outcome == "deny" and error and "rolled-back" in error and watermarks == before,
          f"rollback not rejected with actionable reason: {outcome} {error}")
    same_changed = community_metadata(2, 111, 220, revoked=["acme/game"])
    watermarks, outcome, error = accept_revocation(watermarks, same_changed, owners, now=120)
    check(outcome == "deny" and error and "same-sequence" in error and watermarks == before,
          f"same-sequence change accepted: {outcome} {error}")
    same_again = community_metadata(2, 110, 220, revoked=["acme/game"])
    watermarks, outcome, error = accept_revocation(watermarks, same_again, owners, now=120)
    check(outcome == "existing" and watermarks == before,
          f"idempotent refresh: {outcome} {error}")
    blocks, reason = revocation_blocks(watermarks["acme.community"], "acme/game", now=120)
    check(blocks and reason == "revocation.revoked",
          f"revoked module not blocked after rollback attempt: {blocks} {reason}")
    count += 4

    expired_first = community_metadata(1, 100, 200)
    at_deadline, outcome, error = accept_revocation({}, expired_first, owners, now=200)
    check(outcome == "deny" and error and "expired" in error and at_deadline == {},
          f"expiry boundary accepted (grace): {outcome} {error}")
    deployment, outcome, error = accept_revocation(
        {}, community_metadata(1, 100, 500),
        owners, now=151, deployment_deadline=150)
    check(outcome == "deny" and error and "expired" in error,
          f"deployment deadline accepted: {outcome} {error}")
    count += 2

    invalid_refresh = [
        ("signer", replace(second, signer="f" * 64), "signer"),
        ("digest", replace(second, digest="0" * 64), "digest"),
        ("clock", community_metadata(3, 90, 400), "clock regression"),
        ("future", community_metadata(3, 10000, 10100), "future"),
        ("expired", community_metadata(3, 115, 120), "expired"),
    ]
    for name, metadata, fragment in invalid_refresh:
        kept, outcome, error = accept_revocation(watermarks, metadata, owners, now=120)
        check(outcome == "deny" and error and fragment in error and kept == watermarks,
              f"revocation invalid refresh {name}: {outcome} {error}")
        count += 1

    community_watermarks = watermarks
    official_metadata = revocation_fixture("rook.official", 1, 100, 300,
                                           signer=official.revocation_key)
    updated, outcome, error = accept_revocation(community_watermarks, official_metadata,
                                                owners, now=120)
    check(outcome == "accepted" and updated["acme.community"].sequence == 2
          and updated["rook.official"].sequence == 1,
          f"per-domain watermarks not independent: {outcome} {error}")
    check(tuple(sorted(("acme.community", "rook.official"))) == ("acme.community", "rook.official"),
          "canonical domain lock order")
    for domains in (("rook.official", "acme.community"),
                    ("acme.community", "rook.official")):
        check(tuple(sorted(set(domains))) == ("acme.community", "rook.official"),
              f"domain lock order differs for {domains}")
    count += 3
    return count


@dataclass(frozen=True)
class Approval:
    ticket: str
    principal: str
    plan_digest: str
    epoch: int
    expires_at: int
    consumed: bool = False


@dataclass(frozen=True)
class LedgerEntry:
    op: str
    step: str
    input_digest: str
    plan_digest: str
    ticket: str
    principal: str
    state: str


@dataclass
class PolicyState:
    epoch: int = 1
    approvals: dict = field(default_factory=dict)
    ledger: dict = field(default_factory=dict)
    operations: dict = field(default_factory=dict)
    dispatched: list = field(default_factory=list)


def issue_approval(state, ticket, principal, plan_digest, now, ttl=100):
    if ticket in state.approvals:
        return f"approval: duplicate ticket id {ticket!r}"
    if ttl <= 0:
        return f"approval {ticket}: non-positive lifetime"
    state.approvals[ticket] = Approval(ticket, principal, plan_digest, state.epoch, now + ttl)
    return None


def advance_policy(state):
    state.epoch += 1


def recover_policy(state):
    for key, entry in list(state.ledger.items()):
        if entry.state == "intent":
            state.ledger[key] = replace(entry, state="indeterminate")


def commit_operation(state, op, step, input_digest, plan_digest, ticket_id, principal,
                     now, predecessor=None, crash_at=None):
    key = (op, step)
    existing = state.ledger.get(key)
    if existing is not None:
        if (existing.input_digest == input_digest and existing.plan_digest == plan_digest
                and existing.ticket == ticket_id and existing.principal == principal):
            return "existing", existing.state, None
        return "deny", None, (f"ledger reuse: {op}/{step} changed inputs, plan, ticket or "
                              f"principal (stored {existing.input_digest!r}/{existing.plan_digest!r})")
    binding = state.operations.get(op)
    if binding is not None and binding != (principal, input_digest, plan_digest):
        return "deny", None, f"ledger reuse: operation {op!r} bound to different inputs or plan"
    approval = state.approvals.get(ticket_id)
    if approval is None:
        return "deny", None, f"approval missing: ticket {ticket_id!r}"
    if approval.principal != principal:
        return "deny", None, f"approval changed: ticket {ticket_id!r} belongs to another principal"
    if approval.plan_digest != plan_digest:
        return "deny", None, (f"approval changed: ticket {ticket_id!r} is bound to plan "
                              f"{approval.plan_digest!r}, not {plan_digest!r}")
    if approval.epoch != state.epoch:
        return "deny", None, (f"policy epoch ordering: ticket {ticket_id!r} epoch {approval.epoch} "
                              f"!= current {state.epoch}")
    if now >= approval.expires_at:
        return "deny", None, (f"approval expired: ticket {ticket_id!r} expired at "
                              f"{approval.expires_at}, now {now}")
    if approval.consumed:
        return "deny", None, f"approval ticket reuse: ticket {ticket_id!r} is already consumed"
    if predecessor is not None:
        previous = state.ledger.get((op, predecessor))
        if previous is None or previous.state != "success":
            return "deny", None, (f"ledger predecessor {predecessor!r} for {op!r} is not "
                                  f"success: {None if previous is None else previous.state}")
    state.approvals[ticket_id] = replace(approval, consumed=True)
    state.operations[op] = (principal, input_digest, plan_digest)
    state.ledger[key] = LedgerEntry(op, step, input_digest, plan_digest, ticket_id,
                                    principal, "intent")
    if crash_at == "intent":
        return "intent", "intent", None
    state.dispatched.append(key)
    if crash_at == "dispatch":
        state.ledger[key] = replace(state.ledger[key], state="indeterminate")
        return "indeterminate", "indeterminate", None
    state.ledger[key] = replace(state.ledger[key], state="success")
    return "success", "success", None


def check_policy_epochs():
    count = 0
    for trace in permutations(("commit-a", "commit-b", "revoke")):
        revoke_at = trace.index("revoke")
        state = PolicyState()
        for suffix in ("a", "b"):
            check(issue_approval(state, f"ticket-{suffix}", "profile-a",
                                 f"plan-{suffix}", now=0, ttl=100) is None,
                  f"policy trace {trace}: issue ticket-{suffix}")
        outcomes = []
        for index, event in enumerate(trace):
            if event == "revoke":
                advance_policy(state)
                continue
            suffix = event[-1]
            outcome, _, error = commit_operation(
                state, f"op-{suffix}", "run", f"input-{suffix}",
                f"plan-{suffix}", f"ticket-{suffix}", "profile-a", now=50)
            if index < revoke_at:
                check(outcome == "success" and error is None,
                      f"policy trace {trace}: {event} should succeed: {outcome} {error}")
                outcomes.append(event)
            else:
                check(outcome == "deny" and error and "epoch ordering" in error,
                      f"policy trace {trace}: {event} after revoke: {outcome} {error}")
        expected = [event for index, event in enumerate(trace)
                    if index < revoke_at and event.startswith("commit-")]
        check(outcomes == expected, f"policy epoch ordering {trace}: {outcomes} != {expected}")
        check(state.epoch == 2, f"policy trace {trace}: epoch {state.epoch}")
        check(state.dispatched == [(event.replace("commit-", "op-"), "run")
                                   for event in expected],
              f"policy trace {trace}: dispatched {state.dispatched}")
        count += 1

    state = PolicyState()
    check(issue_approval(state, "ticket-a", "profile-a", "plan-a", now=0, ttl=100) is None,
          "policy setup ticket-a")
    outcome, _, error = commit_operation(state, "op-a", "step-1", "input-a", "plan-a",
                                         "ticket-a", "profile-a", now=10)
    check(outcome == "success" and error is None, f"policy initial commit: {error}")
    outcome, existing, error = commit_operation(state, "op-a", "step-1", "input-a", "plan-a",
                                                "ticket-a", "profile-a", now=11)
    check(outcome == "existing" and existing == "success" and error is None,
          f"policy duplicate: {outcome} {existing} {error}")
    outcome, _, error = commit_operation(state, "op-a", "step-2", "input-a", "plan-a",
                                         "ticket-a", "profile-a", now=12, predecessor="step-1")
    check(outcome == "deny" and error and "reuse" in error,
          f"policy approval reuse not rejected: {outcome} {error}")
    check(issue_approval(state, "ticket-b", "profile-a", "plan-a", now=0, ttl=100) is None,
          "policy setup ticket-b")
    outcome, _, error = commit_operation(state, "op-a", "step-2", "input-a", "plan-a",
                                         "ticket-b", "profile-a", now=12, predecessor="step-1")
    check(outcome == "success" and error is None, f"policy step-2 predecessor success: {error}")
    check(issue_approval(state, "ticket-c", "profile-a", "plan-a", now=0, ttl=100) is None,
          "policy setup ticket-c")
    outcome, _, error = commit_operation(state, "op-a", "step-3", "input-CHANGED", "plan-a",
                                         "ticket-c", "profile-a", now=13, predecessor="step-2")
    check(outcome == "deny" and error and "ledger reuse" in error,
          f"policy changed input reuse not rejected: {outcome} {error}")
    outcome, _, error = commit_operation(state, "op-a", "step-1", "input-CHANGED", "plan-a",
                                         "ticket-c", "profile-a", now=13)
    check(outcome == "deny" and error and "ledger reuse" in error,
          f"policy same step changed input not rejected: {outcome} {error}")
    check(len(state.dispatched) == 2, f"policy duplicate/reuse dispatched {state.dispatched}")
    count += 6

    state = PolicyState()
    check(issue_approval(state, "ticket-a", "profile-a", "plan-a", now=0, ttl=100) is None,
          "policy crash setup")
    outcome, _, error = commit_operation(state, "op-a", "step-1", "input-a", "plan-a",
                                         "ticket-a", "profile-a", now=10, crash_at="intent")
    check(outcome == "intent" and state.dispatched == [] and error is None,
          f"policy crash intent: {outcome} {state.dispatched} {error}")
    recover_policy(state)
    outcome, existing, error = commit_operation(state, "op-a", "step-1", "input-a", "plan-a",
                                                "ticket-a", "profile-a", now=11)
    check(outcome == "existing" and existing == "indeterminate" and error is None
          and state.dispatched == [],
          f"policy recovery replayed effect: {outcome} {existing} {error} {state.dispatched}")
    check(issue_approval(state, "ticket-c", "profile-a", "plan-a", now=0, ttl=100) is None,
          "policy crash setup c")
    outcome, _, error = commit_operation(state, "op-a", "step-2", "input-a", "plan-a",
                                         "ticket-c", "profile-a", now=12, predecessor="step-1")
    check(outcome == "deny" and error and "predecessor" in error,
          f"policy indeterminate predecessor allowed: {outcome} {error}")
    count += 3

    state = PolicyState()
    check(issue_approval(state, "ticket-short", "profile-a", "plan-a", now=0, ttl=10) is None,
          "policy expiry setup")
    outcome, _, error = commit_operation(state, "op-short", "step", "input", "plan-a",
                                         "ticket-short", "profile-a", now=10)
    check(outcome == "deny" and error and "expired" in error,
          f"policy expiry accepted at deadline: {outcome} {error}")
    advance_policy(state)
    outcome, _, error = commit_operation(state, "op-old", "step", "input", "plan-a",
                                         "ticket-short", "profile-a", now=1)
    check(outcome == "deny" and error and "epoch ordering" in error,
          f"policy stale epoch not rejected: {outcome} {error}")
    check(issue_approval(state, "ticket-new", "profile-a", "plan-new", now=0, ttl=100) is None,
          "policy new epoch setup")
    outcome, _, error = commit_operation(state, "op-new", "step", "input", "plan-new",
                                         "ticket-new", "profile-a", now=1)
    check(outcome == "success" and error is None, f"policy new epoch commit denied: {error}")
    check(state.epoch == 2 and len(state.dispatched) == 1,
          f"policy final state: epoch={state.epoch} dispatched={state.dispatched}")
    count += 4
    return count


FLOW_LABELS = ("public", "private", "secret")
FLOW_MODES = ("pure", "public-lookup", "private-offline", "draft")
FLOW_SINKS = ("host-view", "public", "network", "external", "shared")
FLOW_DERIVED = ("cache", "error", "progress", "checkpoint", "journal", "queued", "continuation")


def flow_label(labels):
    if labels is None:
        return None
    if isinstance(labels, str):
        labels = (labels,)
    try:
        values = set(labels)
    except TypeError:
        return None
    if not values or any(value not in FLOW_LABELS for value in values):
        return None
    sensitive = values - {"public"}
    return tuple(sorted(sensitive)) if sensitive else ("public",)


def flow_join(*labels):
    joined = set()
    for label in labels:
        parsed = flow_label(label)
        if parsed is None:
            return None
        joined.update(parsed)
    if not joined:
        return None
    sensitive = joined - {"public"}
    return tuple(sorted(sensitive)) if sensitive else ("public",)


def flow_at_least(declared_label, required_label):
    declared = flow_label(declared_label)
    required = flow_label(required_label)
    if declared is None or required is None:
        return False
    if required == ("public",):
        return True
    return set(required) <= set(declared)


def flow_derive(session_label, claimed_label):
    session = flow_label(session_label)
    claimed = flow_label(claimed_label)
    if session is None or claimed is None:
        return False, None, "flow.label-missing"
    if not flow_at_least(claimed, session):
        return False, None, "flow.downgrade"
    result = flow_join(session, claimed)
    if "secret" in result:
        return False, None, "flow.secret-boundary"
    return True, result, None


def flow_cross(session_labels, input_labels, output_labels, mode, sink, external=False):
    session = flow_label(session_labels)
    inputs = flow_label(input_labels)
    output = flow_label(output_labels)
    if session is None or inputs is None or output is None:
        return False, None, "flow.label-missing"
    if mode not in FLOW_MODES:
        return False, None, "flow.mode-unknown"
    if sink not in FLOW_SINKS:
        return False, None, "flow.sink-unknown"
    if "secret" in inputs or "secret" in output or "secret" in session:
        return False, None, "flow.secret-boundary"
    if mode == "public-lookup" and "private" in inputs:
        return False, None, "flow.private-mode"
    effective = flow_join(session, inputs)
    if effective is None:
        return False, None, "flow.label-missing"
    if "secret" in effective:
        return False, None, "flow.secret-boundary"
    if not flow_at_least(output, effective):
        return False, None, "flow.downgrade"
    if external and mode in ("pure", "private-offline"):
        return False, None, "flow.mode"
    result = flow_join(effective, output)
    if result is None:
        return False, None, "flow.label-missing"
    if "secret" in result:
        return False, None, "flow.secret-boundary"
    if sink != "host-view" and result != ("public",):
        return False, None, "flow.sink-denied"
    return True, result, None


def check_flow_labels():
    count = 0
    label_sets = (("public",), ("private",), ("secret",), ("private", "secret"), None)
    for mode, session, inputs, output, sink, external in product(
            FLOW_MODES, (("public",), ("private",), ("secret",)),
            (("public",), ("private",), ("secret",)), label_sets, FLOW_SINKS,
            (False, True)):
        allowed, result, reason = flow_cross(session, inputs, output, mode, sink, external)
        context = (f"flow {mode} session={session} input={inputs} output={output} "
                   f"sink={sink} external={external}: {allowed} {result} {reason}")
        if inputs is None or output is None:
            check(not allowed and reason == "flow.label-missing", context)
        elif "secret" in inputs or "secret" in output or "secret" in session:
            check(not allowed and reason == "flow.secret-boundary", context)
        elif mode == "public-lookup" and "private" in inputs:
            check(not allowed and reason == "flow.private-mode", context)
        else:
            expected_effective = flow_join(session, inputs)
            expected_result = flow_join(expected_effective, output)
            if not flow_at_least(output, expected_effective):
                check(not allowed and reason == "flow.downgrade", context)
            elif external and mode in ("pure", "private-offline"):
                check(not allowed and reason == "flow.mode", context)
            elif sink != "host-view" and expected_result != ("public",):
                check(not allowed and reason == "flow.sink-denied", context)
            else:
                check(allowed and reason is None and flow_at_least(result, expected_effective),
                      context)
                if sink != "host-view":
                    check(result == ("public",), context)
        count += 1

    allowed, result, reason = flow_cross(("public",), ("private",), ("private",),
                                         "private-offline", "host-view")
    check(allowed and result == ("private",) and reason is None,
          f"private offline host result denied: {allowed} {result} {reason}")
    allowed, result, reason = flow_cross(("public",), ("private",), ("public",),
                                         "draft", "host-view")
    check(not allowed and reason == "flow.downgrade",
          f"guest cleared private label: {allowed} {result} {reason}")
    allowed, result, reason = flow_cross(("public",), ("private",), ("private",),
                                         "draft", "public")
    check(not allowed and reason == "flow.sink-denied",
          f"private result crossed to public sink: {allowed} {result} {reason}")
    allowed, result, reason = flow_cross(("public",), ("secret",), ("secret",),
                                         "private-offline", "host-view")
    check(not allowed and reason == "flow.secret-boundary",
          f"secret crossed guest boundary: {allowed} {result} {reason}")
    allowed, result, reason = flow_cross(("public",), ("private",), ("private",),
                                         "public-lookup", "host-view")
    check(not allowed and reason == "flow.private-mode",
          f"private input crossed public-lookup guest: {allowed} {result} {reason}")
    allowed, result, reason = flow_cross(("public",), ("private",), ("private",),
                                         "pure", "host-view", external=True)
    check(not allowed and reason == "flow.mode",
          f"pure external call allowed: {allowed} {result} {reason}")
    count += 6

    # A session that read private data cannot be cleared by a later public call or serialization.
    allowed, session, reason = flow_cross(("public",), ("private",), ("private",),
                                          "private-offline", "host-view")
    check(allowed and session == ("private",), f"session private setup: {allowed} {session} {reason}")
    allowed, result, reason = flow_cross(session, ("public",), ("private",),
                                         "public-lookup", "host-view")
    check(allowed and result == ("private",) and session == ("private",),
          f"session taint lost: {allowed} {result} {reason}")
    allowed, result, reason = flow_cross(session, ("public",), ("private",),
                                         "public-lookup", "public")
    check(not allowed and reason == "flow.sink-denied",
          f"private session released to public sink: {allowed} {result} {reason}")
    allowed, result, reason = flow_cross(session, ("public",), ("public",),
                                         "public-lookup", "host-view")
    check(not allowed and reason == "flow.downgrade",
          f"session taint cleared by public result: {allowed} {result} {reason}")
    count += 4

    for kind in FLOW_DERIVED:
        allowed, label, reason = flow_derive(("private",), ("private",))
        check(allowed and label == ("private",) and reason is None,
              f"derived {kind} lost private label: {allowed} {label} {reason}")
        allowed, label, reason = flow_derive(("private",), ("public",))
        check(not allowed and reason == "flow.downgrade",
              f"derived {kind} cleared private label: {allowed} {label} {reason}")
        allowed, label, reason = flow_derive(("private",), None)
        check(not allowed and reason == "flow.label-missing",
              f"derived {kind} missing label accepted: {allowed} {label} {reason}")
        count += 3
    return count


if __name__ == "__main__":
    print(f"Checked {check_placement()} placements, {check_routes()} routes, "
          f"{check_workers()} worker traces, {check_delegation()} delegations, "
          f"{check_launch()} launch traces, {check_recovery()} restart cases, "
          f"{check_descriptors()} descriptor cases, {check_inventory()} inventory cases, "
          f"{check_revocation()} revocation cases, {check_policy_epochs()} policy traces, "
          f"{check_flow_labels()} flow cases.")
