#!/usr/bin/env python3
"""Update the Steam Workshop item from the release folder through the running game (SteamUGC needs the game's Steam
session). Run make_release.py first. The game must allow power commands: fair play off and either Dev mode on or
"require Dev mode" off in the Agent Bridge settings (restore them afterwards).

  python Tools/steam_upload.py "short change note"
  python Tools/steam_upload.py --notes-file docs/steam/changes-1.1.12.txt
"""
import argparse, json, os, re, sys
from pathlib import Path
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rwb

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
RELEASE = os.path.join(os.path.dirname(ROOT), 'AgentBridge-release')
DESCRIPTION = os.path.join(ROOT, 'docs', 'steam', 'description.bbcode')

SCRIPT = r'''
using System; using System.IO; using System.Collections.Generic; using Steamworks; using AgentBridge;
public static class Script
{
    static string status = "submitting"; static CallResult<SubmitItemUpdateResult_t> sr;
    public static object Run(Dictionary<string, object> args)
    {
        // Мост кэширует сборку: повторный запуск не должен вернуть результат прежней загрузки.
        sr?.Dispose(); status = "submitting";
        string root = %(root)s;
        var id = new PublishedFileId_t(ulong.Parse(File.ReadAllText(Path.Combine(root, "About", "PublishedFileId.txt")).Trim()));
        if (id.m_PublishedFileId != 3828798135UL || SteamUtils.GetAppID().m_AppId != 294100)
            return "error: unexpected game or Workshop item";
        var h = SteamUGC.StartItemUpdate(SteamUtils.GetAppID(), id);
        bool ok = SteamUGC.SetItemDescription(h, File.ReadAllText(%(description)s))
            & (!%(update_preview)s || SteamUGC.SetItemPreview(h, Path.Combine(root, "About", "Preview.png")))
            & SteamUGC.SetItemTags(h, new List<string> { "Mod", "1.7", "MCP", "AI Agents", "Automation", "JSON API", "Modding Tools" })
            & SteamUGC.SetItemContent(h, root);
        if (!ok) return "error: SetItem returned false";
        sr = CallResult<SubmitItemUpdateResult_t>.Create((s, io) => status = io || s.m_eResult != EResult.k_EResultOK ? "error " + s.m_eResult : "done");
        sr.Set(SteamUGC.SubmitItemUpdate(h, %(note)s));
        return new Pending(() => status == "submitting" ? null : (object)new { status }, 600, () => "timeout");
    }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument('note', nargs='?')
    source.add_argument('--notes-file', type=Path)
    parser.add_argument('--update-preview', action='store_true', help='also replace the existing Workshop cover')
    args = parser.parse_args()
    note = (args.notes_file.read_text(encoding='utf-8') if args.notes_file else args.note).strip()
    if not note:
        parser.error('provide change notes')
    version = re.search(r'<modVersion>([^<]+)', open(os.path.join(RELEASE, 'About', 'About.xml'), encoding='utf-8').read()).group(1)
    package = Path(RELEASE)
    if (package/'About/PublishedFileId.txt').read_text().strip() != '3828798135':
        sys.exit('unexpected Workshop item')
    if (package/'1.7/Assemblies/AgentBridge.dll').read_bytes() != (Path(ROOT)/'Source/bin/AgentBridge.dll').read_bytes():
        sys.exit('package differs from current build')
    if not 0 < Path(DESCRIPTION).stat().st_size < 8000:
        sys.exit('check Workshop description size')
    code = SCRIPT % {'root': json.dumps(RELEASE), 'description': json.dumps(DESCRIPTION), 'note': json.dumps(version + ' — ' + note),
                     'update_preview': 'true' if args.update_preview else 'false'}
    dll, err = rwb.compile_snippet(code)
    if err: sys.exit(err)
    result = rwb.call({'cmd': 'exec', 'dll': str(dll), 'timeout': 600})
    print(json.dumps(result, ensure_ascii=False))
    sys.exit(0 if result.get('ok') and isinstance(result.get('result'), dict) and result['result'].get('status') == 'done' else 1)


if __name__ == '__main__':
    main()
