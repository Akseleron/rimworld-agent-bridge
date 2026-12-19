# Privacy

**English** · [Русский](PRIVACY.ru.md)

Agent Bridge serves only `127.0.0.1` (your own computer) and requires a random token. Agents on your machine can
control the game; nothing on the network can.

## Anonymous statistics and error reports

Both options are **on by default**. A one-time notice appears without requiring an answer. You can turn either option off in
*Options → Mod settings → Agent Bridge*. "Show what would be sent" displays the exact payload.

**Collected**

- random session ID, regenerated at each game launch (the protocol field is still named `install`)
- Agent Bridge version, RimWorld version, runtime (coreclr/mono), OS family (Unix/Win32NT), game language
- session length in minutes, whether Harmony is present
- per-command success/error counts (built-in command names only, other names grouped together)
- agent *kinds* that connected (MCP, curl, other client categories) — never the raw client string
- for Agent Bridge failures: exception type, command name, a hash signature and up to 12 stack frames with your home
  directory, user name and absolute paths removed

**Never collected**: names of pawns/colonies/saves, file paths, your user name, mod lists, game content, IP-based
location (the receiving server does not store IPs).

**Where it goes**: `https://agent-bridge-telemetry.ivanzhe03.workers.dev` (Cloudflare Worker, source in
`telemetry/worker.js`). It stores daily aggregate counts and files each new error signature once as a GitHub issue in
this repository. Automatic reports omit the exception message and source file paths. A pending error triggers
a background send on the next check (every 120 frames). After an attempt, errors wait at least 10 minutes.
Usage statistics are otherwise sent every 30 minutes and delivery is attempted on normal exit.
Up to 10 distinct signatures fit in a report. Pending reports live in memory and can be lost on exit.
A disabled category drops its queued data. A request already sent cannot be recalled.

"Report a bug" sends nothing by itself: it opens a prefilled GitHub issue in your browser and copies the full report to
your clipboard, so you can review it before posting.
