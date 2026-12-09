// 1.5 (user, 2026-12-07: a MODS tab; chosen: "manage the server's mods (list, enable/disable via mods_state.json,
// install a zip, remove, open the folder), plus a downloadable mod list from a mods.json on the user's site, installed
// with one click"). The server's layout (TarkovAlphaServer ModController): Mods/<guid>/mod.json, the folder name is
// the guid; Mods/mods_state.json = admin choices {guid: {enabled, required}} (missing = enabled / mod.json's
// required); folders starting with '_' or '.' are not mods. The mods folder is server.json's mods.folder ("Mods").
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace EftInstaller
{
    sealed class ServerMod
    {
        public string Guid, Dir, Name, Version, Author, Description, Side, Error;
        public bool Enabled = true, Required;
    }

    /// <summary>One entry of the site's mods.json: {"guid", "name", "version", "author", "description", "side", "url"
    /// (absolute or relative to mods.json), "sha256", "size", "date", "notes", "page"}.</summary>
    sealed class CatalogMod
    {
        public string Guid, Name, Version, Author, Description, Side, Url, Sha256, Date, Notes, Page;
        public long Size;
    }

    sealed class ModCatalog
    {
        public List<CatalogMod> Mods = new List<CatalogMod>();
        public string Error;

        public CatalogMod Find(string guid)
        {
            return Mods.FirstOrDefault(m => string.Equals(m.Guid, guid, StringComparison.OrdinalIgnoreCase));
        }

        public static ModCatalog Load(string url)
        {
            var catalog = new ModCatalog();
            if (string.IsNullOrEmpty(url))
            {
                catalog.Error = "no mod catalog on the update site";
                return catalog;
            }
            try
            {
                string text;
                if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    using (var client = new WebClient())
                    {
                        client.Headers.Add("User-Agent", Ops.UserAgent);
                        client.Encoding = Encoding.UTF8;
                        text = client.DownloadString(url + (url.Contains("?") ? "&" : "?") + "t=" + DateTime.UtcNow.Ticks);
                    }
                else text = File.ReadAllText(url);
                var root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text) as Dictionary<string, object>;
                foreach (var m in Feed.Objects(root, "mods"))
                {
                    var mod = new CatalogMod
                    {
                        Guid = Feed.Str(m, "guid"), Name = Feed.Str(m, "name"), Version = Feed.Str(m, "version"), Author = Feed.Str(m, "author"),
                        Description = Feed.Str(m, "description"), Side = Feed.Str(m, "side"), Url = Feed.Str(m, "url"), Sha256 = Feed.Str(m, "sha256"),
                        Size = Feed.Num(m, "size"), Date = Feed.Str(m, "date"), Notes = Feed.Str(m, "notes"), Page = Feed.Str(m, "page"),
                    };
                    if (string.IsNullOrEmpty(mod.Guid) || string.IsNullOrEmpty(mod.Url)) continue;
                    if (string.IsNullOrEmpty(mod.Name)) mod.Name = mod.Guid;
                    try { mod.Url = new Uri(new Uri(url, UriKind.Absolute), mod.Url).AbsoluteUri; } catch (Exception) { }
                    catalog.Mods.Add(mod);
                }
                catalog.Mods.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            }
            catch (WebException ex)
            {
                var response = ex.Response as HttpWebResponse;
                // (user, 2026-12-07: "The launcher is not going to have any mods by default") no catalog file = no mods yet
                if (response != null && (int)response.StatusCode == 404) return catalog;
                catalog.Error = "The mod catalog is not reachable: " + ex.Message;
            }
            catch (Exception ex)
            {
                catalog.Error = "The mod catalog is not readable: " + ex.Message;
            }
            return catalog;
        }
    }

    static class Mods
    {
        static readonly Regex GuidPattern = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._\-]{0,127}$");

        public static bool ValidGuid(string guid)
        {
            return !string.IsNullOrEmpty(guid) && GuidPattern.IsMatch(guid) && !guid.Contains("..");
        }

        static Dictionary<string, object> ReadJson(string path)
        {
            try
            {
                return File.Exists(path) ? new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object> : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The server's mods folder: server.json's mods.folder (else server_base.json's, else "Mods"), relative to
        /// the server folder (its working folder).</summary>
        public static string Folder(string serverDir)
        {
            if (string.IsNullOrEmpty(serverDir)) return null;
            string configs = Path.Combine(serverDir, "Files", "configs");
            string folder = null;
            foreach (string name in new[] { "server.json", "server_base.json" })
            {
                folder = Feed.Str(Feed.Obj(ReadJson(Path.Combine(configs, name)), "mods"), "folder");
                if (!string.IsNullOrWhiteSpace(folder)) break;
            }
            if (string.IsNullOrWhiteSpace(folder)) folder = "Mods";
            try
            {
                return Path.GetFullPath(Path.IsPathRooted(folder) ? folder : Path.Combine(serverDir, folder));
            }
            catch (Exception)
            {
                return Path.Combine(serverDir, "Mods");
            }
        }

        static string StatePath(string modsDir)
        {
            return Path.Combine(modsDir, "mods_state.json");
        }

        static Dictionary<string, object> ReadState(string modsDir)
        {
            return ReadJson(StatePath(modsDir)) ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }

        static void WriteState(string modsDir, Dictionary<string, object> state)
        {
            string path = StatePath(modsDir);
            string temp = path + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(state), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        static bool? Flag(Dictionary<string, object> o, string key)
        {
            object v;
            if (o == null || !o.TryGetValue(key, out v) || !(v is bool)) return null;
            return (bool)v;
        }

        /// <summary>Every mod folder with its mod.json and the admin state, sorted by name.</summary>
        public static List<ServerMod> List(string modsDir)
        {
            var list = new List<ServerMod>();
            if (string.IsNullOrEmpty(modsDir) || !Directory.Exists(modsDir)) return list;
            var state = ReadState(modsDir);
            foreach (string dir in Directory.GetDirectories(modsDir))
            {
                string guid = Path.GetFileName(dir);
                if (guid.StartsWith("_") || guid.StartsWith(".")) continue;
                var mod = new ServerMod { Guid = guid, Dir = dir, Name = guid };
                var manifest = ReadJson(Path.Combine(dir, "mod.json"));
                if (!ValidGuid(guid)) mod.Error = "folder name is not a valid mod id";
                else if (!File.Exists(Path.Combine(dir, "mod.json"))) mod.Error = "no mod.json: the server skips it";
                else if (manifest == null) mod.Error = "mod.json unreadable";
                if (manifest != null)
                {
                    mod.Name = Feed.Str(manifest, "name") ?? guid;
                    if (mod.Name.Length == 0) mod.Name = guid;
                    mod.Version = Feed.Str(manifest, "version");
                    mod.Author = Feed.Str(manifest, "author");
                    mod.Description = Feed.Str(manifest, "description");
                    mod.Side = Feed.Str(manifest, "side");
                    mod.Required = Flag(manifest, "required") ?? false;
                }
                object entry;
                var s = state.TryGetValue(guid, out entry) ? entry as Dictionary<string, object> : null;
                mod.Enabled = Flag(s, "enabled") ?? true;
                mod.Required = Flag(s, "required") ?? mod.Required;
                list.Add(mod);
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>mods_state.json: {guid: {enabled}} (the server reads it per request; server plugins at start).</summary>
        public static void SetEnabled(string modsDir, string guid, bool enabled)
        {
            var state = ReadState(modsDir);
            object entry;
            var s = state.TryGetValue(guid, out entry) ? entry as Dictionary<string, object> : null;
            if (s == null)
            {
                s = new Dictionary<string, object>();
                state[guid] = s;
            }
            s["enabled"] = enabled;
            WriteState(modsDir, state);
        }

        public static void Remove(string modsDir, string guid)
        {
            if (!ValidGuid(guid)) throw new Exception("Not a mod: " + guid);
            string dir = Path.Combine(modsDir, guid);
            if (Directory.Exists(dir)) Directory.Delete(LongPath.Of(dir), true);
            var state = ReadState(modsDir);
            if (state.Remove(guid)) WriteState(modsDir, state);
        }

        /// <summary>Installs a mod zip (mod.json at its root or in one folder): Mods/&lt;guid&gt;/ (guid = mod.json's, else
        /// the folder's or the zip's name). An installed mod is replaced; its forced.json and server-side config files
        /// (the admins' settings) are kept. Returns the guid.</summary>
        public static string InstallZip(string zipPath, string modsDir, Job job)
        {
            if (string.IsNullOrEmpty(modsDir)) throw new Exception("No server folder.");
            Directory.CreateDirectory(modsDir);
            string guid;
            string staging;
            using (ZipArchive zip = ZipFile.OpenRead(zipPath))
            {
                ZipArchiveEntry manifestEntry = zip.Entries.Where(e => e.Name.Equals("mod.json", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName.Length).FirstOrDefault();
                if (manifestEntry == null) throw new Exception(Path.GetFileName(zipPath) + " is not a mod (no mod.json in it).");
                string prefix = manifestEntry.FullName.Substring(0, manifestEntry.FullName.Length - manifestEntry.Name.Length);
                Dictionary<string, object> manifest;
                using (var r = new StreamReader(manifestEntry.Open(), Encoding.UTF8))
                    manifest = new JavaScriptSerializer().DeserializeObject(r.ReadToEnd()) as Dictionary<string, object>;
                guid = Feed.Str(manifest, "guid");
                if (string.IsNullOrEmpty(guid)) guid = prefix.TrimEnd('/').Split('/').LastOrDefault();
                if (string.IsNullOrEmpty(guid)) guid = Path.GetFileNameWithoutExtension(zipPath);
                if (!ValidGuid(guid)) throw new Exception("The mod's id \"" + guid + "\" is not valid (letters, digits, '.', '_' and '-').");
                staging = Path.Combine(modsDir, "_install_" + guid);
                Ops.TryDeleteDir(staging);
                string root = Path.GetFullPath(staging).TrimEnd('\\') + "\\";
                job.Step("Installing the mod " + guid);
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    job.Check();
                    if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal) || entry.Name.Length == 0) continue;
                    string rel = entry.FullName.Substring(prefix.Length).Replace('/', '\\');
                    string dest = Path.GetFullPath(Path.Combine(root, rel));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new Exception("Unsafe path in the mod: " + entry.FullName);
                    dest = LongPath.Of(dest);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    entry.ExtractToFile(dest, true);
                }
            }
            string target = Path.Combine(modsDir, guid);
            if (Directory.Exists(target))
            {
                // the admins' settings stay: forced client values and the mod's server-side config files
                var keep = new List<string> { "forced.json" };
                foreach (var c in Feed.Objects(ReadJson(Path.Combine(target, "mod.json")), "configs"))
                {
                    string file = Feed.Str(c, "file");
                    string side = Feed.Str(c, "side");
                    if (!string.IsNullOrEmpty(file) && (side == "server" || (side == null && !file.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)))) keep.Add(file);
                }
                foreach (string rel in keep)
                {
                    string from = Path.GetFullPath(Path.Combine(target, rel.Replace('/', '\\')));
                    if (!from.StartsWith(Path.GetFullPath(target).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(from)) continue;
                    string to = Path.Combine(staging, rel.Replace('/', '\\'));
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    File.Copy(from, to, true);
                }
                Directory.Delete(LongPath.Of(target), true);
            }
            Directory.Move(staging, target);
            return guid;
        }

        /// <summary>Downloads a catalog mod (checked against its SHA-256 when the catalog gives one) and installs it.</summary>
        public static string InstallFromCatalog(CatalogMod mod, string modsDir, Job job)
        {
            if (string.IsNullOrEmpty(modsDir)) throw new Exception("No server folder.");
            string dir = Path.Combine(modsDir, "_dl");
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, mod.Guid + "_" + (mod.Version ?? "latest") + ".zip");
            Ops.TryDelete(zip);
            job.Step("Downloading the mod " + mod.Name);
            Ops.Download(mod.Url, zip, mod.Size, job, "the mod " + mod.Name);
            if (!string.IsNullOrEmpty(mod.Sha256))
            {
                job.Step("Checking the mod " + mod.Name);
                if (!string.Equals(Ops.Sha256(zip, job), mod.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    Ops.TryDelete(zip);
                    throw new Exception("The mod " + mod.Name + " did not download correctly (checksum). Try again.");
                }
            }
            try
            {
                return InstallZip(zip, modsDir, job);
            }
            finally
            {
                Ops.TryDelete(zip);
                Ops.TryDeleteDir(dir);
            }
        }
    }
}
