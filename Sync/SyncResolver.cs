using DooDesch.Localization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SideHustle.Mods;
using SideHustle.Profiles;
using SideHustle.Shared;

namespace SideHustle.Sync
{
    internal enum DiffStatus
    {
        Present,    // an installed file already has the exact bytes - hardlink it
        Cached,     // the exact bytes sit in the package cache (earlier sync/install) - link from there
        Download,   // ts: source, not cached yet - auto-download before the restart
        Manual,     // nx: source - the player fetches it via the link checklist
        Dropped,    // no source - the session runs without it on this client
    }

    internal sealed class DiffEntry
    {
        public ManifestMod Mod;
        public DiffStatus Status;
        public string SourcePath;   // set for Present/Cached
        /// <summary>Same file+version installed but different bytes (recompiled/self-built) - shown as a warning.</summary>
        public bool HashWarn;
        /// <summary>Satisfied from the client's OWN installed copy of a manual/nx: mod (not the host's exact bytes and
        /// not a download), so they don't have to re-fetch a mod they already have.</summary>
        public bool OwnCopyReuse;
        /// <summary>The reused own copy is a DIFFERENT (or unverifiable) version than the host published.</summary>
        public bool VersionWarn;
        /// <summary>Client-side hint for the manual checklist (near-miss guidance from the folder watcher);
        /// never part of the manifest.</summary>
        public string ManualNote;
        /// <summary>A "ts:" source the Side Hustle backend found for an UNSOURCED manifest row by matching its file
        /// hash inside a Thunderstore package. Kept here, not written into the manifest: the manifest's canonical
        /// text is hashed and must stay exactly what the host published.</summary>
        public string ResolvedSource;

        /// <summary>Where this entry is fetched from: the host's source, or the one the backend resolved.</summary>
        public string EffectiveSource => !string.IsNullOrEmpty(Mod?.Source) ? Mod.Source : ResolvedSource ?? "";

        /// <summary>The identity of this entry in progress reporting: the display name, else the file name. Exactly
        /// what the plan rows are keyed by (<c>SyncDownloadProgress.PlanFrom</c>) and what every
        /// <see cref="SyncProgressEvent"/> carries.</summary>
        public string Key => Mod?.Name ?? Mod?.File ?? "mod";
    }

    internal sealed class SyncDiff
    {
        public List<DiffEntry> Entries = new List<DiffEntry>();
        public List<string> LocalOnly = new List<string>();   // loaded mods NOT in the manifest (unavailable in-session)
        /// <summary>Package-cache directories of DEPENDENCY packages fetched only for their Plugins/UserLibs payload
        /// (e.g. SteamNetworkLib for PropHunt) - shared libraries a synced mod cannot load without.</summary>
        public List<string> LibPackageDirs = new List<string>();

        /// <summary>
        /// Entries the resolver tried to fetch and could NOT, with the reason - "PropHunt 1.3.0 (no file matching the
        /// host's build)". Filled during the download pass, not during Compute: whether a file is fetchable is only
        /// known once the source has been asked.
        ///
        /// These used to exist only as a log line, so a player whose sync failed reached "the gamemode is still
        /// missing" with no idea which mod or why. The progress view already has a place to list them.
        /// </summary>
        public List<string> Unresolved = new List<string>();
        public int Count(DiffStatus s) => Entries.Count(e => e.Status == s);

        /// <summary>A synced profile is only needed when something must be ASSEMBLED that the currently loaded
        /// set does not already provide: a mod to link from the cache/download, or a locally-loaded mod that
        /// must be dropped for the session. All-Present (+ any Dropped/Manual) means the live set already equals
        /// the syncable manifest, so the client can join in place with no restart.</summary>
        public bool NeedsRestart =>
            Entries.Any(e => e.Status == DiffStatus.Cached || e.Status == DiffStatus.Download) || LocalOnly.Count > 0;

        /// <summary>Any entry is satisfied from the client's own copy at a DIFFERENT/unverified version - the join
        /// must route through the consent screen so the player sees the version warning before joining.</summary>
        public bool AnyVersionWarn => Entries.Any(e => e.VersionWarn);
    }

    /// <summary>
    /// Client-side manifest resolution: what of the host's mod set is already here (by SHA256 - the hash wins
    /// over the version everywhere), what the cache can provide, what must be downloaded or fetched manually,
    /// and what is dropped. Also assembles the exact BuildInputs for the sync profile. Worker-thread safe
    /// (hashing every installed mod takes a moment).
    /// </summary>
    internal static class SyncResolver
    {
        internal static SyncDiff Compute(SyncManifest manifest)
        {
            var diff = new SyncDiff();
            string modsPath = ModInventory.ModsPath();
            var localByFile = new Dictionary<string, (string Path, string Sha)>(StringComparer.OrdinalIgnoreCase);
            if (modsPath != null)
            {
                foreach (var f in ModInventory.AvailableFiles())
                {
                    string p = Path.Combine(modsPath, f);
                    if (!File.Exists(p)) p += ".disabled";
                    if (!File.Exists(p)) continue;
                    localByFile[f] = (p, ModInventory.Sha256OfFile(p) ?? "");
                }
            }
            var loadedList = ModInventory.Loaded();
            // A mod manager installs each package into its own subfolder of Mods (with a manifest.json), which
            // MelonLoader loads too but the flat listing above does not see. The loaded copy is the client's copy.
            foreach (var lm in loadedList)
            {
                if (lm.File == null || localByFile.ContainsKey(lm.File) || string.IsNullOrEmpty(lm.Path) || !File.Exists(lm.Path)) continue;
                localByFile[lm.File] = (lm.Path, ModInventory.Sha256OfFile(lm.Path) ?? "");
            }
            var cacheByHash = BuildCacheHashIndex();

            foreach (var m in manifest.Mods)
            {
                var e = new DiffEntry { Mod = m };
                bool haveLocal = localByFile.TryGetValue(m.File, out var local);
                bool shaMatch = haveLocal && !string.IsNullOrEmpty(m.Sha256)
                                && string.Equals(local.Sha, m.Sha256, StringComparison.OrdinalIgnoreCase);

                // Version-based match: the Thunderstore version is the compatibility unit. If the client already
                // has the SAME package version the host published, accept the client's own copy even when the bytes
                // differ (a self-built or re-downloaded copy of the same release) instead of forcing a re-download.
                // A DIFFERENT version still falls through to Download below, so the session aligns to the host's
                // version. Only for ts: (Thunderstore) mods, where the version string is authoritative.
                var loaded = loadedList.FirstOrDefault(x => string.Equals(x.File, m.File, StringComparison.OrdinalIgnoreCase));
                bool versionMatch = haveLocal && !shaMatch && loaded != null && !string.IsNullOrEmpty(m.Version)
                                    && m.Source.StartsWith("ts:", StringComparison.Ordinal)
                                    && string.Equals(loaded.Version ?? "", m.Version, StringComparison.OrdinalIgnoreCase)
                                    && SamePackageIdentity(m);

                if (shaMatch)
                {
                    e.Status = DiffStatus.Present;
                    e.SourcePath = local.Path;
                }
                else if (versionMatch)
                {
                    e.Status = DiffStatus.Present;
                    e.SourcePath = local.Path;
                    e.HashWarn = true;   // same version, different bytes - kept your copy, but noted
                }
                else if (!string.IsNullOrEmpty(m.Sha256) && cacheByHash.TryGetValue(m.Sha256, out var cached))
                {
                    e.Status = DiffStatus.Cached;
                    e.SourcePath = cached;
                }
                else if (m.Source.StartsWith("ts:", StringComparison.Ordinal)) e.Status = DiffStatus.Download;
                // A GitHub-hosted link mod downloads like ts: - releases are an open CDN and the hash check gates
                // the result, so the session aligns to the host's exact bytes instead of reusing a local variant.
                else if (GhReleases.CanAutoFetch(m.Source)) e.Status = DiffStatus.Download;
                // nx: / unsourced: before forcing a hand-download or dropping it, reuse the client's OWN installed
                // copy of the same mod (its exact bytes aren't fetchable anyway) so they don't re-download what they have.
                else if (m.Source.StartsWith("nx:", StringComparison.Ordinal)) { if (!TryReuseOwnCopy(m, e, localByFile, loadedList)) e.Status = DiffStatus.Manual; }
                else { if (!TryReuseOwnCopy(m, e, localByFile, loadedList)) e.Status = DiffStatus.Dropped; }

                diff.Entries.Add(e);
            }

            ResolveUnsourced(diff);

            var inManifest = new HashSet<string>(manifest.Mods.Select(m => m.File), StringComparer.OrdinalIgnoreCase);
            foreach (var m in loadedList)
            {
                if (m.File == null || inManifest.Contains(m.File)) continue;
                if (IsClientEssential(m.File)) continue;   // rides along anyway
                diff.LocalOnly.Add(m.Name ?? m.File);
            }
            return diff;
        }

        /// <summary>
        /// Ask the Side Hustle backend about every mod the host could not source and the client cannot cover from
        /// its own install (status Dropped). A row whose file hash the backend found inside a Thunderstore package
        /// becomes a Download from that package; the download is hash-checked against the manifest like any ts: row,
        /// and falls back to Dropped when it does not match. Everything else stays Dropped, and its page link (if
        /// any) is now cached for the manual checklist. Blocks up to <see cref="SourceLookup.JoinBudget"/>; Compute
        /// already runs on a worker thread.
        /// </summary>
        // The Thunderstore build downloads no packages, so a resolved package there only improves the checklist link.
#if NO_EXTERNAL_FETCH
        private const bool CanDownloadPackages = false;
#else
        private const bool CanDownloadPackages = true;
#endif

        private static void ResolveUnsourced(SyncDiff diff)
        {
            var rows = diff.Entries.Where(x => x.Status == DiffStatus.Dropped && string.IsNullOrEmpty(x.Mod.Source)).ToList();
            if (rows.Count == 0) return;
            if (!SourceLookup.Enabled) { Core.Log?.Msg($"[sync] source lookup is off; {rows.Count} unsourced mod(s) stay dropped."); return; }

            var queries = rows.Select(x => SourceLookup.For(x.Mod)).ToList();
            Core.Log?.Msg($"[sync] looking up {rows.Count} unsourced mod(s): " + string.Join(", ", queries.Select(q => $"{q.Name} {q.Version}")));
            var answers = SourceLookup.ResolveNow(queries, SourceLookup.JoinBudget);

            for (int i = 0; i < rows.Count; i++)
            {
                var e = rows[i];
                answers.TryGetValue(SourceLookup.Key(queries[i]), out var a);
                if (SourceLookup.IsAutoInstallable(a, e.Mod.Sha256) && !CanDownloadPackages)
                    Core.Log?.Msg($"[sync] '{e.Mod.File}': file hash matches {a.Source}; this build does not download, so it stays on the checklist.");
                else if (SourceLookup.IsAutoInstallable(a, e.Mod.Sha256))
                {
                    e.ResolvedSource = a.Source;
                    e.Status = DiffStatus.Download;
                    Core.Log?.Msg($"[sync] '{e.Mod.File}': file hash matches {a.Source}; downloading it from Thunderstore.");
                }
                else if (a == null)
                    Core.Log?.Msg($"[sync] '{e.Mod.File}': no source found in time; stays dropped.");
                else
                    Core.Log?.Msg($"[sync] '{e.Mod.File}': {a.Resolution} [{a.Confidence}] is not a file-hash match; stays dropped"
                                  + (string.IsNullOrEmpty(a.Url) ? "." : $" with link {a.Url}."));
            }
        }

        /// <summary>Download every auto-fetchable entry (ts: Thunderstore, GitHub releases) that is not yet
        /// available locally. Returns false when one failed (the caller re-computes the diff and shows what is
        /// still missing).
        ///
        /// <paramref name="progress"/> receives explicit <see cref="SyncProgressEvent"/>s keyed by
        /// <see cref="DiffEntry.Key"/>: Started, Bytes, then exactly one of Ready (hash verified, in the cache) or
        /// Failed(reason) per entry.
        ///
        /// Cancelling <paramref name="ct"/> stops the transfer, deletes the partial file, leaves the remaining entries
        /// as they were (still Download) and returns false; check <c>ct.IsCancellationRequested</c> to tell it from a
        /// failure. It never throws for a cancellation.</summary>
        internal static async System.Threading.Tasks.Task<bool> DownloadMissingAsync(SyncDiff diff,
            IProgress<SyncProgressEvent> progress, System.Threading.CancellationToken ct)
        {
            try { return await DownloadPendingAsync(diff, progress, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Core.Log?.Msg("[sync] download cancelled.");
                return false;
            }
        }

        /// <summary>Adapts the byte callback of the shared Thunderstore downloader to a keyed event.</summary>
        private sealed class BytesToEvents : IProgress<(string Label, long Done, long Total)>
        {
            private readonly string _key;
            private readonly IProgress<SyncProgressEvent> _sink;
            internal BytesToEvents(string key, IProgress<SyncProgressEvent> sink) { _key = key; _sink = sink; }
            public void Report((string Label, long Done, long Total) v) => _sink?.Report(SyncProgressEvent.Progress(_key, v.Done, v.Total));
        }

        private static async System.Threading.Tasks.Task<bool> DownloadPendingAsync(SyncDiff diff,
            IProgress<SyncProgressEvent> progress, System.Threading.CancellationToken ct)
        {
            TsIndex index = null;   // fetched lazily - a gh-only diff never needs the Thunderstore index
            bool allOk = true;

            // An entry that could not be fetched: one event, one Unresolved line, one log line, and it becomes a
            // hand-install through Downgrade (not by setting the status, which would skip the note).
            void Fail(DiffEntry e, string reason, string unresolvedLabel)
            {
                Core.Log?.Warning($"[sync] '{e.Mod.File}': {reason}; falling back to the manual link.");
                diff.Unresolved.Add($"{unresolvedLabel} - {reason}");
                progress?.Report(SyncProgressEvent.Failed(e.Key, reason));
                Downgrade(e, string.IsNullOrEmpty(reason) ? L10n.T("Download failed") : char.ToUpperInvariant(reason[0]) + reason.Substring(1));
                allOk = false;
            }

            foreach (var e in diff.Entries.Where(x => x.Status == DiffStatus.Download).ToList())
            {
                ct.ThrowIfCancellationRequested();
                string key = e.Key;
                progress?.Report(SyncProgressEvent.Started(key));

                string source = e.EffectiveSource;
                if (GhReleases.CanAutoFetch(source))
                {
                    byte[] bytes = null;
                    string ghWhy = null;
                    // Without the host's hash a GitHub download cannot be checked, and an unchecked DLL never enters
                    // a session.
                    if (string.IsNullOrEmpty(e.Mod.Sha256))
                        ghWhy = L10n.T("the host listed it without a hash, so a GitHub download cannot be checked");
                    else try
                    {
                        bytes = await GhReleases.TryFetchAsync(source.Substring(3), e.Mod.Version, e.Mod.Sha256, ct,
                            failed: w => ghWhy = w,
                            onBytes: (d, t) => progress?.Report(SyncProgressEvent.Progress(key, d, t))).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { ghWhy = ex.Message; Core.Log?.Warning($"[sync] '{e.Mod.File}': GitHub fetch failed: {ex.Message}"); }

                    string ghPromoted = bytes != null && !string.IsNullOrEmpty(e.Mod.Sha256)
                        ? ManualInstall.PromoteBytes(bytes, e.Mod.File, e.Mod.Sha256.ToLowerInvariant()) : null;

                    if (ghPromoted != null)
                    {
                        e.Status = DiffStatus.Cached;
                        e.SourcePath = ghPromoted;
                        progress?.Report(SyncProgressEvent.Ready(key));
                    }
                    else
                    {
                        // The one case where the checklist genuinely cannot be worked through is a host running a
                        // build they made themselves, which exists nowhere to download - say that, not "failed".
                        string reason = bytes != null ? L10n.T("the file could not be saved to the cache")
                            : ghWhy ?? L10n.T("no published file matches the host's build");
                        Fail(e, reason, $"{e.Mod.Name ?? e.Mod.File} {e.Mod.Version}");
                    }
                    continue;
                }

                index ??= await ThunderstoreClient.GetIndexAsync(ProfileEngine.GameRoot, false, ct).ConfigureAwait(false);
                // A failed auto-download must not stay "Download": that status means "will be fetched", so the entry
                // would silently vanish from the profile inputs while the checklist (which lists manual/dropped rows)
                // never shows it. Demote it to what it actually is - a mod the player has to fetch by hand.
                if (source.Length <= 3 || !TsIndex.SplitDependency(source.Substring(3), out var fullName, out var version))
                { Fail(e, L10n.T("no usable download link"), e.Mod.Name ?? e.Mod.File); continue; }

                string tsWhy = null;
                string dir = await ThunderstoreClient.EnsurePackageAsync(ProfileEngine.GameRoot, index, fullName, version,
                    new BytesToEvents(key, progress), ct, failed: w => tsWhy = w).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();   // EnsurePackageAsync reports a cancellation as a plain null
                if (dir == null)
                {
                    Fail(e, tsWhy ?? L10n.T("Thunderstore would not hand it over"), $"{fullName} {version}");
                    continue;
                }
                string src = PackageCache.FindExtractedFile(dir, e.Mod.File);
                string sha = src != null ? ProfileBuilder.Sha256OfFile(src) : null;
                // A dual-branch package ships the same name twice (Mods/Mono, Mods/IL2CPP); the host's copy is the
                // one with the host's bytes, wherever it sits.
                if (src != null && !string.IsNullOrEmpty(e.Mod.Sha256)
                    && !string.Equals(sha, e.Mod.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var copy in PackageCache.FindExtractedFileAll(dir, e.Mod.File))
                    {
                        if (!string.Equals(ProfileBuilder.Sha256OfFile(copy), e.Mod.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
                        src = copy; sha = e.Mod.Sha256;
                        break;
                    }
                }
                // A backend-resolved package matched on the HASH, so its DLL may carry another file name than the
                // host's. Take the file with the host's bytes; the profile still links it under the manifest's name.
                if (e.ResolvedSource != null && !string.Equals(sha, e.Mod.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    string byHash = FindByHash(dir, e.Mod.Sha256);
                    if (byHash != null)
                    {
                        Core.Log?.Msg($"[sync] '{e.Mod.File}': {fullName} ships it as '{Path.GetFileName(byHash)}' (same bytes).");
                        src = byHash; sha = e.Mod.Sha256;
                    }
                }
                // A host that listed the mod without a hash (Side Hustle 3.0.0 and older could not hash a mod loaded
                // from a package subfolder of Mods) still named the exact store version it runs, so that version is the
                // identity to match. Comparing against the empty hash would reject every download.
                bool hostHashless = string.IsNullOrEmpty(e.Mod.Sha256) && e.ResolvedSource == null;
                if (src != null && (hostHashless || string.Equals(sha, e.Mod.Sha256, StringComparison.OrdinalIgnoreCase)))
                {
                    if (hostHashless)
                        Core.Log?.Msg($"[sync] '{e.Mod.File}': the host listed it without a hash; using {fullName} {version} from Thunderstore.");
                    e.Status = DiffStatus.Cached;
                    e.SourcePath = src;
                    progress?.Report(SyncProgressEvent.Ready(key));
                }
                else if (src == null)
                {
                    // The package has no file by that name: a different package, not a different build.
                    Core.Log?.Warning($"[sync] '{e.Mod.File}': {fullName} {version} has no file named '{e.Mod.File}'; skipping.");
                    progress?.Report(SyncProgressEvent.Failed(key, L10n.T("{0} {1} has no {2}", fullName, version, e.Mod.File)));
                    Downgrade(e, L10n.T("{0} {1} does not contain {2}", fullName, version, e.Mod.File));
                    allOk = false;
                }
                else
                {
                    // The store version does not carry the host's exact bytes: treat as
                    // manual/dropped rather than shipping a mismatched DLL into the session. This is the common
                    // "host runs their own build with a released version number" case, so SAY that - otherwise the
                    // player is told "Thunderstore" on the consent screen and then handed a manual checklist.
                    Core.Log?.Warning($"[sync] '{e.Mod.File}': downloaded {fullName} {version} does not match the host's hash; skipping.");
                    progress?.Report(SyncProgressEvent.Failed(key, L10n.T("host's build differs from Thunderstore {0}", version)));
                    Downgrade(e, L10n.T("Host's build differs from Thunderstore {0}", version));
                    allOk = false;
                }
            }

            // The shared libraries the synced mods need, for EVERY Thunderstore entry - not only the ones this run
            // downloaded. A rejoin (or a second sync against the same host) resolves the mods straight from the
            // package cache, and the libraries must still be there.
            var tsEntries = diff.Entries
                .Where(x => x.Mod != null && x.EffectiveSource.StartsWith("ts:", StringComparison.Ordinal)
                            && x.Status != DiffStatus.Manual && x.Status != DiffStatus.Dropped)
                .ToList();
            if (tsEntries.Count > 0)
            {
                try
                {
                    index ??= await ThunderstoreClient.GetIndexAsync(ProfileEngine.GameRoot, false, ct).ConfigureAwait(false);
                    foreach (var e in tsEntries)
                        if (TsIndex.SplitDependency(e.EffectiveSource.Substring(3), out var fn, out var ver))
                            await EnsureLibDependenciesAsync(diff, index, fn, ver, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { Core.Log?.Warning("[sync] library dependencies could not be resolved: " + e.Message); }
            }
            return allOk;
        }

        /// <summary>An entry that could not be auto-fetched becomes a hand-install (or a drop when nothing points at
        /// it), so every "not in the session" mod is visible in exactly one place: the manual checklist. The reason
        /// rides along as the row's note - a checklist row that appears out of nowhere after the consent screen
        /// promised an automatic download needs to explain itself.</summary>
        private static void Downgrade(DiffEntry e, string why = null)
        {
            e.Status = string.IsNullOrEmpty(e.Mod.Source) ? DiffStatus.Dropped : DiffStatus.Manual;
            if (!string.IsNullOrEmpty(why)) e.ManualNote = why;
            // A resolved package that failed is no longer this entry's source, so its libraries stay out of the profile.
            e.ResolvedSource = null;
        }

        /// <summary>The DLL under a package directory whose bytes hash to <paramref name="sha256"/>, else null.</summary>
        private static string FindByHash(string dir, string sha256)
        {
            try
            {
                foreach (var f in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
                    if (string.Equals(ProfileBuilder.Sha256OfFile(f), sha256, StringComparison.OrdinalIgnoreCase)) return f;
                Core.Log?.Warning($"[sync] no DLL in '{dir}' has the host's hash {sha256}.");
            }
            catch (Exception e) { Core.Log?.Warning($"[sync] could not search '{dir}' by hash: {e.Message}"); }
            return null;
        }

        /// <summary>How deep the dependency walk goes, and how many library packages it may fetch - a runaway
        /// closure must never turn one join into dozens of downloads.</summary>
        private const int MaxLibDepth = 2;
        private const int MaxLibPackages = 8;

        /// <summary>
        /// Fetch the SHARED LIBRARIES a synced Thunderstore mod declares as dependencies (its Plugins/UserLibs
        /// payload, e.g. ifBars-SteamNetworkLib_Il2Cpp for PropHunt). The manifest only carries mod DLLs, so without
        /// this a joiner installs the mod and it then throws "Could not load file or assembly" every frame.
        ///
        /// Only the library payload is taken: a dependency's own MOD dlls are deliberately ignored - the host's
        /// manifest is the authority on which mods run, and anything the host really loads is already an entry.
        /// Essentials and the MelonLoader pseudo-package are skipped; a failure is never fatal (the mod may still
        /// work, and the session runs either way).
        /// </summary>
        private static async System.Threading.Tasks.Task EnsureLibDependenciesAsync(SyncDiff diff, TsIndex index,
            string fullName, string version, System.Threading.CancellationToken ct, int depth = 0)
        {
            if (index == null || depth >= MaxLibDepth || diff.LibPackageDirs.Count >= MaxLibPackages) return;
            var deps = index.Find(fullName)?.Get(version)?.Dependencies;
            if (deps == null) return;

            foreach (var dep in deps)
            {
                if (diff.LibPackageDirs.Count >= MaxLibPackages) return;
                if (!TsIndex.SplitDependency(dep, out var depName, out var depVersion)) continue;
                if (Essentials.IsEssentialPackageName(depName)) continue;
                if (depName.IndexOf("melonloader", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                string dir = PackageCache.PathFor(PackageCache.RootFor(ProfileEngine.GameRoot), depName, depVersion);
                if (diff.LibPackageDirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) continue;

                try
                {
                    dir = await ThunderstoreClient.EnsurePackageAsync(ProfileEngine.GameRoot, index, depName, depVersion, null, ct)
                        .ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { Core.Log?.Warning($"[sync] dependency '{dep}' could not be fetched: {e.Message}"); continue; }
                if (dir == null) continue;

                var mf = PackageCache.ReadManifest(dir);
                bool hasLibs = mf != null && ((mf.Plugins?.Count ?? 0) > 0 || (mf.UserLibs?.Count ?? 0) > 0);
                if (hasLibs)
                {
                    diff.LibPackageDirs.Add(dir);
                    Core.Log?.Msg($"[sync] library dependency '{dep}' fetched for the session profile.");
                }
                await EnsureLibDependenciesAsync(diff, index, depName, depVersion, ct, depth + 1).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The Plugins and UserLibs the session profile needs on top of its mods: everything the synced Thunderstore
        /// packages and their library dependencies ship. These are hardlinked into the profile's OWN Plugins/UserLibs
        /// (seeded from the client's global folders), so the client's real install is never written to. Wrong-runtime
        /// flavors (a Mono dll in an Il2Cpp game) are skipped.
        /// </summary>
        internal static void ResolveExtras(SyncDiff diff, out List<BuildInput> plugins, out List<BuildInput> userLibs)
        {
            plugins = new List<BuildInput>();
            userLibs = new List<BuildInput>();
            if (diff == null) return;

            // Derived from the SOURCE, not from what this run happened to download: on a rejoin (or a second sync
            // against the same host) every package is already cached, nothing downloads, and the libraries would
            // otherwise silently go missing. Only directories that really sit in the cache are used.
            string cacheRoot = PackageCache.RootFor(ProfileEngine.GameRoot);
            var index = ThunderstoreClient.GetCachedIndexOrNull(ProfileEngine.GameRoot);
            var dirs = new List<string>();
            void AddDir(string d)
            {
                if (!string.IsNullOrEmpty(d) && Directory.Exists(d) && !dirs.Contains(d, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(d);
            }
            void AddPackage(string fullName, string version, int depth)
            {
                if (fullName == null || version == null) return;
                AddDir(PackageCache.PathFor(cacheRoot, fullName, version));
                if (depth >= MaxLibDepth) return;
                var deps = index?.Find(fullName)?.Get(version)?.Dependencies;
                foreach (var dep in deps ?? new List<string>())
                    if (TsIndex.SplitDependency(dep, out var dn, out var dv)
                        && !Essentials.IsEssentialPackageName(dn)
                        && dn.IndexOf("melonloader", StringComparison.OrdinalIgnoreCase) < 0)
                        AddPackage(dn, dv, depth + 1);
            }
            foreach (var e in diff.Entries)
                if (e.Mod != null && e.EffectiveSource.StartsWith("ts:", StringComparison.Ordinal)
                    && TsIndex.SplitDependency(e.EffectiveSource.Substring(3), out var fn, out var ver))
                    AddPackage(fn, ver, 0);
            foreach (var d in diff.LibPackageDirs) AddDir(d);

            var seenP = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenU = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in dirs)
            {
                var mf = PackageCache.ReadManifest(dir);
                if (mf == null) continue;
                Collect(dir, mf.Plugins, seenP, plugins);
                Collect(dir, mf.UserLibs, seenU, userLibs);
            }

            void Collect(string dir, List<string> files, HashSet<string> seen, List<BuildInput> into)
            {
                foreach (var f in files ?? new List<string>())
                {
                    if (string.IsNullOrEmpty(f) || seen.Contains(f)) continue;
                    var candidates = PackageCache.FindExtractedFileAll(dir, f);
                    string src = candidates.FirstOrDefault(c =>
                        !Shared.RuntimeClassifier.IsWrongForThisGame(Shared.RuntimeClassifier.ClassifyFile(c)));
                    if (src == null) continue;
                    seen.Add(f);
                    into.Add(new BuildInput { FileName = f, SourcePath = src });
                }
            }
        }

        /// <summary>The sync profile's exact inputs: every resolved manifest file + the client-side essentials
        /// (Side Hustle itself and, when the manifest does not carry one, the local S1API).</summary>
        internal static List<BuildInput> ToInputs(SyncDiff diff)
        {
            var inputs = new List<BuildInput>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in diff.Entries)
            {
                if (e.SourcePath == null) continue;
                string name = e.Mod.File;
                if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 9);
                if (seen.Add(name)) inputs.Add(new BuildInput { FileName = name, SourcePath = e.SourcePath });
            }

            foreach (var m in ModInventory.Loaded())
            {
                if (m.File == null || !IsClientEssential(m.File) || seen.Contains(m.File)) continue;
                // The file MelonLoader actually loaded: a mod manager puts it in a package subfolder of Mods.
                string p = m.Path;
                if (string.IsNullOrEmpty(p) || !File.Exists(p))
                {
                    Core.Log?.Warning($"[sync] the running {m.File} has no file on disk ('{p}'); the sync profile goes without it.");
                    continue;
                }
                if (seen.Add(m.File)) inputs.Add(new BuildInput { FileName = m.File, SourcePath = p });
            }
            return inputs;
        }

        // For a manual/nx: (or unsourced) manifest mod whose exact bytes we cannot fetch, reuse the client's OWN
        // installed copy of the same mod instead of forcing a hand-download. Byte-exact hash/cache matches already
        // won in Compute, so this is the identity fallback: tiered, first hit wins, and never masquerades a different
        // mod as the wanted one. Sets OwnCopyReuse (+ HashWarn since bytes aren't exact) and VersionWarn when the
        // reused copy's version differs from or can't be verified against the host's. Returns true when it resolved.
        private static bool TryReuseOwnCopy(ManifestMod m, DiffEntry e,
            Dictionary<string, (string Path, string Sha)> localByFile, List<LoadedMod> loadedList)
        {
            try
            {
                // TIER 0: byte-identical copy under ANY file name (exact bytes, just renamed) - fully safe, no warn.
                if (!string.IsNullOrEmpty(m.Sha256))
                    foreach (var kv in localByFile)
                        if (string.Equals(kv.Value.Sha, m.Sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            bool live = loadedList.Any(x => string.Equals(x.File, kv.Key, StringComparison.OrdinalIgnoreCase));
                            e.Status = live ? DiffStatus.Present : DiffStatus.Cached;
                            e.SourcePath = kv.Value.Path; e.OwnCopyReuse = true;
                            return true;
                        }

                // Same DLL file name in the client's install?
                if (localByFile.TryGetValue(m.File, out var same))
                {
                    var loadedSame = loadedList.FirstOrDefault(x => string.Equals(x.File, m.File, StringComparison.OrdinalIgnoreCase));
                    if (loadedSame != null)
                    {
                        // TIER 1: same file name, currently loaded. Abort if BOTH mod names are known and differ (a
                        // different mod sharing a generic DLL name) - never masquerade.
                        if (!string.IsNullOrEmpty(m.Name) && !string.IsNullOrEmpty(loadedSame.Name)
                            && Norm(m.Name) != Norm(loadedSame.Name)) return false;
                        e.Status = DiffStatus.Present; e.SourcePath = same.Path;
                        e.OwnCopyReuse = true; e.HashWarn = true;
                        e.VersionWarn = !(!string.IsNullOrEmpty(m.Version)
                            && string.Equals(loadedSame.Version ?? "", m.Version, StringComparison.OrdinalIgnoreCase));
                        return true;
                    }
                    // TIER 3: same file present on disk but NOT loaded (disabled/failed). Version unreadable while
                    // unloaded -> flag it and load it via the restart (Cached).
                    e.Status = DiffStatus.Cached; e.SourcePath = same.Path;
                    e.OwnCopyReuse = true; e.HashWarn = true; e.VersionWarn = true;
                    return true;
                }

                // TIER 2: exactly one loaded mod with the same NAME under a different file that exists on disk.
                if (!string.IsNullOrEmpty(m.Name))
                {
                    var byName = loadedList.Where(x => !string.IsNullOrEmpty(x.Name) && Norm(x.Name) == Norm(m.Name)
                                                       && x.File != null && localByFile.ContainsKey(x.File)).ToList();
                    if (byName.Count == 1)
                    {
                        var only = byName[0];
                        e.Status = DiffStatus.Present; e.SourcePath = localByFile[only.File].Path;
                        e.OwnCopyReuse = true; e.HashWarn = true;
                        e.VersionWarn = !(!string.IsNullOrEmpty(m.Version)
                            && string.Equals(only.Version ?? "", m.Version, StringComparison.OrdinalIgnoreCase));
                        return true;
                    }
                }
                return false;
            }
            catch (Exception ex)
            {
                Core.Log?.Warning($"[sync] reusing your own copy of '{m.File}' failed: {ex.Message}");
                return false;
            }
        }

        // Same-version acceptance is only safe when the client's local copy is the SAME Thunderstore package the
        // host published - otherwise a coincidental same-name+same-version DLL from a DIFFERENT package would
        // masquerade as it and the session would run the wrong mod. Requires a confirmed local mapping; an unmapped
        // (hand-dropped) copy falls through to the hash/download path, which fetches the host's exact package.
        private static bool SamePackageIdentity(ManifestMod m)
        {
            try
            {
                if (!TsIndex.SplitDependency(m.Source.Substring(3), out var full, out _)) return false;
                string local = ModMatcher.ConfirmedFullName(m.File);
                return local != null && string.Equals(local, full, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                Core.Log?.Warning($"[sync] could not confirm the package identity of '{m.File}': {ex.Message}");
                return false;
            }
        }

        // Side Hustle must ride into every sync profile (it drives the rejoin + the switch-back UI); S1API is
        // its API layer and comes from the manifest when the host runs it, from the local install otherwise.
        internal static bool IsClientEssential(string file)
        {
            string f = Norm(file);
            return f.Contains("sidehustle") || f.Contains("s1api");
        }

        // Every cached DLL by hash: package-cache manifests record theirs, manual promotions are keyed by it.
        private static Dictionary<string, string> BuildCacheHashIndex()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string cacheRoot = PackageCache.RootFor(ProfileEngine.GameRoot);
                if (!Directory.Exists(cacheRoot)) return map;
                foreach (var mf in Directory.GetFiles(cacheRoot, PackageCache.ManifestName, SearchOption.AllDirectories))
                {
                    var manifest = PackageCache.ReadManifest(Path.GetDirectoryName(mf));
                    if (manifest?.Hashes == null) continue;
                    foreach (var kv in manifest.Hashes)
                    {
                        string src = PackageCache.FindExtractedFile(Path.GetDirectoryName(mf), kv.Key);
                        if (src != null && !map.ContainsKey(kv.Value)) map[kv.Value] = src;
                    }
                }
                string manualRoot = PackageCache.ManualRoot(cacheRoot);
                if (Directory.Exists(manualRoot))
                    foreach (var dir in Directory.GetDirectories(manualRoot))
                    {
                        string sha = Path.GetFileName(dir);
                        var file = Directory.GetFiles(dir).FirstOrDefault();
                        if (file != null && !map.ContainsKey(sha)) map[sha] = file;
                    }
            }
            catch (Exception e) { Core.Log?.Warning("[sync] cache hash index failed: " + e.Message); }
            return map;
        }

        private static string Norm(string s) =>
            s == null ? "" : new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }
}
