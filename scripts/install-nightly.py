#!/usr/bin/env python3
"""Install or roll back a local Linux Nightly as one desktop + CLI generation."""
import argparse
import fcntl
import hashlib
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile


SCRIPTS = Path(__file__).resolve().parent
DATA = Path(os.environ.get('XDG_DATA_HOME') or Path.home() / '.local/share')
ROOT = DATA / 'rook-nightly'
BIN = Path.home() / '.local/bin'
CURRENT = ROOT / 'current'
PREVIOUS = ROOT / 'previous'
PROFILE = ROOT / 'profile'


def require(condition, message):
    if not condition:
        raise SystemExit(f'nightly: {message}')


def extract(archive, build):
    # A sibling checksum protects a local build from corruption; it is not a signature.
    expected = Path(f'{archive}.sha256').read_text().split()[0]
    with archive.open('rb') as stream:
        require(hashlib.file_digest(stream, 'sha256').hexdigest() == expected, 'checksum mismatch')
        stream.seek(0)
        with tarfile.open(fileobj=stream, mode='r:gz') as package:
            for entry in package:
                path = Path(entry.name)
                require(path.parts and path.parts[0] in ('cli', 'app', 'rook.svg')
                        and '..' not in path.parts and (entry.isfile() or entry.isdir()),
                        f'invalid archive entry: {entry.name}')
                package.extract(entry, path=build, filter='data')
    for exe in ('cli/rl', 'cli/rl-complete', 'app/Rook.Desktop.App'):
        require(os.access(build / exe, os.X_OK), f'missing executable {exe}')
    require((build / 'rook.svg').is_file(), 'missing icon')
    (build / 'app/rl').symlink_to('../cli/rl')
    shutil.copyfile(SCRIPTS / 'nightly-launch.sh', build / 'launch')
    (build / 'launch').chmod(0o755)


def prepare(build):
    # Never seed the actual user's profile, even when upgrading an existing installation.
    with tempfile.TemporaryDirectory() as scratch:
        rl = [build / 'cli/rl', '--profile', scratch]
        subprocess.run([*rl, '--version'], check=True)
        # `module list` can read only the seed in cli/catalog, without composing the host.
        subprocess.run([*rl, '--no-color'], check=True, stdout=subprocess.DEVNULL,
                       stdin=subprocess.DEVNULL)
        inventory = Path(scratch) / 'data/rook/catalog/v1/read-models/module-inventory.json'
        loaded = json.loads(inventory.read_text())
        expected = {p.name for p in (build / 'cli/modules').iterdir() if p.is_dir()}
        require(loaded['audit']['healthy'] and expected and
                {item['id'] for item in loaded['modules']} == expected, 'base module admission failed')
        if (build / 'feed').is_dir():
            launcher = Path(scratch) / 'rl'
            launcher.symlink_to(build / 'launch')
            for command in (('official', 'refresh'), ('registry', 'verify')):
                subprocess.run([launcher, '--profile', scratch, 'module', *command], check=True,
                               env={**os.environ, 'RL_REGISTRY': str(build / 'feed/registry.json')},
                               stdout=subprocess.DEVNULL)
        for shell in ('bash', 'zsh'):
            script = subprocess.check_output([*rl, 'completion', shell, '--frontend', 'rl-complete'])
            (build / shell).write_bytes(script)

    executable = str(BIN / 'rook-nightly').replace('%', '%%')
    for char in ('\\', '"', '`', '$'):
        executable = executable.replace(char, '\\\\' + char)
    entry = build / 'rook-nightly.desktop'
    entry.write_text('[Desktop Entry]\nType=Application\nName=Rook Nightly\n'
                     f'Exec="{executable}"\nIcon={CURRENT}/rook.svg\n'
                     'Categories=Game;\nTerminal=false\nStartupNotify=false\n')
    if shutil.which('desktop-file-validate'):
        subprocess.run(['desktop-file-validate', entry], check=True)


def link(target, path):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=path.parent) as tmp:
        new = Path(tmp) / 'link'
        new.symlink_to(target)
        new.replace(path)


def generation(path):
    if not path.is_symlink():
        require(not path.exists(), f'unmanaged directory {path}')
        return None
    target = path.resolve(strict=True)
    require(target.parent == ROOT.resolve() and target.name.startswith('build-')
            and (target / 'launch').is_file(), f'unmanaged generation {target}')
    return target


def activate(build, old, previous):
    entries = {
        BIN / 'rook-nightly': 'launch', BIN / 'rl': 'launch', BIN / 'rl-complete': 'launch',
        DATA / 'applications/rook-nightly.desktop': 'rook-nightly.desktop',
        DATA / 'zsh/site-functions/_rl': 'zsh', DATA / 'bash-completion/completions/rl': 'bash',
    }
    for path, name in entries.items():
        if path.is_symlink():
            allowed = [CURRENT / name]
            if path in (BIN / 'rl', BIN / 'rl-complete'):
                allowed.append(DATA / 'rook/cli' / path.name)
            require(path.readlink() in allowed, f'unmanaged link: {path}')
        elif path.exists():
            require(name in ('bash', 'zsh') and path.is_file() and
                    b'Completion for rl, generated by Respect.CommandLine.' in path.read_bytes()[:160],
                    f'unmanaged file: {path}')
            saved = ROOT / f'original-{name}'
            if not saved.exists():
                shutil.copy2(path, saved)

    with (ROOT / 'use.lock').open('a') as lease:
        try:
            fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise SystemExit('nightly: close Rook Nightly and finish active commands first')
        # The detached daemon outlives the GUI. Request graceful shutdown, never cancel work.
        if old and (PROFILE / 'run/rook/daemon.sock').is_socket():
            subprocess.run([old / 'cli/rl', '--profile', PROFILE, 'daemon', 'stop'], check=True)
        if old:
            link(old, PREVIOUS)
        link(build, CURRENT)
        for path, name in entries.items():
            if not path.is_symlink() or path.readlink() != CURRENT / name:
                link(CURRENT / name, path)
    if previous and previous not in (build, old):
        shutil.rmtree(previous)
    print(f'Rook Nightly: {build}\nProfile: {PROFILE}\nRun: rook-nightly or rl')


def install_catalog(source, build):
    # Trust is provisioned out of band with the local build, never fetched from the registry.
    url = (source / 'source').read_text().strip()
    require(re.fullmatch(r'https://github\.com/rookstudio/rook-registry/releases/download/'
                         r'nightly-\d{8}-\d{6}/registry\.json', url), 'invalid Nightly catalog source')
    destination = build / 'feed'
    destination.mkdir()
    for name in ('source', 'registry.json', 'enrollment.json', 'revocations.json',
                 'inventory.v1.json', 'inventory.v1.json.sig'):
        shutil.copyfile(source / name, destination / name)
    for role in ('registry', 'module', 'enrollment', 'revocation', 'update'):
        key = source / f'{role}-public.pem'
        require(key.read_text().startswith('-----BEGIN PUBLIC KEY-----'), f'invalid {role} key')
        shutil.copyfile(key, destination / key.name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    options = parser.add_mutually_exclusive_group()
    options.add_argument('--archive', type=Path, help='trusted local tar.gz with adjacent .sha256')
    options.add_argument('--rollback', action='store_true', help='swap with the previous Nightly')
    parser.add_argument('--catalog', type=Path, help='trusted local Nightly feed and public keys')
    args = parser.parse_args()
    if args.rollback and args.catalog:
        parser.error('--catalog cannot be used with --rollback')
    if not args.rollback and not args.archive:
        repo = SCRIPTS.parent
        subprocess.run([repo / 'workspace/with-build-lock.sh', SCRIPTS / 'package-nightly.sh'], check=True)
        args.archive = repo / 'artifacts/rook-nightly-linux-x64.tar.gz'
    ROOT.mkdir(mode=0o700, parents=True, exist_ok=True)
    with (ROOT / 'install.lock').open('a') as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        old, previous = generation(CURRENT), generation(PREVIOUS)
        if args.rollback:
            require(previous and old and previous != old, 'no previous Nightly installed')
            activate(previous, old, previous)
            return
        build = Path(tempfile.mkdtemp(prefix='build-', dir=ROOT)).resolve()
        try:
            extract(args.archive, build)
            catalog = args.catalog or (old / 'feed' if old and (old / 'feed').is_dir() else None)
            if catalog:
                install_catalog(catalog, build)
            prepare(build)
            activate(build, old, previous)
        finally:
            if CURRENT.resolve() != build:
                shutil.rmtree(build)


if __name__ == '__main__':
    main()
