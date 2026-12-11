// 1.6 (user, 2026-12-09: "The mod website now has a lot of new functionality ... versions, descriptions, virustotal
// scans, comments, votes, images ... You'll need to edit the launcher to support all of this"; chosen: sign in from the
// launcher). The site's launcher API (ModSite/app/pages/api.php, /api/v1): browsing needs no account; voting, comments
// and bug reports use a token the user approves on the site (/link), stored here encrypted for this Windows user.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace EftInstaller
{
    sealed class ApiException : Exception
    {
        public readonly int Status;
        public ApiException(int status, string message) : base(message) { Status = status; }
    }

    sealed class SiteUser
    {
        public string Name, Avatar, Role, Page;
        public bool Verified;
    }

    sealed class SiteVersion
    {
        public int Id;
        public string Version, Changelog, Sha256, Download, Side, VtStatus, VtUrl;
        public long Size, Date, Downloads, VtChecked;
        public bool Latest;
        public int VtMalicious = -1, VtSuspicious = -1, VtUndetected = -1, VtHarmless = -1;
        public List<string> Dependencies = new List<string>();

        public bool Scanned { get { return VtStatus == "done" && VtMalicious >= 0; } }

        /// <summary>"Clean: 0 of 66 engines" style summary of the VirusTotal scan.</summary>
        public string VtSummary
        {
            get
            {
                if (!Scanned) return "Not scanned yet";
                int engines = Math.Max(0, VtMalicious) + Math.Max(0, VtSuspicious) + Math.Max(0, VtUndetected) + Math.Max(0, VtHarmless);
                if (VtMalicious > 0) return VtMalicious + " of " + engines + " engines flag it";
                if (VtSuspicious > 0) return "Clean, " + VtSuspicious + " of " + engines + " call it suspicious";
                return "Clean: 0 of " + engines + " engines";
            }
        }

        public Color VtColor { get { return !Scanned ? Theme.TextDim : VtMalicious > 0 ? Theme.Bad : VtSuspicious > 0 ? Theme.Notify : Theme.Good; } }
    }

    sealed class SiteDependency
    {
        public string Guid, Slug, Name;
    }

    sealed class SiteMod
    {
        public string Slug, Guid, Name, Summary, Author, Side, Icon, Banner, Version, Page, Description, License, Source, AuthorAvatar;
        public List<string> Tags = new List<string>();
        public long Updated, Downloads, Created;
        public int Score, VotesUp, VotesDown, MyVote, Comments, OpenBugs, PeriodScore = int.MinValue;
        public bool CanVote, Downvotes = true, Detailed;
        public List<SiteVersion> Versions = new List<SiteVersion>();
        public List<KeyValuePair<string, string>> Team = new List<KeyValuePair<string, string>>();
        public List<SiteDependency> Dependencies = new List<SiteDependency>();
        /// <summary>No API on the site: made from the mod catalog (mods.json), latest version only.</summary>
        public CatalogMod FromCatalog;

        public SiteVersion Latest { get { return Versions.FirstOrDefault(v => v.Latest) ?? Versions.FirstOrDefault(); } }
    }

    sealed class SiteComment
    {
        public int Id, ParentId, Depth;
        public string Kind, Author, Avatar, TeamRole, ReplyTo, Body, Title;
        public long Created, Edited;
        public bool Deleted, Mine, Staff;
        /// <summary>The bug report itself, drawn as the first entry of its discussion.</summary>
        public bool IsHeader;
    }

    sealed class SiteBug
    {
        public int Id, Replies;
        public string Title, Status, StatusLabel, Author, Version, Body, Page;
        public bool Open, Mine;
        public long Created, Updated;
    }

    sealed class SitePage
    {
        public List<SiteMod> Mods = new List<SiteMod>();
        public int Total, Page, Pages;
    }

    /// <summary>The mod site's API. One instance per site address; Token/User when signed in.</summary>
    sealed class ModApi
    {
        public readonly string Base;
        public string Token;
        public SiteUser User;
        /// <summary>The token was refused (signed out on the site, expired): the window shows "Sign in" again.</summary>
        public event Action SignedOut = delegate { };

        public ModApi(string baseUrl)
        {
            Base = baseUrl.TrimEnd('/');
            string user;
            Token = ModAuth.Load(Base, out user);
            if (Token != null) User = new SiteUser { Name = user };
        }

        public string Host { get { try { return new Uri(Base).Host; } catch (Exception) { return Base; } } }

        public bool SignedIn { get { return Token != null; } }

        /// <summary>A usable site address: absolute http(s) without query; plain http only for this PC (the token must not
        /// travel unencrypted). Null otherwise.</summary>
        public static string CheckBase(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            Uri u;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return null;
            if (u.Scheme != Uri.UriSchemeHttps && !(u.Scheme == Uri.UriSchemeHttp && IsLocal(u.Host))) return null;
            if (!string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.UserInfo)) return null;
            return u.GetLeftPart(UriPartial.Path).TrimEnd('/');
        }

        public static bool IsLocal(string host)
        {
            return host == "localhost" || host == "127.0.0.1" || host == "[::1]";
        }

        // ------------------------------------------------------------------ HTTP

        Dictionary<string, object> Call(string method, string path, Dictionary<string, object> body)
        {
            var request = (HttpWebRequest)WebRequest.Create(Base + path);
            request.Method = method;
            request.UserAgent = Ops.UserAgent + " mods";
            request.Accept = "application/json";
            // never follow a redirect: the token goes to this site only
            request.AllowAutoRedirect = false;
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;
            if (Token != null)
            {
                request.Headers["Authorization"] = "Bearer " + Token;
                request.Headers["X-ARP-Token"] = Token;
            }
            if (body != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
                request.ContentType = "application/json; charset=utf-8";
                request.ContentLength = data.Length;
                using (Stream s = request.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            HttpWebResponse response;
            try
            {
                response = (HttpWebResponse)request.GetResponse();
            }
            catch (WebException ex)
            {
                response = ex.Response as HttpWebResponse;
                if (response == null) throw new ApiException(0, "The mod site is not reachable: " + ex.Message);
            }
            using (response)
            {
                int status = (int)response.StatusCode;
                string text;
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8)) text = ReadCapped(reader, 4 * 1024 * 1024);
                if (status >= 300 && status < 400)
                    throw new ApiException(status, "The mod site sent the launcher to another address (" + response.Headers["Location"] + "). The site address in the update feed (modSite) needs to be that one.");
                Dictionary<string, object> json = null;
                try { json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text) as Dictionary<string, object>; }
                catch (Exception) { }
                if (status >= 400)
                {
                    string message = Feed.Str(json, "error") ?? ("The mod site answered " + status + ".");
                    if (status == 401 && Token != null)
                    {
                        Token = null;
                        User = null;
                        ModAuth.Clear();
                        SignedOut();
                    }
                    throw new ApiException(status, message);
                }
                if (json == null) throw new ApiException(status, "The mod site's answer is not readable (is " + Base + " the mod site?).");
                return json;
            }
        }

        static string ReadCapped(StreamReader reader, int max)
        {
            var sb = new StringBuilder();
            var buffer = new char[8192];
            int n;
            while ((n = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                sb.Append(buffer, 0, n);
                if (sb.Length > max) throw new ApiException(0, "The mod site's answer is too large.");
            }
            return sb.ToString();
        }

        static string Q(string value)
        {
            return Uri.EscapeDataString(value ?? "");
        }

        static string Seg(string value)
        {
            // slugs are [A-Za-z0-9_.-]; anything else is refused instead of escaped
            if (string.IsNullOrEmpty(value) || !Regex.IsMatch(value, @"^[A-Za-z0-9_.-]{1,120}$") || value.Contains("..")) throw new ApiException(0, "Not a mod: " + value);
            return value;
        }

        // ------------------------------------------------------------------ reading

        public SitePage List(string search, string sort, string period, string tag, int page)
        {
            var json = Call("GET", "/api/v1/mods?per_page=40&page=" + page + "&sort=" + Q(sort) + "&period=" + Q(period) + "&tag=" + Q(tag) + "&q=" + Q(search), null);
            var result = new SitePage { Total = (int)Feed.Num(json, "total"), Page = (int)Feed.Num(json, "page"), Pages = (int)Feed.Num(json, "pages") };
            foreach (var m in Feed.Objects(json, "mods")) result.Mods.Add(ReadMod(m));
            return result;
        }

        public SiteMod Mod(string slug)
        {
            SiteMod mod = ReadMod(Call("GET", "/api/v1/mods/" + Seg(slug), null));
            mod.Detailed = true;
            return mod;
        }

        public List<SiteComment> Comments(string slug)
        {
            return Feed.Objects(Call("GET", "/api/v1/mods/" + Seg(slug) + "/comments", null), "comments").Select(ReadComment).ToList();
        }

        public List<SiteBug> Bugs(string slug, string state)
        {
            return Feed.Objects(Call("GET", "/api/v1/mods/" + Seg(slug) + "/bugs?state=" + Q(state), null), "bugs").Select(ReadBug).ToList();
        }

        public SiteBug Bug(string slug, int id, out List<SiteComment> comments)
        {
            var json = Call("GET", "/api/v1/mods/" + Seg(slug) + "/bugs/" + id, null);
            comments = Feed.Objects(json, "comments").Select(ReadComment).ToList();
            return ReadBug(Feed.Obj(json, "bug"));
        }

        public SiteUser Me()
        {
            User = ReadUser(Feed.Obj(Call("GET", "/api/v1/me", null), "user"));
            if (User != null) ModAuth.Save(Base, Token, User.Name);
            return User;
        }

        // ------------------------------------------------------------------ acting (signed in)

        /// <summary>Votes "up" or "down" (the same again takes it back); updates the mod's score and my vote.</summary>
        public void Vote(SiteMod mod, string value)
        {
            var json = Call("POST", "/api/v1/mods/" + Seg(mod.Slug) + "/vote", new Dictionary<string, object> { { "value", value } });
            mod.MyVote = (int)Feed.Num(json, "my_vote");
            mod.Score = (int)Feed.Num(json, "score");
            mod.VotesUp = (int)Feed.Num(json, "votes_up");
            mod.VotesDown = (int)Feed.Num(json, "votes_down");
        }

        public int Comment(string slug, int bugId, string body, int parentId)
        {
            string path = "/api/v1/mods/" + Seg(slug) + (bugId > 0 ? "/bugs/" + bugId : "") + "/comments";
            return (int)Feed.Num(Call("POST", path, new Dictionary<string, object> { { "body", body }, { "parent_id", parentId } }), "id");
        }

        public void DeleteComment(int id)
        {
            Call("POST", "/api/v1/comments/" + id + "/delete", new Dictionary<string, object>());
        }

        public int ReportBug(string slug, string title, string body, int versionId)
        {
            return (int)Feed.Num(Call("POST", "/api/v1/mods/" + Seg(slug) + "/bugs", new Dictionary<string, object>
                { { "title", title }, { "body", body }, { "version_id", versionId } }), "id");
        }

        public void SignOut()
        {
            try { if (Token != null) Call("POST", "/api/v1/logout", new Dictionary<string, object>()); }
            catch (Exception) { }
            Token = null;
            User = null;
            ModAuth.Clear();
        }

        // ------------------------------------------------------------------ signing in (the site's /link page)

        public sealed class LinkRequest
        {
            public string DeviceCode, UserCode, VerifyUrl;
            public int Interval = 3, ExpiresIn = 600;
        }

        public LinkRequest StartLink()
        {
            string client = "Launcher " + Config.Version + " on " + Environment.MachineName;
            var json = Call("POST", "/api/v1/link/start", new Dictionary<string, object> { { "client", client } });
            var r = new LinkRequest
            {
                DeviceCode = Feed.Str(json, "device_code"), UserCode = Feed.Str(json, "user_code"), VerifyUrl = Feed.Str(json, "verify_url"),
                Interval = Math.Max(2, (int)Feed.Num(json, "interval")), ExpiresIn = Math.Max(60, (int)Feed.Num(json, "expires_in")),
            };
            // the page to open must be on this site
            if (r.VerifyUrl == null || !r.VerifyUrl.StartsWith(Base + "/", StringComparison.OrdinalIgnoreCase)) r.VerifyUrl = Base + "/link";
            if (string.IsNullOrEmpty(r.DeviceCode) || string.IsNullOrEmpty(r.UserCode)) throw new ApiException(0, "The mod site did not give a sign-in code.");
            return r;
        }

        /// <summary>"pending", "denied", "expired" or "approved" (then signed in and saved).</summary>
        public string PollLink(LinkRequest r)
        {
            var json = Call("POST", "/api/v1/link/poll", new Dictionary<string, object> { { "device_code", r.DeviceCode } });
            string status = Feed.Str(json, "status") ?? "expired";
            if (status != "approved") return status;
            string token = Feed.Str(json, "token");
            if (string.IsNullOrEmpty(token) || !Regex.IsMatch(token, @"^arp_[A-Za-z0-9_-]{43}$")) return "expired";
            Token = token;
            User = ReadUser(Feed.Obj(json, "user")) ?? new SiteUser { Name = "?" };
            ModAuth.Save(Base, Token, User.Name);
            return status;
        }

        // ------------------------------------------------------------------ JSON -> objects

        static bool Bool(Dictionary<string, object> o, string key)
        {
            object v;
            return o != null && o.TryGetValue(key, out v) && v is bool && (bool)v;
        }

        static int IntOr(Dictionary<string, object> o, string key, int fallback)
        {
            object v;
            if (o == null || !o.TryGetValue(key, out v) || v == null) return fallback;
            try { return Convert.ToInt32(v); } catch (Exception) { return fallback; }
        }

        static List<string> Strings(Dictionary<string, object> o, string key)
        {
            object v;
            var list = new List<string>();
            if (o != null && o.TryGetValue(key, out v) && v is object[])
                foreach (object item in (object[])v) if (item is string) list.Add((string)item);
            return list;
        }

        static SiteUser ReadUser(Dictionary<string, object> u)
        {
            if (u == null) return null;
            return new SiteUser { Name = Feed.Str(u, "name"), Avatar = Feed.Str(u, "avatar"), Role = Feed.Str(u, "role"), Page = Feed.Str(u, "page"), Verified = Bool(u, "verified") };
        }

        static SiteMod ReadMod(Dictionary<string, object> m)
        {
            var mod = new SiteMod
            {
                Slug = Feed.Str(m, "slug"), Guid = Feed.Str(m, "guid"), Name = Feed.Str(m, "name"), Summary = Feed.Str(m, "summary"),
                Author = Feed.Str(m, "author"), Side = Feed.Str(m, "side"), Icon = Feed.Str(m, "icon"), Banner = Feed.Str(m, "banner"),
                Version = Feed.Str(m, "version"), Page = Feed.Str(m, "page"), Description = Feed.Str(m, "description"), License = Feed.Str(m, "license"),
                Source = Feed.Str(m, "source"), AuthorAvatar = Feed.Str(m, "author_avatar"), Tags = Strings(m, "tags"),
                Updated = Feed.Num(m, "updated"), Downloads = Feed.Num(m, "downloads"), Created = Feed.Num(m, "created"),
                Score = IntOr(m, "score", 0), VotesUp = IntOr(m, "votes_up", 0), VotesDown = IntOr(m, "votes_down", 0), MyVote = IntOr(m, "my_vote", 0),
                Comments = IntOr(m, "comments", 0), OpenBugs = IntOr(m, "open_bugs", 0), PeriodScore = IntOr(m, "period_score", int.MinValue),
                CanVote = Bool(m, "can_vote"), Downvotes = !m.ContainsKey("downvotes") || Bool(m, "downvotes"),
            };
            if (string.IsNullOrEmpty(mod.Name)) mod.Name = mod.Slug;
            foreach (var t in Feed.Objects(m, "team")) mod.Team.Add(new KeyValuePair<string, string>(Feed.Str(t, "name"), Feed.Str(t, "role")));
            foreach (var d in Feed.Objects(m, "dependencies")) mod.Dependencies.Add(new SiteDependency { Guid = Feed.Str(d, "guid"), Slug = Feed.Str(d, "slug"), Name = Feed.Str(d, "name") });
            foreach (var v in Feed.Objects(m, "versions"))
            {
                var vt = Feed.Obj(v, "virustotal");
                mod.Versions.Add(new SiteVersion
                {
                    Id = IntOr(v, "id", 0), Version = Feed.Str(v, "version"), Changelog = Feed.Str(v, "changelog"), Sha256 = Feed.Str(v, "sha256"),
                    Download = Feed.Str(v, "download"), Side = Feed.Str(v, "side"), Size = Feed.Num(v, "size"), Date = Feed.Num(v, "date"),
                    Downloads = Feed.Num(v, "downloads"), Latest = Bool(v, "latest"), Dependencies = Strings(v, "dependencies"),
                    VtStatus = Feed.Str(vt, "status"), VtUrl = Feed.Str(vt, "url"), VtChecked = Feed.Num(vt, "checked"),
                    VtMalicious = IntOr(vt, "malicious", -1), VtSuspicious = IntOr(vt, "suspicious", -1), VtUndetected = IntOr(vt, "undetected", -1), VtHarmless = IntOr(vt, "harmless", -1),
                });
            }
            return mod;
        }

        static SiteComment ReadComment(Dictionary<string, object> c)
        {
            return new SiteComment
            {
                Id = IntOr(c, "id", 0), ParentId = IntOr(c, "parent_id", 0), Depth = IntOr(c, "depth", 0), Kind = Feed.Str(c, "kind") ?? "comment",
                Author = Feed.Str(c, "author"), Avatar = Feed.Str(c, "avatar"), TeamRole = Feed.Str(c, "team_role"), ReplyTo = Feed.Str(c, "reply_to"),
                Body = Feed.Str(c, "body") ?? "", Created = Feed.Num(c, "created"), Edited = Feed.Num(c, "edited"),
                Deleted = Bool(c, "deleted"), Mine = Bool(c, "mine"), Staff = Bool(c, "staff"),
            };
        }

        static SiteBug ReadBug(Dictionary<string, object> b)
        {
            if (b == null) return null;
            return new SiteBug
            {
                Id = IntOr(b, "id", 0), Title = Feed.Str(b, "title"), Status = Feed.Str(b, "status"), StatusLabel = Feed.Str(b, "status_label"),
                Open = Bool(b, "open"), Author = Feed.Str(b, "author"), Version = Feed.Str(b, "version"), Created = Feed.Num(b, "created"),
                Updated = Feed.Num(b, "updated"), Replies = IntOr(b, "replies", 0), Body = Feed.Str(b, "body"), Mine = Bool(b, "mine"), Page = Feed.Str(b, "page"),
            };
        }

        /// <summary>A catalog entry for installing this version (InstallFromCatalog checks the SHA-256).</summary>
        public static CatalogMod ToCatalog(SiteMod mod, SiteVersion v)
        {
            return new CatalogMod
            {
                Guid = mod.Guid, Name = mod.Name, Version = v.Version, Author = mod.Author, Description = mod.Summary, Side = v.Side ?? mod.Side,
                Url = v.Download, Sha256 = v.Sha256, Size = v.Size, Notes = v.Changelog, Page = mod.Page,
            };
        }

        /// <summary>A mod row without the API: from the catalog (mods.json).</summary>
        public static SiteMod FromCatalogMod(CatalogMod c)
        {
            var v = new SiteVersion { Version = c.Version, Changelog = c.Notes, Sha256 = c.Sha256, Download = c.Url, Size = c.Size, Latest = true, Side = c.Side };
            return new SiteMod
            {
                Slug = null, Guid = c.Guid, Name = c.Name, Summary = c.Description, Author = c.Author, Side = c.Side, Version = c.Version, Page = c.Page,
                Description = c.Description, Versions = new List<SiteVersion> { v }, FromCatalog = c, Detailed = true,
            };
        }
    }

    /// <summary>The launcher's sign-in on the mod site: HKCU\Software\EFTAlphaReconstruction\Installer\ModSite, the token
    /// encrypted with Windows' DPAPI for this Windows user (another account or PC cannot read it).</summary>
    static class ModAuth
    {
        const string Key = @"Software\EFTAlphaReconstruction\Installer\ModSite";
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("arp-launcher-mod-token");

        public static string Load(string site, out string user)
        {
            user = null;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key))
                {
                    if (k == null || !string.Equals(k.GetValue("Site") as string, site, StringComparison.OrdinalIgnoreCase)) return null;
                    string sealedToken = k.GetValue("Token") as string;
                    if (string.IsNullOrEmpty(sealedToken)) return null;
                    byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(sealedToken), Entropy, DataProtectionScope.CurrentUser);
                    user = k.GetValue("User") as string;
                    return Encoding.UTF8.GetString(plain);
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static void Save(string site, string token, string user)
        {
            try
            {
                byte[] sealedToken = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    k.SetValue("Site", site);
                    k.SetValue("Token", Convert.ToBase64String(sealedToken));
                    k.SetValue("User", user ?? "");
                }
            }
            catch (Exception ex)
            {
                Program.Log("mod site: could not store the sign-in: " + ex.Message);
            }
        }

        public static void Clear()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(Key, false); }
            catch (Exception) { }
        }
    }

    /// <summary>Mod icons, banners and avatars from the site: loaded in the background (one STA thread, Windows' own image
    /// codecs through WPF, so WebP works), kept for the session. Only from the mod site itself and GitHub's raw image hosts,
    /// at most 8 MB and 16 megapixels each.</summary>
    static class ModImages
    {
        static readonly object sync = new object();
        static readonly Dictionary<string, Image> cache = new Dictionary<string, Image>();
        static readonly HashSet<string> failed = new HashSet<string>();
        static readonly Queue<string> queue = new Queue<string>();
        static readonly HashSet<string> queued = new HashSet<string>();
        static readonly List<Action> listeners = new List<Action>();
        static Thread thread;
        public static string SiteHost;

        /// <summary>Called (on the loader thread) after a picture arrived.</summary>
        public static void OnLoaded(Action a)
        {
            lock (sync) listeners.Add(a);
        }

        public static void RemoveListener(Action a)
        {
            lock (sync) listeners.Remove(a);
        }

        /// <summary>The picture, or null while it loads (OnLoaded listeners are told) or when it cannot be shown.</summary>
        public static Image Get(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            lock (sync)
            {
                Image img;
                if (cache.TryGetValue(url, out img)) return img;
                if (failed.Contains(url) || queued.Contains(url)) return null;
                if (!Allowed(url)) { failed.Add(url); return null; }
                queued.Add(url);
                queue.Enqueue(url);
                if (thread == null)
                {
                    thread = new Thread(Loop) { IsBackground = true, Name = "mod pictures" };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                }
                Monitor.PulseAll(sync);
            }
            return null;
        }

        static bool Allowed(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            string host = u.Host.ToLowerInvariant();
            bool site = SiteHost != null && host == SiteHost.ToLowerInvariant();
            if (u.Scheme == Uri.UriSchemeHttp) return site && ModApi.IsLocal(host);
            if (u.Scheme != Uri.UriSchemeHttps) return false;
            return site || host == "raw.githubusercontent.com" || host == "user-images.githubusercontent.com";
        }

        static void Loop()
        {
            while (true)
            {
                string url;
                lock (sync)
                {
                    while (queue.Count == 0) Monitor.Wait(sync);
                    url = queue.Dequeue();
                }
                Image img = null;
                try { img = Decode(Download(url)); }
                catch (Exception ex) { Program.Log("mod picture " + url + ": " + ex.Message); }
                Action[] tell;
                lock (sync)
                {
                    queued.Remove(url);
                    if (img != null) cache[url] = img;
                    else failed.Add(url);
                    tell = listeners.ToArray();
                }
                foreach (Action a in tell)
                {
                    try { a(); } catch (Exception) { }
                }
            }
        }

        static byte[] Download(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = Ops.UserAgent + " mods";
            request.AllowAutoRedirect = false;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 20000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (Stream s = response.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                if ((int)response.StatusCode != 200) throw new Exception("HTTP " + (int)response.StatusCode);
                var buffer = new byte[65536];
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ms.Write(buffer, 0, n);
                    if (ms.Length > 8 * 1024 * 1024) throw new Exception("too large");
                }
                return ms.ToArray();
            }
        }

        /// <summary>PNG, JPEG, GIF (first frame) and WebP through WIC, into a premultiplied 32-bit GDI+ bitmap.</summary>
        static Image Decode(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            {
                var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(ms, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                var frame = decoder.Frames[0];
                int w = frame.PixelWidth, h = frame.PixelHeight;
                if (w <= 0 || h <= 0 || (long)w * h > 16L * 1024 * 1024) throw new Exception("picture size " + w + "x" + h);
                var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Pbgra32, null, 0);
                int stride = w * 4;
                var pixels = new byte[stride * h];
                converted.CopyPixels(pixels, stride, 0);
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    for (int y = 0; y < h; y++) Marshal.Copy(pixels, y * stride, bd.Scan0 + y * bd.Stride, stride);
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                return bmp;
            }
        }

        /// <summary>Scaled to fit inside the rectangle, centred.</summary>
        public static void Fit(Graphics g, Image img, Rectangle r)
        {
            float scale = Math.Min(r.Width / (float)img.Width, r.Height / (float)img.Height);
            int w = Math.Max(1, (int)(img.Width * scale)), h = Math.Max(1, (int)(img.Height * scale));
            InterpolationMode old = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(img, new Rectangle(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h));
            g.InterpolationMode = old;
        }
    }

    /// <summary>The site's text (a small Markdown: headings, lists, **bold**, *italic*, `code`, [links](url)) as plain
    /// text blocks for TkFeed.</summary>
    static class ModText
    {
        static readonly Regex Link = new Regex(@"\[([^\]\n]{1,200})\]\((https?://[^)\s]{1,500})\)");
        static readonly Regex Bold = new Regex(@"\*\*(.+?)\*\*|__(.+?)__");
        static readonly Regex Italic = new Regex(@"(?<![\w*])\*(?!\s)(.+?)(?<!\s)\*(?![\w*])|(?<![\w_])_(?!\s)(.+?)(?<!\s)_(?![\w_])");
        static readonly Regex Code = new Regex(@"`([^`\n]+)`");

        public static string Inline(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            text = Link.Replace(text, m => m.Groups[1].Value + " (" + m.Groups[2].Value + ")");
            text = Bold.Replace(text, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
            text = Italic.Replace(text, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
            return Code.Replace(text, m => m.Groups[1].Value);
        }

        /// <summary>Headings start new blocks (their title); list items become bullets.</summary>
        public static List<TkBlock> Blocks(string source, string firstTitle)
        {
            var blocks = new List<TkBlock>();
            var current = new TkBlock { Title = firstTitle };
            var body = new StringBuilder();
            Action flush = () =>
            {
                current.Body = body.ToString().Trim('\n');
                if (!string.IsNullOrEmpty(current.Title) || !string.IsNullOrEmpty(current.Body)) blocks.Add(current);
                body.Clear();
            };
            foreach (string raw in (source ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.TrimEnd();
                Match h = Regex.Match(line, @"^#{1,6}\s+(.+)$");
                if (h.Success)
                {
                    flush();
                    current = new TkBlock { Title = Inline(h.Groups[1].Value.Trim()) };
                    continue;
                }
                Match li = Regex.Match(line, @"^\s*[-*+]\s+(.+)$");
                if (li.Success) line = "  •  " + li.Groups[1].Value;
                body.Append(Inline(line)).Append('\n');
            }
            flush();
            return blocks;
        }
    }

    /// <summary>Times like the site shows them.</summary>
    static class Ago
    {
        public static string Of(long unix)
        {
            if (unix <= 0) return "";
            DateTime t = DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;
            TimeSpan d = DateTime.Now - t;
            if (d.TotalSeconds < 60) return "just now";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " min ago";
            if (d.TotalHours < 24) return (int)d.TotalHours + " h ago";
            if (d.TotalDays < 30) return (int)d.TotalDays + (d.TotalDays < 2 ? " day ago" : " days ago");
            return t.ToString("yyyy-MM-dd");
        }

        public static string Date(long unix)
        {
            return unix <= 0 ? "" : DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("yyyy-MM-dd");
        }
    }
}
