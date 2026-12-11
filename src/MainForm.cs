// The installer window: NEWS / GAME / SERVER / MODS / SDK / LAUNCHER tabs, status line and progress bar at the bottom.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace EftInstaller
{
    sealed class MainForm : Form, IModHost
    {
        const int W = 1000, H = 640;

        Feed feed;
        string feedError;
        List<TkBlock> news;
        string newsError;
        Settings settings = Settings.Load();

        // running operation
        Job job;
        Thread worker;
        string resultText;
        Color resultColor = Theme.Text;
        bool closeWhenDone;

        readonly TkTab tabNews = new TkTab("News"), tabGame = new TkTab("Game"), tabServer = new TkTab("Server"), tabLauncher = new TkTab("Launcher"),
            tabMods = new TkTab("Mods"), tabSdk = new TkTab("SDK");
        readonly Panel pageNews = Page(), pageGame = Page(), pageServer = Page(), pageLauncher = Page(), pageMods = Page(), pageSdk = Page();
        // by Settings.Tab index (0 news, 1 game, 2 server, 3 launcher, 4 mods, 5 sdk); shown in the order of TabOrder
        TkTab[] tabs;
        Panel[] pages;
        static readonly int[] TabOrder = { 0, 1, 2, 4, 5, 3 };

        // 1.5: MODS tab (the server's Mods folder + the site's catalog)
        ModCatalog catalog;
        readonly TkLabel mFolder = new TkLabel("", 13) { Color = Theme.TextDim };
        readonly TkList modList = new TkList(), catalogList = new TkList();
        readonly TkButton mInstallZip = new TkButton("Install .zip"), mRemove = new TkButton("Remove"), mOpen = new TkButton("Open folder");

        // 1.5: SDK tab (the Recon Modding SDK, its updates, Unity 5.3.6p6)
        readonly TkInput sdkDir = new TkInput();
        readonly TkLabel kInstalled = Value(), kLatest = Value(), kDownload = Value(), kUnity = Value();
        readonly TkLabel kNote = new TkLabel("", 13) { Color = Theme.TextDim, Wrap = true };
        readonly TkFeed sdkNotes = new TkFeed();
        readonly TkButton kBrowse = new TkButton("Browse"), kFindUnity = new TkButton("Find Unity.exe"), kGetUnity = new TkButton("Download Unity"),
            kOpen = new TkButton("Open folder"), kReinstall = new TkButton("Reinstall"), kMain = new TkButton("Install SDK", true);

        bool prompted;
        readonly TkLabel status = new TkLabel("", 15), detail = new TkLabel("", 14) { Align = StringAlignment.Far, Color = Theme.TextDim };
        readonly TkProgress bar = new TkProgress();
        readonly TkButton cancel = new TkButton("Cancel");
        readonly TkControl minimize = new TitleButton(false), close = new TitleButton(true);

        readonly TkFeed newsFeed = new TkFeed();

        readonly TkInput gameDir = new TkInput();
        readonly TkLabel gInstalled = Value(), gLatest = Value(), gDownload = Value(), gSpace = Value();
        readonly List<TkTab> gMirrors = new List<TkTab>();
        readonly Panel gMirrorRow = new Panel { BackColor = Color.Transparent };
        readonly TkCheck desktop = new TkCheck("Create a desktop shortcut");
        readonly TkFeed gameNotes = new TkFeed();
        readonly TkButton gOpen = new TkButton("Open folder"), gVerify = new TkButton("Verify files"),
            gReinstall = new TkButton("Reinstall"), gMain = new TkButton("Install", true), gBrowse = new TkButton("Browse");

        readonly TkInput serverDir = new TkInput();
        readonly TkLabel sInstalled = Value(), sLatest = Value(), sDownload = Value(), sState = Value();
        readonly TkLabel sPorts = new TkLabel("", 14) { Color = Theme.TextDim };
        readonly TkCheck useBundled = new TkCheck("Run raids with the server's bundled game server (recommended)");
        readonly TkCheck useGame = new TkCheck("Run raids with the installed game (sets gameServerPath)");
        readonly TkFeed serverNotes = new TkFeed();
        readonly TkButton sOpen = new TkButton("Open folder"), sConfig = new TkButton("Config"),
            sInstall = new TkButton("Install server"), sStart = new TkButton("Start server", true), sBrowse = new TkButton("Browse");

        LauncherRelease launcher;
        readonly TkInput lFeed = new TkInput(), lNews = new TkInput();
        readonly TkCheck lGameFeed = new TkCheck("Also use this site for the installed game's UPDATES button");
        readonly TkLabel lSiteState = new TkLabel("", 14) { Color = Theme.TextDim, Wrap = true };
        readonly TkButton lDefault = new TkButton("Use default"), lApply = new TkButton("Apply");
        readonly TkLabel lVersion = Value(), lLatest = Value();
        readonly TkFeed launcherNotes = new TkFeed();
        readonly TkButton lCheck = new TkButton("Check again"), lUpdate = new TkButton("Update launcher", true);

        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 50 };
        int refreshTick;

        static Panel Page()
        {
            return new DoubleBufferedPanel { BackColor = Color.Transparent };
        }

        static TkLabel Value()
        {
            return new TkLabel("", 15);
        }

        public MainForm()
        {
            Text = "Escape from Tarkov Alpha - Installer";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Theme.S(W), Theme.S(H));
            BackColor = Theme.Window;
            DoubleBuffered = true;
            Icon = Theme.AppIcon();
            KeyPreview = true;

            tabs = new[] { tabNews, tabGame, tabServer, tabLauncher, tabMods, tabSdk };
            pages = new[] { pageNews, pageGame, pageServer, pageLauncher, pageMods, pageSdk };
            for (int i = 0; i < TabOrder.Length; i++)
            {
                int index = TabOrder[i];
                Controls.Add(tabs[index]);
                Place(tabs[index], 24 + i * 158, 158, 150, 36);
                tabs[index].Click += (s, e) => ShowTab(index);
            }
            foreach (Panel p in pages)
            {
                Controls.Add(p);
                Place(p, 0, 206, W, 352);
            }
            Controls.Add(minimize);
            Controls.Add(close);
            minimize.Click += (s, e) => WindowState = FormWindowState.Minimized;
            close.Click += (s, e) => Close();

            Controls.Add(status);
            Controls.Add(detail);
            Controls.Add(bar);
            Controls.Add(cancel);
            cancel.Visible = false;
            cancel.Click += (s, e) => { if (job != null && job.Cancellable) { job.Cancel = true; job.Status("Cancelling..."); } };

            BuildNews();
            BuildGame();
            BuildServer();
            BuildLauncher();
            BuildMods();
            BuildSdk();
            ShowTab(settings.Tab);
            ApplyLayout();

            timer.Tick += (s, e) => Tick();
            timer.Start();
            MouseDown += DragWindow;
            // 1.5: after Windows was locked, asleep or changed the display, everything is drawn again
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSystemChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnSystemChanged;
        }

        void OnSystemChanged(object sender, EventArgs e)
        {
            try { BeginInvoke((Action)(() => Invalidate(true))); } catch (Exception) { }
        }

        void OnPowerChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            OnSystemChanged(sender, e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSystemChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnSystemChanged;
            base.OnFormClosed(e);
        }

        // ------------------------------------------------------------------ layout helpers

        static void Place(Control c, int x, int y, int w, int h)
        {
            c.SetBounds(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h));
        }

        static TkLabel Caption(Control parent, string text, int x, int y, int w)
        {
            var l = new TkLabel(text.ToUpperInvariant(), 13, true) { Color = Theme.TextDim };
            parent.Controls.Add(l);
            Place(l, x, y, w, 18);
            return l;
        }

        static void InfoLine(Control parent, string key, TkLabel value, int x, int y)
        {
            var k = new TkLabel(key, 15) { Color = Theme.TextDim };
            parent.Controls.Add(k);
            parent.Controls.Add(value);
            Place(k, x, y, 110, 24);
            Place(value, x + 110, y, 386, 24);
        }

        void ShowTab(int index)
        {
            if (index < 0 || index >= tabs.Length) index = 1;
            settings.Tab = index;
            for (int i = 0; i < tabs.Length; i++)
            {
                tabs[i].Selected = i == index;
                pages[i].Visible = i == index;
                tabs[i].Invalidate();
            }
            // 1.6: the MODS tab makes the window bigger
            ApplyLayout();
        }

        void BuildNews()
        {
            pageNews.Controls.Add(newsFeed);
            Place(newsFeed, 24, 8, 952, 338);
            newsFeed.SetBlocks(null, "Loading news...");
        }

        void BuildGame()
        {
            Panel p = pageGame;
            Caption(p, "Install folder", 24, 8, 300);
            p.Controls.Add(gameDir);
            Place(gameDir, 24, 30, 380, 38);
            gameDir.Text = settings.GameDir;
            gameDir.Box.TextChanged += (s, e) => { settings.GameDir = gameDir.Text.Trim(); RefreshState(); };
            p.Controls.Add(gBrowse);
            Place(gBrowse, 412, 30, 108, 38);
            gBrowse.Click += (s, e) => Browse(gameDir, "Folder to install Escape from Tarkov Alpha in");

            InfoLine(p, "Installed", gInstalled, 24, 82);
            InfoLine(p, "Latest", gLatest, 24, 106);
            InfoLine(p, "Download", gDownload, 24, 130);
            InfoLine(p, "Disk space", gSpace, 24, 154);

            Caption(p, "Download from", 24, 188, 300);
            p.Controls.Add(gMirrorRow);
            Place(gMirrorRow, 24, 210, 496, 32);
            p.Controls.Add(desktop);
            Place(desktop, 24, 254, 400, 26);
            desktop.Checked = settings.Desktop;
            desktop.CheckedChanged += (s, e) => settings.Desktop = desktop.Checked;

            Caption(p, "What's new", 544, 8, 300);
            p.Controls.Add(gameNotes);
            Place(gameNotes, 544, 30, 432, 254);

            foreach (TkButton b in new[] { gOpen, gVerify, gReinstall, gMain }) p.Controls.Add(b);
            Place(gOpen, 24, 298, 150, 44);
            Place(gVerify, 184, 298, 150, 44);
            Place(gReinstall, 544, 298, 140, 44);
            Place(gMain, 696, 298, 280, 44);
            gOpen.Click += (s, e) => OpenFolder(settings.GameDir);
            gVerify.Click += (s, e) => Run("Verify", j => VerifyResult(Ops.VerifyGame(settings.GameDir, j)));
            gReinstall.Click += (s, e) => Run("Reinstall", j => { Ops.InstallGame(feed, CurrentMirror, settings.GameDir, j); Ops.GameShortcuts(settings.GameDir, settings.Desktop, j); }, "The game was reinstalled.");
            gMain.Click += (s, e) => GameMain();
        }

        void BuildServer()
        {
            Panel p = pageServer;
            Caption(p, "Server folder", 24, 8, 300);
            p.Controls.Add(serverDir);
            Place(serverDir, 24, 30, 380, 38);
            serverDir.Text = settings.ServerDir;
            serverDir.Box.TextChanged += (s, e) => { settings.ServerDir = serverDir.Text.Trim(); RefreshState(); };
            p.Controls.Add(sBrowse);
            Place(sBrowse, 412, 30, 108, 38);
            sBrowse.Click += (s, e) => Browse(serverDir, "Folder to install the server in");

            InfoLine(p, "Installed", sInstalled, 24, 82);
            InfoLine(p, "Latest", sLatest, 24, 106);
            InfoLine(p, "Download", sDownload, 24, 130);
            InfoLine(p, "Status", sState, 24, 154);
            p.Controls.Add(sPorts);
            Place(sPorts, 24, 178, 496, 22);

            // raid servers: the bundled stripped game server (default) or the installed game; one at most
            p.Controls.Add(useBundled);
            Place(useBundled, 24, 208, 496, 26);
            p.Controls.Add(useGame);
            Place(useGame, 24, 238, 496, 26);
            if (settings.UseBundled) settings.UseGame = false;
            useBundled.Checked = settings.UseBundled;
            useGame.Checked = settings.UseGame;
            useBundled.CheckedChanged += (s, e) =>
            {
                settings.UseBundled = useBundled.Checked;
                if (useBundled.Checked) useGame.Checked = false;
            };
            useGame.CheckedChanged += (s, e) =>
            {
                settings.UseGame = useGame.Checked;
                if (useGame.Checked) useBundled.Checked = false;
            };

            Caption(p, "Hosting", 544, 8, 300);
            p.Controls.Add(serverNotes);
            Place(serverNotes, 544, 30, 432, 254);

            foreach (TkButton b in new[] { sOpen, sConfig, sInstall, sStart }) p.Controls.Add(b);
            Place(sOpen, 24, 298, 150, 44);
            Place(sConfig, 184, 298, 150, 44);
            Place(sInstall, 544, 298, 190, 44);
            Place(sStart, 746, 298, 230, 44);
            sOpen.Click += (s, e) => OpenFolder(settings.ServerDir);
            sConfig.Click += (s, e) => ServerConfig();
            sInstall.Click += (s, e) => Run("Server", j =>
            {
                Ops.InstallServer(feed, settings.ServerDir, settings.GameDir, settings.UseBundled, settings.UseGame, j);
                Ops.ServerShortcut(settings.ServerDir, j);
            }, "The server is installed. Press START SERVER to run it.");
            sStart.Click += (s, e) =>
            {
                try
                {
                    Ops.EnsureServerConfig(settings.ServerDir, Ops.RaidClient(settings.ServerDir, settings.GameDir, settings.UseBundled, settings.UseGame), new Job());
                    // first start: open the server's ports in Windows Firewall (asks once for administrator rights)
                    string firewall = Firewall.FirstStart(settings.ServerDir);
                    Ops.StartServer(settings.ServerDir);
                    Result("Server started in its own window. Type exit there to stop it." + (firewall != null ? " " + firewall : ""), Theme.Good);
                }
                catch (Exception ex)
                {
                    Result(ex.Message, Theme.Bad);
                }
            };
        }

        void Browse(TkInput input, string description)
        {
            using (var dialog = new FolderBrowserDialog { Description = description, ShowNewFolderButton = true })
            {
                string current = input.Text.Trim();
                while (!string.IsNullOrEmpty(current) && !Directory.Exists(current)) current = Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(current)) dialog.SelectedPath = current;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string chosen = dialog.SelectedPath;
                // an empty or foreign folder gets its own subfolder, so the game never spreads over e.g. D:\
                bool isGame = input == gameDir, isSdk = input == sdkDir;
                string marker = isSdk ? "release_manifest.json" : isGame ? Ops.GameExe : Ops.ServerExe;
                bool sdkProject = isSdk && Directory.Exists(Path.Combine(chosen, "ProjectSettings"));
                if (!File.Exists(Path.Combine(chosen, marker)) && !sdkProject && Directory.EnumerateFileSystemEntries(chosen).Any())
                    chosen = Path.Combine(chosen, isSdk ? "Recon Modding SDK" : isGame ? "Escape from Tarkov Alpha" : "Escape from Tarkov Alpha Server");
                input.Text = chosen;
            }
        }

        static void OpenFolder(string folder)
        {
            if (Directory.Exists(folder)) Process.Start("explorer.exe", "\"" + folder + "\"");
        }

        /// <summary>SERVER > CONFIG: address/port, match client, matchmaking (ServerConfigForm).</summary>
        void ServerConfig()
        {
            try
            {
                Ops.EnsureServerConfig(settings.ServerDir, Ops.RaidClient(settings.ServerDir, settings.GameDir, settings.UseBundled, settings.UseGame), new Job());
                using (var dialog = new ServerConfigForm(settings.ServerDir, settings.GameDir, settings.UseGame, settings.UseBundled))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    // the installed game as match client is kept up to date on every start (EnsureServerConfig)
                    useBundled.Checked = dialog.UseBundledServer;
                    useGame.Checked = dialog.UseInstalledGame;
                    settings.Save();
                    Result(Ops.ServerRunning(settings.ServerDir) ? "Server config saved. Restart the server to use it." : "Server config saved.", Theme.Good);
                    RefreshState();
                }
            }
            catch (Exception ex)
            {
                Result(ex.Message, Theme.Bad);
            }
        }

        // ------------------------------------------------------------------ LAUNCHER tab

        void BuildLauncher()
        {
            Panel p = pageLauncher;
            Caption(p, "Update site (updates.json)", 24, 8, 496);
            p.Controls.Add(lFeed);
            Place(lFeed, 24, 30, 496, 38);
            lFeed.Text = Config.Feed;
            Caption(p, "News (news.json, empty = the update site's)", 24, 78, 496);
            p.Controls.Add(lNews);
            Place(lNews, 24, 100, 496, 38);
            lNews.Text = Config.News;
            p.Controls.Add(lGameFeed);
            Place(lGameFeed, 24, 148, 496, 26);
            lGameFeed.Checked = settings.GameFeed;
            lGameFeed.CheckedChanged += (s, e) => settings.GameFeed = lGameFeed.Checked;
            p.Controls.Add(lSiteState);
            Place(lSiteState, 24, 184, 496, 100);

            Caption(p, "Launcher", 544, 8, 300);
            var kv = new TkLabel("Installed", 15) { Color = Theme.TextDim };
            var kl = new TkLabel("Latest", 15) { Color = Theme.TextDim };
            foreach (Control c in new Control[] { kv, kl, lVersion, lLatest }) p.Controls.Add(c);
            Place(kv, 544, 30, 100, 24);
            Place(lVersion, 644, 30, 332, 24);
            Place(kl, 544, 54, 100, 24);
            Place(lLatest, 644, 54, 332, 24);
            p.Controls.Add(launcherNotes);
            Place(launcherNotes, 544, 86, 432, 198);
            launcherNotes.SetBlocks(null, "Checking for launcher updates...");

            foreach (TkButton b in new[] { lDefault, lApply, lCheck, lUpdate }) p.Controls.Add(b);
            Place(lDefault, 24, 298, 150, 44);
            Place(lApply, 370, 298, 150, 44);
            Place(lCheck, 544, 298, 150, 44);
            Place(lUpdate, 704, 298, 272, 44);
            lDefault.Click += (s, e) => { lFeed.Text = Config.DefaultFeed; lNews.Text = Config.DefaultNews; ApplySite(); };
            lApply.Click += (s, e) => ApplySite();
            lCheck.Click += (s, e) => { launcher = null; RefreshState(); LoadFeedAsync(); };
            lUpdate.Click += (s, e) => UpdateLauncher();
        }

        /// <summary>Takes the typed site, remembers it (registry; the launcher's default when it equals the default),
        /// optionally points the installed game at it, reloads feed, news and launcher info.</summary>
        void ApplySite()
        {
            string f = lFeed.Text.Trim(), n = lNews.Text.Trim();
            Uri uri;
            if (f.Length > 0 && !(Uri.TryCreate(f, UriKind.Absolute, out uri) && (uri.Scheme == "http" || uri.Scheme == "https" || uri.IsFile)))
            {
                Result("The update site must be a full address (https://.../updates.json).", Theme.Bad);
                return;
            }
            if (n.Length > 0 && !(Uri.TryCreate(n, UriKind.Absolute, out uri) && (uri.Scheme == "http" || uri.Scheme == "https" || uri.IsFile)))
            {
                Result("The news address must be a full address (https://.../news.json), or empty.", Theme.Bad);
                return;
            }
            if (f.Length == 0) { f = Config.DefaultFeed; lFeed.Text = f; }
            bool isDefault = f == Config.DefaultFeed && n == (Config.DefaultNews ?? "");
            settings.Feed = isDefault ? "" : f;
            settings.News = isDefault ? "" : n;
            settings.Save();
            Config.Feed = f;
            Config.News = n;
            Program.Log("update site: " + f + (n.Length > 0 ? ", news " + n : "") + (isDefault ? " (default)" : ""));
            if (settings.GameFeed && Manifest.Read(settings.GameDir) != null)
                Archive.SetGameFeed(settings.GameDir, f, new Job { Log = Program.Log }, true);
            feed = null;
            feedError = null;
            launcher = null;
            newsFeed.SetBlocks(null, "Loading news...");
            Result("Update site set. Loading...", Theme.Text);
            RefreshState();
            LoadFeedAsync();
        }

        void UpdateLauncher()
        {
            LauncherRelease r = launcher;
            if (!Launcher.IsNewer(r)) return;
            string exe = null;
            Run("Launcher", j => { exe = Launcher.Update(r, j); }, null);
            // Run finishes on the UI thread (Finished): start the new launcher there
            pendingRestart = () =>
            {
                if (exe == null) return;
                try
                {
                    settings.Save();
                    Process.Start(new ProcessStartInfo(exe, "--updated-from \"" + Config.Version + "\"") { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false });
                    Close();
                }
                catch (Exception ex)
                {
                    Result("The launcher was updated. Start it again: " + ex.Message, Theme.Good);
                }
            };
        }

        Action pendingRestart;

        /// <summary>1.5: run on the UI thread when the running operation finished (after its result).</summary>
        Action pendingDone;

        public void ShowUpdated(string from)
        {
            settings.Tab = 3;
            ShowTab(3);
            Result("The launcher was updated from " + from + " to " + Config.Version + ".", Theme.Good);
        }

        void RefreshLauncher(bool busy)
        {
            lVersion.Set(Config.Version, Theme.Text);
            if (launcher == null)
            {
                lLatest.Set("checking...", Theme.TextDim);
                lUpdate.Enabled = false;
            }
            else if (launcher.Error != null)
            {
                lLatest.Set(launcher.Error, Theme.Bad);
                launcherNotes.SetBlocks(null, "Launcher updates are looked for at " + (launcher.Source ?? "-") + ".");
                lUpdate.Enabled = false;
            }
            else
            {
                bool newer = Launcher.IsNewer(launcher);
                bool older = !newer && Launcher.Compare(launcher.Version, Config.Version) < 0;
                lLatest.Set((launcher.Name ?? launcher.Version) + (string.IsNullOrEmpty(launcher.Date) ? "" : "   " + launcher.Date) + (newer ? "" : older ? "  (older than yours)" : "  (you have it)"), newer ? Theme.Text : Theme.Good);
                lVersion.Set(Config.Version + (newer ? "  (update available)" : "  (up to date)"), newer ? Theme.Text : Theme.Good);
                var blocks = new List<TkBlock>();
                if (!string.IsNullOrEmpty(launcher.Notes) || newer)
                    blocks.Add(new TkBlock { Title = "Launcher " + (launcher.Name ?? launcher.Version), Date = launcher.Date, Body = string.IsNullOrEmpty(launcher.Notes) ? "No notes." : launcher.Notes });
                launcherNotes.SetBlocks(blocks, "No launcher notes. Updates come from " + launcher.Source + ".");
                lUpdate.Enabled = !busy && newer;
                lUpdate.Text = newer ? "Update to " + (launcher.Name ?? launcher.Version) : "Update launcher";
            }
            lCheck.Enabled = !busy;
            lApply.Enabled = lDefault.Enabled = !busy;
            lFeed.Enabled = lNews.Enabled = !busy;
            string site = feed != null ? "Connected: latest game " + feed.NameOf(feed.Latest) + (feed.Server != null ? ", server " + (feed.Server.Name ?? feed.Server.Version ?? "-") : "") + "."
                : feedError != null ? feedError : "Loading " + Config.Feed + "...";
            bool custom = !string.IsNullOrEmpty(settings.Feed);
            lSiteState.Set(site + (custom ? "\nYour own site (USE DEFAULT goes back to " + Config.DefaultFeed + ")." : "\nThe launcher's default site."), feed != null ? Theme.TextDim : feedError != null ? Theme.Bad : Theme.TextDim);
        }

        Mirror CurrentMirror { get { return feed != null ? feed.MirrorById(settings.Mirror) : null; } }

        void BuildMirrors(Panel row, List<TkTab> list)
        {
            foreach (TkTab t in list) { row.Controls.Remove(t); t.Dispose(); }
            list.Clear();
            if (feed == null) return;
            int x = 0;
            foreach (Mirror m in feed.Mirrors)
            {
                Mirror mirror = m;
                var t = new TkTab(m.Name ?? m.Id);
                row.Controls.Add(t);
                t.SetBounds(Theme.S(x), 0, Theme.S(160), row.Height);
                t.Click += (s, e) => { settings.Mirror = mirror.Id; RefreshState(); };
                list.Add(t);
                x += 168;
            }
        }

        // ------------------------------------------------------------------ MODS tab (1.5; 1.6: the mod site)

        // 1.6 (user: "auto resize it if the tab is open"): while the MODS tab is shown the window is this big (smaller
        // screens: what fits), the other tabs keep the 1000 x 640 window.
        int BigW = 1280, BigH = 860;
        int curW, curH;

        List<ServerMod> serverMods = new List<ServerMod>();
        ModApi modApi;
        ModView modView;
        bool modsServerView;
        List<SiteMod> browse = new List<SiteMod>();
        int browsePage, browsePages, browseTotal, browseSeq, searchTick = -1;
        bool browseLoading, apiProblemShown;
        string browseError;
        static readonly string[] SortKeys = { "updated", "top", "downloads", "new", "name" };
        static readonly string[] SortNames = { "Updated", "Most voted", "Downloads", "Newest", "Name" };
        int sortIndex;

        string ModsDir { get { return Mods.Folder(settings.ServerDir); } }

        bool ServerInstalled { get { return Ops.ServerVersion(settings.ServerDir) != null; } }

        // IModHost (the mod page)
        public ModApi Api { get { return modApi; } }
        public bool Busy { get { return job != null; } }
        public bool ServerReady { get { return ServerInstalled; } }

        public ServerMod Installed(string guid)
        {
            return guid == null ? null : serverMods.FirstOrDefault(m => string.Equals(m.Guid, guid, StringComparison.OrdinalIgnoreCase));
        }

        public void Report(string text, Color color)
        {
            if (job == null) Result(text, color);
        }

        /// <summary>Places the window's parts for the small (1000 x 640) or the big (MODS tab) size; the window keeps its centre.</summary>
        void ApplyLayout()
        {
            bool big = settings.Tab == 4;
            int w = big ? BigW : W, h = big ? BigH : H;
            if (w == curW && h == curH) return;
            bool shown = Visible && curW > 0 && Left > -10000;
            Point centre = new Point(Left + Width / 2, Top + Height / 2);
            curW = w;
            curH = h;
            SuspendLayout();
            ClientSize = new Size(Theme.S(w), Theme.S(h));
            Place(minimize, w - 76, 0, 38, 32);
            Place(close, w - 38, 0, 38, 32);
            foreach (Panel p in pages) Place(p, 0, 206, W, 352);
            Place(pageMods, 0, 206, BigW, BigH - 206 - 88);
            Place(status, 24, h - 74, w - 360, 22);
            Place(detail, w - 440, h - 74, 416, 22);
            Place(bar, 24, h - 46, job != null ? w - 170 : w - 48, 26);
            Place(cancel, w - 134, h - 48, 110, 30);
            ResumeLayout();
            if (shown)
            {
                Rectangle area = Screen.FromPoint(centre).WorkingArea;
                int x = Math.Max(area.Left, Math.Min(area.Right - Width, centre.X - Width / 2));
                int y = Math.Max(area.Top, Math.Min(area.Bottom - Height, centre.Y - Height / 2));
                Location = new Point(x, y);
            }
            Invalidate(true);
        }

        readonly TkTab mBrowse = new TkTab("Browse"), mServer = new TkTab("On server");
        readonly TkInput mSearch = new TkInput();
        readonly TkButton mSort = new TkButton("Sort: Updated"), mAccount = new TkButton("Sign in");

        void BuildMods()
        {
            // the big size, as far as the screen allows
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            BigW = Math.Max(W, Math.Min(BigW, (int)(area.Width / Theme.Scale) - 16));
            BigH = Math.Max(H, Math.Min(BigH, (int)(area.Height / Theme.Scale) - 16));
            int ph = BigH - 206 - 88;
            Panel p = pageMods;

            p.Controls.Add(mBrowse);
            p.Controls.Add(mServer);
            Place(mBrowse, 24, 8, 206, 34);
            Place(mServer, 238, 8, 206, 34);
            mBrowse.Click += (s, e) => { modsServerView = false; RefreshMods(job != null); };
            mServer.Click += (s, e) => { modsServerView = true; RefreshMods(job != null); };

            // browse (the mod site)
            p.Controls.Add(mSearch);
            p.Controls.Add(mSort);
            p.Controls.Add(catalogList);
            p.Controls.Add(mAccount);
            Place(mSearch, 24, 52, 270, 38);
            Place(mSort, 302, 52, 142, 38);
            Place(catalogList, 24, 98, 420, ph - 98 - 56);
            Place(mAccount, 24, ph - 48, 420, 44);
            mSearch.Box.TextChanged += (s, e) => searchTick = refreshTick;
            mSearch.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; searchTick = -1; LoadBrowse(false); } };
            mSort.Click += (s, e) =>
            {
                sortIndex = (sortIndex + 1) % SortKeys.Length;
                mSort.Text = "Sort: " + SortNames[sortIndex];
                LoadBrowse(false);
            };
            mAccount.Click += (s, e) => AccountClicked();
            catalogList.SelectedChanged += (s, e) => BrowseSelected();

            // the server's mods
            p.Controls.Add(mFolder);
            p.Controls.Add(modList);
            Place(mFolder, 24, 52, 420, 20);
            Place(modList, 24, 76, 420, ph - 76 - 56);
            foreach (TkButton b in new[] { mInstallZip, mRemove, mOpen }) p.Controls.Add(b);
            Place(mInstallZip, 24, ph - 48, 136, 44);
            Place(mRemove, 166, ph - 48, 120, 44);
            Place(mOpen, 292, ph - 48, 152, 44);

            modView = new ModView(this, BigW - 460 - 24, ph - 8);
            p.Controls.Add(modView);
            Place(modView, 460, 8, BigW - 460 - 24, ph - 8);

            modList.CheckClicked += index =>
            {
                if (job != null || index < 0 || index >= serverMods.Count) return;
                ServerMod mod = serverMods[index];
                try
                {
                    Mods.SetEnabled(ModsDir, mod.Guid, !mod.Enabled);
                    Result(mod.Name + (mod.Enabled ? " is off." : " is on.") + RestartHint(), Theme.Good);
                }
                catch (Exception ex)
                {
                    Result("Could not change " + mod.Name + ": " + ex.Message, Theme.Bad);
                }
                RefreshState();
            };
            modList.SelectedChanged += (s, e) => ServerModSelected();
            mInstallZip.Click += (s, e) =>
            {
                using (var dialog = new OpenFileDialog { Title = "Mod to install on the server", Filter = "Mod (*.zip)|*.zip", CheckFileExists = true })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    string zip = dialog.FileName, dir = ModsDir, hint = RestartHint();
                    string guid = null;
                    pendingDone = () => { if (guid != null) Result("Installed the mod " + guid + "." + hint, Theme.Good); };
                    Run("Mod", j => { guid = Mods.InstallZip(zip, dir, j); }, null);
                }
            };
            mRemove.Click += (s, e) =>
            {
                TkRow row = modList.SelectedRow;
                if (row == null || job != null) return;
                if (MessageBox.Show(this, "Remove the mod " + row.Title + " from the server?\n\n" + Path.Combine(ModsDir, row.Key), "Remove mod",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                try
                {
                    Mods.Remove(ModsDir, row.Key);
                    Result("Removed the mod " + row.Title + "." + RestartHint(), Theme.Good);
                }
                catch (Exception ex)
                {
                    Result("Could not remove " + row.Title + ": " + ex.Message, Theme.Bad);
                }
                RefreshState();
            };
            mOpen.Click += (s, e) =>
            {
                try { Directory.CreateDirectory(ModsDir); } catch (Exception) { }
                OpenFolder(ModsDir);
            };
            catalogList.SetRows(null, "Loading the mods...");
            // pictures arrive on a background thread: the list and the page are drawn again
            ModImages.OnLoaded(() =>
            {
                try { BeginInvoke((Action)(() => { RefreshMods(job != null); modView.Invalidate(true); })); }
                catch (InvalidOperationException) { }
            });
        }

        string RestartHint()
        {
            return Ops.ServerRunning(settings.ServerDir) ? " Restart the server to load mod changes." : "";
        }

        /// <summary>After the feed and the catalog loaded: the mod site's API (feed "modSite", installer.cfg modsite=, else
        /// the site the catalog's mod pages are on), then the first page of mods.</summary>
        void SetupModSite()
        {
            string site = Config.ModSiteFor(feed, catalog);
            if (modApi == null ? site != null : modApi.Base != site)
            {
                modApi = site != null ? new ModApi(site) : null;
                apiProblemShown = false;
                if (modApi != null)
                {
                    ModImages.SiteHost = modApi.Host;
                    ModApi api = modApi;
                    api.SignedOut += () =>
                    {
                        try { BeginInvoke((Action)(() => { Result("The launcher was signed out of the mod site. Sign in again to vote and comment.", Theme.Notify); RefreshMods(job != null); })); }
                        catch (InvalidOperationException) { }
                    };
                    if (api.SignedIn)
                        new Thread(() =>
                        {
                            try { api.Me(); } catch (Exception) { }
                            try { BeginInvoke((Action)(() => RefreshMods(job != null))); } catch (InvalidOperationException) { }
                        }) { IsBackground = true }.Start();
                }
                Program.Log("mod site: " + (site ?? "none (catalog only)"));
            }
            LoadBrowse(false);
        }

        void LoadBrowse(bool append)
        {
            int seq = ++browseSeq;
            string search = mSearch.Text.Trim();
            if (modApi == null)
            {
                // no API: the catalog (mods.json), searched and sorted here
                browse = catalog == null ? new List<SiteMod>() : catalog.Mods
                    .Where(c => search.Length == 0 || (c.Name ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
                        || (c.Guid ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 || (c.Author ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
                    .Select(ModApi.FromCatalogMod).ToList();
                if (SortKeys[sortIndex] == "updated" || SortKeys[sortIndex] == "new") browse = browse.OrderByDescending(m => m.FromCatalog.Date ?? "").ToList();
                browsePage = browsePages = 1;
                browseTotal = browse.Count;
                browseError = catalog != null ? catalog.Error : null;
                browseLoading = false;
                RefreshMods(job != null);
                return;
            }
            ModApi api = modApi;
            int page = append ? browsePage + 1 : 1;
            string sort = SortKeys[sortIndex];
            browseLoading = true;
            if (!append) browseError = null;
            RefreshMods(job != null);
            new Thread(() =>
            {
                SitePage result = null;
                Exception error = null;
                try { result = api.List(search, sort, "all", "", page); }
                catch (Exception ex) { error = ex; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (seq != browseSeq) return;
                        browseLoading = false;
                        if (error != null)
                        {
                            browseError = "The mod site is not reachable: " + error.Message;
                            if (!append && catalog != null && catalog.Mods.Count > 0)
                            {
                                // the list still comes from the catalog; pages, comments and votes need the site
                                browse = catalog.Mods.Select(ModApi.FromCatalogMod).ToList();
                                browsePage = browsePages = 1;
                                browseTotal = browse.Count;
                                browseError = null;
                                if (!apiProblemShown) Result("The mod site (" + api.Host + ") did not answer: " + error.Message + " Showing the mod list only.", Theme.Notify);
                                apiProblemShown = true;
                            }
                        }
                        else
                        {
                            if (append) browse.AddRange(result.Mods.Where(m => !browse.Any(b => b.Slug == m.Slug)));
                            else browse = result.Mods;
                            browsePage = result.Page;
                            browsePages = result.Pages;
                            browseTotal = result.Total;
                        }
                        RefreshMods(job != null);
                    }));
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }

        static string RowKey(SiteMod m)
        {
            return m.Slug ?? ("guid:" + m.Guid);
        }

        void BrowseSelected()
        {
            TkRow row = catalogList.SelectedRow;
            if (row == null) return;
            if (row.Key == "__more")
            {
                if (!browseLoading) LoadBrowse(true);
                return;
            }
            SiteMod m = browse.FirstOrDefault(x => RowKey(x) == row.Key);
            if (m != null && (modView.Mod == null || RowKey(modView.Mod) != row.Key)) modView.Show(m);
        }

        /// <summary>A mod of the server picked: its page from the site when it is there, else what its mod.json says.</summary>
        void ServerModSelected()
        {
            TkRow row = modList.SelectedRow;
            if (row == null || !modsServerView) return;
            ServerMod have = Installed(row.Key);
            if (have == null) return;
            if (modView.Mod != null && string.Equals(modView.Mod.Guid, have.Guid, StringComparison.OrdinalIgnoreCase)) return;
            SiteMod known = browse.FirstOrDefault(b => string.Equals(b.Guid, have.Guid, StringComparison.OrdinalIgnoreCase));
            if (known != null) { modView.Show(known); return; }
            CatalogMod c = catalog != null ? catalog.Find(have.Guid) : null;
            var local = c != null ? ModApi.FromCatalogMod(c) : new SiteMod
            {
                Guid = have.Guid, Name = have.Name, Author = have.Author, Side = have.Side, Version = have.Version, Detailed = true,
                Description = (string.IsNullOrEmpty(have.Description) ? "" : have.Description + "\n\n") + "This mod is not on the mod site: it was installed from a .zip.",
                FromCatalog = new CatalogMod { Guid = have.Guid, Name = have.Name },
            };
            modView.Show(local);
            if (modApi == null) return;
            // look it up on the site by its id
            ModApi api = modApi;
            string guid = have.Guid;
            new Thread(() =>
            {
                SiteMod found = null;
                try
                {
                    SiteMod hit = api.List(guid, "name", "all", "", 1).Mods.FirstOrDefault(m => string.Equals(m.Guid, guid, StringComparison.OrdinalIgnoreCase));
                    if (hit != null) found = api.Mod(hit.Slug);
                }
                catch (Exception) { }
                if (found == null) return;
                try { BeginInvoke((Action)(() => { if (modView.Mod != null && string.Equals(modView.Mod.Guid, guid, StringComparison.OrdinalIgnoreCase)) modView.Show(found); })); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }

        void AccountClicked()
        {
            if (modApi == null) return;
            if (!modApi.SignedIn) { EnsureSignedIn(); return; }
            string name = modApi.User != null ? modApi.User.Name : "";
            if (MessageBox.Show(this, "Sign " + name + " out of the mod site in this launcher?", "Sign out", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            ModApi api = modApi;
            new Thread(() =>
            {
                api.SignOut();
                try { BeginInvoke((Action)(() => { Result("Signed out of the mod site.", Theme.Good); modView.Reload(); RefreshMods(job != null); })); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }

        public bool EnsureSignedIn()
        {
            if (modApi == null)
            {
                Result("This update site has no mod site to sign in to.", Theme.Bad);
                return false;
            }
            if (modApi.SignedIn) return true;
            using (var dialog = new SignInDialog(modApi))
            {
                bool ok = dialog.ShowDialog(this) == DialogResult.OK && modApi.SignedIn;
                if (ok)
                {
                    Result("Signed in to the mod site as " + modApi.User.Name + ".", Theme.Good);
                    modView.Reload();
                }
                RefreshMods(job != null);
                return ok;
            }
        }

        /// <summary>Installs a version of a mod on the server, with the mods it needs when the user wants them.</summary>
        public void Install(SiteMod mod, SiteVersion v)
        {
            if (job != null || mod == null || v == null || !ServerInstalled) return;
            if (string.IsNullOrEmpty(v.Download)) { Result("This version has no download.", Theme.Bad); return; }
            ServerMod have = Installed(mod.Guid);
            if (have != null && !string.IsNullOrEmpty(have.Version) && Launcher.Compare(v.Version ?? "0", have.Version) < 0
                && MessageBox.Show(this, "Replace " + mod.Name + " " + have.Version + " on the server with the older version " + v.Version + "?", "Older version",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (v.Scanned && v.VtMalicious > 0
                && MessageBox.Show(this, "VirusTotal: " + v.VtSummary + ".\n\nA moderator of the mod site let this file through anyway. Install it?", "VirusTotal warning",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var missing = v.Dependencies.Where(g => Installed(g) == null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            bool withDeps = false;
            if (missing.Count > 0)
            {
                DialogResult answer = MessageBox.Show(this, mod.Name + " " + v.Version + " needs these mods, which are not on the server:\n\n" + string.Join("\n", missing)
                    + "\n\nInstall them too (their newest versions from the mod site)?", "Required mods", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel) return;
                withDeps = answer == DialogResult.Yes;
            }
            string dir = ModsDir, hint = RestartHint();
            ModApi api = modApi;
            ModCatalog cat = catalog;
            CatalogMod target = ModApi.ToCatalog(mod, v);
            Run("Mod", j =>
            {
                if (withDeps) foreach (string guid in missing) InstallRequired(api, cat, guid, dir, j);
                Mods.InstallFromCatalog(target, dir, j);
            }, "Installed " + mod.Name + " " + v.Version + (withDeps ? " and the mods it needs" : "") + "." + hint);
        }

        static void InstallRequired(ModApi api, ModCatalog cat, string guid, string dir, Job j)
        {
            CatalogMod c = cat != null ? cat.Find(guid) : null;
            if (c == null && api != null)
            {
                SiteMod hit = api.List(guid, "name", "all", "", 1).Mods.FirstOrDefault(m => string.Equals(m.Guid, guid, StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                {
                    SiteMod d = api.Mod(hit.Slug);
                    if (d.Latest != null) c = ModApi.ToCatalog(d, d.Latest);
                }
            }
            if (c == null) throw new Exception("The required mod " + guid + " is not on the mod site. Install it from a .zip first.");
            Mods.InstallFromCatalog(c, dir, j);
        }

        void RefreshMods(bool busy)
        {
            bool server = ServerInstalled;
            string dir = ModsDir;
            mFolder.Set(server ? dir : "Install the server first (SERVER tab).", Theme.TextDim);
            try { serverMods = server ? Mods.List(dir) : new List<ServerMod>(); }
            catch (Exception) { serverMods = new List<ServerMod>(); }
            bool updates = false;
            var rows = new List<TkRow>();
            foreach (ServerMod m in serverMods)
            {
                CatalogMod c = catalog != null ? catalog.Find(m.Guid) : null;
                bool newer = c != null && !string.IsNullOrEmpty(c.Version) && Launcher.Compare(c.Version, m.Version ?? "0") > 0;
                updates |= newer;
                string detail = (string.IsNullOrEmpty(m.Author) ? "" : "by " + m.Author + "   ") + (m.Side ?? "") + (m.Error != null ? "   " + m.Error : "");
                rows.Add(new TkRow
                {
                    Key = m.Guid, Title = m.Name + (string.IsNullOrEmpty(m.Version) ? "" : "  " + m.Version), Detail = detail.Trim(),
                    HasCheck = true, Checked = m.Enabled, Dim = !m.Enabled || m.Error != null,
                    Right = newer ? "UPDATE " + c.Version : m.Error != null ? "ERROR" : !m.Enabled ? "OFF" : m.Required ? "REQUIRED" : "",
                    RightColor = newer ? Theme.Notify : m.Error != null ? Theme.Bad : Theme.TextDim,
                });
            }
            modList.SetRows(rows, server ? "No mods on this server yet. Install one from BROWSE or a .zip (a mod built with the SDK).\n\nThe box in front of a mod turns it on or off for everyone (Mods\\mods_state.json)." : "Install the server first (SERVER tab): mods live in its Mods folder.");

            var brows = new List<TkRow>();
            foreach (SiteMod m in browse)
            {
                ServerMod have = Installed(m.Guid);
                bool newer = have != null && !string.IsNullOrEmpty(m.Version) && Launcher.Compare(m.Version, have.Version ?? "0") > 0;
                brows.Add(new TkRow
                {
                    Key = RowKey(m), Title = m.Name, ShowIcon = m.FromCatalog == null, Icon = ModImages.Get(m.Icon),
                    Detail = ((string.IsNullOrEmpty(m.Author) ? "" : "by " + m.Author + "   ") + (m.Version ?? "")).Trim(),
                    Right = have == null ? (m.FromCatalog == null ? "SCORE " + (m.PeriodScore != int.MinValue ? m.PeriodScore : m.Score) : "") : newer ? "UPDATE" : "INSTALLED",
                    RightColor = have == null ? Theme.TextDim : newer ? Theme.Notify : Theme.Good,
                });
            }
            if (browsePage < browsePages)
                brows.Add(new TkRow { Key = "__more", Title = browseLoading ? "Loading..." : "More mods", Detail = browse.Count + " of " + browseTotal + " shown" });
            string search = mSearch.Text.Trim();
            catalogList.SetRows(brows, browseLoading && browse.Count == 0 ? "Loading the mods..." : browseError
                ?? (modApi == null && catalog == null ? "Loading the mod catalog..." : search.Length > 0 ? "No mod matches \"" + search + "\"." : "No mods available yet."));

            mBrowse.Selected = !modsServerView;
            mServer.Selected = modsServerView;
            mServer.Badge = updates;
            mBrowse.Invalidate();
            mServer.Invalidate();
            mSearch.Visible = mSort.Visible = catalogList.Visible = mAccount.Visible = !modsServerView;
            mFolder.Visible = modList.Visible = mInstallZip.Visible = mRemove.Visible = mOpen.Visible = modsServerView;
            mSort.Enabled = !browseLoading || modApi == null;
            mAccount.Enabled = modApi != null;
            mAccount.Text = modApi == null ? "No mod site: list only" : modApi.SignedIn ? "Signed in as " + (modApi.User != null ? modApi.User.Name : "?") + "  (sign out)" : "Sign in to vote and comment";
            mAccount.Invalidate();
            mRemove.Enabled = !busy && modList.SelectedRow != null;
            mInstallZip.Enabled = !busy && server;
            mOpen.Enabled = server;
            if (modView != null) modView.Fill();
            SetBadge(tabMods, updates);
        }

        /// <summary>Screenshot only: shows a mod of the site on the MODS tab and opens one of its tabs.</summary>
        public void TestShowMod(string slug, string tab)
        {
            if (modApi == null) return;
            SiteMod m = modApi.Mod(slug);
            // an off-screen window only paints when captured: ask for the pictures now
            ModImages.Get(m.Banner);
            ModImages.Get(m.Icon);
            modView.Show(m);
            modView.ShowTab(tab ?? "overview");
        }

        // ------------------------------------------------------------------ SDK tab (1.5)

        string unityFound;
        int unityCheckedTick = -1000;

        void BuildSdk()
        {
            Panel p = pageSdk;
            Caption(p, "SDK folder", 24, 8, 300);
            p.Controls.Add(sdkDir);
            Place(sdkDir, 24, 30, 380, 38);
            sdkDir.Text = settings.SdkDir;
            sdkDir.Box.TextChanged += (s, e) => { settings.SdkDir = sdkDir.Text.Trim(); RefreshState(); };
            p.Controls.Add(kBrowse);
            Place(kBrowse, 412, 30, 108, 38);
            kBrowse.Click += (s, e) => Browse(sdkDir, "Folder for the Recon Modding SDK");

            InfoLine(p, "Installed", kInstalled, 24, 82);
            InfoLine(p, "Latest", kLatest, 24, 106);
            InfoLine(p, "Download", kDownload, 24, 130);
            InfoLine(p, "Unity", kUnity, 24, 154);
            p.Controls.Add(kNote);
            Place(kNote, 24, 182, 496, 48);
            p.Controls.Add(kFindUnity);
            Place(kFindUnity, 24, 238, 170, 38);
            p.Controls.Add(kGetUnity);
            Place(kGetUnity, 204, 238, 190, 38);

            Caption(p, "What's new", 544, 8, 300);
            p.Controls.Add(sdkNotes);
            Place(sdkNotes, 544, 30, 432, 254);

            foreach (TkButton b in new[] { kOpen, kReinstall, kMain }) p.Controls.Add(b);
            Place(kOpen, 24, 298, 150, 44);
            Place(kReinstall, 544, 298, 140, 44);
            Place(kMain, 696, 298, 280, 44);
            kOpen.Click += (s, e) => OpenFolder(settings.SdkDir);
            kReinstall.Click += (s, e) => Run("SDK", j => Sdk.Install(feed.Sdk, CurrentMirror, settings.SdkDir, j), "The SDK was reinstalled.");
            kMain.Click += (s, e) => SdkMain();
            kFindUnity.Click += (s, e) =>
            {
                using (var dialog = new OpenFileDialog { Title = "Unity 5.3.6p6's Unity.exe (its Editor folder)", Filter = "Unity.exe|Unity.exe|Programs (*.exe)|*.exe", CheckFileExists = true })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    string version = Sdk.UnityVersionOf(dialog.FileName);
                    if (version != Sdk.UnityVersion)
                    {
                        Result("That is Unity " + (version ?? "?") + ". The SDK needs Unity " + Sdk.UnityVersion + ".", Theme.Bad);
                        return;
                    }
                    settings.UnityExe = dialog.FileName;
                    settings.Save();
                    unityCheckedTick = -1000;
                    Result("Unity " + Sdk.UnityVersion + " set: " + dialog.FileName, Theme.Good);
                    RefreshState();
                }
            };
            kGetUnity.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "Download Unity " + Sdk.UnityVersion + " (64-bit, " + Ops.Size(Sdk.UnityInstallerSize) + ") from Unity's archive and start its installer?\n\n" +
                    "Install it where you like; the launcher looks for it in the usual places (else use FIND UNITY.EXE).", "Unity " + Sdk.UnityVersion,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                string dir = settings.SdkDir;
                Run("Unity", j => Sdk.DownloadUnity(dir, j), "Unity's installer is running. When it is done, come back here: OPEN SDK starts the SDK in it.");
            };
            sdkNotes.SetBlocks(null, "");
        }

        void SdkMain()
        {
            if (kMain.Text == "Open SDK")
            {
                try
                {
                    string unity = Sdk.FindUnity(settings.UnityExe);
                    if (unity == null) { Result("Unity " + Sdk.UnityVersion + " was not found: DOWNLOAD UNITY or FIND UNITY.EXE.", Theme.Bad); return; }
                    Sdk.Open(unity, settings.SdkDir, settings.GameDir);
                    settings.Save();
                    bool first = !Directory.Exists(Path.Combine(settings.SdkDir, "Library"));
                    Result("Unity is starting the SDK (Direct3D 9)." + (first ? " The first start imports the whole project and takes a while." : ""), Theme.Good);
                }
                catch (Exception ex)
                {
                    Result(ex.Message, Theme.Bad);
                }
            }
            else if (kMain.Text == "Update SDK")
                Run("SDK", j => Sdk.Update(feed.Sdk, CurrentMirror, settings.SdkDir, j), "The SDK is up to date.");
            else
                Run("SDK", j => Sdk.Install(feed.Sdk, CurrentMirror, settings.SdkDir, j), "The SDK is installed. OPEN SDK starts it in Unity " + Sdk.UnityVersion + ".");
        }

        void RefreshSdk(bool busy)
        {
            Feed sf = feed != null ? feed.Sdk : null;
            Mirror mirror = CurrentMirror;
            string dir = settings.SdkDir;
            Manifest installed = Manifest.Read(dir);
            bool project = installed == null && !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "ProjectSettings", "ProjectVersion.txt"));
            List<Patch> chain = sf != null && installed != null ? sf.Chain(installed.Version, sf.Latest) : null;
            List<Patch> baseChain = null;
            Release installBase = sf != null ? sf.InstallBase(mirror, out baseChain) : null;
            bool upToDate = sf != null && installed != null && installed.Version == sf.Latest;
            kInstalled.Set(installed != null ? (sf != null ? sf.NameOf(installed.Version) : installed.Version) + (upToDate ? "  (up to date)" : "")
                : project ? "an SDK project (no release_manifest.json)" : "not installed", installed != null ? (upToDate ? Theme.Good : Theme.Text) : Theme.TextDim);
            Release latest = sf != null ? sf.LatestRelease : null;
            kLatest.Set(sf == null ? (feed == null ? (feedError != null ? "update site not reachable" : "checking...") : "no SDK on the update site yet")
                : sf.NameOf(sf.Latest) + (latest != null && !string.IsNullOrEmpty(latest.Date) ? "   " + latest.Date : ""), sf == null ? Theme.TextDim : Theme.Text);
            if (sf != null && installed != null && !upToDate && chain != null)
                kDownload.Set(chain.Count + " update" + (chain.Count == 1 ? "" : "s") + ", " + Ops.Size(chain.Sum(x => x.Size)), Theme.Text);
            else if (sf != null && installed != null && !upToDate)
                kDownload.Set("no update path from this version: use REINSTALL", Theme.Bad);
            else if (sf != null && installed == null && installBase != null)
            {
                long bytes = installBase.Full.Size + baseChain.Sum(x => x.Size);
                kDownload.Set((bytes > 0 ? Ops.Size(bytes) : "size unknown") + (installBase.Full.UnpackedSize > 0 ? ",  " + Ops.Size(installBase.Full.UnpackedSize) + " installed" : ""), Theme.Text);
            }
            else kDownload.Set(upToDate ? "nothing to download" : "-", Theme.TextDim);

            // Unity: looked for at most every 15 s (registry and drives)
            if (unityCheckedTick < 0 || refreshTick - unityCheckedTick >= 300)
            {
                unityCheckedTick = refreshTick;
                unityFound = Sdk.FindUnity(settings.UnityExe);
            }
            kUnity.Set(unityFound != null ? Sdk.UnityVersion + "   " + unityFound : "Unity " + Sdk.UnityVersion + " not found", unityFound != null ? Theme.Good : Theme.Bad);
            bool gameThere = File.Exists(Ops.GameExePath(settings.GameDir) ?? "");
            kNote.Set(unityFound == null
                ? "The SDK is a Unity " + Sdk.UnityVersion + " project. DOWNLOAD UNITY gets Unity's 64-bit installer from Unity's archive; FIND UNITY.EXE if it is installed somewhere else."
                : "OPEN SDK starts Unity with Direct3D 9 (the game's shaders need it)" + (gameThere ? " and your game folder (Play Map, item previews)." : ". Install the game too: Play Map and the item previews use it."), Theme.TextDim);
            kGetUnity.Enabled = !busy;
            kFindUnity.Enabled = !busy;

            bool open = Sdk.OpenInUnity(dir);
            if (installed == null && !project)
            {
                kMain.Text = "Install SDK";
                kMain.Enabled = !busy && sf != null && installBase != null && !string.IsNullOrEmpty(dir);
            }
            else if (installed != null && !upToDate && chain != null)
            {
                kMain.Text = "Update SDK";
                kMain.Enabled = !busy && !open;
            }
            else
            {
                kMain.Text = open ? "SDK is open" : "Open SDK";
                kMain.Enabled = !busy && !open && unityFound != null;
            }
            kReinstall.Enabled = !busy && !open && installed != null && installBase != null;
            kOpen.Enabled = Directory.Exists(dir);
            kBrowse.Enabled = !busy;
            sdkDir.Enabled = !busy;

            var notes = new List<TkBlock>();
            if (sf != null)
                foreach (Release r in sf.NewerThan(installed != null ? installed.Version : null).Take(installed != null ? 50 : 3))
                    notes.Add(new TkBlock { Title = r.Name ?? r.Version, Date = r.Date, Body = r.Notes });
            sdkNotes.SetBlocks(notes, sf == null ? "The Recon Modding SDK: make items, traders, quests and maps for the game in Unity, and build them into mods for a server (MODS tab)."
                : upToDate ? "You have the latest SDK." : "No release notes.");
            SetBadge(tabSdk, sf != null && installed != null && !upToDate);
        }

        // ------------------------------------------------------------------ feed and state

        public void LoadFeedAsync()
        {
            var thread = new Thread(() =>
            {
                Feed f = null;
                string error = null;
                try
                {
                    if (string.IsNullOrEmpty(Config.Feed)) error = "No update site is set for this installer (installer.cfg: feed=<URL of updates.json>).";
                    else f = Feed.Load(Config.Feed);
                }
                catch (Exception ex)
                {
                    error = "Could not read the update site: " + ex.Message;
                }
                List<TkBlock> n = null;
                string nError = null;
                try
                {
                    string newsUrl = Config.NewsFor(f);
                    if (!string.IsNullOrEmpty(newsUrl)) n = News.Load(newsUrl);
                }
                catch (Exception ex)
                {
                    nError = "Could not load the news: " + ex.Message;
                }
                LauncherRelease l;
                try { l = Launcher.Find(f); }
                catch (Exception ex) { l = new LauncherRelease { Error = ex.Message }; }
                ModCatalog c = ModCatalog.Load(Config.ModsFor(f));
                try { BeginInvoke((Action)(() => { catalog = c; FeedLoaded(f, error, n, nError, l); })); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true };
            thread.Start();
        }

        public void FeedLoaded(Feed f, string error, List<TkBlock> n, string nError, LauncherRelease l)
        {
            feed = f;
            feedError = error;
            news = n;
            newsError = nError;
            launcher = l;
            if (l != null) Program.Log("launcher: running " + Config.Version + ", latest " + (l.Error ?? l.Version + " (" + l.Source + ")"));
            if (feed != null && feed.MirrorById(settings.Mirror) != null) settings.Mirror = feed.MirrorById(settings.Mirror).Id;
            BuildMirrors(gMirrorRow, gMirrors);
            newsFeed.SetBlocks(news, newsError ?? (string.IsNullOrEmpty(Config.NewsFor(feed)) ? "No news." : "No news yet."));
            if (feedError != null) Result(feedError, Theme.Bad);
            RefreshState();
            SetupModSite();
            PromptUpdates();
        }

        /// <summary>Screenshot / tests: the catalog without the background load.</summary>
        public void CatalogLoaded(ModCatalog c)
        {
            catalog = c;
            RefreshState();
            SetupModSite();
        }

        /// <summary>1.5 (user: "The launcher needs an update prompt or tab notification to show that there are new
        /// updates"): once per start, after the update site was read, the status line names what has an update (the tabs
        /// carry a dot, Badges).</summary>
        void PromptUpdates()
        {
            if (prompted || feed == null || job != null) return;
            prompted = true;
            var names = new List<string>();
            for (int i = 0; i < TabOrder.Length; i++)
                if (tabs[TabOrder[i]].Badge) names.Add(tabs[TabOrder[i]].Text.ToUpperInvariant());
            if (names.Count == 0) return;
            Result("Updates available: " + string.Join(", ", names) + ". The marked tab" + (names.Count == 1 ? " has it." : "s have them."), Theme.Notify);
            Program.Log("updates available: " + string.Join(", ", names));
        }

        void RefreshState()
        {
            bool busy = job != null;
            Mirror mirror = CurrentMirror;
            foreach (TkTab t in gMirrors) { t.Selected = mirror != null && t.Text == (mirror.Name ?? mirror.Id); t.Invalidate(); }

            // game
            string dir = settings.GameDir;
            Manifest installed = Manifest.Read(dir);
            bool hasExe = !string.IsNullOrEmpty(dir) && File.Exists(Ops.GameExePath(dir));
            List<Patch> chain = null;
            Release installBase = null;
            List<Patch> baseChain = null;
            if (feed != null)
            {
                installBase = feed.InstallBase(mirror, out baseChain);
                if (installed != null) chain = feed.Chain(installed.Version, feed.Latest);
            }
            bool upToDate = feed != null && installed != null && installed.Version == feed.Latest;
            gInstalled.Set(installed != null ? (feed != null ? feed.NameOf(installed.Version) : installed.Version) + (upToDate ? "  (up to date)" : "")
                : hasExe ? "unknown version (no release_manifest.json)" : "not installed", installed != null ? (upToDate ? Theme.Good : Theme.Text) : Theme.TextDim);
            Release latest = feed != null ? feed.LatestRelease : null;
            gLatest.Set(feed == null ? (feedError != null ? "update site not reachable" : "checking...") :
                feed.NameOf(feed.Latest) + (latest != null && !string.IsNullOrEmpty(latest.Date) ? "   " + latest.Date : ""), feed == null ? Theme.TextDim : Theme.Text);
            long need = 0;
            if (feed != null && installed != null && !upToDate && chain != null)
            {
                long bytes = chain.Sum(p => p.Size);
                gDownload.Set(chain.Count + " update" + (chain.Count == 1 ? "" : "s") + ", " + Ops.Size(bytes), Theme.Text);
                need = bytes * 3;
            }
            else if (feed != null && installed != null && !upToDate && chain == null)
                gDownload.Set("no update path from this version: use REINSTALL", Theme.Bad);
            else if (feed != null && installBase != null && installed == null)
            {
                long bytes = installBase.Full.Size + baseChain.Sum(p => p.Size);
                gDownload.Set((bytes > 0 ? Ops.Size(bytes) : "size unknown") + (installBase.Full.UnpackedSize > 0 ? ",  " + Ops.Size(installBase.Full.UnpackedSize) + " installed" : ""), Theme.Text);
                need = installBase.Full.Size + installBase.Full.UnpackedSize;
            }
            else if (feed != null && installBase == null && installed == null)
                gDownload.Set("no full download" + (mirror != null ? " at " + mirror.Name : ""), Theme.Bad);
            else gDownload.Set(upToDate ? "nothing to download" : "-", Theme.TextDim);
            long free = string.IsNullOrEmpty(dir) ? -1 : Ops.FreeSpace(dir);
            gSpace.Set(free < 0 ? "-" : Ops.Size(free) + " free" + (need > 0 ? ",  " + Ops.Size(need) + " needed" : ""), free >= 0 && need > free ? Theme.Bad : Theme.Text);

            if (installed == null)
            {
                gMain.Text = "Install";
                gMain.Enabled = !busy && feed != null && installBase != null && !string.IsNullOrEmpty(dir);
            }
            else if (!upToDate && chain != null)
            {
                gMain.Text = "Update";
                gMain.Enabled = !busy;
            }
            else
            {
                gMain.Text = "Play";
                gMain.Enabled = !busy && hasExe;
            }
            gReinstall.Enabled = !busy && installed != null && installBase != null;
            gVerify.Enabled = !busy && installed != null;
            gOpen.Enabled = Directory.Exists(dir);
            gBrowse.Enabled = !busy;
            gameDir.Enabled = !busy;

            var notes = new List<TkBlock>();
            if (feed != null)
                foreach (Release r in feed.NewerThan(installed != null ? installed.Version : null).Take(installed != null ? 50 : 3))
                    notes.Add(new TkBlock { Title = r.Name ?? r.Version, Date = r.Date, Body = r.Notes });
            if (!showingVerify) gameNotes.SetBlocks(notes, feed == null ? "" : upToDate ? "You have the latest version." : "No release notes.");

            // server
            string sdir = settings.ServerDir;
            string sv = Ops.ServerVersion(sdir);
            ServerRelease sr = feed != null ? feed.Server : null;
            bool serverInstalled = sv != null;
            bool serverCurrent = serverInstalled && sr != null && sv == sr.Version;
            sInstalled.Set(!serverInstalled ? "not installed" : (sr != null && sv == sr.Version ? (sr.Name ?? sv) + "  (up to date)" : sv), !serverInstalled ? Theme.TextDim : serverCurrent ? Theme.Good : Theme.Text);
            if (sr != null && sr.Error != null)
            {
                sLatest.Set(sr.Error, Theme.Bad);
                sDownload.Set("-", Theme.TextDim);
            }
            else
            {
                sLatest.Set(sr == null ? (feed == null ? "-" : "no server on the update site") : (sr.Name ?? sr.Version) + (string.IsNullOrEmpty(sr.Date) ? "" : "   " + sr.Date), sr == null ? Theme.TextDim : Theme.Text);
                sDownload.Set(sr == null ? "-" : serverCurrent ? "nothing to download" : (sr.Size > 0 ? Ops.Size(sr.Size) : "size unknown") + (sr.UnpackedSize > 0 ? ",  " + Ops.Size(sr.UnpackedSize) + " installed" : ""), serverCurrent || sr == null ? Theme.TextDim : Theme.Text);
            }
            bool running = serverInstalled && Ops.ServerRunning(sdir);
            sState.Set(!serverInstalled ? "-" : running ? "running" : "stopped", running ? Theme.Good : Theme.TextDim);
            sPorts.Set(serverInstalled ? (Ops.ServerPorts(sdir) ?? "") : "", Theme.TextDim);
            sInstall.Text = serverInstalled ? (serverCurrent ? "Reinstall server" : "Update server") : "Install server";
            sInstall.Enabled = !busy && sr != null && sr.Error == null && !running && !string.IsNullOrEmpty(sdir);
            sStart.Enabled = !busy && serverInstalled && File.Exists(Ops.ServerExePath(sdir)) && !running;
            sConfig.Enabled = serverInstalled;
            sOpen.Enabled = Directory.Exists(sdir);
            sBrowse.Enabled = !busy;
            serverDir.Enabled = !busy;

            var hosting = new List<TkBlock>();
            if (sr != null && !string.IsNullOrEmpty(sr.Notes)) hosting.Add(new TkBlock { Title = sr.Name ?? sr.Version, Date = sr.Date, Body = sr.Notes });
            hosting.Add(new TkBlock
            {
                Title = "Hosting your own server",
                Body = "The server keeps accounts, profiles, traders and quests, and starts a raid server for each match " +
                       "(the game server bundled with the server runs it, without a window; or the installed game, if you pick that).\n\n" +
                       "Playing alone: start the server, then pick it in the game's server list (SERVER button on the login screen, address 127.0.0.1, port 6969).\n\n" +
                       "Playing with others: they connect to your address. Forward TCP for the server's port and UDP for the raid ports " +
                       "in your router, or use a VPN such as Radmin VPN or ZeroTier and set the server address and the raid address in CONFIG to that address.\n\n" +
                       "CONFIG also picks the match client (the program that runs the raids), the match mode and the raid ports."
            });
            serverNotes.SetBlocks(hosting, "");

            RefreshLauncher(busy);
            RefreshMods(busy);
            RefreshSdk(busy);

            // 1.5: update marks on the tabs
            SetBadge(tabGame, feed != null && installed != null && !upToDate);
            SetBadge(tabServer, serverInstalled && sr != null && sr.Error == null && !string.IsNullOrEmpty(sr.Version) && sv != "unknown" && sv != sr.Version);
            SetBadge(tabLauncher, launcher != null && launcher.Error == null && Launcher.IsNewer(launcher));
        }

        static void SetBadge(TkTab tab, bool on)
        {
            if (tab.Badge == on) return;
            tab.Badge = on;
            tab.Invalidate();
        }

        bool showingVerify;

        void VerifyResult(List<string> bad)
        {
            BeginInvoke((Action)(() =>
            {
                showingVerify = true;
                gameNotes.SetBlocks(new List<TkBlock>
                {
                    new TkBlock
                    {
                        Title = bad.Count == 0 ? "All files are OK" : bad.Count + " file" + (bad.Count == 1 ? " is" : "s are") + " missing or changed",
                        Body = bad.Count == 0 ? "Every file matches this version." : "REINSTALL downloads the game again and replaces them.\n\n" + string.Join("\n", bad.Take(60)) + (bad.Count > 60 ? "\n..." : "")
                    }
                }, "");
                Result(bad.Count == 0 ? "All game files are OK." : bad.Count + " game files are missing or changed. REINSTALL repairs them.", bad.Count == 0 ? Theme.Good : Theme.Bad);
            }));
        }

        void GameMain()
        {
            if (gMain.Text == "Play")
            {
                try
                {
                    Ops.StartGame(settings.GameDir);
                    settings.Save();
                    Close();
                }
                catch (Exception ex)
                {
                    Result(ex.Message, Theme.Bad);
                }
            }
            else if (gMain.Text == "Update")
                Run("Update", j => Ops.UpdateGame(feed, CurrentMirror, settings.GameDir, j), "The game is up to date.");
            else
                Run("Install", j => { Ops.InstallGame(feed, CurrentMirror, settings.GameDir, j); Ops.GameShortcuts(settings.GameDir, settings.Desktop, j); }, "The game is installed. Press PLAY to start it.");
        }

        // ------------------------------------------------------------------ running operations

        void Result(string text, Color color)
        {
            resultText = text;
            resultColor = color;
            status.Set(text, color);
            detail.Set("", Theme.TextDim);
            bar.Set(-1, "");
        }

        void Run(string name, Action<Job> action, string success = null)
        {
            if (job != null) return;
            settings.Save();
            showingVerify = false;
            var j = new Job();
            j.Log = text => Program.Log(name + ": " + text);
            job = j;
            cancel.Visible = true;
            bar.Width = Theme.S(curW - 170);
            RefreshState();
            worker = new Thread(() =>
            {
                string message = success;
                Color color = Theme.Good;
                try
                {
                    action(j);
                }
                catch (CancelledException)
                {
                    message = "Cancelled. The download continues where it stopped next time.";
                    color = Theme.TextDim;
                }
                catch (Exception ex)
                {
                    Program.Log(name + " failed: " + ex);
                    message = ex.Message;
                    color = Theme.Bad;
                }
                try { BeginInvoke((Action)(() => Finished(message, color))); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true };
            worker.Start();
        }

        void Finished(string message, Color color)
        {
            job = null;
            worker = null;
            cancel.Visible = false;
            bar.Width = Theme.S(curW - 48);
            if (message != null) Result(message, color);
            else if (!showingVerify) Result("", Theme.Text);
            RefreshState();
            Action done = pendingDone;
            pendingDone = null;
            if (done != null) done();
            Action restart = pendingRestart;
            pendingRestart = null;
            if (restart != null && !closeWhenDone) { restart(); return; }
            if (closeWhenDone) Close();
        }

        void Tick()
        {
            if (job != null)
            {
                string text, more;
                double fraction;
                job.Read(out text, out more, out fraction);
                status.Set(text, Theme.Text);
                detail.Set(more, Theme.TextDim);
                bar.Set(fraction, fraction >= 0 ? (int)(fraction * 100) + "%" : "");
                cancel.Enabled = job.Cancellable;
            }
            // 1.6: the mod search runs half a second after the last key
            if (searchTick >= 0 && refreshTick - searchTick >= 10) { searchTick = -1; LoadBrowse(false); }
            // folders change outside (game started, server window closed): check every 2 s
            if (++refreshTick % 40 == 0 && job == null) RefreshState();
            // 1.5: a paint failed (TkControl.OnPaint): everything is drawn again, once a second at most
            if (refreshTick % 20 == 0 && Program.TakeRepaint()) Invalidate(true);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (job != null)
            {
                if (!job.Cancellable)
                {
                    e.Cancel = true;
                    status.Set("Wait until the update is applied.", Theme.Bad);
                    return;
                }
                job.Cancel = true;
                closeWhenDone = true;
                e.Cancel = true;
                return;
            }
            settings.Save();
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------------ window chrome

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                cp.Style |= 0x20000;      // WS_MINIMIZEBOX: taskbar click minimises
                return cp;
            }
        }

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.Y > Theme.S(150)) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
        }

        /// <summary>1.5: guarded like TkControl's (a failed paint would leave the red-X state, see TkControl.OnPaint); also
        /// run for every transparent control's background.</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            try { PaintWindow(e); }
            catch (Exception ex) { Program.PaintFailed("MainForm", ex); }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            try { base.OnPaintBackground(e); }
            catch (Exception ex) { Program.PaintFailed("MainForm background", ex); }
        }

        void PaintWindow(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Quality(g);
            int w = ClientSize.Width;
            // header: a raid photo of the game's info window, darkened towards the tabs, with the logo
            var header = new Rectangle(0, 0, w, Theme.S(150));
            Theme.Cover(g, Theme.Img("test_infowindow_external"), header, 0.55f);
            using (var shade = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, header.Bottom - Theme.S(110), w, Theme.S(111)), Color.FromArgb(0, Theme.Window), Theme.Window, 90f))
                g.FillRectangle(shade, 0, header.Bottom - Theme.S(110), w, Theme.S(110));
            using (var top = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, w, Theme.S(33)), Color.FromArgb(200, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90f))
                g.FillRectangle(top, 0, 0, w, Theme.S(32));
            Theme.Draw(g, Theme.Img("trader_panel_diagonal_lines"), new Rectangle(w - Theme.S(420), Theme.S(40), Theme.S(400), Theme.S(100)), null, 0.35f);
            Image logo = Theme.Img("escape_from_tarkov_logo");
            int lh = Theme.S(104), lw = logo.Width * lh / logo.Height;
            Theme.Draw(g, logo, new Rectangle(Theme.S(18), Theme.S(36), lw, lh));
            Theme.DrawText(g, "ALPHA", Theme.Font(22, true), Theme.Text, new RectangleF(Theme.S(26) + lw, Theme.S(100), Theme.S(200), Theme.S(30)));
            Theme.DrawText(g, "LAUNCHER  " + Config.Version, Theme.Font(13, true), Theme.TextDim, new RectangleF(Theme.S(14), 0, Theme.S(300), Theme.S(32)));
            // header line under the tabs, the game's header_panel plate
            using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, Theme.S(24), Theme.S(196), w - Theme.S(24), Theme.S(196));
            Theme.Draw(g, Theme.Img("header_shadow"), new Rectangle(Theme.S(24), Theme.S(197), Theme.S(140), Theme.S(10)), null, 0.6f);
            // bottom bar
            using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, Theme.S(24), Theme.S(curH - 82), w - Theme.S(24), Theme.S(curH - 82));
            Theme.Frame(g, ClientRectangle, Theme.LineLight);
        }

        sealed class TitleButton : TkControl
        {
            readonly bool isClose;

            public TitleButton(bool closeButton)
            {
                isClose = closeButton;
                Cursor = Cursors.Hand;
            }

            protected override void Render(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Theme.Quality(g);
                if (hover) using (var b = new SolidBrush(isClose ? Color.FromArgb(150, 160, 0, 0) : Color.FromArgb(60, 255, 255, 255))) g.FillRectangle(b, ClientRectangle);
                if (isClose)
                {
                    Image x = Theme.Img("close_window_x");
                    int w = Theme.S(x.Width), h = Theme.S(x.Height);
                    Theme.Draw(g, x, new Rectangle((Width - w) / 2, (Height - h) / 2, w, h), hover ? Color.White : Theme.Text);
                }
                else
                {
                    using (var b = new SolidBrush(hover ? Color.White : Theme.Text))
                        g.FillRectangle(b, Width / 2 - Theme.S(5), Height / 2 + Theme.S(3), Theme.S(10), Math.Max(1, Theme.S(2)));
                }
            }
        }

        sealed class DoubleBufferedPanel : Panel
        {
            public DoubleBufferedPanel()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                try { base.OnPaintBackground(e); }
                catch (Exception ex) { Program.PaintFailed("page background", ex); }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                try { base.OnPaint(e); }
                catch (Exception ex) { Program.PaintFailed("page", ex); }
            }
        }

        // ------------------------------------------------------------------ screenshot (layout check)

        public Bitmap CaptureImage()
        {
            var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height);
            DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            return bitmap;
        }

        public void SelectTab(int index) { ShowTab(index); }

        /// <summary>Screenshot only: the bottom bar as it looks during a download.</summary>
        public void DemoProgress()
        {
            job = new Job();
            cancel.Visible = true;
            bar.Width = Theme.S(curW - 170);
            job.Step("Downloading the game (0.1.4)");
            job.Bytes(0, 3400000000, true);
            Thread.Sleep(600);
            job.Bytes(1312000000, 3400000000, true);
            Tick();
        }
    }
}
