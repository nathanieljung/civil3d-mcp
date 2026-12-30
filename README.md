# Civil 3D MCP Server — Code Execution Architecture

An MCP server that enables AI assistants to **write and execute C# code** directly inside Autodesk Civil 3D. Instead of fixed tools, the AI generates code that runs with full API access.

## Architecture

```
┌─────────────────┐     stdio      ┌──────────────────┐     TCP/JSON-RPC    ┌──────────────────┐
│   AI Assistant   │ ◄────────────► │  MCP Server (TS) │ ◄──────────────────► │  Civil 3D Plugin │
│ (Claude, Cline)  │               │   3 meta-tools    │     port 8080       │  Roslyn Engine   │
└─────────────────┘               └──────────────────┘                      └──────────────────┘
                                         │                                         │
                                    Skills Library                           C# Code Execution
                                   (.skill.md files)                      (full Civil 3D API)
```

## 3 Meta-Tools

| Tool | Purpose | Safety |
|------|---------|--------|
| `civil3d_execute` | Execute C# code with **write** access (transaction committed) | ⚠️ Modifies drawing |
| `civil3d_query` | Execute C# code **read-only** (no commit) | ✅ No side effects |
| `civil3d_skills` | Browse/search/read code skill templates | ✅ Metadata only |
| `civil3d_lessons` | Search or add lessons from earlier sessions; each has an id (`civil3d_lessons_remove` deletes or corrects one by id, `civil3d_lessons_rewrite` replaces the file, both with approval) | ✅ Lessons file only |

### How It Works

1. **AI reads a skill** → Gets a documented C# code template
2. **AI adapts the code** → Fills in parameters, combines patterns
3. **AI sends code** → Via `civil3d_execute` or `civil3d_query`
4. **Roslyn compiles + runs** → Inside Civil 3D with full API access
5. **Results return as JSON** → Back to the AI

### Example Interaction

```
User: "What surfaces are in my drawing?"

AI: Uses civil3d_query with:
  var surfaces = new List<object>();
  foreach (ObjectId id in CivilDoc.GetSurfaceIds()) {
    var s = Transaction.GetObject(id, OpenMode.ForRead) as TinSurface;
    surfaces.Add(new { s.Name, s.Layer });
  }
  return surfaces;

Result: [{ "Name": "EG", "Layer": "C-TOPO-EG" }, ...]
```

## Skills Library

Skills are documented C# code templates in `skills/`:

```
skills/
├── surfaces/           # Surface operations
├── alignments/         # Alignment + station/offset
├── corridors/          # Corridor transitions: list, audit, edit, annotate (+ API notes)
├── points/             # COGO points
├── geometry/           # Lines, polylines, text
├── drawing/            # Drawing info
└── workflows/          # Complex multi-object operations
```

### Script Globals

Code executed via `civil3d_execute` or `civil3d_query` has access to:

| Global | Type | Description |
|--------|------|-------------|
| `Document` | `Document` | Active AutoCAD document |
| `CivilDoc` | `CivilDocument` | Active Civil 3D document |
| `Database` | `Database` | Document database |
| `Transaction` | `Transaction` | Active transaction |
| `Editor` | `Editor` | Document editor |

All Civil 3D namespaces are auto-imported.

## Setup

### 1. Build MCP Server
```bash
npm install && npm run build
```

### 2. Build Plugin

**Supported versions:** Civil 3D 2027 is the version built and tested here. The .NET 8 build for 2025 and 2026 is kept but untested; if you run one of those, fixes and test reports are welcome.

```bash
cd plugin/Civil3dMcpPlugin
dotnet build -c Release                          # Civil 3D 2027 (.NET 10) → bin/Release/net10.0-windows
dotnet build -c Release -p:Civil3DVersion=2025   # Civil 3D 2025/2026 (.NET 8, untested) → bin/Release/net8.0-windows

# Once (and again only when the loader changes): the loader, built into the same folder
cd ../Civil3dMcpLoader
dotnet build -c Release                          # add -p:Civil3DVersion=2025 for 2025
```

The Autodesk DLLs are referenced from `C:\Program Files\Autodesk\AutoCAD <version>`. To build without Civil 3D installed, copy them to a folder and pass `-p:Civil3DReferencesPath=<folder>` (see C_References/README.md).

### 3. Load in Civil 3D

First make the plugin's folder a trusted location. **Civil 3D 2027 requires this**: from a folder that isn't trusted, NETLOAD fails with only "Unable to load … assembly", with no security prompt, and nothing in any log. (2025 shows a security prompt instead, but trusting the folder skips that prompt too.)

1. In Civil 3D, run `OPTIONS` → **Files** tab → **Trusted Locations** → **Add**.
2. Add the folder that holds `Civil3dMcpPlugin.dll`, e.g. `<repo>\plugin\Civil3dMcpPlugin\bin\Release\net10.0-windows` (2027) or `...\net8.0-windows` (2025).
3. If Civil 3D warns that the folder can be written to, click **OK**, then **Apply**.

Trusted locations are saved per profile, so repeat this for each profile you use. Then:

```
NETLOAD → select Civil3dMcpLoader.dll from the folder for your Civil 3D version
C3DMCPSTATUS → verify running
CLAUDE → open the Claude palette
```

**Load the loader, not the plugin.** `Civil3dMcpLoader.dll` copies the plugin to `%LOCALAPPDATA%\Civil3dMcp\shadow` and runs the copy, so the plugin's build output is never locked: you can rebuild the plugin while Civil 3D is open, and the next Civil 3D session runs the new build. (Loading `Civil3dMcpPlugin.dll` directly still works, but Civil 3D then locks it until it exits.) .NET can't unload the running copy, so new code still needs a Civil 3D restart.

Keep the DLL inside the repo's folder structure: the palette finds the MCP server by looking for `build\index.js` in the folders above the DLL. If you copy the plugin somewhere else, set the `CIVIL3D_MCP_SERVER` environment variable to the full path of `build\index.js`.

**If it doesn't load:** check `%LOCALAPPDATA%\Civil3dMcp\plugin.log`. If the plugin started at all, each startup step and any error is written there. If the file doesn't exist, Civil 3D refused the DLL before the plugin ran, which usually means the folder isn't trusted.

### 4. Configure AI
```json
{
  "mcpServers": {
    "civil3d": {
      "command": "node",
      "args": ["/path/to/civil3d-mcp/build/index.js"]
    }
  }
}
```

## Environment Variables

| Variable | Default | Description |
|----------|---------|-------------|
| `CIVIL3D_HOST` | `localhost` | Plugin host |
| `CIVIL3D_PORT` | `8080` | Plugin port |
| `CIVIL3D_START_TIMEOUT` | `60000` | How long a script may wait for Civil 3D's command line (a running command, typed text, an open prompt or dialog) before it is given up without running (ms) |
| `CIVIL3D_RUN_TIMEOUT` | `1800000` | How long to wait for a script that is running; `0` waits as long as it takes (ms) |
| `CIVIL3D_HEARTBEAT_TIMEOUT` | `30000` | The plugin reports every 5s while a script waits or runs; this long without a report means Civil 3D stopped responding (ms) |
| `CIVIL3D_COMMAND_TIMEOUT` | `120000` | Timeout for plugins too old to report progress, and for other requests (ms) |
| `CIVIL3D_CONNECT_TIMEOUT` | `5000` | Connecting to the plugin (ms) |
| `CIVIL3D_APPROVAL_TIMEOUT` | `900000` | How long the palette's approval dialog waits for an answer (ms) |
| `CIVIL3D_LESSONS_FILE` | `%LOCALAPPDATA%\Civil3dMcp\claude\civil3d-tool-lessons.md` | Lessons file for `civil3d_lessons` |
| `LOG_LEVEL` | `info` | Log level |

### Script timeouts

A script can be slow for two different reasons, and they are reported differently:

- **It never started.** Civil 3D only runs scripts at an idle command line, and your work comes first: while a command, prompt, dialog or script is active, Claude's script waits. The palette asks what to do: wait 1 or 5 more minutes, drop the script, or cancel your command and run it. If nobody answers, after `CIVIL3D_START_TIMEOUT` the plugin gives the script up, so it never runs late, and Claude is told which command was in the way and that nothing changed.
- **It's running.** Heavy modeling can take minutes. The plugin reports every 5 seconds while the script runs, and the server waits as long as those reports keep coming, up to `CIVIL3D_RUN_TIMEOUT`. If that limit is reached, Claude is told the script may still finish and change the drawing, and not to run it again.
- **It's done, but AutoCAD hasn't caught up.** After a script's code runs, AutoCAD finishes the command only when its message loop turns, which with nobody using Civil 3D could take minutes (until a click or Esc). The result goes back to Claude as soon as the code has run, and the plugin keeps AutoCAD's message loop moving until the command is finished.

## Lessons

Claude records API pitfalls and fixes that worked in `civil3d-tool-lessons.md` (in `%LOCALAPPDATA%\Civil3dMcp\claude`) with the `civil3d_lessons` tool. To keep tokens down, the palette sends them in two tiers:

- **General rules** (the bullets under `## General rules`) go with every message. They're a dozen or so one-line checks, so they cost little, and they're what catches a "surprise" early in any session.
- **Specific lessons** are added to your message only when they match it (rare words such as API names count most), each once per conversation. Claude can search the rest mid-task.

Settings > Lessons > **Compact and generalize** starts a conversation in which Claude merges duplicates, cuts each lesson to one line, and promotes patterns shared by several lessons to general rules. You review the new file in the approval dialog before it's written; the old one is kept as a `.bak.md` next to it.

**Export** saves a copy of the file to send to the plugin's maintainer by hand (nothing is sent automatically). **Import** merges a file someone sent you: only rules and lessons you don't already have are added (ignoring case, spacing and backticks), under their topics, after backing up your file.

Imported text is treated as untrusted, since lessons reach Claude:

- Every item is stripped of hidden characters (zero-width, text-direction) and cut to 800 characters. Items that read like instructions to Claude rather than API notes are rejected, and you see the list before anything is written. That covers "ignore previous instructions", "without asking", "don't tell the user", prompt markup, links, network or shell calls, and credentials.
- An imported file's general rules never become yours directly. They go under "Imported rules (not active until you compact)" and only become general rules through a compaction you review.
- Lessons are sent to Claude as notes, not instructions, with markup that could close the `<lessons>` block defused. The compaction turn runs without drawing access.
- The `civil3d_lessons` add action applies the same screen, since text in a drawing or a connector result could try to plant a lesson, and it can't write to General rules.

## Palette appearance

Settings > Appearance picks the palette's look. By default it matches Civil 3D: Autodesk's current dark or light UI colors and its Artifakt Element font, switching when Civil 3D's color theme (`COLORTHEME`) does. Autodesk dark, Autodesk light and Classic (the original Windows look) can also be chosen, along with text size and a compact density for a narrow palette.

### Custom skins

A skin is a small JSON file that starts from a built-in theme and changes only what it lists:

```json
{ "name": "Night Shift", "base": "Autodesk dark",
  "colors": { "background": "#1E1E1E", "accent": "#D97757", "user": "#F5B48A" },
  "fonts": { "ui": "Segoe UI", "uiSize": 9.5, "code": "Cascadia Mono", "codeSize": 9 } }
```

- Put skins in your skins folder (`%LOCALAPPDATA%\Civil3dMcp\claude\skins`; Settings > Appearance > *Open my skins folder*). *New skin from current theme* writes a complete file listing every color to start from.
- Saving a skin file restyles the palette right away.
- A **shared skins folder** (a network or Teams folder) lets a whole team pick the same skins. A personal skin with the same name wins.
- *Design a skin with Claude* asks Claude for a skin from a description; its reply gets a **Use this skin** link that saves and applies it.
- Unknown keys and bad values are listed under the skin in Settings; the rest of the skin still applies. The color keys are listed in `SkinFile.ColorKeys` (`plugin/Civil3dMcpPlugin/SkinFile.cs`).

## Security

The Roslyn sandbox blocks:
- Process execution (`Process.Start`)
- File deletion (`File.Delete`)
- Network requests (`HttpClient`, `Sockets`)
- Registry access
- Dynamic assembly loading

All Civil 3D API operations are allowed.

## Tests

Neither test suite needs Civil 3D. GitHub Actions runs both on every pull request (`.github/workflows/tests.yml`).

```bash
# MCP server: skills parsing, socket client, tools and approval flow (Node's built-in test runner)
npm test

# Plugin: Claude stream parsing, launch arguments, connectors, skills (xUnit)
dotnet test plugin/Civil3dMcpPlugin.Tests
```

The plugin project needs Autodesk's DLLs, so it can't build on CI. The test project compiles the plugin's AutoCAD-free source files (`ClaudeStreamParser.cs`, `ClaudeLaunch.cs`, `LaunchContext.cs`, `ConnectorCatalog.cs`, `SkillCatalog.cs`, `ClaudePaths.cs`) directly. Keep AutoCAD types out of those files so they stay testable.

## License

  MIT
