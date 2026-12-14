#!/usr/bin/env python3
"""Однократно устанавливает проверенную DLL на Linux после закрытия RimWorld.

Не завершает игру и не заменяет загруженную DLL. Источник должен быть отдельной
сохранённой копией сборки. Состояние и резервная копия остаются рядом с --state.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import signal
import shutil
import sys
import tempfile
import time

GAME_NAMES = {'rimworld', 'rimworldlinux', 'rimworldlinux.x86_64',
              'rimworldwin.exe', 'rimworldwin64.exe'}
cancelled = False


def game_pids():
    pids = []
    for proc in Path('/proc').iterdir():
        if not proc.name.isdigit():
            continue
        try:
            name = (proc / 'comm').read_text().strip().lower()
        except FileNotFoundError:
            continue
        # При недоступном имени процесс не считаем безопасно проверенным.
        if name in GAME_NAMES or name.startswith('rimworldlinux'):
            pids.append(int(proc.name))
    return sorted(pids)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def stop(_signal, _frame):
    global cancelled
    cancelled = True


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', required=True, type=Path)
    parser.add_argument('--dest', required=True, type=Path)
    parser.add_argument('--expected-current', required=True)
    parser.add_argument('--expected-new', required=True)
    parser.add_argument('--state', required=True, type=Path)
    parser.add_argument('--timeout-hours', type=float, default=48)
    args = parser.parse_args()
    if sys.platform != 'linux':
        parser.error('this installer supports Linux only')
    source, dest, state = args.source.resolve(), args.dest.resolve(), args.state.resolve()
    state.parent.mkdir(parents=True, exist_ok=True)

    def record(status, **extra):
        data = dict(status=status, source=str(source), destination=str(dest),
                    expectedNew=args.expected_new, utc=time.strftime('%Y-%m-%dT%H:%M:%SZ', time.gmtime()), **extra)
        pending = state.with_suffix('.tmp')
        pending.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n')
        os.replace(pending, state)
        print(json.dumps(data, ensure_ascii=False), flush=True)

    temp = None
    try:
        if source == dest or digest(source) != args.expected_new:
            raise RuntimeError('source is not the expected staged DLL')
        current = digest(dest)
        if current == args.expected_new:
            record('already-installed')
            return 0
        if current != args.expected_current:
            raise RuntimeError('destination changed; refusing to replace an unknown DLL')
        backup = state.parent / 'AgentBridge.before.dll'
        if backup.exists():
            if digest(backup) != current:
                raise RuntimeError('backup already exists with different contents')
        else:
            shutil.copy2(dest, backup)
        if digest(backup) != current:
            raise RuntimeError('backup verification failed')
        record('waiting-for-game-exit', pids=game_pids(), backup=str(backup))
        deadline = time.monotonic() + args.timeout_hours * 3600
        while game_pids():
            if cancelled:
                record('cancelled')
                return 0
            if time.monotonic() >= deadline:
                raise RuntimeError('game is still running; installation expired without changes')
            time.sleep(2)
        if cancelled:
            record('cancelled')
            return 0
        if digest(dest) != args.expected_current or digest(source) != args.expected_new:
            raise RuntimeError('source or destination changed while waiting')
        record('installing')
        fd, name = tempfile.mkstemp(prefix='.AgentBridge-install-', suffix='.tmp', dir=dest.parent)
        temp = Path(name)
        with os.fdopen(fd, 'wb') as output:
            output.write(source.read_bytes())
            output.flush()
            os.fsync(output.fileno())
        shutil.copymode(dest, temp)
        if digest(temp) != args.expected_new:
            raise RuntimeError('staged copy verification failed')
        # Повторная проверка непосредственно перед атомарной установкой.
        if game_pids():
            raise RuntimeError('RimWorld started again; DLL was not replaced')
        if digest(dest) != args.expected_current:
            raise RuntimeError('destination changed before installation')
        os.replace(temp, dest)
        temp = None
        if digest(dest) != args.expected_new:
            raise RuntimeError('installed DLL verification failed')
        record('installed', sha256=digest(dest), backup=str(backup))
        return 0
    except Exception as error:
        record('error', error=str(error))
        return 1
    finally:
        if temp is not None:
            temp.unlink(missing_ok=True)


if __name__ == '__main__':
    signal.signal(signal.SIGTERM, stop)
    signal.signal(signal.SIGINT, stop)
    sys.exit(main())
