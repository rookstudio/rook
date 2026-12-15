"""Measure built-in fixtures only. No user modules, profiles, credentials or network."""
import argparse
from concurrent.futures import ProcessPoolExecutor
import contextlib
import hashlib
import io
import json
import math
import multiprocessing
import os
from pathlib import Path
import platform
import random
import resource
import shutil
import signal
import sqlite3
import struct
import subprocess as sp
import tempfile
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUT = HERE / "bin/Release/net10.0"
DLL = "Re.SandboxLab.dll"
DOTNET = Path(shutil.which("dotnet")).resolve()
APP = [DOTNET, OUT / DLL]
ENV = {"LANG": "C", "DOTNET_EnableDiagnostics": "0", "DOTNET_NOLOGO": "1",
       "PATH": "/usr/bin:/bin", "DOTNET_ROOT": str(DOTNET.parent)}
SIZES = (0, 10, 100, 1000)
WARMUPS = 5
CLOCK = time.perf_counter_ns


def require(condition, detail):
    if not condition:
        raise RuntimeError(detail)


def single(*args, data=b"", refused=False):
    result = sp.run([*APP, *args], env=ENV, input=data, capture_output=True, timeout=15)
    require(result.returncode == int(refused), (args, result.stderr[:512]))
    return result.stdout


@contextlib.contextmanager
def child(cmd, *, exit_code=0, expected_error=None):
    proc = sp.Popen(cmd, stdin=sp.PIPE, stdout=sp.PIPE, env=ENV, start_new_session=True,
                    stderr=sp.PIPE if expected_error is not None else None)
    try:
        yield proc
        proc.stdin.close()
        with deadline():
            require(not proc.stdout.read(1), "trailing output")
            require(proc.wait() == exit_code, f"unexpected exit {proc.returncode}: {cmd}")
            if proc.stderr:
                require(proc.stderr.read() == expected_error, "unexpected refusal")
    finally:
        if proc.poll() is None:
            with contextlib.suppress(ProcessLookupError):
                os.killpg(proc.pid, signal.SIGKILL)
            proc.wait()
        proc.stdout.close()
        proc.stdin.close()
        if proc.stderr:
            proc.stderr.close()


def timeout(*_):
    raise TimeoutError("experiment deadline")


@contextlib.contextmanager
def deadline():
    signal.alarm(15)
    try:
        yield
    finally:
        signal.alarm(0)


def request(proc, command):
    proc.stdin.write(command.encode() + b"\n")
    proc.stdin.flush()
    return json.loads(proc.stdout.readline(65536))


def page(rows):
    owners = ("accounts", "library", "library.local", "sharing")
    expected = sorted(f"{owner}/item-{i:02}" for owner in owners for i in range(16))[:50]
    require(rows == [[key, key.split("/")[0], "r1", "Card " + key] for key in expected],
            "first page changed")


def frame(values):
    body = json.dumps(values, separators=(",", ":")).encode()
    return struct.pack(">I", len(body)) + body


def receive(stream):
    header = stream.read(4)
    require(len(header) == 4, "incomplete frame header")
    size, = struct.unpack(">I", header)
    require(0 < size <= 65536, "bad length")
    body = stream.read(size)
    require(len(body) == size, "incomplete frame body")
    return json.loads(body.decode("utf-8"))


def expect_cursor(stream, expected):
    reply = receive(stream)
    require(isinstance(reply, list) and len(reply) == 1 and
            type(reply[0]) is int and reply[0] == expected, f"invalid cursor, expected {expected}")


def graph(size, chunks):
    require(size in (1000, 10000) and 1 <= chunks <= 100, "invalid assignment")
    masters = [*range(1, size), -1]
    return frame([size, chunks]), [frame(masters[i * size // chunks:(i + 1) * size // chunks])
                                  for i in range(chunks)]


def validate_order(order, size):
    # For this chain every precedence edge is mandatory and there is exactly one valid order.
    require(isinstance(order, list) and len(order) == size and
            all(type(value) is int and value == size - i - 1 for i, value in enumerate(order)),
            "invalid permutation or precedence")


def catalog_checks(work):
    db = work / "controls.db"
    single("seed", db, "1000")
    with contextlib.closing(sqlite3.connect(db)) as conn:
        owners = ["accounts", "library", "library.local", "sharing",
                  *(f"vendor-{i:04}" for i in range(4, 1004))]
        expected = sorted((key, owner, "r1", "Card " + key, int(i < 4 or i % 7 != 0))
                          for i, owner in enumerate(owners)
                          for key in (f"{owner}/item-{j:02}" for j in range(16)))
        require(list(conn.execute("SELECT * FROM cards ORDER BY route")) == expected,
                "incomplete projection or incorrect visibility")
    with child([*APP, "serve", db]) as proc, deadline():
        plan = request(proc, "explain")
        require(len(plan) == 1 and "SEARCH cards USING INDEX visible" in plan[0][0], plan)
        page(request(proc, "page"))
        page(request(proc, "scan"))
        require(request(proc, "disabled")[0][1] == "vendor-0008", "disabled owner visible")
        require(len(request(proc, "tail")) == 16, "missing tail rows")
        # A pinned reader observes one generation. A fresh reader must see the replacement.
        replacement = work / "replacement.db"
        single("seed", replacement, "0")
        replacement.replace(db)
        require(len(request(proc, "tail")) == 16, "mixed generations")
        require(json.loads(single("serve", db, data=b"tail\n")) == [], "stale reader")
    with contextlib.closing(sqlite3.connect(db)) as conn:
        try:
            conn.execute("INSERT INTO cards SELECT * FROM cards LIMIT 1")
        except sqlite3.IntegrityError:
            conn.rollback()
        else:
            raise RuntimeError("duplicate route accepted")
        conn.execute("PRAGMA user_version=42")
    single("read", db, refused=True)
    db.write_bytes(b"bad index")
    single("read", db, refused=True)
    single("read", work / "missing.db", refused=True)


def worker_checks():
    expect_cursor(io.BytesIO(frame([1])), 1)
    for bad in (b"", b"\x00\x01", struct.pack(">I", 0), struct.pack(">I", 65537),
                struct.pack(">I", 4) + b"[1]", frame([True]), frame([1.0]),
                frame([2]), frame([]), frame([1, 1]), frame(1)):
        try:
            expect_cursor(io.BytesIO(bad), 1)
        except RuntimeError:
            continue
        raise RuntimeError("invalid acknowledgement accepted")
    for size in (1000, 10000):
        for parts in range(1, 101):
            invocation, payload = graph(size, parts)
            require(invocation == frame([size, parts]) and len(payload) == parts, "chunk count")
            values = [value for part in payload for value in receive(io.BytesIO(part))]
            require(values == [*range(1, size), -1], "chunk contents")
    header, chunks = graph(1000, 1)
    for bad in (b"", b"\x00\x01", struct.pack(">I", 0), struct.pack(">I", 65537),
                frame([1000, 101]), frame([1000, 0]), frame([1000, True]), frame([1000, 1.0]),
                header + frame([]), header + frame([0] * 1001), header + chunks[0][:-1]):
        require(single("worker", data=bad, refused=True) == frame([1]), "unexpected result")
    require(single("worker", data=header + frame([0] * 1000), refused=True)
            == frame([1]) + frame([1000]), "invalid graph accepted")
    for bad in ([0, 1], [1, 1], [1], [2, 0], [True, 0], [1.0, 0]):
        try:
            validate_order(bad, 2)
        except RuntimeError:
            continue
        raise RuntimeError("incorrect order accepted")
    job = header + chunks[0]
    reply = frame([1]) + frame([1000]) + frame(list(reversed(range(1000))))
    padded = struct.pack(">I", 65536) + header[4:].ljust(65536)
    require(single("worker", data=padded + chunks[0]) == reply, "maximum frame refused")
    # Two assignments on one channel can yield only one result.
    require(single("worker", data=job + job) == reply, "worker reuse")
    for sequence in range(4):
        interrupt_upload(APP, sequence)
    for parts in (1, 10, 99, 100):
        run_worker(APP, 10000, parts)
    run_worker(APP, 1000, 1, "primed")


def namespace_command():
    bwrap = shutil.which("bwrap")
    require(bwrap, "benchmark requires bubblewrap. No fallback to a plain worker.")
    # Partial isolation for our own fixture only. No checkout, home or profile mount.
    cmd = [bwrap, "--unshare-all", "--die-with-parent", "--ro-bind", "/usr", "/usr"]
    for path in ("/lib", "/lib64"):
        if Path(path).exists():
            cmd += ["--ro-bind", path, path]
    if not DOTNET.is_relative_to("/usr"):
        cmd += ["--ro-bind", DOTNET.parent, str(DOTNET.parent)]
    return [*cmd, "--proc", "/proc", "--dev", "/dev", "--tmpfs", "/tmp",
            "--ro-bind", OUT, "/lab", "--chdir", "/lab", DOTNET, "/lab/" + DLL]


def run_worker(command, size, parts, mode="worker"):
    header, chunks = graph(size, parts)
    with deadline():
        start = CLOCK()
        with child([*command, mode]) as proc:
            expect_cursor(proc.stdout, 1)
            ready = CLOCK()
            proc.stdin.write(header)
            for i, chunk in enumerate(chunks, 1):
                proc.stdin.write(chunk)
                proc.stdin.flush()
                expect_cursor(proc.stdout, i * size // parts)
            uploaded = CLOCK()
            validate_order(receive(proc.stdout), size)
            done = CLOCK()
        end = CLOCK()
    return dict(fresh=(done-start)/1e6, assigned=(done-ready)/1e6, bootstrap=(ready-start)/1e6,
                upload=(uploaded-ready)/1e6, reap=(end-done)/1e6, total=(end-start)/1e6)


def footprint(pid):
    # Observe the process tree at a barrier, outside timing samples.
    proc = Path("/proc") / str(pid)
    values = {}
    for line in (proc / "smaps_rollup").read_text().splitlines():
        if line.startswith(("Rss:", "Pss:")):
            key, amount, unit = line.split()
            values[key[:-1]] = int(amount)
    for child_pid in (proc / f"task/{pid}/children").read_text().split():
        for key, amount in footprint(child_pid).items():
            values[key] += amount
    return values


def observe_reservation(ns, mode):
    with child([*ns, mode]) as proc, deadline():
        expect_cursor(proc.stdout, 1)
        memory = footprint(proc.pid)
        header, chunks = graph(1000, 1)
        proc.stdin.write(header + chunks[0])
        proc.stdin.flush()
        expect_cursor(proc.stdout, 1000)
        validate_order(receive(proc.stdout), 1000)
        return memory


def measure_catalog(db, server, variant):
    start = CLOCK()
    rows = (json.loads(single("read", db)) if variant == "cli"
            else request(server, variant))
    elapsed = (CLOCK()-start)/1e6
    page(rows)
    return elapsed


def summarize(samples):
    ordered = sorted(samples)
    return {f"p{p}": round(ordered[math.ceil(p*len(ordered)/100)-1], 3) for p in (50, 95, 99)}


def measure(work, report, rounds):
    ns = namespace_command()
    rng = random.Random(42)
    dbs = {n: work / f"{n}.db" for n in SIZES}
    report["ready_kib"] = {mode: [observe_reservation(ns, mode) for _ in range(5)]
                           for mode in ("worker", "primed")}
    report["fixtures"] = {}
    tasks = {}
    with contextlib.ExitStack() as stack:
        for n, db in dbs.items():
            start = CLOCK()
            digest = single("seed", db, str(n)).decode().strip()
            report["fixtures"][n] = dict(sha256=digest, bytes=db.stat().st_size,
                                          build_ms=(CLOCK()-start)/1e6)
            server = stack.enter_context(child([*APP, "serve", db]))
            for variant in ("page", "scan", "cli"):
                tasks[f"catalog.{variant}.{n}"] = (measure_catalog, db, server, variant)
        for size in (1000, 10000):
            ref = stack.enter_context(child([*APP, "reference", str(size)]))
            tasks[f"local.{size}"] = (request, ref, "sort")
            tasks[f"ns.{size}"] = (run_worker, ns, size, 1)
        tasks["plain.1000"] = (run_worker, APP, 1000, 1)
        tasks["ns.1000.primed"] = (run_worker, ns, 1000, 1, "primed")
        tasks["ns.10000.chunks10"] = (run_worker, ns, 10000, 10)
        tasks["ns.10000.chunks100"] = (run_worker, ns, 10000, 100)
        for i in range(-WARMUPS, rounds):
            order = list(tasks)
            rng.shuffle(order)
            row = {}
            for name in order:
                action, *args = tasks[name]
                if action == run_worker:
                    value = action(*args)
                else:
                    with deadline():
                        value = action(*args)
                if isinstance(value, dict):
                    row.update({name + "." + k: v for k, v in value.items()})
                else:
                    row[name] = value
            for size in (1000, 10000):
                for phase in ("fresh", "assigned"):
                    row[f"extra.{size}.{phase}"] = row[f"ns.{size}.{phase}"] - row[f"local.{size}"]
            row["extra.1000.primed"] = row["ns.1000.primed.assigned"] - row["local.1000"]
            if i >= 0:
                report["samples_ms"].append(row)
                if (i+1) % 20 == 0:
                    print(f"{i+1}/{rounds} rounds", flush=True)
    rows = report["samples_ms"]
    report["summary_ms"] = {name: summarize([r[name] for r in rows]) for name in sorted(rows[0])}


def interrupt_upload(ns, sequence):
    # EOF at a protocol barrier must refuse cleanly. Only kill the direct trusted fixture
    # for the crash control so the harness can reap it and verify its exact wait status.
    kind = ("ready", "header", "chunk", "kill")[sequence % 4]
    crash = kind == "kill"
    header, chunks = graph(10000, 100)
    cmd = [*(APP if crash else ns), "worker"]
    with child(cmd, exit_code=-signal.SIGKILL if crash else 1,
               expected_error=None if crash else b"EndOfStreamException\n") as proc, deadline():
        expect_cursor(proc.stdout, 1)
        if kind != "ready":
            proc.stdin.write(header)
        if kind in ("chunk", "kill"):
            sent = 1 + sequence // 4 % 99
            for i in range(sent):
                proc.stdin.write(chunks[i])
                proc.stdin.flush()
                expect_cursor(proc.stdout, (i + 1) * 100)
            if crash:
                proc.kill()
            else:
                proc.stdin.write(chunks[sent][:-1])
        start = CLOCK()
    return kind, (CLOCK() - start) / 1e6


def stress_job(ns, index, submitted):
    queue = (CLOCK() - submitted) / 1e6
    size = 1000 if index % 2 == 0 else 10000
    mode = "worker" if index % 4 < 2 else "primed"
    parts = 1 + index // 4 % 100
    result = run_worker(ns, size, parts, mode)
    return dict(size=size, mode=mode, parts=parts, queue=queue, **result)


def stress(work, report, rounds, clients):
    ns = namespace_command()
    db = work / "live.db"
    pending = work / "pending.db"
    sources = {n: work / f"{n}.db" for n in (0, 1000)}
    report["fixtures"] = {n: single("seed", path, str(n)).decode().strip()
                          for n, path in sources.items()}
    shutil.copyfile(sources[1000], db)
    tail = [[f"vendor-1003/item-{i:02}", "vendor-1003", "r1", f"Card vendor-1003/item-{i:02}"]
            for i in range(16)]
    report["clients"] = clients
    rows = report["samples_ms"]
    rng = random.Random(42)
    # Each client needs its own SIGALRM deadline. Only the Python drivers are reused.
    with ProcessPoolExecutor(clients + 1, mp_context=multiprocessing.get_context("spawn"),
                             initializer=signal.signal, initargs=(signal.SIGALRM, timeout)) as pool, \
            child([*APP, "serve", db]) as pinned:
        with deadline():
            require(request(pinned, "tail") == tail, "initial snapshot")
        variants = list(range(400))
        rng.shuffle(variants)
        for i in range(-WARMUPS, rounds):
            generation = 0 if (i + WARMUPS) % 2 == 0 else 1000
            shutil.copyfile(sources[generation], pending)
            indices = [variants[j % len(variants)] for j in range(i * clients, (i + 1) * clients)]
            start = CLOCK()
            fault = pool.submit(interrupt_upload, ns, i)
            jobs = [pool.submit(stress_job, ns, j, CLOCK()) for j in indices]
            pending.replace(db)
            with child([*APP, "serve", db]) as fresh, deadline():
                pages = [measure_catalog(db, pinned, "page") for _ in range(16)]
                require(request(pinned, "tail") == tail, "pinned snapshot changed")
                require(request(fresh, "tail") == (tail if generation else []), "stale snapshot")
                page(request(fresh, "page"))
            kind, drain = fault.result(timeout=30)
            results = [job.result(timeout=30) for job in jobs]
            if i >= 0:
                rows.append(dict(jobs=results, pages=pages, generation=generation,
                                 interruption=kind, drain=drain, burst=(CLOCK() - start) / 1e6))
                if (i + 1) % 20 == 0:
                    print(f"{i+1}/{rounds} bursts", flush=True)
        # A fresh assignment after the last interruption must still succeed.
        run_worker(ns, 1000, 1)
    jobs = [job for row in rows for job in row["jobs"]]
    summary = report["summary_ms"] = {
        "catalog.page.1000": summarize([p for row in rows for p in row["pages"]]),
        "burst": summarize([row["burst"] for row in rows]),
        "interruption.drain": summarize([row["drain"] for row in rows]),
        "queue": summarize([j["queue"] for j in jobs]),
    }
    for size, mode in sorted({(j["size"], j["mode"]) for j in jobs}):
        subset = [j for j in jobs if j["size"] == size and j["mode"] == mode]
        for phase in ("fresh", "assigned", "upload", "reap", "total"):
            summary[f"ns.{size}.{mode}.{phase}"] = summarize([j[phase] for j in subset])
    report["totals"] = dict(sorts=len(jobs), chunks=sum(j["parts"] for j in jobs),
                            items=sum(j["size"] for j in jobs), swaps=len(rows),
                            interruptions=len(rows), pages=sum(len(r["pages"]) for r in rows))


def metadata():
    def git(*args):
        return sp.check_output(["git", "-C", ROOT, *args], text=True).strip()
    cpu = next((s.split(":", 1)[1].strip() for s in Path("/proc/cpuinfo").read_text().splitlines()
                if s.startswith("model name")), "unknown")
    return dict(launcher=git("rev-parse", "HEAD"), dirty=bool(git("status", "--porcelain")),
                core=git("-C", "../rook-core", "rev-parse", "HEAD"), python=platform.python_version(),
                harness=hashlib.sha256(Path(__file__).read_bytes()).hexdigest(),
                binaries={p.name: hashlib.sha256(p.read_bytes()).hexdigest()
                          for p in (OUT / DLL, OUT / "Re.GameKit.dll")},
                cpu=cpu, kernel=platform.release(), arch=platform.machine(),
                runtime=[line.split(" [")[0] for line in
                         sp.check_output([DOTNET, "--list-runtimes"], text=True).splitlines()],
                bubblewrap=sp.check_output(["bwrap", "--version"], text=True).strip(),
                warmups=WARMUPS, seed=42, profile="trusted fixture, partial namespaces only")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=["check", "bench", "stress"])
    parser.add_argument("--rounds", default=100, type=int, choices=range(1, 1001), metavar="N")
    parser.add_argument("--clients", type=int, choices=range(1, 17), metavar="N")
    args = parser.parse_args()
    if args.clients and args.mode != "stress":
        parser.error("--clients requires stress")
    signal.signal(signal.SIGALRM, timeout)
    with tempfile.TemporaryDirectory(prefix="rook-lab-") as directory:
        work = Path(directory)
        catalog_checks(work)
        worker_checks()
        print("Fixture checks passed", flush=True)
        if args.mode == "check":
            return
        report = {"environment": metadata(), "mode": args.mode, "rounds": args.rounds, "samples_ms": []}
        output = ROOT / "artifacts/sandbox-lab" / f"{time.time_ns()}.json"
        output.parent.mkdir(exist_ok=True, parents=True)
        start = CLOCK()
        usage = resource.getrusage(resource.RUSAGE_CHILDREN)
        try:
            if args.mode == "stress":
                stress(work, report, args.rounds, args.clients or 4)
            else:
                measure(work, report, args.rounds)
        except Exception as error:
            report["failure"] = str(error)
            raise
        finally:
            end = resource.getrusage(resource.RUSAGE_CHILDREN)
            report["elapsed_s"] = (CLOCK() - start) / 1e9
            report["child_cpu_s"] = end.ru_utime + end.ru_stime - usage.ru_utime - usage.ru_stime
            output.write_text(json.dumps(report, indent=2) + "\n")
            print(output)
        if "totals" in report:
            print(report["totals"])
        for name, stats in report["summary_ms"].items():
            print(f"{name:<32}", *(f"{k}={v:.3f}" for k, v in stats.items()))


if __name__ == "__main__":
    main()
