#!/usr/bin/env python3
"""Assemble a clean mod folder for Steam Workshop / GitHub release (no .git, Source, bin, caches).

  python Tools/make_release.py [dest]   # default: ../AgentBridge-release
"""
import argparse, shutil, sys, tempfile
from pathlib import Path
root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('dest', nargs='?', type=Path, default=root.parent/'AgentBridge-release')
parser.add_argument('--assembly', type=Path, help='stage a SkipModCopy build without replacing a loaded DLL')
args = parser.parse_args()
dest = args.dest
if dest.is_symlink(): sys.exit('refusing symlink destination')
dll = args.assembly.resolve() if args.assembly else root/'1.7/Assemblies/AgentBridge.dll'
if not dll.is_file(): sys.exit('build first: cd Source && dotnet build -c Release')
if dest.resolve().is_relative_to(root) or root.is_relative_to(dest.resolve()): sys.exit('release destination must be outside the source repository and its ancestors')
if dll.is_relative_to(dest.resolve()): sys.exit('assembly source must be outside the release destination')
target = dest.resolve()
target.parent.mkdir(parents=True, exist_ok=True)
saved = None
if target.exists() and any(target.iterdir()):
    keep = target/'About/PublishedFileId.txt'
    if not (target/'1.7/Assemblies/AgentBridge.dll').is_file() or not (target/'About/About.xml').is_file() or '<packageId>akseleron.agentbridge</packageId>' not in (target/'About/About.xml').read_text(encoding='utf-8'):
        sys.exit('refusing unrelated non-empty destination')
    saved = keep.read_text() if keep.is_file() else None
stage = tempfile.TemporaryDirectory(dir=target.parent, prefix='.agentbridge-stage-')
dest = Path(stage.name)/'package'
for item in ['About', '1.7', 'Languages', 'LICENSE', 'README.md', 'README.ru.md', 'PRIVACY.md', 'PRIVACY.ru.md', 'CHANGELOG.md', 'CHANGELOG.ru.md', 'docs/PLAYING.md', 'docs/PLAYING.ru.md', 'docs/PROTOCOL.md', 'docs/PROTOCOL.ru.md', 'docs/EXTENDING.md', 'docs/EXTENDING.ru.md']:
    src = root/item
    if item == '1.7':
        # Старый отдельный индикатор заменён встроенным; игровые DLL в пакет не попадают.
        (dest/'1.7/Assemblies').mkdir(parents=True)
        shutil.copy2(dll, dest/'1.7/Assemblies/AgentBridge.dll')
    elif src.is_dir(): shutil.copytree(src, dest/item)
    elif src.is_file(): (dest/item).parent.mkdir(parents=True, exist_ok=True); shutil.copy2(src, dest/item)
(dest/'About/Preview.svg').unlink(missing_ok=True)  # source art stays in the repo
(dest/'Tools').mkdir()
for f in ['rwb.py', 'rwb_dashboard.py', 'rwb_client.py', 'rwb_mcp.py', 'rwb_smoke.py', 'rwb_test_guard.py', 'rwb_agent.py', 'rwb_agent_anthropic.py', 'rwb_play_prompt.md', 'rwb_playtest.py']: shutil.copy2(root/'Tools'/f, dest/'Tools'/f)
# Steam keeps the Workshop id here after the first upload; preserve it across rebuilds.
pid = root/'About/PublishedFileId.txt'
if saved and not pid.is_file(): (dest/'About/PublishedFileId.txt').write_text(saved)
backup = None
if target.exists():
    backup = Path(tempfile.mkdtemp(dir=target.parent, prefix='AgentBridge-backup-'))/'previous'
    target.rename(backup)
    print(f'previous folder: {backup}')
try:
    dest.rename(target)
except OSError:
    if backup is not None and not target.exists(): backup.rename(target)
    raise
stage.cleanup()
dest = target
size = sum(f.stat().st_size for f in dest.rglob('*') if f.is_file())
print(f'release folder: {dest} ({size // 1024} KB)')
if not (dest/'About/Preview.png').is_file(): print('WARNING: About/Preview.png missing (Workshop preview image)')
