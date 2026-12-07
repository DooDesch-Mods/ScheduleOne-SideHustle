using DooDesch.Localization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SideHustle.Mods
{
    /// <summary>
    /// Builds and tears down an alternate MelonLoader base directory so a gamemode can run with ONLY its allowed
    /// mods - without ever touching the player's real Mods folder. The alt base is a sibling directory on the same
    /// volume that holds directory junctions back to the real MelonLoader/Plugins/UserLibs/UserData and a real
    /// Mods/ with hardlinks to only the allowed mod DLLs. Relaunching the game with --melonloader.basedir=&lt;alt&gt;
    /// then loads exactly that curated set. Because nothing in the managed Mods/ is renamed, moved or deleted, mod
    /// managers (r2modman / Thunderstore) keep a truthful picture and clean install/uninstall keep working.
    ///
    /// Hardlinks need the same volume as the real Mods (no admin on NTFS); junctions can point anywhere (no admin).
    /// A plain Steam launch (no arg) always loads the real full set, so the player can never get stuck.
    /// </summary>
    internal static class AltBase
    {
        // Folders that --melonloader.basedir relocates and that must therefore exist under the alt base. They are
        // junctioned straight back to the real install so the loader runtime, plugins and user libraries are shared.
        // UserData is NOT junctioned anymore: a profile gets its own UserData via CloneUserData (subdirectories
        // junctioned - including the generated-assembly cache, whose absence is what hangs a FRESH UserData at
        // startup - and top-level files copied), so a profile can carry its own MelonPreferences.cfg. Callers of
        // Build MUST follow up with CloneUserData before relaunching.
        private static readonly string[] JunctionDirs = { "MelonLoader", "Plugins", "UserLibs" };

        /// <summary>The real game root (parent of the game's data folder); always the real install, never the alt base.</summary>
        internal static string GameRoot() => ModInventory.GameRoot();

        /// <summary>The home install's Mods folder (the hardlink source), independent of the current base directory.</summary>
        internal static string RealModsDir()
        {
            var r = HomeBase();
            return r == null ? null : Path.Combine(r, "Mods");
        }

        /// <summary>File inside a profile that names the base directory the profile was built from.</summary>
        internal const string HomeFileName = "sidehustle-home.txt";

        private static string _homeBase;

        /// <summary>
        /// The base directory the player's own mod set lives in: the game folder on a plain launch, or the mod
        /// manager's profile folder when r2modman or Gale started the game with --melonloader.basedir. Profiles are
        /// built from this folder and a restore relaunches into it. Inside one of Side Hustle's own profiles it is
        /// read from <see cref="HomeFileName"/>, which the profile build writes.
        /// </summary>
        internal static string HomeBase()
        {
            if (_homeBase != null) return _homeBase;
            string cur = CurrentBase();
            string root = GameRoot();
            if (string.IsNullOrEmpty(cur)) return root;
            if (!IsUnder(cur, BasesRoot())) { _homeBase = cur; return cur; }
            try
            {
                string file = Path.Combine(cur, HomeFileName);
                if (File.Exists(file))
                {
                    string recorded = File.ReadAllText(file).Trim();
                    if (recorded.Length > 0 && Directory.Exists(recorded) && !IsUnder(recorded, BasesRoot()))
                    {
                        _homeBase = recorded;
                        Core.Log?.Msg($"[modpolicy] this profile was built from '{recorded}'; a restore returns there.");
                        return recorded;
                    }
                    Core.Log?.Warning($"[modpolicy] {HomeFileName} names '{recorded}', which is not a usable folder; using the game folder.");
                }
                else Core.Log?.Msg($"[modpolicy] this profile has no {HomeFileName} (built by an older version); using the game folder.");
            }
            catch (Exception e) { Core.Log?.Warning($"[modpolicy] could not read {HomeFileName}; using the game folder: " + e.Message); }
            _homeBase = root;
            return root;
        }

        /// <summary>True when the player's own mod set lives somewhere other than the game folder (a mod manager
        /// profile), so a relaunch has to name it with --melonloader.basedir.</summary>
        internal static bool HomeIsForeign()
        {
            string home = HomeBase(), root = GameRoot();
            return !string.IsNullOrEmpty(home) && !string.IsNullOrEmpty(root) && !PathsEqual(home, root);
        }

        /// <summary>Record the home base inside a freshly built profile, so the session started from it knows where
        /// to return. False when the file could not be written.</summary>
        internal static bool WriteHomeFile(string altPath)
        {
            try
            {
                File.WriteAllText(Path.Combine(altPath, HomeFileName), HomeBase() ?? "");
                return true;
            }
            catch (Exception e)
            {
                Core.Log?.Error($"[modpolicy] could not write {HomeFileName} into '{altPath}': " + e.Message);
                return false;
            }
        }

        /// <summary>The home base's copy of a runtime folder (MelonLoader, Plugins, UserLibs, UserData), or the
        /// game folder's when the home has none.</summary>
        private static string HomeDir(string name)
        {
            string home = HomeBase();
            if (home != null)
            {
                string d = Path.Combine(home, name);
                if (Directory.Exists(d)) return d;
            }
            string root = GameRoot();
            if (root == null) return null;
            string fallback = Path.Combine(root, name);
            if (home != null && !PathsEqual(home, root) && Directory.Exists(fallback))
                WarnOnce("homedir:" + name, $"'{home}' has no {name} folder; using the game folder's.");
            return fallback;
        }

        /// <summary>The directory that holds everything profile-related, inside the game folder so the player can
        /// find and delete it easily, e.g. "&lt;game&gt;\SideHustle_Profiles". (Same volume as Mods, so hardlinks work.)
        /// Subdirectories with distinct lifecycles: session\ (temporary per-gamemode/sync profiles, swept on normal
        /// launches), profiles\ (named persistent profiles, never swept) and cache\ (downloaded packages).</summary>
        internal static string BasesRoot()
        {
            var root = GameRoot();
            return root == null ? null : Path.Combine(root, "SideHustle_Profiles");
        }

        /// <summary>The parent of all TEMPORARY session profiles (gamemode policy + lobby sync) - the only
        /// subtree SweepStale touches.</summary>
        internal static string SessionRoot()
        {
            var bases = BasesRoot();
            return bases == null ? null : Path.Combine(bases, "session");
        }

        /// <summary>A FRESH alt base path for a gamemode id (sanitized folder name + a unique nonce). A new nonce
        /// every build guarantees a locked, un-deletable stale profile (a hardlink to a currently-loaded mod DLL
        /// cannot be removed by ANY of its names) can never block a new "Required only" host. Old profiles are cheap
        /// - hardlinks share the real file's bytes and junctions are reparse points - and get swept on a later normal
        /// launch when their mods are not loaded. The exact path is persisted (Preferences.ActiveAltBase + the
        /// relaunch .bat), so nothing relies on this being recomputable.</summary>
        internal static string ComputeAltPath(string gamemodeId)
        {
            var bases = SessionRoot();
            if (bases == null) return null;
            var safe = new string((gamemodeId ?? "gamemode")
                .Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_').ToArray());
            if (safe.Length == 0) safe = "gamemode";
            string nonce = Guid.NewGuid().ToString("N").Substring(0, 8);
            return Path.Combine(bases, safe + "-" + nonce);
        }

        /// <summary>The base directory the CURRENT process actually loaded from (alt or real).</summary>
        internal static string CurrentBase()
        {
            try { return MelonLoader.Utils.MelonEnvironment.MelonBaseDirectory; }
            catch (Exception e)
            {
                WarnOnce("current-base", "could not read MelonLoader's base directory; using the game folder: " + e.Message);
                return GameRoot();
            }
        }

        /// <summary>True when the running process booted into a NAMED profile's isolated base (under profiles\),
        /// as opposed to a temporary gamemode/sync policy base (under session\). Distinguished by path so the two
        /// kinds of alt-base session get the right handling at menu load.</summary>
        internal static bool IsNamedProfileSession()
        {
            try
            {
                if (!IsAltSession()) return false;
                string cur = CurrentBase();
                string profilesRoot = Shared.ProfileResolver.ProfilesRoot(GameRoot());
                if (string.IsNullOrEmpty(cur) || string.IsNullOrEmpty(profilesRoot)) return false;
                string p = Path.GetFullPath(cur).TrimEnd('\\', '/');
                string pre = Path.GetFullPath(profilesRoot).TrimEnd('\\', '/');
                return p.StartsWith(pre + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                       || p.Equals(pre, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e)
            {
                WarnOnce("named-session", "could not tell whether this is a named-profile session (treated as no): " + e.Message);
                return false;
            }
        }

        /// <summary>True when the running process was launched into one of Side Hustle's own profiles (under
        /// SideHustle_Profiles). A mod manager's --melonloader.basedir points elsewhere and is the player's normal
        /// mod set, not a profile session.</summary>
        internal static bool IsAltSession()
        {
            try
            {
                string cur = CurrentBase();
                string bases = BasesRoot();
                if (string.IsNullOrEmpty(cur) || string.IsNullOrEmpty(bases)) return false;
                return IsUnder(cur, bases);
            }
            catch (Exception e)
            {
                WarnOnce("alt-session", "could not tell whether this is a profile session (treated as no): " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// Build the alt base for <paramref name="altPath"/> containing only <paramref name="keepFiles"/> (DLL names).
        /// Returns true on success. Safe to call while the game is running (hardlinks/junctions don't lock the targets).
        /// </summary>
        /// <summary>The junction-only shell of an alt base (clean slate + Mods dir + runtime junctions), shared
        /// by the name-based gamemode build below and the explicit-source sync build (ModSwitcher).</summary>
        internal static bool BuildSkeleton(string altPath)
        {
            try
            {
                if (altPath == null || HomeBase() == null) return false;

                Teardown(altPath);                       // clean slate (a stale tree is never in use in a normal session)
                Directory.CreateDirectory(altPath);
                Directory.CreateDirectory(Path.Combine(altPath, "Mods"));

                foreach (var d in JunctionDirs)
                {
                    string target = HomeDir(d);
                    if (target == null || !Directory.Exists(target)) continue;   // Plugins/UserLibs may be absent on a minimal install
                    string link = Path.Combine(altPath, d);
                    // MelonLoader gets the per-session split (own Logs + Latest.log); Plugins/UserLibs junction whole.
                    bool ok = d.Equals("MelonLoader", StringComparison.OrdinalIgnoreCase)
                        ? BuildMelonLoaderBase(altPath, target)
                        : MakeJunction(link, target);
                    if (!ok)
                    {
                        Core.Log?.Error($"[modpolicy] could not junction {d}; aborting alt-base build.");
                        Teardown(altPath);
                        return false;
                    }
                }
                return true;
            }
            catch (Exception e)
            {
                Core.Log?.Error("[modpolicy] alt-base skeleton failed: " + e);
                Teardown(altPath);   // logs its own failures
                return false;
            }
        }

        internal static bool Build(string altPath, IEnumerable<string> keepFiles)
        {
            try
            {
                string realMods = RealModsDir();
                if (realMods == null || !BuildSkeleton(altPath)) return false;

                int linked = 0;
                foreach (var file in keepFiles.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string src = ResolveSource(realMods, file);
                    if (src == null)
                    {
                        // A profile without Side Hustle or its libraries boots into a menu that cannot return.
                        if (Profiles.Essentials.IsEssentialFile(file))
                        {
                            Core.Log?.Error($"[modpolicy] '{file}' is required in every profile and was not found in '{realMods}'; aborting the profile build.");
                            Teardown(altPath);
                            return false;
                        }
                        Core.Log?.Warning($"[modpolicy] keep '{file}' has no source on disk; skipping.");
                        continue;
                    }
                    string dst = Path.Combine(altPath, "Mods", file);   // always the enabled .dll name (enables a .disabled source)
                    // Already present from a reused profile whose stale hardlink was locked (un-deletable): if it
                    // already matches the source, count it as done rather than failing to re-link/overwrite it.
                    if (File.Exists(dst) && SameSize(dst, src) && ContentEquals(dst, src)) { linked++; continue; }
                    if (MakeHardLink(dst, src)) { linked++; continue; }
                    // Fallback to a copy (cross-volume, non-NTFS, or a locked source).
                    try { File.Copy(src, dst, true); linked++; }
                    catch (Exception e) { Core.Log?.Warning($"[modpolicy] could not link or copy '{file}': {e.Message}"); }
                }

                Core.Log?.Msg($"[modpolicy] alt base ready at '{altPath}' with {linked} mod(s).");
                return linked > 0;
            }
            catch (Exception e)
            {
                Core.Log?.Error("[modpolicy] alt-base build failed: " + e);
                Teardown(altPath);
                return false;
            }
        }

        /// <summary>The on-disk source for a wanted DLL: the enabled file, or the .disabled file (which we then enable).
        /// Falls back to the CURRENT session's Mods folder when that differs from the real one - a gamemode launched
        /// from inside another profile may want a DLL that exists only there (e.g. installed from the package cache).</summary>
        private static string ResolveSource(string realMods, string file)
        {
            // A package a mod manager installed sits in its own subfolder of Mods (ModInventory.PackageFolders).
            string found = ModInventory.FindModFile(realMods, file);
            if (found != null) return found;
            string curMods = ModInventory.ModsPath();
            if (curMods != null && !PathsEqual(curMods, realMods))
                return ModInventory.FindModFile(curMods, file);
            return null;
        }

        /// <summary>
        /// Build a NAMED profile's FULLY ISOLATED base directory: only the shared MelonLoader runtime is junctioned
        /// (never duplicated), while Mods/, Plugins/ and UserLibs/ are the profile's OWN real folders. Plugins/ and
        /// UserLibs/ are seeded from the global install (hardlinks, so everything that loaded globally still loads)
        /// and then the profile's Thunderstore packages add their own - all WITHOUT ever writing into the global
        /// folders a mod manager owns. Callers follow up with CloneUserData before relaunching.
        /// </summary>
        internal static bool BuildIsolatedBase(string altPath, IReadOnlyList<Shared.BuildInput> modInputs,
            IReadOnlyList<Shared.BuildInput> pluginInputs, IReadOnlyList<Shared.BuildInput> userLibInputs)
        {
            try
            {
                if (altPath == null || HomeBase() == null) return false;

                Teardown(altPath);                       // clean slate (a named profile is never in use in a normal session)
                Directory.CreateDirectory(altPath);

                string mlTarget = HomeDir("MelonLoader");
                if (mlTarget != null && Directory.Exists(mlTarget) && !BuildMelonLoaderBase(altPath, mlTarget))
                {
                    Core.Log?.Error("[profiles] could not build the profile MelonLoader base; aborting isolated build.");
                    Teardown(altPath);
                    return false;
                }

                bool ok = Shared.ProfileBuilder.BuildModsDir(Path.Combine(altPath, "Mods"), modInputs,
                    s => Core.Log?.Warning("[profiles] " + s));
                // The mod file names this profile carries, so a seeded library can be traced back to the package
                // that shipped it and dropped when that package is not here - see BuildSeededFolder.
                var profileMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in modInputs ?? (IReadOnlyList<Shared.BuildInput>)Array.Empty<Shared.BuildInput>())
                    if (m?.FileName != null) profileMods.Add(m.FileName);

                ok &= BuildSeededFolder(Path.Combine(altPath, "Plugins"), HomeDir("Plugins"), pluginInputs, profileMods);
                ok &= BuildSeededFolder(Path.Combine(altPath, "UserLibs"), HomeDir("UserLibs"), userLibInputs, profileMods);
                if (ok) Core.Log?.Msg($"[profiles] isolated base ready at '{altPath}'.");
                return ok;
            }
            catch (Exception e)
            {
                Core.Log?.Error("[profiles] isolated base build failed: " + e);
                Teardown(altPath);
                return false;
            }
        }

        // Give an alt base its OWN MelonLoader/Logs + Latest.log (so a client can send a clean per-profile/-session
        // log) while sharing the loader runtime: junction every MelonLoader subdirectory EXCEPT Logs, and leave Logs
        // a real per-profile folder. MelonLoader then writes Latest.log + dated logs INTO the profile base, not the
        // shared install. A junction failure aborts the build (the caller's Teardown removes any links link-only).
        private static bool BuildMelonLoaderBase(string altPath, string mlTarget)
        {
            try
            {
                string mlLink = Path.Combine(altPath, "MelonLoader");
                Directory.CreateDirectory(mlLink);
                foreach (var sub in Directory.GetDirectories(mlTarget))
                {
                    string name = Path.GetFileName(sub);
                    if (name.Equals("Logs", StringComparison.OrdinalIgnoreCase)) continue;   // per-profile, kept real
                    string source = sub;
                    if (IsReparsePoint(sub))
                    {
                        // Never chain a junction: link the folder it finally points at. Skipping it left the profile
                        // without the MelonLoader runtime on installs whose runtime folders are links themselves.
                        source = ResolveFinalTarget(sub);
                        if (source == null)
                        {
                            Core.Log?.Warning($"[profiles] MelonLoader\\{name} is a link whose target cannot be read; the profile goes without it.");
                            continue;
                        }
                    }
                    if (!MakeJunction(Path.Combine(mlLink, name), source)) return false;
                }
                Directory.CreateDirectory(Path.Combine(mlLink, "Logs"));
                return true;
            }
            catch (Exception e) { Core.Log?.Warning("[profiles] MelonLoader base build failed: " + e.Message); return false; }
        }

        /// <summary>
        /// A profile Plugins/UserLibs folder = the profile's own package files, PLUS the DLLs from the matching global
        /// folder, all hardlinked. The global seed is what keeps things that loaded outside a profile working (the S1API
        /// loader, a hand-installed helper); the profile's own files win a name clash.
        ///
        /// What it does NOT seed: a library that a KNOWN package shipped when that package's mod is not in this profile.
        /// Removing Hash from a profile removed Sideload with it, correctly, and then seeded Sideload's Jint, AngleSharp
        /// and Esprima back in from the global folder - the mod was gone and its libraries stayed. A library follows the
        /// package that brought it; anything the cache cannot account for is left alone.
        /// </summary>
        private static bool BuildSeededFolder(string destDir, string globalDir, IReadOnlyList<Shared.BuildInput> extras,
                                              HashSet<string> profileModFiles)
        {
            var inputs = new List<Shared.BuildInput>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in extras ?? (IReadOnlyList<Shared.BuildInput>)Array.Empty<Shared.BuildInput>())
                if (e?.FileName != null && seen.Add(e.FileName)) inputs.Add(e);

            var orphaned = LibrariesOfAbsentPackages(profileModFiles);
            if (globalDir != null && Directory.Exists(globalDir))
                foreach (var f in Directory.GetFiles(globalDir, "*.dll"))
                {
                    string name = Path.GetFileName(f);
                    if (seen.Contains(name)) continue;                    // the profile provides it itself
                    if (orphaned.Contains(name))
                    {
                        Core.Log?.Msg($"[profiles] not seeding '{name}': it came with a package this profile does not have.");
                        continue;
                    }
                    seen.Add(name);
                    inputs.Add(new Shared.BuildInput { FileName = name, SourcePath = f });
                }
            return Shared.ProfileBuilder.BuildModsDir(destDir, inputs, s => Core.Log?.Warning("[profiles] " + s));
        }

        /// <summary>
        /// Plugin/UserLib file names that belong to cached packages whose OWN mods are not in this profile.
        ///
        /// "Belongs to" is decided per package from its cache manifest, and a name is only orphaned when EVERY package
        /// that ships it is absent: two mods may share a library, and one of them being present has to keep it. A name
        /// no cached package claims is never orphaned - it could be hand-installed, and dropping it would break a
        /// profile over a file this code knows nothing about.
        /// </summary>
        private static HashSet<string> LibrariesOfAbsentPackages(HashSet<string> profileModFiles)
        {
            var orphaned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string root = GameRoot();
                if (root == null) return orphaned;
                string cacheRoot = Profiles.PackageCache.RootFor(root);
                if (!Directory.Exists(cacheRoot)) return orphaned;

                foreach (var pkgDir in Directory.GetDirectories(cacheRoot))
                    foreach (var verDir in Directory.GetDirectories(pkgDir))
                    {
                        var mf = Profiles.PackageCache.ReadManifest(verDir);
                        if (mf == null) continue;
                        var libs = (mf.Plugins ?? new List<string>()).Concat(mf.UserLibs ?? new List<string>()).ToList();
                        if (libs.Count == 0) continue;

                        bool present = (mf.Mods ?? new List<string>())
                            .Any(m => profileModFiles != null && profileModFiles.Contains(m));
                        foreach (var lib in libs)
                        {
                            if (present) { claimed.Add(lib); orphaned.Remove(lib); }
                            else if (!claimed.Contains(lib)) orphaned.Add(lib);
                        }
                    }
            }
            catch (Exception e) { Core.Log?.Warning("[profiles] could not work out which libraries belong to absent packages: " + e.Message); }
            return orphaned;
        }

        /// <summary>
        /// Give the alt base its OWN UserData: every subdirectory of the real UserData is junctioned in (shared -
        /// including the generated-assembly cache, whose absence is what hangs a fresh UserData at startup), every
        /// top-level FILE is copied, and MelonPreferences.cfg is written through <paramref name="prefsTransform"/>
        /// (session tokens + host-synced categories). The real cfg is never touched; a missing real cfg still
        /// produces a transformed clone (first-run installs). Returns false when any junction or the transform
        /// fails - the caller must abort and tear the alt base down.
        /// </summary>
        internal static bool CloneUserData(string altPath, Func<string, string> prefsTransform)
        {
            const string CfgName = "MelonPreferences.cfg";
            try
            {
                string realUserData = HomeDir("UserData");
                if (altPath == null || realUserData == null) return false;
                string clone = Path.Combine(altPath, "UserData");
                Directory.CreateDirectory(clone);

                bool cfgSeen = false;
                if (Directory.Exists(realUserData))
                {
                    foreach (var sub in Directory.GetDirectories(realUserData))
                    {
                        if (IsReparsePoint(sub)) continue;   // never junction a junction (would chain reparse points)
                        string link = Path.Combine(clone, Path.GetFileName(sub));
                        if (!MakeJunction(link, sub))
                        {
                            Core.Log?.Error($"[modpolicy] could not junction UserData\\{Path.GetFileName(sub)}; aborting clone.");
                            return false;
                        }
                    }
                    foreach (var f in Directory.GetFiles(realUserData))
                    {
                        string name = Path.GetFileName(f);
                        string dst = Path.Combine(clone, name);
                        if (string.Equals(name, CfgName, StringComparison.OrdinalIgnoreCase) && prefsTransform != null)
                        {
                            File.WriteAllText(dst, prefsTransform(File.ReadAllText(f)));
                            cfgSeen = true;
                        }
                        else
                        {
                            File.Copy(f, dst, true);
                        }
                    }
                }
                if (!cfgSeen && prefsTransform != null)
                    File.WriteAllText(Path.Combine(clone, CfgName), prefsTransform(""));
                return true;
            }
            catch (Exception e)
            {
                Core.Log?.Error("[modpolicy] UserData clone failed: " + e);
                return false;
            }
        }

        /// <summary>
        /// Safely remove an alt base. Junctions are removed link-only via `rmdir` so the REAL targets are never
        /// touched; only once every reparse point is gone do we recursively delete the remaining real content
        /// (the Mods hardlinks - deleting a hardlink never removes the original).
        /// </summary>
        internal static void Teardown(string altPath)
        {
            try
            {
                if (string.IsNullOrEmpty(altPath) || !Directory.Exists(altPath)) return;

                foreach (var dir in Directory.GetDirectories(altPath, "*", SearchOption.AllDirectories)
                                             .Concat(new[] { altPath })
                                             .Where(IsReparsePoint)
                                             .OrderByDescending(p => p.Length))   // deepest first
                {
                    // rmdir on a junction removes the link only. A failure leaves the link, and the check below then
                    // refuses to delete recursively.
                    int code = RunCmd(string.Format("rmdir \"{0}\"", dir), out string detail);
                    if (code != 0) Core.Log?.Warning($"[modpolicy] could not remove the junction '{dir}' (exit {code}): {detail}");
                }

                // Refuse a recursive delete if any reparse point survived (would risk following it into a real target).
                if (Directory.GetDirectories(altPath, "*", SearchOption.AllDirectories).Any(IsReparsePoint))
                {
                    Core.Log?.Error($"[modpolicy] alt base '{altPath}' still has junctions; NOT deleting recursively.");
                    return;
                }

                // Delete the remaining real content (the Mods hardlinks) ONE BY ONE, tolerating locked files: a
                // hardlink to a currently-loaded mod DLL is un-deletable, and an all-or-nothing Directory.Delete(true)
                // would throw and leave the whole profile behind (the old "Access denied" failure). Deleting a
                // hardlink never removes the original file. Anything we cannot delete now is left in place (it costs
                // ~nothing - it shares bytes with the real mod) and is swept on a later launch when it is not loaded.
                bool allGone = true;
                int locked = 0;
                foreach (var f in Directory.GetFiles(altPath, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                    catch { allGone = false; locked++; }   // locked (loaded DLL) - leave it, sweep later
                }
                int dirsLeft = 0;
                foreach (var dir in Directory.GetDirectories(altPath, "*", SearchOption.AllDirectories)
                                             .OrderByDescending(p => p.Length))   // deepest first
                {
                    try { Directory.Delete(dir, false); }
                    catch { allGone = false; dirsLeft++; }
                }
                if (locked > 0 || dirsLeft > 0)
                    Core.Log?.Msg($"[modpolicy] alt base '{altPath}': {locked} file(s) and {dirsLeft} folder(s) are in use and stay until a later sweep.");
                if (allGone)
                {
                    try { Directory.Delete(altPath, false); }
                    catch (Exception e) { Core.Log?.Msg($"[modpolicy] alt base '{altPath}' was not empty after the teardown; the next sweep removes it: {e.Message}"); }
                }
            }
            catch (Exception e) { Core.Log?.Warning("[modpolicy] alt-base teardown: " + e.Message); }
        }

        private static bool SameSize(string a, string b)
        {
            try { return new FileInfo(a).Length == new FileInfo(b).Length; }
            catch (Exception e)
            {
                WarnOnce("size:" + a, $"could not compare the sizes of '{a}' and '{b}' (treated as different): {e.Message}");
                return false;
            }
        }

        /// <summary>Remove every leftover SESSION profile (call from a normal session). Named profiles (profiles\)
        /// and the package cache (cache\) have their own lifecycles and are never swept. Pre-2.0 session profiles
        /// lived directly under the root as "&lt;id&gt;-&lt;8-hex-nonce&gt;" - those are swept too as migration; anything
        /// else at the top level is left alone. Optionally keep one path.</summary>
        internal static void SweepStale(string keep = null)
        {
            try
            {
                string bases = BasesRoot();
                if (bases == null || !Directory.Exists(bases)) return;
                foreach (var d in Directory.GetDirectories(bases))
                {
                    string name = Path.GetFileName(d);
                    if (string.Equals(name, "session", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var s in Directory.GetDirectories(d))
                        {
                            if (keep != null && PathsEqual(s, keep)) continue;
                            Teardown(s);
                        }
                        try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); }
                        catch (Exception e) { WarnOnce("sweep:" + d, $"could not remove the empty session folder '{d}': {e.Message}"); }
                        continue;
                    }
                    // Legacy top-level session profile (pre-2.0 layout): "<id>-<8-hex-nonce>".
                    if (!System.Text.RegularExpressions.Regex.IsMatch(name, "-[0-9a-fA-F]{8}$")) continue;
                    if (keep != null && PathsEqual(d, keep)) continue;
                    Teardown(d);
                }
                try { if (!Directory.EnumerateFileSystemEntries(bases).Any()) Directory.Delete(bases); }
                catch (Exception e) { WarnOnce("sweep:" + bases, $"could not remove the empty profile folder '{bases}': {e.Message}"); }
            }
            catch (Exception e) { Core.Log?.Warning("[modpolicy] sweep: " + e.Message); }
        }

        /// <summary>
        /// True when the CURRENT alt-profile session's mods no longer match the real install - e.g. the player updated
        /// a mod (a new beta) AFTER this profile was built, so its hardlinks/copies are out of date (a replaced DLL
        /// orphans the old hardlink). Compares every DLL in the profile's Mods to its real-install source by size, then
        /// content on a size tie; a source that is now gone also counts as stale. Cheap (a handful of DLLs) and only
        /// meaningful inside a profile session. When true, the caller should restore the full set so a fresh launch
        /// rebuilds the profile from the up-to-date mods.
        /// </summary>
        internal static bool ProfileIsStale()
        {
            try
            {
                if (!IsAltSession()) return false;
                string profMods = Path.Combine(CurrentBase() ?? "", "Mods");
                string realMods = RealModsDir();
                if (!Directory.Exists(profMods) || realMods == null || !Directory.Exists(realMods)) return false;

                foreach (var f in Directory.GetFiles(profMods, "*.dll", SearchOption.TopDirectoryOnly)
                             .Concat(ModInventory.PackageFolders(profMods).SelectMany(d => Directory.GetFiles(d, "*.dll"))))
                {
                    string name = Path.GetFileName(f);
                    string src = ResolveSource(realMods, name);
                    if (src == null) return true;                                  // a mod removed from the real install
                    // Resolved to itself: no external source to be stale against (a cache-backed mod that only
                    // exists in this profile - its freshness is the profile registry's fingerprint job, not ours).
                    if (PathsEqual(src, f)) continue;
                    if (new FileInfo(f).Length != new FileInfo(src).Length) return true;   // a different build (updated mod)
                    if (!ContentEquals(f, src)) return true;                       // same size, different content
                }
                return false;
            }
            catch (Exception e)
            {
                Core.Log?.Warning("[modpolicy] could not check whether this profile is out of date (treated as current): " + e.Message);
                return false;
            }
        }

        private static bool ContentEquals(string a, string b)
        {
            try
            {
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] ha, hb;
                    using (var s = File.OpenRead(a)) ha = sha.ComputeHash(s);
                    using (var s = File.OpenRead(b)) hb = sha.ComputeHash(s);
                    return ha.AsSpan().SequenceEqual(hb);
                }
            }
            catch (Exception e)
            {
                // Unreadable: treated as changed (safer to rebuild).
                WarnOnce("content:" + a, $"could not compare '{a}' with '{b}' (treated as changed): {e.Message}");
                return false;
            }
        }

        // --- win32 link helpers (mklink is a cmd builtin; no admin needed for /J junctions or /H hardlinks) ---

        private static bool MakeJunction(string link, string target)
        {
            int code = RunCmd(string.Format("mklink /J \"{0}\" \"{1}\"", link, target), out string detail);
            bool ok = code == 0 && Directory.Exists(link);
            if (!ok) Core.Log?.Warning($"[modpolicy] mklink /J '{link}' -> '{target}' failed (exit {code}): {detail}");
            return ok;
        }

        private static bool MakeHardLink(string link, string target)
        {
            int code = RunCmd(string.Format("mklink /H \"{0}\" \"{1}\"", link, target), out string detail);
            bool ok = code == 0 && File.Exists(link);
            // Expected across volumes and on non-NTFS: the caller copies instead.
            if (!ok) Core.Log?.Msg($"[modpolicy] mklink /H '{Path.GetFileName(link)}' failed (exit {code}): {detail}; copying instead.");
            return ok;
        }

        /// <summary>Whether a folder is a junction or symlink. A folder that cannot be inspected counts as one, so no
        /// caller recurses into something it could not look at.</summary>
        /// <summary>The real folder at the end of a junction or symlink chain, or null when it cannot be resolved.</summary>
        private static string ResolveFinalTarget(string path)
        {
            try
            {
                string t = new DirectoryInfo(path).ResolveLinkTarget(true)?.FullName;
                return t != null && Directory.Exists(t) ? t : null;
            }
            catch (Exception e)
            {
                WarnOnce("resolve:" + path, $"could not resolve the link '{path}': {e.Message}");
                return null;
            }
        }

        private static bool IsReparsePoint(string path)
        {
            try { return (new DirectoryInfo(path).Attributes & FileAttributes.ReparsePoint) != 0; }
            catch (Exception e)
            {
                WarnOnce("reparse:" + path, $"could not inspect '{path}'; treating it as a link and not descending into it: {e.Message}");
                return true;
            }
        }

        private static int RunCmd(string command) => RunCmd(command, out _);

        /// <summary>Run a cmd builtin. Returns its exit code, or -1 when it did not start or did not finish; the
        /// output (stderr then stdout) or the failure reason comes back in <paramref name="detail"/>.</summary>
        private static int RunCmd(string command, out string detail)
        {
            detail = "";
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c " + command)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) { detail = "cmd.exe did not start"; return -1; }
                    // Both streams are read while waiting, or a noisy failure fills the pipe and the wait times out.
                    var err = p.StandardError.ReadToEndAsync();
                    var output = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(15000))
                    {
                        detail = "did not finish within 15 s";
                        try { p.Kill(); }
                        catch (Exception e) { detail += " (and could not be stopped: " + e.Message + ")"; }
                        return -1;
                    }
                    detail = ((err.Wait(1000) ? err.Result : "") + " " + (output.Wait(1000) ? output.Result : "")).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception e)
            {
                detail = e.GetType().Name + ": " + e.Message;
                return -1;
            }
        }

        /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or lies inside it.</summary>
        internal static bool IsUnder(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            try
            {
                string p = Path.GetFullPath(path).TrimEnd('\\', '/');
                string r = Path.GetFullPath(root).TrimEnd('\\', '/');
                return p.Equals(r, StringComparison.OrdinalIgnoreCase)
                       || p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e)
            {
                WarnOnce("under:" + path, $"could not tell whether '{path}' lies in '{root}' (treated as no): {e.Message}");
                return false;
            }
        }

        private static bool PathsEqual(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
            catch (Exception e)
            {
                WarnOnce("path:" + a, $"could not normalise '{a}' / '{b}'; comparing the text: {e.Message}");
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static readonly HashSet<string> _warned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>These probes run repeatedly (menu loads, sweeps); a problem with one path is logged once.</summary>
        private static void WarnOnce(string key, string message)
        {
            if (_warned.Count >= 200 || !_warned.Add(key)) return;
            Core.Log?.Warning("[modpolicy] " + message);
        }
    }
}
