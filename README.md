# Installer

`Build\Installer\Escape from Tarkov Alpha Installer.exe` (the launcher): one file, .NET Framework 4.8 (part of
Windows 10/11). Tabs: **NEWS** (`news.json`), **GAME** (install, update, reinstall, verify, play; NA/EU download
location), **SERVER** (install/update the server from GitHub, start it, **CONFIG** window), **LAUNCHER** (update site,
launcher self-update). The look is the game's: Bender font and the project's UI sprites (`Assets/`, cropped from
`Unity/Assets` by `extract_ui_sprites.py`).

## Build

```powershell
powershell -ExecutionPolicy Bypass -File Tools\installer\AlphaInstaller\build_installer.ps1 [-Feed https://<site>/updates.json] [-News https://<site>/news.json] [-Version 1.2] [-LauncherRepo owner/repo] [-LauncherApi <API URL>]
```

Without `-Feed` it takes the game's own feed URL from `Unity\Assets\StreamingAssets\Reconstruction\update_feed.txt`.
`-News` defaults to the feed's `news` field / `news.json` next to `updates.json`. `-Version` defaults to
`version.txt`; `-LauncherRepo` (default `ReplayDEVYT/AlphaInstaller`) and `-LauncherApi` (default `https://api.github.com`; Codeberg:
`https://codeberg.org/api/v1`) are where launcher updates are looked for.
The site can be changed later without a rebuild: `installer.cfg` next to the exe (`feed=<URL>` / `news=<URL>`), or by
the player on the LAUNCHER tab (stored in `HKCU\Software\EFTAlphaReconstruction\Installer`, `Feed`/`News`; wins over
installer.cfg; USE DEFAULT clears it). With "Also use this site for the installed game's UPDATES button" the game's
`StreamingAssets/Reconstruction/update_feed.txt` is pointed at the new site too.

## LAUNCHER tab: self-update

The launcher shows its version (`version.txt`) and the latest published one: the feed's `"launcher"` entry when it
has one (`make_patch.py launcher`), else the latest release of `-LauncherRepo` on `-LauncherApi` (tag = version, release text =
notes, the `.exe` asset, GitHub's digest = checksum). UPDATE downloads it next to the running exe (`.new`), checks
the checksum and that it is a program, renames the running exe to `.old` (Windows allows renaming a running exe, not
overwriting it), moves the new one into its place, starts it with `--updated-from <old version>` and closes; the new
one deletes the `.old`. A launcher in a folder it cannot write to says where to download the update instead.

Publishing a launcher update: raise `version.txt`, build, attach the exe to a new GitHub release of the repository
with the version as tag (e.g. `1.2`). Launchers before 1.1 have no self-update: their players download 1.1 once.

```powershell
python -I Tools\patch\make_patch.py launcher HostSite\versions --github owner/repo         # another repository
python -I Tools\patch\make_patch.py launcher HostSite\versions <exe> --version 1.2 --url <link or ../download/x.exe>
python -I Tools\patch\make_patch.py launcher HostSite\versions --remove                    # back to the built-in repo
```

## SERVER tab: CONFIG

Edits `Files/configs/server.json` (created from `server_base.json` when missing; the previous file is kept as
`server.json.bak`): server address/port/name; the **match client**, i.e. the program that runs the raids
(`matchmaking.gameServerPath`): the installed game (kept in step with the GAME tab's folder on every start), another
exe, or none; its extra arguments (`gameServerArgs`); match mode (auto/dedicated/host), raid address (`matchIp`, empty
= `servers[0].ip`), host public address (`hostPublicIp`), host port and the raid port range (`portStart`-`portEnd`).
Values are checked (addresses, port ranges, server port outside the raid ports, the exe exists). Every other key of
the file stays, in its order. OPEN SERVER.JSON opens the file in Notepad for the rest.

Server 1.4.0 settings that are only in the file (all optional; documented in
`ServerLib/Json/Classes/ServerConfig.Security.cs` and `ServerConfig.Bots.cs`):
- `security.https.enabled` (default false): the server port speaks HTTPS. The certificate is `certs/server.pfx`
  (`pfxPath`, `pfxPassword`), e.g. Let's Encrypt from win-acme exported as .pfx; without one a self-signed certificate is
  made on first start (the game accepts it). The SHA-256 fingerprint is printed at start. Game servers on the same PC
  use a plain listener on 127.0.0.1 (`localHttpPort`, default port + 1). `allowLegacyTls` adds TLS 1.0/1.1, needed only
  by game servers running on another PC. Players then enter `https://` server addresses.
- `security.allowLegacyAidSessions` (default false): accept clients before 0.5.0 (they send the account id as session).
- `security.requireJoinTicket` (default true), `security.allowMatchIpAuth` (default true), `security.sessionIdleDays`
  (7), `security.maxLoginFailures` / `loginLockMinutes`.
- `rankIcons`: name icon per rank (`Owner`/`Admin` 1 = developer, `Moderator` 32 = chat moderator, 256 = emissary).
- `bots`: `maxAlive` (8), `maxPerRaid` (15), `perMap` by location id (`bigmap`, `factory4`, `Woods`, `hvh`).
- `Files/configs/permissions.json` (made from `permissions_base.json`): minimum rank per server command.

## MODS tab (1.5)

Left: the server's mod folder (`<server>/<server.json mods.folder, default Mods>/<guid>/mod.json`; folders starting
with `_` or `.` are ignored) with an enable box per mod, written to `mods_state.json` (`{guid:{enabled,required}}`,
missing = enabled). INSTALL .ZIP takes the zip's shallowest `mod.json` (guid from it, else the folder / zip name),
stages it in `_install_<guid>` and keeps the old copy's `forced.json` and server-side configs; REMOVE asks first. A
running server needs a restart to see changes (the tab says so).

Right: the mod catalog, `mods.json` (feed key `"mods"`, default `../mods/mods.json` next to `versions/`):
`{"format":1,"mods":[{guid,name,version,author,side,notes,page,url,sha256,size}]}`. INSTALL MOD downloads, checks the
SHA-256 and installs like a zip. No catalog (404) or an empty one shows "No mods available yet." Entries:
`make_patch.py mod HostSite\mods <mod.zip> --url <direct link> [--notes "..."] [--page <url>]`, removal
`make_patch.py mod HostSite\mods --remove <guid>`. CLI: `mods-catalog`, `mods-install --guid <g> --dir <server>`.

### 1.6: the mod site in the launcher

While the MODS tab is open the window grows to 1280 x 860 (less on small screens) and shrinks back on the other
tabs. Left: **BROWSE** (the mod site: search, sort Updated / Most voted / Downloads / Newest / Name, icons, score,
installed / update marks, "More mods" pages, the sign-in button) or **ON SERVER** (the list above, with INSTALL .ZIP,
REMOVE, OPEN FOLDER). Right: the selected mod's page. The header has the banner, icon, author, version, tags and
numbers, INSTALL / UPDATE, UPVOTE / DOWNVOTE and OPEN ON SITE. Its tabs:
- **Overview:** description, latest version with its VirusTotal result, required mods, team, details, source link.
- **Versions:** every published version, CLEAN / FLAGGED, changelog, VirusTotal numbers, SHA-256. Any version can be
  installed, going back to an older one included (asks first).
- **Comments:** the thread, with reply, delete (own) and a comment box.
- **Bugs:** open / closed / all, a report with its discussion, a reply box, and REPORT A BUG (title, version,
  description).

Installing checks the SHA-256 as before. It warns when VirusTotal flags the file, and offers to install required mods
the server lacks (from the catalog, else found on the site by their id).

The site address comes from the feed's `"modSite"` (https), `installer.cfg` `modsite=`, `--modsite`, or else the
site the catalog's mod pages are on. Plain http is allowed only for localhost (testing). Without a site API the list
comes from `mods.json` as in 1.5, and comments and votes are not available.

**Sign in** (needed to vote, comment and report bugs): the launcher gets a code from the site, opens `<site>/link`, and
waits while the user approves the code there. The token is stored in `HKCU\Software\EFTAlphaReconstruction\Installer\ModSite`,
encrypted with DPAPI for this Windows user, and only for that site. A token refused by the site (signed out there)
clears it. The site's API is described in `ModSite/README.md`, "Launcher API".

Pictures come only from the mod site itself and GitHub's raw image hosts, at most 8 MB and 16 MP each. They are decoded
by Windows' codecs (WPF), and WebP arrives as PNG from the site. Links from site data open only if they are http(s).
Screenshot: `--screenshot x.png --tab 4 --mod <slug> --mod-tab overview|versions|comments|bugs [--modsite <url>]`.

## SDK tab (1.5)

Installs the Recon Modding SDK (a Unity 5.3.6p6 project) from the feed's `"sdk"` product (same format as the game:
latest, releases with fullLinks, patches; it uses the root mirrors) into a folder of its own (default
`%USERPROFILE%\Games\Recon Modding SDK`). Updates go through SDK patches; Unity's `Library/`, `Temp/`, `obj/`, `Logs/`,
`UserSettings/`, `Build/`, `Screenshots/` and project files are never touched, `Mods/` and `Assets/Content/` (the
modders' work) never removed. Unity 5.3.6p6 is found (uninstall keys, Program Files, `X:\5.3.6p6\Unity\Editor`, ...),
picked by hand, or downloaded: Unity's own **64-bit** installer (revision 8f5aa09cf3e8). OPEN SDK runs
`Unity.exe -force-d3d9 -projectPath <sdk> -reconGameFolder <game>` (the game's shaders are D3D9; the SDK's
ReconSdkLaunchArgs sets its game folder from the argument); install / update refuse while Unity has the project open.
CLI: `sdk-install`, `sdk-update`.

Publishing an SDK release (from the SDK folder itself, so the .meta GUIDs stay):

```powershell
python -I Tools\patch\make_patch.py full <SDK copy> <out> --prefix sdk
python -I Tools\patch\make_patch.py patch <last SDK snapshot, Build\SdkReleases\<id>> <SDK copy> <out>   # updates
python -I Tools\patch\make_patch.py release HostSite\versions <SDK copy> --product sdk --name "SDK 0.6.1" `
    --notes-file <notes> --full <out>\sdk_<id>.zip --full-url NA=<link> --full-url EU=<link> [--patch ... --patch-url ...]
python -I Tools\patch\make_patch.py snapshot <SDK copy> Build\SdkReleases
```

## Update notice and red X (1.5)

Tabs with something newer (game, server, launcher, a catalog mod newer than the installed one, SDK) get an orange dot,
and the status line lists them once after the feed loads. Every control paints through a guarded `Render`: an
exception while painting is logged once (`%TEMP%\EFTAlphaInstaller.log`, "paint failed") and the window is painted
again, instead of WinForms' permanent white box with a red X; the window also repaints on unlock, resume and display
changes, and unhandled UI-thread exceptions are logged instead of ending the launcher.

## Publishing (per release)

```powershell
# game: full zip (first installs) and patch (updates) from the new player build
python -I Tools\patch\make_patch.py full  Build\Player Build\Patches
python -I Tools\patch\make_patch.py patch <last release snapshot> Build\Player Build\Patches
# upload both zips to NA and EU, then:
python -I Tools\patch\make_patch.py release Build\UpdateSite Build\Player --name 0.1.4 --notes "..." `
    --full Build\Patches\game_<id>.zip --full-url NA=<link> --full-url EU=<link> `
    --patch Build\Patches\patch_<a>_to_<b>.zip --patch-url NA=<link> --patch-url EU=<link>
# news
python -I Tools\patch\make_patch.py news Build\UpdateSite --title "..." --text "line 1\nline 2" [--url <link>]
```

Upload `updates.json` and `news.json` to the update site. `--full` with links only reads the local zip for its
checksum and sizes. A release without a full zip is fine: fresh installs take the newest full download and apply the
patches after it.

## The live site: HostSite/

`HostSite/` is what gets uploaded to the website: `versions/updates.json` (the feed; its URL goes into the installer
and the game), `news/news.json` (found through the feed's `"news": "../news/news.json"`), `_headers` (JSON content
type, CORS, no-cache). Game downloads are external links (buzzheavier, NA and EU), not files on the site.

- Full downloads may be **zip or RAR** (WinRAR 7 / RAR5 included): the installer carries 7-Zip 26.01 (`7zip/`,
  `7z.exe` + `7z.dll`, LGPL with the unRAR restriction; `License.txt` is unpacked next to it) and decides by content.
  Personal files in a full download (Replays, logs, BepInEx config, crash folders) are not installed.
- Games installed or updated by the installer get the feed URL in `StreamingAssets/Reconstruction/update_feed.txt`
  when that file names none (Verify ignores that file).
- `real_install_test.py NA|EU <folder>` installs the real published game from HostSite served locally and verifies it.

## Server (GitHub releases)

Packaging: double-click `Package server.bat` (project root) -> `Build\ServerPackage\EFT-Alpha-Server_<date>.zip`,
shown in Explorer, with the `make_patch.py server ... --url <link>` line to run once it is uploaded.
`smoke_server.ps1 <zip>` starts a package on port 6979 and asks it for its info.

Once: `python -I Tools\patch\make_patch.py server Build\UpdateSite --github <owner>/<repo>` (upload `updates.json`).
Each server release: `powershell -ExecutionPolicy Bypass -File Tools\installer\package_server.ps1` makes
`Build\ServerPackage\server_<date>.zip` (self-contained .NET, no runtime needed; no profiles/logs). Attach it to a new
GitHub release of that repository. The installer reads the latest release: tag = version, release text = notes, the
`.zip` asset (one with "server" in its name first), GitHub's SHA-256 digest = checksum. Server updates keep
`profiles/`, `logs/`, `TraderStock.json` and the `Files/configs/*.json` the server writes.

## Test

`python Tools\installer\test_installer.py`: synthetic builds, local NA (dead) / EU hosts with Range support, a stand-in
GitHub API; installs, resume, update, reinstall, verify, server; screenshots in `Build\InstallerTest\shot_*.png`.

Without the window: `--cli launcher-check` / `--cli launcher-update` (self-update), `--screenshot <png> --tab 3`
(LAUNCHER tab) and `--screenshot <png> --server-config` (the CONFIG window). Screenshots save the launcher's settings
to the registry: back up `HKCU\Software\EFTAlphaReconstruction\Installer` first on a player's machine.
