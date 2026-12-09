// 1.4.1: game updates are applied here, in the launcher, straight from the patch zip (what the patch's own
// apply_patch.ps1 does, which 1.4 and earlier ran in Windows PowerShell). Every game path goes through LongPath.Of
// (\\?\ form): 0.4.0's game files reach 206 characters inside the game folder, and without that form Windows stops at
// 260 unless long paths are turned on for the whole PC (which most players' PCs do not have). Nothing is unpacked: the
// zip's entries are read directly, results are staged under short names, and the game folder is only changed once every
// file has its expected SHA-256.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Web.Script.Serialization;

namespace EftInstaller
{
    static class LongPath
    {
        /// <summary>The \\?\ form of a local or network path (no 260-character limit); already-prefixed paths stay.</summary>
        public static string Of(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + full.Substring(2);
            return @"\\?\" + full;
        }

        /// <summary>The path as players read it (no \\?\).</summary>
        public static string Plain(string path)
        {
            if (path == null) return null;
            if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + path.Substring(8);
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path.Substring(4);
            return path;
        }
    }

    static class Patcher
    {
        static Dictionary<string, object> Json(ZipArchive zip, string name)
        {
            ZipArchiveEntry e = zip.GetEntry(name);
            if (e == null) throw new Exception("The update is damaged (no " + name + " in it). Try again.");
            using (var r = new StreamReader(e.Open(), System.Text.Encoding.UTF8))
                return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(r.ReadToEnd()) as Dictionary<string, object>;
        }

        static ZipArchiveEntry Entry(ZipArchive zip, string name)
        {
            ZipArchiveEntry e = zip.GetEntry(name);
            if (e == null) throw new Exception("The update is damaged (" + name + " is missing). Download it again.");
            return e;
        }

        /// <summary>Applies one patch zip (Tools/patch/make_patch.py) to the game folder; stageDir holds the prepared
        /// files and is removed afterwards.</summary>
        public static void Apply(string zipPath, string folder, string stageDir, Job job)
        {
            Manifest installed = Manifest.Read(folder);
            if (installed == null) throw new Exception("No release_manifest.json in " + folder + ".");
            string stage = LongPath.Of(stageDir);
            using (ZipArchive zip = ZipFile.OpenRead(zipPath))
            {
                Dictionary<string, object> patch = Json(zip, "patch.json");
                string from = Feed.Str(patch, "from"), to = Feed.Str(patch, "to");
                if (installed.Version == to) { job.Log("already at " + to); return; }
                if (installed.Version != from)
                    throw new Exception("This update is for version " + from + "; the game folder is " + installed.Version + ". Use REINSTALL.");
                Dictionary<string, object> files = Feed.Obj(patch, "files") ?? new Dictionary<string, object>();
                string[] deleted = ((patch.ContainsKey("deleted") ? patch["deleted"] as object[] : null) ?? new object[0])
                    .OfType<string>().Where(rel => !Archive.IsPlayerMod(rel)).ToArray(); // 0.5.0: never the player's mods
                ZipArchiveEntry manifestEntry = Entry(zip, "release_manifest.json");

                // only programs this update touches block it: the game and any exe it replaces or removes
                var touched = new HashSet<string>(files.Keys.Concat(deleted).Concat(new[] { Ops.GameExe })
                    .Select(rel => LongPath.Plain(LongPath.Of(Path.Combine(folder, rel.Replace('/', '\\'))))), StringComparer.OrdinalIgnoreCase);
                int self = Process.GetCurrentProcess().Id;
                foreach (Process p in Process.GetProcesses())
                {
                    string exe = null;
                    try { if (p.Id != self) exe = p.MainModule.FileName; }
                    catch (Exception) { } // another user's or an elevated process: not ours
                    if (exe != null && touched.Contains(exe))
                        throw new Exception("Close " + Path.GetFileName(exe) + " first (it is running from the game folder).");
                }

                job.Log("Updating " + from + " -> " + to + ": " + files.Count + " files, " + deleted.Length + " removed");
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                Directory.CreateDirectory(stage);
                try
                {
                    // 1. prepare and check everything
                    var ready = new List<KeyValuePair<string, string>>();
                    long total = files.Values.OfType<Dictionary<string, object>>().Sum(i => Feed.Num(i, "size")), done = 0;
                    int n = 0;
                    var buffer = new byte[1 << 20];
                    foreach (var kv in files)
                    {
                        job.Check();
                        n++;
                        string rel = kv.Key;
                        var info = kv.Value as Dictionary<string, object>;
                        string target = LongPath.Of(Path.Combine(folder, rel.Replace('/', '\\')));
                        string staged = Path.Combine(stage, n.ToString("D4"));
                        job.Status("Preparing " + rel);
                        string delta = Feed.Str(info, "delta");
                        if (!string.IsNullOrEmpty(delta))
                        {
                            if (!File.Exists(target)) throw new Exception("Missing " + rel + " (needed to update it). Use REINSTALL.");
                            if (Ops.Sha256(target, null) != Feed.Str(info, "base_sha256"))
                                throw new Exception(rel + " is not the file this update expects (modified or damaged). Use REINSTALL.");
                            using (Stream d = Entry(zip, delta).Open()) ApplyDelta(target, d, staged, buffer);
                        }
                        else
                        {
                            // files/0001 (patches since 2026-11-29) or files/<game path> (older ones)
                            string name = Feed.Str(info, "zip");
                            if (string.IsNullOrEmpty(name)) name = "files/" + rel;
                            using (Stream input = Entry(zip, name).Open())
                            using (var output = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                            {
                                int read;
                                while ((read = input.Read(buffer, 0, buffer.Length)) > 0) output.Write(buffer, 0, read);
                            }
                        }
                        if (Ops.Sha256(staged, null) != Feed.Str(info, "sha256"))
                            throw new Exception("The update's copy of " + rel + " does not match (download the update again).");
                        ready.Add(new KeyValuePair<string, string>(target, staged));
                        done += Feed.Num(info, "size");
                        job.Bytes(done, total, false);
                    }
                    string newManifest = Path.Combine(stage, "release_manifest.json");
                    using (Stream input = manifestEntry.Open())
                    using (var output = new FileStream(newManifest, FileMode.Create, FileAccess.Write)) input.CopyTo(output);

                    // 2. replace (not cancellable: the folder must not be left half updated)
                    job.Status("Replacing files");
                    job.Cancellable = false;
                    try
                    {
                        foreach (var r in ready)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(r.Key));
                            if (File.Exists(r.Key))
                            {
                                File.SetAttributes(r.Key, FileAttributes.Normal);
                                File.Delete(r.Key);
                            }
                            File.Move(r.Value, r.Key);
                        }
                        foreach (string rel in deleted)
                        {
                            string target = LongPath.Of(Path.Combine(folder, rel.Replace('/', '\\')));
                            if (File.Exists(target))
                            {
                                File.SetAttributes(target, FileAttributes.Normal);
                                File.Delete(target);
                            }
                        }
                        string manifest = LongPath.Of(Path.Combine(folder, "release_manifest.json"));
                        File.Copy(newManifest, manifest, true);
                    }
                    finally
                    {
                        job.Cancellable = true;
                    }
                    job.Log("Done: the game is now version " + to + ".");
                }
                finally
                {
                    try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch (Exception) { }
                }
            }
        }

        // Format EFTD1 (Tools/patch/bdelta.py): magic, u64 old size, 32-byte old SHA-256, u64 new size, then
        // 0 u64 offset u64 length (copy from old) | 1 u64 length bytes (insert) | 2 (end). The delta is read in order
        // (straight from the zip); only the old file is read at random.
        static void ApplyDelta(string oldPath, Stream deltaStream, string outPath, byte[] buffer)
        {
            using (var old = new FileStream(oldPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var delta = new BinaryReader(deltaStream))
            using (var output = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                byte[] magic = delta.ReadBytes(5);
                if (System.Text.Encoding.ASCII.GetString(magic) != "EFTD1") throw new InvalidDataException("not an EFTD1 delta");
                long oldSize = delta.ReadInt64();
                delta.ReadBytes(32);
                long newSize = delta.ReadInt64();
                if (old.Length != oldSize) throw new InvalidDataException("old file has the wrong size");
                while (true)
                {
                    byte kind = delta.ReadByte();
                    if (kind == 2) break;
                    if (kind == 0)
                    {
                        long offset = delta.ReadInt64();
                        long length = delta.ReadInt64();
                        old.Position = offset;
                        while (length > 0)
                        {
                            int read = old.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                            if (read <= 0) throw new InvalidDataException("copy past the end of the old file");
                            output.Write(buffer, 0, read);
                            length -= read;
                        }
                    }
                    else if (kind == 1)
                    {
                        long length = delta.ReadInt64();
                        while (length > 0)
                        {
                            int read = delta.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                            if (read <= 0) throw new InvalidDataException("delta ends early");
                            output.Write(buffer, 0, read);
                            length -= read;
                        }
                    }
                    else throw new InvalidDataException("bad operation " + kind);
                }
                if (output.Length != newSize) throw new InvalidDataException("result has the wrong size");
            }
        }
    }
}
