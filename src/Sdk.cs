// 1.5 (user, 2026-12-07: "The launcher needs new tabs, MODS and SDK. The SDK will have the same update system as every
// other client, hosted on the Cloudflare servers. It will also prompt you to download Unity 5.3.6p6 ... Launching the
// SDK will run it with d3d9."): the Recon Modding SDK (a Unity 5.3.6p6 project) installed and updated like the game
// (updates.json "sdk": full download + patches, release_manifest.json in the SDK folder), the Unity 5.3.6p6 editor
// found or downloaded (64-bit, Unity's own archive), and the SDK opened in it with Direct3D 9.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace EftInstaller
{
    static class Sdk
    {
        public const string UnityVersion = "5.3.6p6";
        /// <summary>Unity.exe's file version for 5.3.6p6 (5.3.6 + its build number).</summary>
        public const string UnityFileVersion = "5.3.6.9394848";
        public const string UnityInstallerUrl = "https://download.unity3d.com/download_unity/8f5aa09cf3e8/Windows64EditorInstaller/UnitySetup64-5.3.6p6.exe";
        public const long UnityInstallerSize = 263629136;

        // the modder's own files: never written by an install, never removed as "files of the old version"
        static readonly string[] Personal = { "Library\\", "Temp\\", "obj\\", "Logs\\", "UserSettings\\", "Build\\", "Screenshots\\" };

        static bool IsPersonal(string rel)
        {
            rel = rel.Replace('/', '\\');
            return Personal.Any(p => rel.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                || rel.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".sln", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The modders' mods (workspaces, maps, items): kept when an install or update removes old files.</summary>
        static bool IsModderWork(string rel)
        {
            rel = rel.Replace('/', '\\');
            return rel.StartsWith("Mods\\", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("Assets\\Content\\", StringComparison.OrdinalIgnoreCase);
        }

        public static Manifest Installed(string folder)
        {
            return Manifest.Read(folder);
        }

        /// <summary>Unity keeps Temp\UnityLockfile open while it has the project loaded.</summary>
        public static bool OpenInUnity(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            string lockFile = Path.Combine(folder, "Temp", "UnityLockfile");
            if (!File.Exists(lockFile)) return false;
            try
            {
                using (new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                return false;
            }
            catch (IOException)
            {
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Fresh install or reinstall: the newest full SDK download, then the patches up to the latest. Library\
        /// (Unity's import cache), the modders' mods and the other personal folders are never touched.</summary>
        public static void Install(Feed sdk, Mirror mirror, string folder, Job job)
        {
            if (OpenInUnity(folder)) throw new Exception("Unity has the SDK open. Close it first.");
            List<Patch> chain;
            Release release = sdk.InstallBase(mirror, out chain);
            if (release == null) throw new Exception("The update site has no full SDK download" + (mirror != null ? " at " + mirror.Name : "") + ".");
            Ops.CheckWritable(folder);
            Manifest old = Manifest.Read(folder);
            long patchBytes = chain.Sum(p => p.Size);
            long already = old != null ? old.Sizes.Values.Sum() : 0;
            Ops.CheckSpace(folder, release.Full.Size + Math.Max(0, release.Full.UnpackedSize - already) + patchBytes * 2);
            string dir = Path.Combine(folder, Ops.DownloadDir);
            string zip = Ops.Fetch(release.Full, mirror, dir, "sdk_" + release.Version + ".download", job, "the SDK (" + sdk.NameOf(release.Version) + ")");
            job.Step("Installing the SDK");
            HashSet<string> written = Ops.Extract(zip, folder, "release_manifest.json", IsPersonal, job, release.Full.UnpackedSize);
            if (old != null)
            {
                job.Step("Removing files of the old version");
                foreach (string rel in old.Files.Keys)
                {
                    if (written.Contains(rel) || IsPersonal(rel) || IsModderWork(rel)) continue;
                    string path = LongPath.Of(Path.Combine(folder, rel.Replace('/', '\\')));
                    try { if (File.Exists(path)) File.Delete(path); }
                    catch (Exception ex) { job.Log("could not remove " + rel + ": " + ex.Message); }
                }
            }
            Ops.TryDelete(zip);
            if (chain.Count > 0) Ops.ApplyChain(sdk, mirror, folder, chain, job);
            Ops.TryDeleteDir(dir);
        }

        /// <summary>Installed SDK -> latest through the SDK's patches.</summary>
        public static void Update(Feed sdk, Mirror mirror, string folder, Job job)
        {
            if (OpenInUnity(folder)) throw new Exception("Unity has the SDK open. Close it first.");
            Manifest installed = Manifest.Read(folder);
            if (installed == null) throw new Exception("No installed SDK in " + folder + ". Use INSTALL.");
            if (installed.Version == sdk.Latest)
            {
                job.Step("The SDK is up to date.");
                return;
            }
            List<Patch> chain = sdk.Chain(installed.Version, sdk.Latest);
            if (chain == null) throw new Exception("There is no update path from your SDK version (" + sdk.NameOf(installed.Version) + "). Use REINSTALL.");
            Ops.CheckWritable(folder);
            Ops.CheckSpace(folder, chain.Sum(p => p.Size) * 3);
            Ops.ApplyChain(sdk, mirror, folder, chain, job);
            Ops.TryDeleteDir(Path.Combine(folder, Ops.DownloadDir));
        }

        // ------------------------------------------------------------------ Unity 5.3.6p6

        /// <summary>The Unity.exe's version: "5.3.6p6", another version string, or null (no file).</summary>
        public static string UnityVersionOf(string exe)
        {
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;
            try
            {
                string v = FileVersionInfo.GetVersionInfo(exe).FileVersion ?? "";
                return v == UnityFileVersion ? UnityVersion : v;
            }
            catch (Exception)
            {
                return "unknown";
            }
        }

        /// <summary>Unity 5.3.6p6's editor: the one picked by hand, else from the uninstall entries Unity's installer
        /// writes, else the usual folders. Null when none is 5.3.6p6.</summary>
        public static string FindUnity(string chosen)
        {
            if (UnityVersionOf(chosen) == UnityVersion) return chosen;
            foreach (string exe in Candidates())
                if (UnityVersionOf(exe) == UnityVersion) return exe;
            return null;
        }

        static IEnumerable<string> Candidates()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            Action<string> add = path =>
            {
                if (!string.IsNullOrEmpty(path) && seen.Add(path)) list.Add(path);
            };
            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                        using (RegistryKey uninstall = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                        {
                            if (uninstall == null) continue;
                            foreach (string name in uninstall.GetSubKeyNames())
                            {
                                if (name.IndexOf("Unity", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                using (RegistryKey k = uninstall.OpenSubKey(name))
                                {
                                    if (k == null) continue;
                                    foreach (string value in new[] { "InstallLocation", "DisplayIcon", "UninstallString" })
                                    {
                                        string v = (k.GetValue(value) as string ?? "").Trim().Trim('"');
                                        int comma = v.IndexOf(',');
                                        if (comma > 0) v = v.Substring(0, comma);
                                        if (v.Length == 0) continue;
                                        string d = v.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(v) : v;
                                        if (d == null) continue;
                                        add(Path.Combine(d, "Unity.exe"));
                                        add(Path.Combine(d, "Editor", "Unity.exe"));
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception) { }
                }
            foreach (string pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
            {
                if (string.IsNullOrEmpty(pf)) continue;
                add(Path.Combine(pf, "Unity " + UnityVersion, "Editor", "Unity.exe"));
                add(Path.Combine(pf, "Unity", "Editor", "Unity.exe"));
                add(Path.Combine(pf, "Unity", "Hub", "Editor", UnityVersion, "Editor", "Unity.exe"));
            }
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                }
                catch (Exception)
                {
                    continue;
                }
                string r = drive.RootDirectory.FullName;
                add(Path.Combine(r, "Unity " + UnityVersion, "Editor", "Unity.exe"));
                add(Path.Combine(r, UnityVersion, "Editor", "Unity.exe"));
                add(Path.Combine(r, UnityVersion, "Unity", "Editor", "Unity.exe"));
                add(Path.Combine(r, "Unity", UnityVersion, "Editor", "Unity.exe"));
                add(Path.Combine(r, "Program Files", "Unity " + UnityVersion, "Editor", "Unity.exe"));
            }
            return list;
        }

        /// <summary>Downloads Unity's 64-bit 5.3.6p6 editor installer into the SDK's download folder and starts it (Unity's
        /// own setup: the player picks the folder). Returns the installer's path.</summary>
        public static string DownloadUnity(string sdkFolder, Job job)
        {
            string dir = Path.Combine(string.IsNullOrEmpty(sdkFolder) ? Path.GetTempPath() : sdkFolder, Ops.DownloadDir);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "UnitySetup64-" + UnityVersion + ".exe");
            if (!File.Exists(path) || new FileInfo(path).Length != UnityInstallerSize)
            {
                job.Step("Downloading Unity " + UnityVersion + " (64-bit)");
                Ops.Download(UnityInstallerUrl, path, UnityInstallerSize, job, "Unity " + UnityVersion);
            }
            if (new FileInfo(path).Length != UnityInstallerSize) throw new Exception("The Unity installer did not download completely. Try again.");
            job.Step("Starting Unity's installer");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = dir });
            return path;
        }

        /// <summary>Opens the SDK in Unity with Direct3D 9 (the game's shaders are D3D9 only) and the installed game's
        /// folder for the SDK's game folder setting (ReconSdkLaunchArgs).</summary>
        public static void Open(string unityExe, string sdkFolder, string gameFolder)
        {
            string args = "-force-d3d9 -projectPath \"" + sdkFolder.TrimEnd('\\') + "\"";
            if (!string.IsNullOrEmpty(gameFolder) && File.Exists(Ops.GameExePath(gameFolder)))
                args += " -reconGameFolder \"" + gameFolder.TrimEnd('\\') + "\"";
            Process.Start(new ProcessStartInfo(unityExe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(unityExe) });
        }
    }
}
