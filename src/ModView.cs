// 1.6: the MODS tab's mod page (user, 2026-12-09: the site's versions, descriptions, VirusTotal scans, comments, votes and
// pictures in the launcher; "auto resize it if the tab is open": the window grows while the MODS tab is shown and the
// page sits next to the browse list). Header (banner, icon, score, vote, install), tabs Overview / Versions / Comments /
// Bugs. Network calls run on background threads; the page is filled on the UI thread.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace EftInstaller
{
    /// <summary>What the mod page needs from the launcher window.</summary>
    interface IModHost
    {
        ModApi Api { get; }
        bool Busy { get; }
        bool ServerReady { get; }
        ServerMod Installed(string guid);
        void Install(SiteMod mod, SiteVersion version);
        void Report(string text, Color color);
        bool EnsureSignedIn();
    }

    /// <summary>A comment thread (or a bug report and its discussion): indented replies, REPLY / DELETE links, scrolling.</summary>
    sealed class TkComments : TkControl
    {
        List<SiteComment> items = new List<SiteComment>();
        string empty = "";
        bool replyable;
        int scroll, contentHeight;
        bool dragging;
        int dragStart, dragScroll;
        readonly List<Tuple<Rectangle, SiteComment, bool>> actions = new List<Tuple<Rectangle, SiteComment, bool>>();
        public event Action<SiteComment> Reply = delegate { };
        public event Action<SiteComment> Delete = delegate { };

        public TkComments()
        {
            SetStyle(ControlStyles.Selectable, true);
        }

        public void SetItems(List<SiteComment> list, string emptyText, bool canReply, bool keepScroll)
        {
            items = list ?? new List<SiteComment>();
            empty = emptyText ?? "";
            replyable = canReply;
            if (!keepScroll) scroll = 0;
            Invalidate();
        }

        int Pad { get { return Theme.S(16); } }
        int BarWidth { get { return Theme.S(11); } }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollTo(scroll - e.Delta / 120 * Theme.S(60));
            base.OnMouseWheel(e);
        }

        void ScrollTo(int value)
        {
            int v = Math.Max(0, Math.Min(Math.Max(0, contentHeight - Height), value));
            if (v != scroll) { scroll = v; Invalidate(); }
        }

        Rectangle Thumb()
        {
            if (contentHeight <= Height) return Rectangle.Empty;
            int track = Height - Theme.S(8);
            int h = Math.Max(Theme.S(30), track * Height / contentHeight);
            int y = Theme.S(4) + (track - h) * scroll / Math.Max(1, contentHeight - Height);
            return new Rectangle(Width - BarWidth - Theme.S(4), y, BarWidth, h);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            Rectangle thumb = Thumb();
            if (!thumb.IsEmpty && e.X >= thumb.X - 4)
            {
                if (thumb.Contains(e.Location)) { dragging = true; dragStart = e.Y; dragScroll = scroll; }
                else ScrollTo(scroll + (e.Y < thumb.Y ? -Height : Height) * 9 / 10);
                return;
            }
            foreach (var a in actions)
                if (a.Item1.Contains(e.Location))
                {
                    if (a.Item3) Delete(a.Item2);
                    else Reply(a.Item2);
                    return;
                }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                int track = Height - Theme.S(8) - Thumb().Height;
                if (track > 0) ScrollTo(dragScroll + (e.Y - dragStart) * (contentHeight - Height) / track);
            }
            Cursor = actions.Any(a => a.Item1.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            dragging = false;
            base.OnMouseUp(e);
        }

        static string RoleLabel(SiteComment c)
        {
            if (c.TeamRole == "owner") return "AUTHOR";
            if (c.TeamRole == "collaborator") return "COLLABORATOR";
            if (c.TeamRole == "helper") return "HELPER";
            return c.Staff ? "STAFF" : null;
        }

        protected override void Render(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Quality(g);
            var r = new Rectangle(0, 0, Width, Height);
            using (var b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, r);
            Theme.Frame(g, r, Theme.Line);
            actions.Clear();
            int right = Width - Pad - BarWidth - Theme.S(4);
            if (items.Count == 0)
            {
                Theme.DrawText(g, empty, Theme.Font(15), Theme.TextDim, new RectangleF(Pad, Pad, right - Pad, Height - 2 * Pad), StringAlignment.Near, StringAlignment.Near, true);
                contentHeight = 0;
                return;
            }
            g.SetClip(Rectangle.Inflate(r, -1, -1));
            int y = Pad - scroll;
            Font name = Theme.Font(15, true), small = Theme.Font(13), tag = Theme.Font(12, true), body = Theme.Sans(15), link = Theme.Font(13, true);
            foreach (SiteComment c in items)
            {
                int x = Pad + Math.Min(c.Depth, 4) * Theme.S(24);
                int width = Math.Max(Theme.S(120), right - x);
                int top = y;
                if (c.IsHeader)
                {
                    SizeF ts = Theme.Measure(g, c.Title, Theme.Font(19, true), width);
                    Theme.DrawText(g, c.Title, Theme.Font(19, true), Color.White, new RectangleF(x, y, width, ts.Height + 2), StringAlignment.Near, StringAlignment.Near, true);
                    y += (int)ts.Height + Theme.S(2);
                }
                if (c.Kind == "status")
                {
                    string line = (c.Author ?? "Someone") + " set the status to " + c.Body + "   " + Ago.Of(c.Created);
                    Theme.DrawText(g, line, small, Theme.TextDim, new RectangleF(x, y, width, Theme.S(20)));
                    y += Theme.S(30);
                    continue;
                }
                // author line
                int cx = x;
                string author = c.Deleted ? "[deleted]" : (c.Author ?? "?");
                SizeF an = Theme.Measure(g, author, name, width);
                Theme.DrawText(g, author, name, c.Deleted ? Theme.TextDim : Color.White, new RectangleF(cx, y, an.Width + 4, Theme.S(20)));
                cx += (int)an.Width + Theme.S(8);
                string role = c.Deleted ? null : RoleLabel(c);
                if (role != null)
                {
                    SizeF rs = Theme.Measure(g, role, tag, width);
                    var rr = new Rectangle(cx, y + Theme.S(2), (int)rs.Width + Theme.S(8), Theme.S(16));
                    using (var b = new SolidBrush(Color.FromArgb(60, Theme.Good))) g.FillRectangle(b, rr);
                    Theme.DrawText(g, role, tag, Theme.Good, rr, StringAlignment.Center);
                    cx += rr.Width + Theme.S(8);
                }
                string when = Ago.Of(c.Created) + (c.Edited > 0 ? "  (edited)" : "") + (c.ReplyTo != null && c.Depth >= 4 ? "   replying to " + c.ReplyTo : "");
                Theme.DrawText(g, when, small, Theme.TextDim, new RectangleF(cx, y, Math.Max(0, x + width - cx), Theme.S(20)));
                y += Theme.S(24);
                // text
                string text = c.Deleted ? "This comment was deleted." : ModText.Inline(c.Body);
                SizeF bs = Theme.Measure(g, text, body, width);
                Theme.DrawText(g, text, body, c.Deleted ? Theme.TextDim : Theme.Text, new RectangleF(x, y, width, bs.Height + 4), StringAlignment.Near, StringAlignment.Near, true);
                y += (int)bs.Height + Theme.S(4);
                // actions
                int ax = x;
                if (replyable && !c.Deleted && c.Kind == "comment")
                {
                    var rr = new Rectangle(ax, y, Theme.S(56), Theme.S(20));
                    Theme.DrawText(g, "REPLY", link, Theme.Good, rr);
                    actions.Add(Tuple.Create(rr, c, false));
                    ax += Theme.S(72);
                }
                if (c.Mine && !c.Deleted && c.Kind == "comment" && !c.IsHeader)
                {
                    var rr = new Rectangle(ax, y, Theme.S(64), Theme.S(20));
                    Theme.DrawText(g, "DELETE", link, Color.FromArgb(220, 90, 80), rr);
                    actions.Add(Tuple.Create(rr, c, true));
                }
                y += Theme.S(22);
                if (c.Depth > 0)
                    using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, x - Theme.S(12), top, x - Theme.S(12), y - Theme.S(6));
                y += Theme.S(12);
                if (c.IsHeader)
                {
                    using (var pen = new Pen(Theme.LineLight)) g.DrawLine(pen, Pad, y - Theme.S(6), right, y - Theme.S(6));
                    y += Theme.S(8);
                }
            }
            contentHeight = y + scroll;
            g.ResetClip();
            Rectangle thumb = Thumb();
            if (!thumb.IsEmpty)
            {
                Theme.Sliced(g, Theme.Img("slider_background"), new Rectangle(thumb.X, Theme.S(4), BarWidth, Height - Theme.S(8)), 0, 43, 0, 42, null, 0.8f);
                using (var b = new SolidBrush(dragging ? Color.White : Theme.LineLight)) g.FillRectangle(b, Rectangle.Inflate(thumb, -Theme.S(3), 0));
            }
        }
    }

    /// <summary>The mod page's header: banner (darkened), icon, name, author line, tags and numbers.</summary>
    sealed class ModHeader : TkControl
    {
        public SiteMod Mod;
        public int TextRight;

        protected override void Render(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Quality(g);
            var r = new Rectangle(0, 0, Width, Height);
            using (var b = new SolidBrush(Color.FromArgb(18, 18, 16))) g.FillRectangle(b, r);
            if (Mod == null) return;
            Image banner = ModImages.Get(Mod.Banner);
            if (banner != null)
            {
                Theme.Cover(g, banner, r, 0.5f);
                using (var shade = new System.Drawing.Drawing2D.LinearGradientBrush(r, Color.FromArgb(220, 8, 8, 7), Color.FromArgb(90, 8, 8, 7), 0f))
                    g.FillRectangle(shade, r);
            }
            Theme.Frame(g, r, Theme.Line);
            int icon = Height - Theme.S(36);
            var ir = new Rectangle(Theme.S(16), Theme.S(18), icon, icon);
            using (var b = new SolidBrush(Color.FromArgb(28, 28, 25))) g.FillRectangle(b, ir);
            Image img = ModImages.Get(Mod.Icon);
            if (img != null) ModImages.Fit(g, img, ir);
            else Theme.DrawText(g, (Mod.Name ?? "?").Substring(0, 1).ToUpperInvariant(), Theme.Font(48, true), Theme.TextDim, ir, StringAlignment.Center);
            Theme.Frame(g, ir, Theme.LineLight);
            int x = ir.Right + Theme.S(18);
            int w = Math.Max(Theme.S(100), TextRight - x);
            Theme.DrawText(g, Mod.Name, Theme.Font(26, true), Color.White, new RectangleF(x, Theme.S(14), w, Theme.S(34)));
            string line = "by " + (Mod.Author ?? "?") + (string.IsNullOrEmpty(Mod.Version) ? "" : "    v" + Mod.Version) + (string.IsNullOrEmpty(Mod.Side) ? "" : "    " + Mod.Side)
                + (Mod.Updated > 0 ? "    updated " + Ago.Of(Mod.Updated) : "");
            Theme.DrawText(g, line, Theme.Font(15), Theme.Text, new RectangleF(x, Theme.S(50), w, Theme.S(22)));
            if (!string.IsNullOrEmpty(Mod.Summary))
                Theme.DrawText(g, Mod.Summary, Theme.Sans(14), Theme.TextDim, new RectangleF(x, Theme.S(74), w, Theme.S(20)));
            // tags as chips
            int tx = x;
            foreach (string t in Mod.Tags)
            {
                string label = t.ToUpperInvariant();
                SizeF s = Theme.Measure(g, label, Theme.Font(12, true), w);
                var tr = new Rectangle(tx, Theme.S(100), (int)s.Width + Theme.S(12), Theme.S(18));
                if (tr.Right > x + w) break;
                using (var b = new SolidBrush(Color.FromArgb(46, 46, 42))) g.FillRectangle(b, tr);
                Theme.DrawText(g, label, Theme.Font(12, true), Theme.Text, tr, StringAlignment.Center);
                tx = tr.Right + Theme.S(6);
            }
            string numbers = (Mod.FromCatalog != null ? "" : "SCORE " + Mod.Score + "     ") + (Mod.Downloads > 0 ? "DOWNLOADS " + Mod.Downloads + "     " : "")
                + (Mod.Detailed && Mod.FromCatalog == null ? "COMMENTS " + Mod.Comments + "     OPEN BUGS " + Mod.OpenBugs : "");
            Theme.DrawText(g, numbers.Trim(), Theme.Font(13, true), Theme.Text, new RectangleF(x, Theme.S(126), w, Theme.S(18)));
        }
    }

    /// <summary>The mod page (right side of the MODS tab).</summary>
    sealed class ModView : Panel
    {
        readonly IModHost host;
        readonly int W, H;
        const int HeaderH = 152, TabsY = 160, ContentY = 202, BugW = 380;

        SiteMod mod;
        int loadSeq;
        string tab = "overview";
        List<SiteComment> comments;
        List<SiteBug> bugs;
        string bugState = "open";
        SiteBug bug;
        List<SiteComment> bugComments;
        SiteComment replyTo;
        bool posting;

        readonly ModHeader header = new ModHeader();
        readonly TkButton install = new TkButton("Install", true), voteUp = new TkButton("Upvote"), voteDown = new TkButton("Downvote"), openSite = new TkButton("Open on site");
        readonly TkTab tOverview = new TkTab("Overview"), tVersions = new TkTab("Versions"), tComments = new TkTab("Comments"), tBugs = new TkTab("Bugs");
        readonly TkLabel hint = new TkLabel("", 17) { Color = Theme.TextDim, Wrap = true, Align = StringAlignment.Center };
        // overview
        readonly TkFeed desc = new TkFeed { Prose = true }, details = new TkFeed();
        // versions
        readonly TkList verList = new TkList();
        readonly TkFeed verNotes = new TkFeed { Prose = true };
        readonly TkButton verInstall = new TkButton("Install this version"), verScan = new TkButton("VirusTotal report");
        // comments
        readonly TkComments thread = new TkComments();
        readonly TkLabel replyLabel = new TkLabel("", 13) { Color = Theme.TextDim };
        readonly TkButton cancelReply = new TkButton("Cancel reply");
        readonly TkInput input = new TkInput(true);
        readonly TkButton post = new TkButton("Post", true);
        // bugs
        readonly TkTab bOpen = new TkTab("Open"), bClosed = new TkTab("Closed"), bAll = new TkTab("All");
        readonly TkList bugList = new TkList();
        readonly TkButton report = new TkButton("Report a bug");

        public SiteMod Mod { get { return mod; } }

        public ModView(IModHost host, int w, int h)
        {
            this.host = host;
            W = w;
            H = h;
            BackColor = Color.Transparent;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            int ch = H - ContentY;

            Add(header, 0, 0, W, HeaderH);
            header.TextRight = W - 256;
            header.Controls.Add(install);
            header.Controls.Add(voteUp);
            header.Controls.Add(voteDown);
            header.Controls.Add(openSite);
            Place(install, W - 240, 16, 224, 44);
            Place(voteUp, W - 240, 68, 110, 32);
            Place(voteDown, W - 124, 68, 108, 32);
            Place(openSite, W - 240, 108, 224, 30);
            install.Click += (s, e) => InstallLatest();
            voteUp.Click += (s, e) => Vote("up");
            voteDown.Click += (s, e) => Vote("down");
            openSite.Click += (s, e) => { if (mod != null && mod.Page != null) Program.OpenUrl(mod.Page); };

            TkTab[] tabs = { tOverview, tVersions, tComments, tBugs };
            string[] names = { "overview", "versions", "comments", "bugs" };
            for (int i = 0; i < tabs.Length; i++)
            {
                string name = names[i];
                Add(tabs[i], i * 158, TabsY, 150, 34);
                tabs[i].Click += (s, e) => ShowTab(name);
            }
            Add(hint, 40, 120, W - 80, 120);

            Add(desc, 0, ContentY, W - 290, ch);
            Add(details, W - 280, ContentY, 280, ch);
            desc.LinkClicked = Program.OpenUrl;
            details.LinkClicked = Program.OpenUrl;

            Add(verList, 0, ContentY, 380, ch - 54);
            Add(verInstall, 0, H - 44, 200, 44);
            Add(verScan, 208, H - 44, 172, 44);
            Add(verNotes, 392, ContentY, W - 392, ch);
            verNotes.LinkClicked = Program.OpenUrl;
            verList.SelectedChanged += (s, e) => FillVersionNotes();
            verInstall.Click += (s, e) => { SiteVersion v = SelectedVersion(); if (v != null) host.Install(mod, v); };
            verScan.Click += (s, e) => { SiteVersion v = SelectedVersion(); if (v != null && v.VtUrl != null) Program.OpenUrl(v.VtUrl); };

            Add(thread, 0, ContentY, W, ch - 100);
            Add(replyLabel, 0, H - 96, W - 330, 22);
            Add(cancelReply, W - 324, H - 98, 140, 24);
            Add(input, 0, H - 70, W - 184, 70);
            Add(post, W - 176, H - 70, 176, 70);
            thread.Reply += c => { if (EnsureSignedIn()) { replyTo = c; UpdateReplyLine(); input.Box.Focus(); } };
            thread.Delete += c => DeleteComment(c);
            cancelReply.Click += (s, e) => { replyTo = null; UpdateReplyLine(); };
            post.Click += (s, e) => Post();

            Add(bOpen, 0, ContentY, 96, 30);
            Add(bClosed, 100, ContentY, 96, 30);
            Add(bAll, 200, ContentY, 96, 30);
            bOpen.Click += (s, e) => { bugState = "open"; LoadBugs(); };
            bClosed.Click += (s, e) => { bugState = "closed"; LoadBugs(); };
            bAll.Click += (s, e) => { bugState = "all"; LoadBugs(); };
            Add(bugList, 0, ContentY + 36, BugW, ch - 36 - 54);
            Add(report, 0, H - 44, BugW, 44);
            bugList.SelectedChanged += (s, e) => LoadBug();
            report.Click += (s, e) => ReportBug();

            Show(null);
        }

        void Add(Control c, int x, int y, int w, int h)
        {
            Controls.Add(c);
            Place(c, x, y, w, h);
        }

        static void Place(Control c, int x, int y, int w, int h)
        {
            c.SetBounds(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h));
        }

        bool EnsureSignedIn()
        {
            return host.EnsureSignedIn();
        }

        /// <summary>Runs work on a background thread and the result on the UI thread, unless another mod was opened meanwhile.</summary>
        void Background<T>(Func<T> work, Action<T> done, Action<Exception> failed = null)
        {
            int seq = loadSeq;
            new Thread(() =>
            {
                T result = default(T);
                Exception error = null;
                try { result = work(); }
                catch (Exception ex) { error = ex; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (seq != loadSeq || IsDisposed) return;
                        if (error == null) done(result);
                        else if (failed != null) failed(error);
                        else host.Report(error.Message, Theme.Bad);
                    }));
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }

        // ------------------------------------------------------------------ showing a mod

        /// <summary>Shows a mod (null: the "pick a mod" text). Rows from the list are shown at once, the rest loads.</summary>
        public void Show(SiteMod m)
        {
            loadSeq++;
            mod = m;
            comments = null;
            bugs = null;
            bug = null;
            bugComments = null;
            replyTo = null;
            input.Text = "";
            header.Mod = m;
            if (m == null)
            {
                hint.Text = "Pick a mod on the left to see what it does, its versions and VirusTotal scans, comments and bug reports.";
                Fill();
                return;
            }
            Fill();
            if (!m.Detailed && host.Api != null && m.Slug != null)
            {
                string slug = m.Slug;
                Background(() => host.Api.Mod(slug), d => { mod = d; header.Mod = d; Fill(); if (tab == "comments") LoadComments(); if (tab == "bugs") LoadBugs(); });
            }
            else
            {
                if (tab == "comments") LoadComments();
                if (tab == "bugs") LoadBugs();
            }
        }

        /// <summary>The mod again from the site (after signing in: my vote, "mine" on comments).</summary>
        public void Reload()
        {
            if (mod == null || mod.Slug == null || host.Api == null) { Fill(); return; }
            string slug = mod.Slug;
            Background(() => host.Api.Mod(slug), d => { mod = d; header.Mod = d; Fill(); if (tab == "comments") LoadComments(); if (tab == "bugs") LoadBugs(); });
        }

        bool OnSite { get { return mod != null && mod.FromCatalog == null && host.Api != null && mod.Slug != null; } }

        public void ShowTab(string name)
        {
            tab = name;
            if (name == "comments" && comments == null) LoadComments();
            if (name == "bugs" && bugs == null) LoadBugs();
            Fill();
        }

        /// <summary>Everything visible from the current state (also called every 2 s by the window: install state).</summary>
        public void Fill()
        {
            bool has = mod != null;
            hint.Visible = !has;
            header.Visible = has;
            foreach (TkTab t in new[] { tOverview, tVersions, tComments, tBugs }) t.Visible = has;
            tOverview.Selected = tab == "overview";
            tVersions.Selected = tab == "versions";
            tComments.Selected = tab == "comments";
            tBugs.Selected = tab == "bugs";
            foreach (TkTab t in new[] { tOverview, tVersions, tComments, tBugs }) t.Invalidate();
            if (has)
            {
                tVersions.Text = "Versions" + (mod.Versions.Count > 1 ? " (" + mod.Versions.Count + ")" : "");
                tComments.Text = "Comments" + (mod.Detailed && OnSite ? " (" + mod.Comments + ")" : "");
                tBugs.Text = "Bugs" + (mod.Detailed && OnSite && mod.OpenBugs > 0 ? " (" + mod.OpenBugs + ")" : "");
            }
            bool ov = has && tab == "overview", vs = has && tab == "versions", cm = has && tab == "comments", bg = has && tab == "bugs";
            desc.Visible = details.Visible = ov;
            verList.Visible = verNotes.Visible = verInstall.Visible = verScan.Visible = vs;
            thread.Visible = cm || bg;
            replyLabel.Visible = input.Visible = post.Visible = (cm || (bg && bug != null)) && OnSite;
            bOpen.Visible = bClosed.Visible = bAll.Visible = bugList.Visible = report.Visible = bg;
            Place(thread, cm ? 0 : BugW + 12, ContentY, cm ? W : W - BugW - 12, H - ContentY - (OnSite ? 100 : 0));
            Place(replyLabel, cm ? 0 : BugW + 12, H - 96, (cm ? W : W - BugW - 12) - 330, 22);
            Place(input, cm ? 0 : BugW + 12, H - 70, (cm ? W : W - BugW - 12) - 184, 70);
            cancelReply.Visible = replyLabel.Visible && replyTo != null;
            if (!has) { Invalidate(); return; }

            header.Invalidate();
            FillHeaderButtons();
            if (ov) FillOverview();
            if (vs) FillVersions();
            if (cm) FillComments();
            if (bg) FillBugs();
        }

        void FillHeaderButtons()
        {
            SiteVersion latest = mod.Latest;
            ServerMod have = host.Installed(mod.Guid);
            bool newer = have != null && latest != null && Launcher.Compare(latest.Version ?? "0", have.Version ?? "0") > 0;
            if (!host.ServerReady) install.Text = "Server needed";
            else if (latest == null) install.Text = "No version";
            else if (have == null) install.Text = "Install " + latest.Version;
            else if (newer) install.Text = "Update to " + latest.Version;
            else install.Text = "Installed";
            install.Enabled = host.ServerReady && latest != null && !host.Busy && (have == null || newer);
            bool site = OnSite;
            voteUp.Visible = site;
            voteDown.Visible = site && mod.Downvotes;
            voteUp.Text = mod.MyVote > 0 ? "Upvoted" : "Upvote";
            voteDown.Text = mod.MyVote < 0 ? "Downvoted" : "Downvote";
            voteUp.Primary = mod.MyVote > 0;
            voteDown.Primary = mod.MyVote < 0;
            bool canVote = host.Api == null || !host.Api.SignedIn || !mod.Detailed || mod.CanVote;
            voteUp.Enabled = voteDown.Enabled = canVote && !posting;
            voteUp.Invalidate();
            voteDown.Invalidate();
            openSite.Visible = mod.Page != null;
        }

        void FillOverview()
        {
            var blocks = ModText.Blocks(string.IsNullOrEmpty(mod.Description) ? mod.Summary : mod.Description, null);
            desc.SetBlocks(blocks, mod.Detailed ? "The author wrote no description." : "Loading...");
            var d = new List<TkBlock>();
            SiteVersion latest = mod.Latest;
            if (latest != null)
                d.Add(new TkBlock { Title = "Latest version", Body = (latest.Version ?? "?") + (latest.Date > 0 ? ", " + Ago.Date(latest.Date) : "") + (latest.Size > 0 ? ", " + Ops.Size(latest.Size) : "")
                    + (latest.VtStatus != null ? "\nVirusTotal: " + latest.VtSummary : ""), BodyColor = latest.VtStatus != null ? latest.VtColor : (Color?)null,
                    Url = latest.VtUrl, LinkText = "VirusTotal report" });
            ServerMod have = host.Installed(mod.Guid);
            if (have != null) d.Add(new TkBlock { Title = "On your server", Body = "Version " + (have.Version ?? "?") + (have.Enabled ? "" : ", turned off") });
            if (mod.Dependencies.Count > 0)
                d.Add(new TkBlock { Title = "Requires", Body = string.Join("\n", mod.Dependencies.Select(x => (x.Name ?? x.Guid) + (x.Slug == null ? " (not on the site)" : host.Installed(x.Guid) != null ? " (installed)" : ""))) });
            if (mod.Team.Count > 0)
                d.Add(new TkBlock { Title = "Team", Body = string.Join("\n", mod.Team.Select(t => t.Key + "  (" + t.Value + ")")) });
            d.Add(new TkBlock { Title = "Details", Body = "Id: " + mod.Guid + (string.IsNullOrEmpty(mod.Side) ? "" : "\nRuns on: " + mod.Side)
                + (string.IsNullOrEmpty(mod.License) ? "" : "\nLicense: " + mod.License) + (mod.Created > 0 ? "\nPublished: " + Ago.Date(mod.Created) : ""),
                Url = string.IsNullOrEmpty(mod.Source) ? null : mod.Source, LinkText = "Source code" });
            details.SetBlocks(d, "");
        }

        void InstallLatest()
        {
            if (mod != null && mod.Latest != null) host.Install(mod, mod.Latest);
        }

        SiteVersion SelectedVersion()
        {
            TkRow row = verList.SelectedRow;
            return row == null || mod == null ? null : mod.Versions.FirstOrDefault(v => (v.Id + "|" + v.Version) == row.Key);
        }

        void FillVersions()
        {
            ServerMod have = host.Installed(mod.Guid);
            var rows = new List<TkRow>();
            foreach (SiteVersion v in mod.Versions)
            {
                bool installed = have != null && have.Version == v.Version;
                rows.Add(new TkRow
                {
                    Key = v.Id + "|" + v.Version,
                    Title = (v.Version ?? "?") + (v.Latest ? "   LATEST" : "") + (installed ? "   INSTALLED" : ""),
                    Detail = (Ago.Date(v.Date) + (v.Size > 0 ? "   " + Ops.Size(v.Size) : "") + (v.Downloads > 0 ? "   " + v.Downloads + " downloads" : "")).Trim(),
                    Right = v.VtStatus == null ? "" : !v.Scanned ? "NOT SCANNED" : v.VtMalicious > 0 ? "FLAGGED " + v.VtMalicious : "CLEAN",
                    RightColor = v.VtColor,
                });
            }
            verList.SetRows(rows, "No versions.");
            if (verList.SelectedRow == null && rows.Count > 0) verList.SelectKey(rows[0].Key);
            FillVersionNotes();
        }

        void FillVersionNotes()
        {
            SiteVersion v = SelectedVersion();
            if (v == null) { verNotes.SetBlocks(null, "Pick a version."); verInstall.Enabled = verScan.Enabled = false; return; }
            var blocks = ModText.Blocks(string.IsNullOrEmpty(v.Changelog) ? "No changelog." : v.Changelog, "Version " + v.Version);
            if (blocks.Count > 0) blocks[0].Date = Ago.Date(v.Date) + (v.Size > 0 ? "   " + Ops.Size(v.Size) : "");
            if (v.VtStatus != null)
                blocks.Add(new TkBlock
                {
                    Title = "VirusTotal", BodyColor = v.VtColor,
                    Body = v.VtSummary + (v.Scanned ? "\nmalicious " + v.VtMalicious + ", suspicious " + Math.Max(0, v.VtSuspicious) + ", undetected " + Math.Max(0, v.VtUndetected)
                        + ", harmless " + Math.Max(0, v.VtHarmless) + (v.VtChecked > 0 ? "\nScanned " + Ago.Of(v.VtChecked) : "") : "")
                        + (string.IsNullOrEmpty(v.Sha256) ? "" : "\nSHA-256 " + v.Sha256),
                    Url = v.VtUrl, LinkText = "Full report",
                });
            if (v.Dependencies.Count > 0) blocks.Add(new TkBlock { Title = "Requires", Body = string.Join("\n", v.Dependencies) });
            verNotes.SetBlocks(blocks, "");
            ServerMod have = host.Installed(mod.Guid);
            bool same = have != null && have.Version == v.Version;
            verInstall.Text = !host.ServerReady ? "Server needed" : same ? "Installed" : have == null ? "Install " + v.Version
                : Launcher.Compare(v.Version ?? "0", have.Version ?? "0") > 0 ? "Update to " + v.Version : "Go back to " + v.Version;
            verInstall.Enabled = host.ServerReady && !host.Busy && !same && !string.IsNullOrEmpty(v.Download);
            verScan.Enabled = v.VtUrl != null;
        }

        // ------------------------------------------------------------------ comments and bugs

        string NoApiText { get { return "This mod site has no comments for the launcher (only the mod list). Open the mod on the site to see them."; } }

        void LoadComments()
        {
            if (!OnSite) { comments = new List<SiteComment>(); Fill(); return; }
            string slug = mod.Slug;
            Background(() => host.Api.Comments(slug), list => { comments = list; Fill(); });
        }

        void FillComments()
        {
            string empty = !OnSite ? NoApiText : comments == null ? "Loading comments..." : "No comments yet. Be the first.";
            thread.SetItems(comments, empty, OnSite, true);
            UpdateReplyLine();
        }

        void UpdateReplyLine()
        {
            bool signed = host.Api != null && host.Api.SignedIn;
            if (!signed) replyLabel.Text = "Sign in to comment (the POST button asks).";
            else if (replyTo != null) replyLabel.Text = "Replying to " + (replyTo.Author ?? "a comment") + ":";
            else replyLabel.Text = tab == "bugs" && bug != null ? "Add to this bug report as " + host.Api.User.Name + ":" : "Comment as " + host.Api.User.Name + ":";
            replyLabel.Invalidate();
            cancelReply.Visible = replyLabel.Visible && replyTo != null;
            post.Enabled = !posting;
        }

        void Post()
        {
            if (!OnSite || posting) return;
            if (!EnsureSignedIn()) return;
            string text = input.Text.Trim();
            if (text.Length < 2) { host.Report("Write something first.", Theme.Bad); return; }
            string slug = mod.Slug;
            int bugId = tab == "bugs" && bug != null ? bug.Id : 0;
            int parent = replyTo != null ? replyTo.Id : 0;
            posting = true;
            UpdateReplyLine();
            Background(() => host.Api.Comment(slug, bugId, text, parent), id =>
            {
                posting = false;
                input.Text = "";
                replyTo = null;
                host.Report("Posted.", Theme.Good);
                if (bugId > 0) LoadBug(); else { mod.Comments++; LoadComments(); }
            }, ex => { posting = false; UpdateReplyLine(); host.Report(ex.Message, Theme.Bad); });
        }

        void DeleteComment(SiteComment c)
        {
            if (MessageBox.Show(FindForm(), "Delete your comment?\n\n" + (c.Body.Length > 200 ? c.Body.Substring(0, 200) + "..." : c.Body), "Delete comment",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            int id = c.Id;
            Background(() => { host.Api.DeleteComment(id); return true; }, ok =>
            {
                host.Report("Comment deleted.", Theme.Good);
                if (tab == "bugs" && bug != null) LoadBug(); else LoadComments();
            });
        }

        void Vote(string value)
        {
            if (!OnSite || posting) return;
            if (!EnsureSignedIn()) return;
            posting = true;
            FillHeaderButtons();
            SiteMod m = mod;
            Background(() => { host.Api.Vote(m, value); return true; }, ok => { posting = false; Fill(); },
                ex => { posting = false; Fill(); host.Report(ex.Message, Theme.Bad); });
        }

        void LoadBugs()
        {
            bOpen.Selected = bugState == "open";
            bClosed.Selected = bugState == "closed";
            bAll.Selected = bugState == "all";
            foreach (TkTab t in new[] { bOpen, bClosed, bAll }) t.Invalidate();
            if (!OnSite) { bugs = new List<SiteBug>(); Fill(); return; }
            string slug = mod.Slug, state = bugState;
            bugs = null;
            Fill();
            Background(() => host.Api.Bugs(slug, state), list => { bugs = list; Fill(); });
        }

        void FillBugs()
        {
            var rows = new List<TkRow>();
            if (bugs != null)
                foreach (SiteBug b in bugs)
                    rows.Add(new TkRow
                    {
                        Key = b.Id.ToString(), Title = b.Title,
                        Detail = "#" + b.Id + "  " + (b.Author ?? "") + "  " + Ago.Of(b.Updated) + (b.Replies > 0 ? "  " + b.Replies + " repl" + (b.Replies == 1 ? "y" : "ies") : ""),
                        Right = (b.StatusLabel ?? b.Status ?? "").ToUpperInvariant(), RightColor = b.Open ? Theme.Notify : Theme.TextDim,
                    });
            bugList.SetRows(rows, !OnSite ? "No bug reports here: open the mod on the site." : bugs == null ? "Loading..." : bugState == "open" ? "No open bug reports." : "None.");
            report.Enabled = OnSite;
            if (bug != null && bugComments != null)
            {
                var items = new List<SiteComment> { new SiteComment { IsHeader = true, Title = "#" + bug.Id + "  " + bug.Title, Author = bug.Author, Body = bug.Body ?? "",
                    Created = bug.Created, Kind = "comment", Mine = bug.Mine, TeamRole = null } };
                items.AddRange(bugComments);
                thread.SetItems(items, "", true, true);
            }
            else thread.SetItems(null, bugList.SelectedRow != null ? "Loading the report..." : "Pick a bug report to read it and its discussion.", false, false);
            UpdateReplyLine();
        }

        void LoadBug()
        {
            TkRow row = bugList.SelectedRow;
            if (row == null || !OnSite) { bug = null; bugComments = null; Fill(); return; }
            int id = int.Parse(row.Key);
            string slug = mod.Slug;
            if (bug == null || bug.Id != id) { bug = null; bugComments = null; replyTo = null; Fill(); }
            List<SiteComment> list = null;
            Background(() => host.Api.Bug(slug, id, out list), b => { bug = b; bugComments = list; Fill(); });
        }

        void ReportBug()
        {
            if (!OnSite || !EnsureSignedIn()) return;
            using (var dialog = new BugDialog(host.Api, mod))
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
                host.Report("Bug report sent. The mod's team was told.", Theme.Good);
                mod.OpenBugs++;
                bugState = "open";
                LoadBugs();
            }
        }
    }

    /// <summary>Signing the launcher in: the site gives a code, the user approves it on the site's /link page (logged in
    /// there, 2FA included); this window asks the site every few seconds until it is approved.</summary>
    sealed class SignInDialog : TkDialog
    {
        readonly ModApi api;
        readonly TkLabel intro = new TkLabel("", 15) { Wrap = true };
        readonly TkLabel code = new TkLabel("", 44, true) { Align = StringAlignment.Center, Color = Color.White };
        readonly TkLabel state = new TkLabel("Asking the site for a code...", 14) { Color = Theme.TextDim, Wrap = true, Align = StringAlignment.Center };
        readonly TkButton open = new TkButton("Open the sign-in page", true), copy = new TkButton("Copy code"), cancelButton = new TkButton("Cancel");
        ModApi.LinkRequest request;
        volatile bool closed;

        public SignInDialog(ModApi api) : base("Sign in to the mod site", 640, 400)
        {
            this.api = api;
            Controls.Add(intro);
            Place(intro, 28, 58, 584, 66);
            intro.Text = "Signing in lets the launcher vote, comment and report bugs as you on " + api.Host + ". Open the sign-in page, log in there if asked, and type this code:";
            Controls.Add(code);
            Place(code, 28, 132, 584, 70);
            Controls.Add(state);
            Place(state, 28, 210, 584, 48);
            Controls.Add(open);
            Controls.Add(copy);
            Controls.Add(cancelButton);
            Place(open, 28, 272, 360, 48);
            Place(copy, 400, 272, 212, 48);
            Place(cancelButton, 400, 334, 212, 40);
            open.Enabled = copy.Enabled = false;
            open.Click += (s, e) => { if (request != null) Program.OpenUrl(request.VerifyUrl); };
            copy.Click += (s, e) => { try { if (request != null) Clipboard.SetText(request.UserCode); state.Set("Code copied.", Theme.TextDim); } catch (Exception) { } };
            cancelButton.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            FormClosed += (s, e) => closed = true;
            Shown += (s, e) => new Thread(Work) { IsBackground = true }.Start();
        }

        void Ui(Action a)
        {
            try { if (!closed) BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        void Work()
        {
            try
            {
                request = api.StartLink();
                Ui(() =>
                {
                    code.Text = request.UserCode;
                    code.Invalidate();
                    open.Enabled = copy.Enabled = true;
                    state.Set("Waiting for you to approve it on " + request.VerifyUrl + " (the code works for " + request.ExpiresIn / 60 + " minutes).", Theme.TextDim);
                    Program.OpenUrl(request.VerifyUrl);
                });
                DateTime until = DateTime.UtcNow.AddSeconds(request.ExpiresIn);
                while (!closed && DateTime.UtcNow < until)
                {
                    Thread.Sleep(request.Interval * 1000);
                    if (closed) return;
                    string status;
                    try { status = api.PollLink(request); }
                    catch (ApiException ex) when (ex.Status == 429 || ex.Status == 0) { continue; }
                    if (status == "approved")
                    {
                        Ui(() => { DialogResult = DialogResult.OK; Close(); });
                        return;
                    }
                    if (status == "denied") { Ui(() => state.Set("The request was refused on the site. Close this window and try again.", Theme.Bad)); return; }
                    if (status == "expired") break;
                }
                Ui(() => state.Set("The code ran out. Close this window and sign in again.", Theme.Bad));
            }
            catch (Exception ex)
            {
                Ui(() => state.Set(ex.Message, Theme.Bad));
            }
        }
    }

    /// <summary>Reporting a bug: title, the version it happened with, what happened.</summary>
    sealed class BugDialog : TkDialog
    {
        readonly ModApi api;
        readonly SiteMod mod;
        readonly TkInput title = new TkInput(), body = new TkInput(true);
        readonly List<TkTab> versionTabs = new List<TkTab>();
        readonly TkLabel error = new TkLabel("", 14) { Color = Theme.Bad, Wrap = true };
        readonly TkButton send = new TkButton("Send report", true), cancelButton = new TkButton("Cancel");
        int versionId;

        public BugDialog(ModApi api, SiteMod mod) : base("Report a bug: " + mod.Name, 760, 560)
        {
            this.api = api;
            this.mod = mod;
            Caption("Title (what goes wrong, in a few words)", 28, 56, 600);
            Controls.Add(title);
            Place(title, 28, 78, 704, 40);
            title.Box.MaxLength = 120;
            Caption("Version", 28, 130, 300);
            int x = 28;
            foreach (SiteVersion v in mod.Versions.Take(5))
            {
                var t = new TkTab(v.Version ?? "?");
                int id = v.Id;
                Controls.Add(t);
                Place(t, x, 152, 132, 32);
                t.Click += (s, e) => SelectVersion(id);
                t.Tag = id;
                versionTabs.Add(t);
                x += 140;
            }
            SiteVersion latest = mod.Latest;
            SelectVersion(latest != null ? latest.Id : 0);
            Caption("What happened, and how to make it happen again", 28, 198, 600);
            Controls.Add(body);
            Place(body, 28, 220, 704, 230);
            body.Box.MaxLength = 10000;
            Controls.Add(error);
            Place(error, 28, 456, 704, 40);
            Controls.Add(send);
            Controls.Add(cancelButton);
            Place(send, 444, 500, 288, 44);
            Place(cancelButton, 28, 500, 180, 44);
            cancelButton.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            send.Click += (s, e) => Send();
        }

        void SelectVersion(int id)
        {
            versionId = id;
            foreach (TkTab t in versionTabs) { t.Selected = (int)t.Tag == id; t.Invalidate(); }
        }

        void Send()
        {
            string t = title.Text.Trim(), b = body.Text.Trim();
            if (t.Length < 5) { error.Set("Give the report a short title (5-120 characters).", Theme.Bad); return; }
            if (b.Length < 15) { error.Set("Describe what happened and how to make it happen again.", Theme.Bad); return; }
            send.Enabled = false;
            error.Set("Sending...", Theme.TextDim);
            string slug = mod.Slug;
            int version = versionId;
            new Thread(() =>
            {
                string problem = null;
                try { api.ReportBug(slug, t, b, version); }
                catch (Exception ex) { problem = ex.Message; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (problem == null) { DialogResult = DialogResult.OK; Close(); return; }
                        send.Enabled = true;
                        error.Set(problem, Theme.Bad);
                    }));
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }
    }
}
