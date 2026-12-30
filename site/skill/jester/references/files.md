# Jester files

Jester keeps its own data in `%AppData%\Jester` (usually `C:\Users\<name>\AppData\Roaming\Jester`). The app itself is the single file `Jester.exe`, wherever the user keeps it.

None of these files holds a date or a time of something the user did. The newest session is the one with the highest `Order`.

## settings.json

Preferences, window bounds and the recent-files list, as indented JSON. Jester reads it when a window opens. It writes it under a second after a change to a Format or View choice, the font, the zoom, the recent files or the window's size, position or maximised state, and again when a window closes. A save keeps every value in the file that this window did not change itself, and joins the recent files of all windows; a file cleared from the list in one window stays out unless it is opened again. An open window does not read the file again, so an edit shows only after a restart, and a value the window changes as well is overwritten. Close every Jester window before editing it.

Each write goes to a temporary `settings.json.<random>.tmp` beside it that then replaces the file, so a crash during a write leaves the previous settings whole.

Key names are case-sensitive and must match exactly. Unknown keys are ignored. A missing or empty file makes Jester start with the defaults below and write a fresh file at the next change or on close. A file with a broken value is copied to `settings.json.unreadable` first; Jester then keeps the values it can read and uses the defaults for the rest, or for all of them when the file is not valid JSON. A file that is there but cannot be opened is left alone: that window runs on the defaults and saves no settings.

```json
{
  "WindowLeft": null,
  "WindowTop": null,
  "WindowWidth": 950,
  "WindowHeight": 640,
  "WindowMaximized": false,
  "FontFamily": "Cascadia Mono",
  "FontSize": 11,
  "Bold": false,
  "Italic": false,
  "Zoom": 1,
  "WordWrap": false,
  "ShowLineNumbers": true,
  "AutoIndent": true,
  "StatusBarVisible": true,
  "RecentFiles": [],
  "OpenFiles": [],
  "ActiveTab": 0
}
```

| Key | Meaning |
| --- | --- |
| `WindowLeft`, `WindowTop` | Window position in device-independent pixels. `null` centres the window. A position off every screen is ignored. |
| `WindowWidth`, `WindowHeight` | Window size; at least 480 by 320. |
| `WindowMaximized` | Start maximised. |
| `FontFamily` | Name of an installed font family, used in every tab and in PDF export. When this PC does not have the font, Jester uses Consolas, and the next write saves `Consolas` in place of the name. A font that comes back later has to be chosen again. |
| `FontSize` | Font size in points, 1 to 512. |
| `Bold`, `Italic` | Font style, used in every tab and for the text in PDF export. |
| `Zoom` | 1 is 100%; kept between 0.2 and 5. |
| `WordWrap` | Format, Word Wrap. |
| `ShowLineNumbers` | View, Line Numbers. |
| `AutoIndent` | Format, Auto Indent: Enter repeats the leading spaces and tabs of the current line. |
| `StatusBarVisible` | View, Status Bar. |
| `RecentFiles` | Full paths for File, Open Recent, newest first, at most 10. |
| `OpenFiles`, `ActiveTab` | The saved files open at the last close. Jester reads them only when the `sessions` folder is missing or holds no session file, neither a `<id>.json` nor a temp file of one, and when it holds sessions of which none could be read while no other Jester window runs; otherwise the session files below decide which tabs open. |

To reset every preference, close Jester and delete `settings.json`.

## sessions\

One session per Jester window, so several windows never overwrite each other:

- `<id>.json`: the window's tabs, in order. A window also has one for each tab whose unsaved text was left out of its session, holding only that tab with the last version of its text that was kept.
- `<id>.lock`: exists while the window of that `<id>.json` runs. Windows deletes it when the window closes, also after a crash.
- `<id>.json.<random>.tmp`: present for a moment while a session is written. A crash or a power cut in that moment can leave it behind, whole or cut off; the next start takes it over as described below.
- `order`: how many session writes there were so far, counted by all windows together. Without it the count goes on from the sessions there are.
- `<id>.json.unreadable`: a session file that could not be read, renamed with its bytes unchanged, so that the next start does not try it again.

A window writes its session about 2 seconds after the last change, at the latest about 12 seconds after the first one while typing goes on, when it closes, and when Windows shuts down. Before those last two writes it looks for files deleted by another program, so a tab without edits whose file is gone, also together with its folder, keeps its text in the session while the drive or share it was on still answers. When a write fails, as on a full disk, the status bar says that unsaved tabs could not be kept, also when it is hidden, and the window tries again about every 10 seconds until a write succeeds. An unsaved text too large to keep is left out and the rest is written; the status bar names its tab, and closing the window asks about that tab alone. The last version of that text that was kept stays in a file of its own, written before the session without it, until a newer version is kept or the tab was answered for and the window closed. On start, a window takes over every session whose window is no longer running, opens their tabs (oldest session first), and deletes those files once its own session, and the file of any tab left out, is written. Of a session and the temp files a cut-off write left beside it, the whole one with the highest `Sequence` is taken over, and when it left a tab out, the unsaved texts only the others hold come back as well, once each, so a text closed just before a crash can come back once; all of them are deleted after the window's first write, never while another window holds that `<id>.lock`. A session file that cannot be read is renamed to `<id>.json.unreadable`, a temp file with nothing whole beside it as well; one with a higher `Format`, or one another program holds open, stays as it is. A session file that may go but cannot be deleted yet is named in `Superseded` and its tabs are not opened a second time. A stored tab whose text cannot be opened stays in the window's session as it was, so it is there at the next start. A saved file that is missing while neither its folder nor its drive or share answers stays in every session and opens again once the drive answers. Once the window is up, one message names every file that could not be opened, given at the start or from the last session, each session file that could not be read, and each text kept that way; a missing file whose drive does not answer is named the first time only. When closing asks about tabs and every question is answered, the session is written once more: a tab saved by a Yes comes back as a saved file, and one answered No comes back without its unsaved text. When that write fails too, the session files that hold only texts answered for are deleted, so a text turned down does not come back; one that also holds a text nobody answered for stays whole. A saved file open in several sessions comes back once. When two sessions hold unsaved edits to the same file, the newest stays on the file and the older edits come back as Untitled tabs.

Each `<id>.json` is compact JSON:

```json
{
  "Format": 1,
  "Order": 57,
  "Sequence": 42,
  "LeftOut": [],
  "Superseded": [],
  "ActiveTab": 0,
  "Tabs": [
    {
      "Path": "C:\\Notes\\todo.txt",
      "Text": null,
      "Caret": 120,
      "CodePage": 65001,
      "Bom": false,
      "Disk": { "Length": 2048 },
      "Hash": "LPJNul+wow4m6DsqxbninhsWHlwfp0JecwQzYpOLmCQ=",
      "IsDirty": false
    }
  ]
}
```

| Key | Meaning |
| --- | --- |
| `Format` | The form of the file; 1 when it is missing. A file with a higher number is from a newer Jester and is left as it is. |
| `Order` | The place of this write among those of all windows: the session with the highest was written last. In the file of a tab left out, the place of the write that held its version before. |
| `SavedUtc` | Only in sessions of an older Jester: when the session was written. They come before every session with an `Order`, and Jester does not write it any more. |
| `Sequence` | The number of the write that made the file; of a session and its temp files the higher one is the newer, also when the clock was set back. Older sessions do not have it. |
| `LeftOut` | The tabs this write left out, each with its `Path` (`null` for an Untitled tab) and `Own`, the `<id>` of the file of its own that holds its last kept version, or `null`. Older sessions do not have it. |
| `Superseded` | The `<id>`s of session files whose texts this session holds or that were answered for, but that could not be deleted yet; a start that reads this session whole does not open their tabs again. Older sessions do not have it. |
| `ActiveTab` | Index into `Tabs` of the selected tab. |
| `Path` | The tab's file, or `null` for an Untitled tab. |
| `Text` | The unsaved text, or `null` for a saved file, which is read from disk on start. |
| `Caret` | Caret position as a character offset. |
| `CodePage`, `Bom` | The tab's encoding: 65001 UTF-8, 1200 UTF-16 LE, 1201 UTF-16 BE, 12000 and 12001 UTF-32, any other number a Windows code page. `Bom` says whether a byte-order mark is written. |
| `Disk` | `Length`, the size of the file when it was last read or saved (for a symbolic link, of the file it leads to), used with `Hash` to flag a file that changed on disk since. Older sessions also hold the time the file had, as `LastWriteUtcTicks`. |
| `Hash` | A hash of the file's bytes when it was last read or saved, so that a change is seen and a file whose time alone changed is not flagged. For a saved file it tells whether the encoding chosen for it still holds. Older sessions do not have it, or only with unsaved edits. |
| `IsDirty` | Written for reference only; Jester derives it from `Text`. |
| `Unreached` | Only on a saved file that was missing while its folder and drive did not answer: kept for a later start, and already named. |

Empty Untitled tabs are not stored.

Never delete or edit a session while its `.lock` file exists. To read unsaved text without starting Jester, this PowerShell command lists the unsaved tabs of every `<id>.json`:

```powershell
Get-ChildItem "$env:APPDATA\Jester\sessions\*.json" | ForEach-Object { (Get-Content $_ -Raw | ConvertFrom-Json).Tabs | Where-Object { $null -ne $_.Text } | Select-Object Path, Text }
```

It does not read `<id>.json.<random>.tmp` or any file ending in `.unreadable`, which after a crash can hold the newest text, so open those as text too.

## crash.log

Jester appends an entry for every unexpected error and keeps running when it can:

```text
(Dispatcher)
<error type, message and stack trace>
```

`Dispatcher` marks an error in the window, which Jester survives after showing a message; `AppDomain` marks one that ended the process. The newest entry is the last. Entries hold no time, and those an older Jester wrote lose theirs at the next start. Deleting the file is safe.
