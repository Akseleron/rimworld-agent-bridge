#!/usr/bin/env python3
"""Stage only the reviewed build and public mod files.

  python Tools/make_release.py [dest] --assembly Source/bin/AgentBridge.dll --sha256 HASH

Use the SHA-256 recorded for the tested Release build with -p:SkipModCopy=true.
The default destination is ../AgentBridge-release.
"""
import argparse
import hashlib
import shutil
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DLL = '1.7/Assemblies/AgentBridge.dll'
ITEM = 'About/PublishedFileId.txt'
EXECUTABLES = ('Tools/rwb.py', 'Tools/rwb_mcp.py')

# Не копируем каталоги целиком: рядом с переводами и картинками могут лежать личные файлы.
LANGUAGES = (
    'Catalan (Català)', 'ChineseSimplified (简体中文)', 'ChineseTraditional (繁體中文)',
    'Czech (Čeština)', 'Danish (Dansk)', 'Dutch (Nederlands)', 'English', 'Estonian (Eesti)',
    'Finnish (Suomi)', 'French (Français)', 'German (Deutsch)', 'Greek (Ελληνικά)',
    'Hungarian (Magyar)', 'Italian (Italiano)', 'Japanese (日本語)', 'Korean (한국어)',
    'Norwegian (Norsk Bokmål)', 'Polish (Polski)', 'Portuguese (Português)',
    'PortugueseBrazilian (Português Brasileiro)', 'Romanian (Română)', 'Russian (Русский)',
    'Slovak (Slovenčina)', 'Spanish (Español(Castellano))', 'SpanishLatin (Español(Latinoamérica))',
    'Swedish (Svenska)', 'Turkish (Türkçe)', 'Ukrainian (Українська)', 'Vietnamese (tiếng Việt)',
)
FILES = (
    'About/About.xml', 'About/Preview.png', ITEM,
    'LICENSE', 'README.md', 'README.ru.md', 'PRIVACY.md', 'PRIVACY.ru.md', 'CHANGELOG.md', 'CHANGELOG.ru.md',
    'docs/PLAYING.md', 'docs/PLAYING.ru.md', 'docs/PROTOCOL.md', 'docs/PROTOCOL.ru.md',
    'docs/EXTENDING.md', 'docs/EXTENDING.ru.md',
    *EXECUTABLES, 'Tools/rwb_dashboard.py', 'Tools/rwb_client.py', 'Tools/rwb_guided.py',
    'Tools/rwb_smoke.py', 'Tools/rwb_test_guard.py', 'Tools/rwb_agent.py', 'Tools/rwb_agent_anthropic.py',
    'Tools/rwb_play_prompt.md', 'Tools/rwb_playtest.py',
    *(f'Languages/{name}/Keyed/AgentBridge.xml' for name in LANGUAGES),
)


def regular(path):
    return path.resolve() == path and path.is_file() and path.stat().st_nlink == 1


def verify_build(path, expected):
    if not regular(path):
        sys.exit('expected a regular AgentBridge.dll from the local build, not a link')
    data = path.read_bytes()
    if not data or hashlib.sha256(data).hexdigest() != expected.lower():
        sys.exit('empty build or SHA-256 mismatch')


def stage_files(dest, target, dll, digest):
    for item in FILES:
        src = ROOT/item
        if item == ITEM and not src.exists() and not src.is_symlink():
            src = target/ITEM
        if not regular(src):
            sys.exit(f'missing or linked release input: {item}')
        out = dest/item
        out.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(src, out)
        out.chmod(0o755 if item in EXECUTABLES else 0o644)
    if (dest/ITEM).read_text(encoding='utf-8').strip() != '3828798135':
        sys.exit('unexpected Workshop item')
    out = dest/DLL
    out.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(dll, out)
    out.chmod(0o644)
    # Проверяем именно скопированные байты до переноса прежнего пакета.
    verify_build(out, digest)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument('dest', nargs='?', type=Path, default=ROOT.parent/'AgentBridge-release')
    parser.add_argument('--assembly', required=True, type=Path, help='Source/bin/AgentBridge.dll')
    parser.add_argument('--sha256', required=True, help='SHA-256 of the approved build')
    args = parser.parse_args(argv)
    dll = ROOT/'Source/bin/AgentBridge.dll'
    if args.assembly.absolute() != dll:
        parser.error('--assembly must point to Source/bin/AgentBridge.dll in this checkout')
    verify_build(dll, args.sha256)
    if args.dest.is_symlink():
        sys.exit('refusing symlink destination')
    target = args.dest.resolve()
    if target.is_relative_to(ROOT) or ROOT.is_relative_to(target):
        sys.exit('release destination must be outside the source repository and its ancestors')
    if target.exists() and any(target.iterdir()):
        about = target/'About/About.xml'
        if (not regular(target/DLL) or not regular(about)
                or '<packageId>akseleron.agentbridge</packageId>' not in about.read_text(encoding='utf-8')):
            sys.exit('refusing unrelated non-empty destination')

    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target.parent, prefix='.agentbridge-stage-') as stage:
        dest = Path(stage)/'package'
        stage_files(dest, target, dll, args.sha256)
        backup = None
        if target.exists():
            backup = Path(tempfile.mkdtemp(dir=target.parent, prefix='AgentBridge-backup-'))/'previous'
            target.rename(backup)
            print(f'previous folder: {backup}')
        try:
            dest.rename(target)
        except OSError:
            if backup is not None and not target.exists():
                backup.rename(target)
            raise
    size = sum(f.stat().st_size for f in target.rglob('*') if f.is_file())
    print(f'release folder: {target} ({size // 1024} KB)')


if __name__ == '__main__':
    main()
