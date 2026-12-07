using DooDesch.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using SideHustle.Config;
using SideHustle.Multiplayer;
using SideHustle.Profiles;
using SideHustle.Sync;
using UnityEngine;

namespace SideHustle.Menu
{
    /// <summary>
    /// The "Vanilla Co-op" screens (partial Hub): host your own real savegame as a PUBLIC lobby with a mod
    /// manifest, or browse published vanilla lobbies. Entered via a pinned row at the top of the gamemode list -
    /// unlike Mod Profiles this IS a session type, so it belongs with the gamemodes.
    /// </summary>
    internal static partial class Hub
    {
#if DEBUG
        /// <summary>Dev.SelfTest only: host the first save publicly with defaults - the full host path
        /// (plan -> lobby -> tag -> world) without UI clicks, for the MCP dev loop.</summary>
        internal static void HostVanillaForTest()
        {
            Il2CppScheduleOne.Persistence.SaveInfo save = null;
            try
            {
                var saves = Il2CppScheduleOne.Persistence.LoadManager.SaveGames;
                if (saves != null)
                    for (int i = 0; i < saves.Length && save == null; i++)
                    {
                        try { if (saves[i] != null && !string.IsNullOrEmpty(saves[i].OrganisationName)) save = saves[i]; }
                        catch (Exception e) { Core.Log?.Warning("[selftest] vanillahost: a save could not be read, trying the next: " + e.Message); }
                    }
            }
            catch (Exception e) { Core.Log?.Error("[selftest] vanillahost: save enumeration failed: " + e.Message); }
            if (save == null) { Core.Log?.Error("[selftest] vanillahost: no save found."); return; }

            System.Threading.Tasks.Task.Run(async () =>
            {
                PublishPlan plan = null;
                try
                {
                    var index = await ThunderstoreClient.GetIndexAsync(ProfileEngine.GameRoot, false, System.Threading.CancellationToken.None);
                    plan = SyncPublisher.BuildPlan(index);
                }
                catch (Exception e) { Core.Log?.Error("[selftest] vanillahost: plan failed: " + e.Message); }
                MainThread.Post(() =>
                {
                    if (plan == null) return;
                    Core.Log?.Msg($"[selftest] vanillahost: plan auto={plan.AutoCount} gh={plan.GhCount} link={plan.LinkCount} dropped={plan.DroppedCount}");
                    if (!SyncCoordinator.StartHostVanilla(save, new HostOptions { MaxPlayers = 4 },
                        plan.Manifest.ToCanonicalText(), "", $"{plan.AutoCount + plan.GhCount}/{plan.LinkCount}/{plan.DroppedCount}", false))
                        Core.Log?.Warning("[selftest] vanillahost refused: " + SyncCoordinator.LastRefusal);
                });
            });
        }

        /// <summary>Dev.SelfTest only: open the host FORM for the first save (async plan -> form) to screenshot it.</summary>
        internal static void OpenVanillaHostFormForTest()
        {
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) return;
            if (!_cloneScreen.IsOpen) { ShowVanillaChoice(); _cloneScreen.Open(); }
            Il2CppScheduleOne.Persistence.SaveInfo save = null;
            try
            {
                var saves = Il2CppScheduleOne.Persistence.LoadManager.SaveGames;
                if (saves != null)
                    for (int i = 0; i < saves.Length && save == null; i++)
                    {
                        try { if (saves[i] != null && !string.IsNullOrEmpty(saves[i].OrganisationName)) save = saves[i]; }
                        catch (Exception e) { Core.Log?.Warning("[selftest] hostform: a save could not be read, trying the next: " + e.Message); }
                    }
            }
            catch (Exception e) { Core.Log?.Error("[selftest] hostform: save enumeration failed: " + e.Message); }
            if (save != null) ShowVanillaHostForm(save);
        }

        /// <summary>Dev.SelfTest only: a synthetic manifest + diff covering every status, for screenshotting the
        /// consent and manual-install views without a live host.</summary>
        private static (VanillaLobbyRow Row, SyncManifest Manifest, SyncDiff Diff, string MHash, string Prefs) SyntheticSync()
        {
            var manifest = new SyncManifest { GameVersion = "0.4.5f2", MelonLoaderVersion = "0.7.3", SideHustleVersion = "2.0.0" };
            var diff = new SyncDiff();
            void Add(string file, string name, string ver, DiffStatus status, string source, bool hashWarn = false, string sha = "deadbeef")
            {
                var mod = new ManifestMod { File = file, Name = name, Version = ver, Sha256 = sha, Source = source };
                manifest.Mods.Add(mod);
                diff.Entries.Add(new DiffEntry { Mod = mod, Status = status, HashWarn = hashWarn });
            }
            Add("Siesta.dll", "Siesta", "1.2.0", DiffStatus.Present, "ts:DooDesch-Siesta-1.2.0");
            Add("Litterally.dll", "Litterally", "1.0.0", DiffStatus.Download, "ts:DooDesch-Litterally-1.0.0");
            Add("Backrooms.dll", "Backrooms", "2.0.0", DiffStatus.Cached, "ts:DooDesch-Backrooms-2.0.0", hashWarn: true);
            // The manual entries carry REAL hashes of tiny deterministic payloads so the folder watcher can be
            // exercised live: a file whose ASCII content is "SIDEHUSTLE SYNTHETIC PAYLOAD <stem>" resolves the row.
            Add("SecretMod.dll", "Nexus Only Mod", "3.1.0", DiffStatus.Manual, "nx:https://www.nexusmods.com/schedule1/mods/123",
                sha: "13d4dbd989bf57ab12d072d5a0918cd37cfa8508680a0a13ba53a2dce3c4082f");
            Add("HomeBrew.dll", "Home-brewed Mod", "0.0.1", DiffStatus.Dropped, "",
                sha: "bf89a3abb406ca4ab7bf38a76d7a150a70235092a28781d2cfbf515f737dde9d");
            // A source-less mod whose NAME does identify one published Nexus mod, so the checklist row resolves to
            // that exact page ("Open on Nexus") while "Home-brewed Mod" above stays on the search ("Find online").
            Add("TightBeam.dll", "TightBeam", "1.0.0", DiffStatus.Dropped, "",
                sha: "d7eb160108bf6d0895c6eec243b901aeb0729c3a401eeff605f400bfc29c5f3f");
            diff.LocalOnly.Add("Your Private HUD");
            diff.LocalOnly.Add("Cheat Menu");
            var row = new VanillaLobbyRow
            {
                LobbyId = 1234567, LobbyName = "Sam's modded run", HostName = "Sam", Org = "Kings of Cul-de-Sac",
                Enforced = true, MHash = "1a2b3c4d5e6f7a8b", Members = 2, MaxPlayers = 4, OwnerSteamId = 76561190000000000UL,
                HostReady = true, Runtime = LobbyCoordinator.ThisRuntime,   // a healthy lobby, so the self-test exercises the join itself
            };
            return (row, manifest, diff, "1a2b3c4d5e6f7a8b", "[SomeMod_01_Main]\nDifficulty = \"hard\"\nSpawnRate = 2.5\n");
        }

        /// <summary>Dev.SelfTest only: open the Sync consent screen (synthetic diff) for a screenshot.</summary>
        internal static void OpenConsentForTest()
        {
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) return;
            if (!_cloneScreen.IsOpen) { ShowVanillaChoice(); _cloneScreen.Open(); }
            var s = SyntheticSync();
            ShowVanillaConsent(s.Row, s.Manifest, s.Diff, s.MHash, s.Prefs);
        }

        /// <summary>Dev.SelfTest only: open the manual-install checklist (synthetic diff) for a screenshot.</summary>
        internal static void OpenManualForTest()
        {
            EnsureInit();
            EnsureClone();
            if (_clone == null) return;
            if (!_cloneScreen.IsOpen) { ShowVanillaChoice(); _cloneScreen.Open(); }
            var s = SyntheticSync();
            ClearFormHost();
            SetTmp(_clone.transform, "Title", "Manual installs");
            var host = CreateFormHost("SH_ManualInstall");
            SyncManualInstallView.Build(host, s.Diff,
                s.Row?.OwnerSteamId ?? 0UL, s.Row?.HostName, s.Row?.AcceptsMessages ?? false,
                onContinue: ShowVanillaChoice, onBack: ShowVanillaChoice);
        }

        /// <summary>Dev.SelfTest only: open the hub straight on the vanilla lobby browser for a screenshot.</summary>
        internal static void OpenVanillaBrowserForTest()
        {
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) return;
            if (!_cloneScreen.IsOpen) { ShowGamemodeList(); _cloneScreen.Open(); }
            ShowVanillaChoice();
        }

        /// <summary>Dev only: skip the choice screen and land on the lobby LIST - the screen that carries the Join
        /// and Chat buttons, and therefore the one worth looking at.</summary>
        internal static void OpenVanillaListForTest()
        {
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) return;
            if (!_cloneScreen.IsOpen) { ShowGamemodeList(); _cloneScreen.Open(); }
            ShowVanillaBrowser();
        }

        /// <summary>Dev.SelfTest only: find the first published vanilla lobby, read its manifest, diff and run
        /// the REAL sync-and-join path with auto-consent - the headless client half of the 2-instance rig test
        /// (paired with SIDEHUSTLE_SELFTEST_DRYRUN so the rig controls the relaunch itself).</summary>
        internal static void JoinVanillaForTest()
        {
            ServerBrowser.BeginQueryVanilla(rows => MainThread.Post(() =>
            {
                var row = rows?.FirstOrDefault(r => !string.IsNullOrEmpty(r.MHash));
                if (row == null) { Core.Log?.Error("[selftest] vanillajoin: no published lobby found."); return; }
                if (!VanillaLobby.TryReadPayloads(row.LobbyId, out var manifest, out _, out var mhash))
                { Core.Log?.Error("[selftest] vanillajoin: payloads unreadable."); return; }
                Core.Log?.Msg($"[selftest] vanillajoin: lobby={row.LobbyId} mods={manifest.Mods.Count} mhash={mhash}");
                System.Threading.Tasks.Task.Run(() =>
                {
                    SyncDiff diff = null;
                    try { diff = SyncResolver.Compute(manifest); }
                    catch (Exception e) { Core.Log?.Error("[selftest] vanillajoin: diff failed: " + e.Message); }
                    MainThread.Post(() =>
                    {
                        if (diff == null) return;
                        Core.Log?.Msg($"[selftest] vanillajoin: diff present={diff.Count(DiffStatus.Present)} cached={diff.Count(DiffStatus.Cached)} download={diff.Count(DiffStatus.Download)} manual={diff.Count(DiffStatus.Manual)} dropped={diff.Count(DiffStatus.Dropped)} localOnly={diff.LocalOnly.Count}");
                        StartSyncAndJoin(row, manifest, diff, mhash);
                    });
                });
            }));
        }

        /// <summary>Dev.SelfTest only: once the session is live, read our OWN lobby's published data back.</summary>
        internal static void VerifyOwnVanillaLobbyForTest()
        {
            ulong id = LobbyCoordinator.CurrentLobbyId;
            var summary = VanillaLobby.ReadSummary(id);
            bool readable = VanillaLobby.TryReadPayloads(id, out var manifest, out var prefs, out var mhash);
            Core.Log?.Msg($"[selftest] vanillahost: lobby={id} org='{summary.Org}' summary='{summary.ModSummary}' payloadReadable={readable} mods={manifest?.Mods.Count ?? -1} mhash={mhash} prefsLen={prefs?.Length ?? -1}");
        }
#endif

        /// <summary>The overlay canvas this class owns; created lazily, kept across scene loads.</summary>
        private static UnityEngine.GameObject _overlayCanvas;
        /// <summary>The live download progress view for a host-mod sync, so the async download can report into it.</summary>
        private static InstallProgressView.Controller _syncUi;

        /// <summary>
        /// Canvas root for a modal dialog, usable even when the hub screen is not the active view
        /// (the continue interstitial fires from the vanilla Continue screen).
        ///
        /// This used to borrow whichever game canvas had the highest sortingOrder. That was already
        /// a guess, and game 0.4.6f11 turned it into a wrong one: the winner is DisclaimerCanvas
        /// (order 50) rather than MainMenu (order 0), so dialogs were parented into the start-up
        /// disclaimer overlay and never became visible. Borrowing is also fragile in general now,
        /// because menu screens are detached and re-attached instead of toggled, so whoever attaches
        /// last ends up in front.
        ///
        /// A modal owns its canvas instead. Nothing the game reparents, hides or re-sorts can put it
        /// behind, and there is no heuristic left to be wrong.
        /// </summary>
        internal static UnityEngine.Transform DialogRootStatic()
        {
            try
            {
                if (_overlayCanvas != null) return _overlayCanvas.transform;

                _overlayCanvas = new UnityEngine.GameObject("SideHustle_DialogOverlay");
                UnityEngine.Object.DontDestroyOnLoad(_overlayCanvas);

                var canvas = _overlayCanvas.AddComponent<UnityEngine.Canvas>();
                canvas.renderMode = UnityEngine.RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 30000;   // above every game canvas seen so far (highest: 50)

                // Match the game's reference resolution so the dialog scales like native UI.
                var scaler = _overlayCanvas.AddComponent<UnityEngine.UI.CanvasScaler>();
                scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new UnityEngine.Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 0.5f;

                // Without its own raycaster the dialog would draw but take no clicks.
                _overlayCanvas.AddComponent<UnityEngine.UI.GraphicRaycaster>();

                Core.Log?.Msg("[ui] dialog overlay canvas created (order 30000).");
                return _overlayCanvas.transform;
            }
            catch (System.Exception e)
            {
                Core.Log?.Warning("[ui] dialog overlay canvas failed: " + e.Message);
                return DialogRoot();
            }
        }

        /// <summary>Host an arbitrary save publicly (used by the Continue interstitial): open the host form for it,
        /// building the clone if the hub screen is not up.</summary>
        internal static void HostVanillaSave(Il2CppScheduleOne.Persistence.SaveInfo save)
        {
            // Hosted before: reuse those settings instead of asking again. The form only opens the first time.
            var remembered = Preferences.GetHost(Preferences.VanillaHostKey);
            if (remembered != null && remembered.MaxPlayers >= 2)
            {
                HostVanillaDirect(save, remembered);
                return;
            }
            Core.Log?.Msg("[sync] no remembered vanilla host settings; opening the host form.");
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) { Core.Log?.Warning("[sync] host screen unavailable."); return; }
            if (!_cloneScreen.IsOpen) { ShowVanillaChoice(); _cloneScreen.Open(); }
            ShowVanillaHostForm(save);
        }

        private static Row BuildVanillaRow() => new Row
        {
            Name = L10n.T("Vanilla co-op"),
            Subtitle = L10n.T("Host a save or join a lobby - mods sync on join."),
            Corner = L10n.T("Sync"),
            OnClick = ShowVanillaChoice
        };

        // The save the remembered vanilla host settings last hosted, when that slot still holds a save.
        private static Il2CppScheduleOne.Persistence.SaveInfo RememberedVanillaSave(Preferences.RememberedHost saved)
        {
            if (saved == null || !int.TryParse(saved.Save, out int slot)) return null;
            try
            {
                var saves = Il2CppScheduleOne.Persistence.LoadManager.SaveGames;
                if (saves == null) return null;
                for (int i = 0; i < saves.Length; i++)
                {
                    var info = saves[i];
                    if (info == null) continue;
                    try
                    {
                        if (info.SaveSlotNumber == slot && !string.IsNullOrEmpty(info.OrganisationName)) return info;
                    }
                    catch (Exception e) { Core.Log?.Warning($"[sync] host again: save {i + 1} could not be read: {e.Message}"); }
                }
            }
            catch (Exception e) { Core.Log?.Warning("[sync] host again: save enumeration failed: " + e.Message); }
            Core.Log?.Msg($"[sync] host again: remembered save slot {slot} no longer exists.");
            return null;
        }

        // Writes the hosted save's slot into the remembered vanilla host, so "Host again" follows the last save hosted.
        private static void RememberVanillaSave(Il2CppScheduleOne.Persistence.SaveInfo save)
        {
            try
            {
                var saved = Preferences.GetHost(Preferences.VanillaHostKey);
                if (saved == null) return;
                string slot = save.SaveSlotNumber.ToString();
                if (saved.Save == slot) return;
                saved.Save = slot;
                Preferences.SetHost(Preferences.VanillaHostKey, saved);
            }
            catch (Exception e) { Core.Log?.Warning("[sync] could not remember the hosted save: " + e.Message); }
        }

        // The mod list for a vanilla lobby needs the Thunderstore index and a hash of every mod DLL, so it is built off
        // the main thread; the result (null on failure) comes back through done on the main thread.
        private static void BuildPublishPlanAsync(Action<PublishPlan> done)
        {
            System.Threading.Tasks.Task.Run(async () =>
            {
                PublishPlan plan = null;
                try
                {
                    var index = await ThunderstoreClient.GetIndexAsync(ProfileEngine.GameRoot, false, System.Threading.CancellationToken.None);
                    plan = SyncPublisher.BuildPlan(index);
                }
                catch (Exception e) { Core.Log?.Warning("[sync] publish plan failed: " + e.Message); }
                MainThread.Post(() => done(plan));
            });
        }

        // The one place a vanilla lobby is started, for the host form and the Host again shortcuts alike.
        private static void StartVanillaHost(Il2CppScheduleOne.Persistence.SaveInfo target, HostOptions opts, bool enforce,
            List<string> syncedCats, PublishPlan plan)
        {
            string prefsText = PrefsCatalog.BuildOverlay(syncedCats);
            CloseHubScreen();
            if (!SyncCoordinator.StartHostVanilla(target, opts,
                plan.Manifest.ToCanonicalText(), prefsText,
                $"{plan.AutoCount + plan.GhCount}/{plan.LinkCount}/{plan.DroppedCount}", enforce))
                ShowRefusal(SyncCoordinator.LastRefusal);
        }

        /// <summary>Host a save straight away with the remembered vanilla settings: same players, visibility, lobby
        /// name, enforce flag and Discord code, the mod-settings categories at their defaults, no password.</summary>
        private static void HostVanillaDirect(Il2CppScheduleOne.Persistence.SaveInfo save, Preferences.RememberedHost saved)
        {
            bool inHub = _clone != null && _cloneScreen != null && _cloneScreen.IsOpen;
            if (inHub)
            {
                _back = null;
                ClearFormHost();
                SetTmp(_clone.transform, "Title", VanillaHostView.HostLabel(saved.Visibility));
                ProfilesViews.BuildInstalling(CreateFormHost("SH_VanillaHost"), "Preparing your mod list...");
            }
            int players = Mathf.Clamp(saved.MaxPlayers >= 2 ? saved.MaxPlayers : 4, 2, Mathf.Max(2, LobbyCaps.MaxClients()));
            var opts = new HostOptions
            {
                MaxPlayers = players,
                Visibility = saved.Visibility == 1 ? LobbyVisibility.Private : LobbyVisibility.Public,
                LobbyName = string.IsNullOrWhiteSpace(saved.LobbyName) ? null : saved.LobbyName,
                DiscordCode = DiscordInvite.IsCode(saved.DiscordCode) ? saved.DiscordCode : null,
            };
            var syncedCats = PrefsCatalog.Enumerate().Where(c => c.SyncByDefault).Select(c => c.Id).ToList();
            Core.Log?.Msg($"[sync] host again: {players} players, {(opts.Visibility == LobbyVisibility.Private ? "private" : "public")}, " +
                          $"enforce={saved.Enforce}, save slot {save.SaveSlotNumber}.");
            BuildPublishPlanAsync(plan =>
            {
                if (plan == null)
                {
                    Core.Log?.Error("[sync] host again: the mod list could not be prepared; not hosting.");
                    if (_flow != null && _flow.Error == null && HubReady)
                    {
                        ClearFormHost();
                        HubFlowFail(L10n.T("Couldn't prepare your mod list."));
                        _hubView = true;
                        return;
                    }
                    if (inHub && _formHost != null && _formHost.name == "SH_VanillaHost")
                    {
                        ClearFormHost();
                        ProfilesViews.BuildInstalling(CreateFormHost("SH_VanillaHost"), "Couldn't prepare your mod list.", ShowVanillaChoice);
                    }
                    else ShowToast(L10n.T("Couldn't prepare your mod list."), DooDesch.UI.Severity.Warning);
                    return;
                }
                // The player left the screen while the list was built: that is a cancel, not a host.
                if (inHub && (_cloneScreen == null || !_cloneScreen.IsOpen || _formHost == null || _formHost.name != "SH_VanillaHost"))
                {
                    Core.Log?.Msg("[sync] host again: the player left the screen; not hosting.");
                    return;
                }
                RememberVanillaSave(save);
                StartVanillaHost(save, opts, saved.Enforce, syncedCats, plan);
            });
        }

        private static void ShowVanillaChoice()
        {
            InvalidateJoinChecks();   // whatever join was being prepared, the player is somewhere else now
            _mpDesc = null;
            _back = ShowGamemodeList;
            if (RouteToHub("play", null, false)) return;
            var rows = new List<Row>();
            var again = Preferences.GetHost(Preferences.VanillaHostKey);
            var againSave = RememberedVanillaSave(again);
            if (againSave != null)
            {
                string org;
                try { org = againSave.OrganisationName; }
                catch (Exception e) { org = "Your save"; Core.Log?.Warning("[sync] host again: could not read the organisation name: " + e.Message); }
                rows.Add(new Row
                {
                    Name = L10n.T("Host again"),
                    Subtitle = $"{org} - {HostAgainSummary(again)}",
                    OnClick = () => HostVanillaDirect(againSave, again)
                });
            }
            rows.AddRange(new[]
            {
                new Row
                {
                    Name = L10n.T("Host a lobby"),
                    Subtitle = L10n.T("Open one of your saves as a lobby."),
                    OnClick = ShowVanillaSavePicker
                },
                new Row
                {
                    Name = L10n.T("Join a lobby"),
                    Subtitle = L10n.T("Browse open lobbies."),
                    OnClick = ShowVanillaBrowser
                },
                new Row { Name = L10n.T("Back"), Subtitle = L10n.T("Back to the gamemode list."), OnClick = ShowGamemodeList }
            });
            ShowRows(L10n.T("Vanilla co-op"), rows, aliasForGamemodeId: "vanilla");
        }

        private static void ShowVanillaSavePicker()
        {
            _back = ShowVanillaChoice;
            var saves = new List<(int Slot, string Org, float Worth, Il2CppScheduleOne.Persistence.SaveInfo Save)>();
            try
            {
                var games = Il2CppScheduleOne.Persistence.LoadManager.SaveGames;
                if (games != null)
                {
                    for (int i = 0; i < games.Length; i++)
                    {
                        var info = games[i];
                        if (info == null) continue;
                        string org;
                        float worth = 0f;
                        try { org = info.OrganisationName; }
                        catch (Exception e) { org = null; Core.Log?.Warning($"[sync] save slot {i + 1}: could not read the organisation name: {e.Message}"); }
                        try { worth = info.Networth; }
                        catch (Exception e) { Core.Log?.Warning($"[sync] save slot {i + 1}: could not read the net worth: {e.Message}"); }
                        if (string.IsNullOrEmpty(org)) continue;   // empty slot
                        saves.Add((i, org, worth, info));
                    }
                }
            }
            catch (Exception e) { Core.Log?.Warning("[sync] save enumeration failed: " + e.Message); }

            // A fresh start, mirroring the main menu's "New Game": create a real save and host it directly. Offered
            // whenever a save slot is free (also the only action when the player has no saves yet, so "Host a save"
            // is never a dead end); hidden when all five slots are full, since a new save could not be created anyway.
            bool canCreate = FirstFreeSaveSlot() >= 0;

            if (ShowOnPage("vanilla.saves", "play", pv =>
            {
                pv.Frame = "board";
                pv.Add(pv.Head(L10n.T("Host a lobby"), L10n.T("Open one of your saves as a lobby."), L10n.T("Play"), ShowVanillaChoice));
                var list = new List<SideHustle.Phone.Json>();
                if (canCreate) list.Add(pv.Save("+", L10n.T("New game"), L10n.T("Create a save and host it."), null, false, PromptNewGame));
                foreach (var s in saves)
                {
                    var save = s.Save;
                    list.Add(pv.Save((s.Slot + 1).ToString(), s.Org, L10n.T("Slot {0}", s.Slot + 1), $"${s.Worth:n0}", false, () => ShowVanillaHostForm(save)));
                }
                if (list.Count == 0) list.Add(pv.Quiet(L10n.T("All save slots are full. Delete a save in the main menu first.")));
                pv.Add(pv.Saves(list));
            })) return;

            var rows = new List<Row>();
            foreach (var s in saves)
            {
                var save = s.Save;
                rows.Add(new Row
                {
                    Name = s.Org,
                    Subtitle = L10n.T("Slot {0} - net worth ${1:n0}", s.Slot + 1, s.Worth),
                    Corner = L10n.T("Save"),
                    OnClick = () => ShowVanillaHostForm(save)
                });
            }
            if (canCreate)
                rows.Insert(0, new Row
                {
                    Name = L10n.T("New game"),
                    Subtitle = L10n.T("Create a save and host it."),
                    Corner = L10n.T("New"),
                    OnClick = PromptNewGame
                });
            rows.Add(new Row { Name = L10n.T("Back"), Subtitle = L10n.T("Back to Vanilla co-op."), OnClick = ShowVanillaChoice });
            ShowRows(L10n.T("Host a lobby"), rows);
        }

        // Name the organisation (like the vanilla New Game setup screen), then create + host a fresh save.
        private static void PromptNewGame()
        {
            AskText(L10n.T("New game"), L10n.T("Name your organisation."), L10n.T("Organisation name"), "", L10n.T("Create and host"), name =>
            {
                if (string.IsNullOrWhiteSpace(name)) return L10n.T("Enter an organisation name.");
                HostNewGame(name.Trim());
                return null;
            });
        }

        private static void HostNewGame(string orgName)
        {
            if (FirstFreeSaveSlot() < 0)
            {
                ShowRows(L10n.T("Host a lobby"), new List<Row>
                {
                    new Row { Name = L10n.T("All save slots are full"), Subtitle = L10n.T("Delete a save in the main menu first."), Disabled = true },
                    new Row { Name = L10n.T("Back"), Subtitle = L10n.T("Back to your saves."), OnClick = ShowVanillaSavePicker }
                });
                return;
            }
            // The fresh save is created only when the player presses Host (in ShowVanillaHostForm's onHost), so
            // abandoning the form never leaves an orphaned slot.
            ShowVanillaHostForm(null, orgName);
        }

        // The first save slot (0..4) with no folder or an empty one, or -1 when all five hold something. A slot the
        // game could not read still holds the player's data and is never reported free.
        private static int FirstFreeSaveSlot() => Multiplayer.WorldBoot.FirstFreeSaveSlot();

        // Host an existing save, or - when newGameOrg is set - a fresh new game. For a new game the save is NOT
        // created here: it is materialized only when the player actually presses Host (in the onHost callback), so
        // backing out of the form or a failed plan build never leaves an orphaned, never-played save slot behind.
        private static void ShowVanillaHostForm(Il2CppScheduleOne.Persistence.SaveInfo save, string newGameOrg = null)
        {
            if (_clone == null) return;
            _back = ShowVanillaSavePicker;
            var prefsCats = PrefsCatalog.Enumerate();
            var form = VanillaHostView.NewForm(prefsCats, LobbyCaps.MaxClients());
            DescribeHostTarget(form, save, newGameOrg);

            void Host(PublishPlan plan, HostOptions opts, bool enforce, List<string> syncedCats, Action<string> fail)
            {
                var target = save;
                if (target == null && newGameOrg != null)
                {
                    // Create the fresh save now, at the moment of hosting, so an abandoned form leaves nothing.
                    int slot = FirstFreeSaveSlot();
                    target = slot >= 0 ? Multiplayer.WorldBoot.CreateNewSave(slot, newGameOrg) : null;
                    if (target == null)
                    {
                        Core.Log?.Error(slot < 0 ? "[sync] new game: no free save slot." : $"[sync] new game: creating the save in slot {slot + 1} failed.");
                        fail(slot < 0 ? L10n.T("All save slots are full. Delete one to start a new game.") : L10n.T("Couldn't create the new save."));
                        return;
                    }
                }
                if (target == null) { Core.Log?.Warning("[sync] host form: there is no save to host."); return; }
                RememberVanillaSave(target);
                StartVanillaHost(target, opts, enforce, syncedCats, plan);
            }

            bool onPage = ShowOnPage("vanilla.host", "play", pv => VanillaHostView.BuildPage(pv, form, ShowVanillaSavePicker,
                () => VanillaHostView.Submit(form, (opts, enforce, cats) => Host(form.Plan, opts, enforce, cats, why =>
                {
                    form.Error = why;
                    _hubSinceState = 999f;
                }))));
            if (!onPage)
            {
                ClearFormHost();
                SetTmp(_clone.transform, "Title", VanillaHostView.HostLabel(form.Visibility));
                var host = CreateFormHost("SH_VanillaHost");
                ProfilesViews.BuildInstalling(host, L10n.T("Preparing your mod list..."));
            }

            // The mod list needs the Thunderstore index (source resolution) + a hash of every mod DLL - both off
            // the main thread; the form appears once it is ready.
            BuildPublishPlanAsync(plan =>
            {
                Core.Log?.Msg(plan == null ? "[sync] host form: the mod list could not be prepared." : "[sync] host form: mod list ready.");
                if (onPage)
                {
                    form.Plan = plan;
                    form.Failed = plan == null;
                    _hubSinceState = 999f;
                    return;
                }
                // Only rebuild if the host form is still the active view (the player may have navigated away
                // during the async index fetch).
                if (_cloneScreen == null || !_cloneScreen.IsOpen || _formHost == null || _formHost.name != "SH_VanillaHost") return;
                ClearFormHost();
                var h = CreateFormHost("SH_VanillaHost");
                if (plan == null)
                {
                    ProfilesViews.BuildInstalling(h, L10n.T("Couldn't prepare your mod list."), ShowVanillaSavePicker);
                    return;
                }
                VanillaHostView.Build(h, plan, prefsCats, LobbyCaps.MaxClients(),
                    setTitle: title => { if (_clone != null) SetTmp(_clone.transform, "Title", title); },
                    onBack: ShowVanillaSavePicker,
                    onHost: (opts, enforce, syncedCats) => Host(plan, opts, enforce, syncedCats,
                        why => ProfilesViews.BuildInstalling(CreateFormHost("SH_VanillaHost"), why, ShowVanillaSavePicker)));
            });
        }

        // The name and line over the host form: the save's organisation, slot and net worth, or the new game's name.
        private static void DescribeHostTarget(VanillaHostView.HostForm form, Il2CppScheduleOne.Persistence.SaveInfo save, string newGameOrg)
        {
            if (save == null)
            {
                form.Title = string.IsNullOrWhiteSpace(newGameOrg) ? L10n.T("New game") : newGameOrg;
                form.Sub = L10n.T("New game");
                form.Mono = Initials(form.Title);
                return;
            }
            string org = null;
            float worth = 0f;
            int slot = -1;
            try { org = save.OrganisationName; }
            catch (Exception e) { Core.Log?.Warning("[sync] host form: could not read the organisation name: " + e.Message); }
            try { worth = save.Networth; }
            catch (Exception e) { Core.Log?.Warning("[sync] host form: could not read the net worth: " + e.Message); }
            try { slot = save.SaveSlotNumber; }
            catch (Exception e) { Core.Log?.Warning("[sync] host form: could not read the save slot: " + e.Message); }
            form.Title = string.IsNullOrEmpty(org) ? L10n.T("Your save") : org;
            form.Sub = slot >= 0 ? L10n.T("Slot {0} - net worth ${1:n0}", slot + 1, worth) : L10n.T("Net worth ${0:n0}", worth);
            form.Mono = Initials(form.Title);
        }

        // The row behind each browser card, so a card's Join can recover the full vanilla row (manifest hash,
        // enforce flag, owner trust) that the generic LobbyRow card model does not carry.
        private static readonly Dictionary<ulong, VanillaLobbyRow> _vanillaRowsById = new Dictionary<ulong, VanillaLobbyRow>();

        // The vanilla lobby browser now uses the SAME card list as the gamemode Join browser (JoinBrowserView) -
        // scrollable lobby cards with a per-card Join button and a Refresh/Back footer - instead of the old plain
        // text rows. Both back onto the identical Steam lobby query; only the row DTO and post-select flow differ.
        private static void ShowVanillaBrowser()
        {
            if (_clone == null) return;
            InvalidateJoinChecks();   // back on the list: the lobby being read is no longer the one being joined
            _back = ShowVanillaChoice;
            if (RouteToHub("lobbies", "vanilla", false)) return;
            ClearFormHost();
            SetTmp(_clone.transform, "Title", L10n.T("Join a lobby"));

            var host = CreateFormHost("SH_VanillaBrowser");
            JoinBrowserView.Build(host, new JoinBrowserView.Options
            {
                Query = done => ServerBrowser.BeginQueryVanilla(rows => MainThread.Post(() =>
                {
                    if (_cloneScreen == null || !_cloneScreen.IsOpen || _formHost == null || _formHost.name != "SH_VanillaBrowser")
                    {
                        Core.Log?.Msg("[browser] dropped a lobby answer for a screen that is gone.");
                        return;
                    }
                    _vanillaRowsById.Clear();
                    var mapped = new List<LobbyRow>();
                    foreach (var r in rows ?? new List<VanillaLobbyRow>())
                    {
                        _vanillaRowsById[r.LobbyId] = r;
                        mapped.Add(MapVanillaRow(r));
                    }
                    done(mapped);
                })),
                OnJoin = lr =>
                {
                    if (_vanillaRowsById.TryGetValue(lr.LobbyId, out var vr)) StartVanillaJoin(vr);
                    else Core.Log?.Warning($"[browser] lobby {lr.LobbyId} is no longer in the last result; not joining.");
                },
                JoinBlock = lr => _vanillaRowsById.TryGetValue(lr.LobbyId, out var vr) && !VanillaLobby.AcceptsJoiners(vr)
                    ? "Not accepting joiners" : null,
                OnBack = ShowVanillaChoice,
                OnHost = ShowVanillaSavePicker,
            });
        }

        // Adapt a vanilla lobby summary to the generic browser-card model: the save name, published mod counts and
        // enforce flag ride in the card's secondary line (LobbyRow.Mode, shown after "Vanilla Co-op").
        private static LobbyRow MapVanillaRow(VanillaLobbyRow r)
        {
            // Keep the card's secondary line short (it already leads with the player count, and BuildCard appends a
            // "Locked" flag): just the save name plus a compact synced-only marker. The full published mod breakdown
            // is shown on the sync-consent screen after the player picks the lobby. No "Vanilla Co-op" label - the
            // screen title above every card already says "Join a lobby".
            string extra = L10n.T("save '{0}'", r.Org);
            if (r.Enforced) extra += L10n.T("  ·  synced players only");
            return new LobbyRow
            {
                LobbyId = r.LobbyId,
                LobbyName = r.LobbyName,
                HostName = r.HostName,
                Members = r.Members,
                MaxPlayers = r.MaxPlayers,
                HasPassword = r.HasPassword,
                PwHash = r.PwHash,
                Mode = extra,
                Runtime = r.Runtime,
                AcceptsMessages = r.AcceptsMessages,
                OwnerSteamId = r.OwnerSteamId,
            };
        }

        /// <summary>
        /// Whether the attempt that started at <paramref name="gen"/> is still the one the player is waiting on.
        /// </summary>
        /// <remarks>
        /// The manifest read retries itself for five seconds through background delays, and the compare that follows
        /// hashes every installed mod on a worker. Both come back by posting to the main thread, and the only thing
        /// they used to check was whether SOME hub screen was open - which it is after a back press, because the
        /// player is looking at the lobby list again. So an abandoned attempt kept running and, seconds later, threw
        /// the consent screen for the lobby they had walked away from over whatever they had chosen instead.
        ///
        /// The counter is the gamemode join's <c>_joinGen</c>, shared on purpose: both flows mean the same thing by
        /// "the player moved on", and one number cannot get out of step with the other.
        /// </remarks>
        private static bool JoinStale(int gen) => gen != _joinGen || _cloneScreen == null || !_cloneScreen.IsOpen;

        /// <summary>What a notice calls the lobby: its name, else the host's, else "the host". A lobby without a name
        /// carries "" rather than null, so ?? alone printed an empty name.</summary>
        private static string LobbyLabel(VanillaLobbyRow row) =>
            !string.IsNullOrWhiteSpace(row?.LobbyName) ? row.LobbyName
            : !string.IsNullOrWhiteSpace(row?.HostName) ? row.HostName : L10n.T("the host");

        private static void StartVanillaJoin(VanillaLobbyRow row)
        {
            InvalidateJoinChecks();    // this lobby is the attempt now; anything still running belongs to the last one
            _vanillaRetried = false;   // a newly picked lobby gets its own "show me what is missing" pass

            // Before anything else, including a password prompt: will entering this lobby get us into a game at all?
            // A host whose lobby never got the game's own "ready" key admits members and then leaves them standing in
            // the menu - and finding that out costs a full mod sync plus a game restart first. Say it here instead.
            //
            // Offered rather than refused, because the key can lag: a host who finished loading a second ago has it
            // set locally before our cached copy of their lobby data shows it.
            if (!VanillaLobby.AcceptsJoiners(row))
            {
                var gate = DialogRoot();
                if (gate != null)
                {
                    DooDesch.UI.Components.ConfirmDialog(gate, L10n.T("Not accepting joiners"),
                        L10n.T("{0}'s lobby never told the game it is ready for players. Joining would install their mods, restart your game and leave you in the menu.\n\nAsk the host to unpublish and publish again, or try anyway if they just finished loading.",
                            string.IsNullOrEmpty(row.HostName) ? L10n.T("This host") : row.HostName),
                        L10n.T("Try anyway"), () => StartVanillaJoinChecked(row));
                    return;
                }
            }

            StartVanillaJoinChecked(row);
        }

        /// <summary>The join proper, past the "can this lobby be entered at all" gate.</summary>
        private static void StartVanillaJoinChecked(VanillaLobbyRow row)
        {
            // Password gate first (client-side hash compare, the casual gate the gamemode browser also uses).
            if (row.HasPassword && !string.IsNullOrEmpty(row.PwHash))
            {
                var root = DialogRoot();
                if (root != null)
                {
                    DooDesch.UI.Components.PromptDialog(root, L10n.T("Password required"),
                        (string.IsNullOrEmpty(row.HostName) ? L10n.T("Enter the password for this lobby.") : L10n.T("Enter the password for {0}'s lobby.", row.HostName)),
                        "password", L10n.T("Continue"),
                        entered => string.Equals(LobbyCoordinator.HashPassword(entered ?? ""), row.PwHash, StringComparison.Ordinal)
                                   ? VanillaJoinAccepted(row)
                                   : "Incorrect password.");
                    return;
                }
            }
            ShowVanillaSyncCheck(row);
        }

        private static string VanillaJoinAccepted(VanillaLobbyRow row) { ShowVanillaSyncCheck(row); return null; }

        /// <summary>
        /// The pre-join sync check: read the host's manifest, diff it against the local install + cache (on a
        /// worker - it hashes every installed mod) and show the consent screen. Entering the lobby immediately
        /// triggers the vanilla world pull, so EVERYTHING (consent, downloads, restart) happens before JoinLobby.
        /// Trust-on-rejoin: a known host with an unchanged manifest and nothing left to fetch skips the screen.
        /// </summary>
        private static void ShowVanillaSyncCheck(VanillaLobbyRow row)
        {
            _back = ShowVanillaBrowser;

            // The browse read the card off Steam's lobby-LIST snapshot, which delivers big values (the chunked
            // manifest) late and unreliably - so a first read can miss the manifest entirely, producing a false
            // "Sync unavailable". Request the full lobby data and retry a few times before declaring it unsyncable.
            ShowManifestWait(L10n.T("Reading the host's mods..."), L10n.T("Reading the host's mod list..."), 0, ShowVanillaBrowser);
            ChatPanel.Keep(row.OwnerSteamId, row.HostName, row.AcceptsMessages);
            RequestLobbyData(row.LobbyId);
            WaitForManifest(row, 0, _joinGen);
        }

        // Retry reading the host's chunked manifest (re-requesting lobby data each attempt) until it validates or the
        // ~3s window elapses. The read + UI run on the main thread; only the delay rides a background task.
        private static void WaitForManifest(VanillaLobbyRow row, int attempt, int gen)
        {
            if (JoinStale(gen)) return;
            if (VanillaLobby.TryReadPayloads(row.LobbyId, out var manifest, out var hostPrefs, out var mhash))
            {
                BeginSyncCompare(row, manifest, hostPrefs, mhash, gen);
                return;
            }
            // Two ways to reach the backend: the host says up front that Steam is not carrying the payload (a mod list
            // past Steam's 8 KB of lobby data publishes the hash alone), or Steam simply never produced it. Only the
            // second one is worth waiting five seconds for.
            if (attempt >= JoinManifestAttempts || VanillaLobby.PayloadOnBackendOnly(row.LobbyId))
            {
                TryDirectoryFallback(row, gen);
                return;
            }
            if (attempt > 0) ShowManifestWait(L10n.T("Reading the host's mods..."), L10n.T("Reading the host's mod list..."), attempt, ShowVanillaBrowser);
            ChatPanel.Keep(row.OwnerSteamId, row.HostName, row.AcceptsMessages);
            RequestLobbyData(row.LobbyId);
            System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(700);
                MainThread.Post(() => WaitForManifest(row, attempt + 1, gen));
            });
        }

        // Steam couldn't produce the manifest (likely too large to propagate) - fall back to the backend directory.
        // The backend is untrusted, so its manifest is only accepted when it hashes to the mhash the host wrote to the
        // real Steam lobby (see VanillaLobby.TryReadFromDirectoryAsync).
        private static void TryDirectoryFallback(VanillaLobbyRow row, int gen)
        {
            Core.Log?.Msg("[sync] Steam manifest unavailable; trying the backend fallback...");
            ShowRows(L10n.T("Reading the host's mods..."), new List<Row>
            {
                new Row { Name = L10n.T("Reading the host's mod list..."), Subtitle = L10n.T("Steam couldn't share it, trying another way."), Disabled = true },
                new Row { Name = L10n.T("Cancel"), Subtitle = L10n.T("Back to the lobby list."), OnClick = () => { InvalidateJoinChecks(); ShowVanillaBrowser(); } }
            });
            HubFlowWait("Mods compared", L10n.T("Trying another way"));
            ChatPanel.Keep(row.OwnerSteamId, row.HostName, row.AcceptsMessages);
            System.Threading.Tasks.Task.Run(async () =>
            {
                var res = await VanillaLobby.TryReadFromDirectoryAsync(row.LobbyId);
                MainThread.Post(() =>
                {
                    if (JoinStale(gen)) return;
                    if (res != null)
                    {
                        Core.Log?.Msg("[sync] backend fallback provided the manifest.");
                        BeginSyncCompare(row, res.Manifest, res.Prefs, res.Mhash, gen);
                    }
                    else
                    {
                        Core.Log?.Warning("[sync] manifest unreadable via Steam AND backend: " + VanillaLobby.DescribeReadFailure(row.LobbyId));
                        ShowUnsyncableJoin(row, L10n.T("Couldn't read the host's mod list. The host may run a different Side Hustle version."));
                    }
                });
            });
        }

        private static void BeginSyncCompare(VanillaLobbyRow row, SyncManifest manifest, string hostPrefs, string mhash, int gen)
        {
            ShowRows(L10n.T("Comparing mods..."), new List<Row>
            {
                new Row { Name = L10n.T("Comparing the host's mods with yours..."), Subtitle = L10n.T("Checking your installed mods."), Disabled = true }
            });
            HubFlowWait("Mods compared", L10n.T("Comparing"));
            ChatPanel.Keep(row.OwnerSteamId, row.HostName, row.AcceptsMessages);

            System.Threading.Tasks.Task.Run(() =>
            {
                SyncDiff diff = null;
                try { diff = SyncResolver.Compute(manifest); }
                catch (Exception e) { Core.Log?.Warning("[sync] diff failed: " + e.Message); }
                MainThread.Post(() =>
                {
                    if (JoinStale(gen)) return;
                    if (diff == null) { ShowUnsyncableJoin(row, L10n.T("Couldn't compare the mod lists.")); return; }

                    bool nothingToFetch = diff.Count(DiffStatus.Download) == 0 && diff.Count(DiffStatus.Manual) == 0;
                    if (!diff.NeedsRestart && !diff.AnyVersionWarn && string.IsNullOrEmpty(hostPrefs))
                    {
                        // Our mods already match the manifest and there is nothing to overlay: join in place, but
                        // through the coordinator so the synced handshake (sh_sync member data) is still set -
                        // otherwise an enforcing host's gate would kick us after the grace period for never syncing.
                        CloseHubScreen();
                        if (!SyncCoordinator.StartInPlaceJoin(row.LobbyId, mhash)) ShowRefusal(SyncCoordinator.LastRefusal);
                        return;
                    }
                    if (!diff.NeedsRestart && !diff.AnyVersionWarn && nothingToFetch)
                    {
                        // Reaching here with matching mods means only the host's synced mod settings differ (the
                        // no-overlay case joined in place above). Nothing is downloaded or removed, so there is
                        // nothing to consent to: continue as the consent screen's "Sync and join" would.
                        Core.Log?.Msg("[sync] consent skipped: mods match the host's, only the host's mod settings differ.");
                        StartSyncAndJoin(row, manifest, diff, mhash, hostPrefs);
                        return;
                    }
                    if (nothingToFetch && TrustStore.IsTrusted(row.OwnerSteamId, mhash))
                    {
                        // Consent already given for THIS manifest: rejoin seamlessly, no checklist even if dropped mods remain.
                        StartSyncAndJoin(row, manifest, diff, mhash, hostPrefs, offerChecklist: false);
                        return;
                    }
                    ShowVanillaConsent(row, manifest, diff, mhash, hostPrefs);
                });
            });
        }

        private static void ShowVanillaConsent(VanillaLobbyRow row, SyncManifest manifest, SyncDiff diff, string mhash, string hostPrefs)
        {
            if (_clone == null) return;
            _back = ShowVanillaBrowser;
            Action onSyncJoin = () => StartSyncAndJoin(row, manifest, diff, mhash, hostPrefs);
            Action onPlainJoin = () => { ChatPanel.Hide(); CloseHubScreen(); LobbyCoordinator.JoinLobby(row.LobbyId); };
            Action onBack = () => { ChatPanel.Hide(); ShowVanillaBrowser(); };
            string title = string.IsNullOrEmpty(row.LobbyName) ? L10n.T("Sync check") : row.LobbyName;
            bool onPage = ShowConsentOnPage("lobbies", title, manifest, diff, row.Enforced, !string.IsNullOrEmpty(hostPrefs),
                row.OwnerSteamId, row.HostName, row.AcceptsMessages, onSyncJoin, onPlainJoin, onBack, L10n.T("Lobbies"));

            // The question this screen raises - "can I actually get all of that?" - has one answer nobody here can
            // give, and it belongs to the host. So the conversation is already open beside it rather than behind a
            // button on the NEXT screen, which is where it used to live.
            if (ChatPanel.Possible(row.OwnerSteamId, row.AcceptsMessages)) ChatPanel.Show(row.OwnerSteamId, row.HostName);
            if (onPage) return;

            ClearFormHost();
            SetTmp(_clone.transform, "Title", title);
            var host = CreateFormHost("SH_SyncConsent");
            SyncConsentView.Build(host, manifest, diff, row.Enforced, hasPrefs: !string.IsNullOrEmpty(hostPrefs),
                row.OwnerSteamId, row.HostName, row.AcceptsMessages, onSyncJoin, onPlainJoin, onBack);
        }

        private static void ShowUnsyncableJoin(VanillaLobbyRow row, string why)
        {
            _back = ShowVanillaBrowser;
            var rows = new List<Row>
            {
                new Row { Name = L10n.T("Sync unavailable"), Subtitle = why, Disabled = true },
                new Row
                {
                    Name = L10n.T("Join without syncing"),
                    Subtitle = row.Enforced
                        ? L10n.T("The host removes players who are not synced.")
                        : L10n.T("Join with your current mods - gameplay may desync."),
                    Corner = L10n.T("Join"),
                    OnClick = () => { CloseHubScreen(); LobbyCoordinator.JoinLobby(row.LobbyId); }
                },
                new Row { Name = L10n.T("Try again"), Subtitle = L10n.T("Read the host's mod list again."), OnClick = () => { InvalidateJoinChecks(); ShowVanillaSyncCheck(row); } },
                new Row { Name = L10n.T("Back"), Subtitle = L10n.T("Back to the lobby list."), OnClick = ShowVanillaBrowser }
            };
            ShowRows(string.IsNullOrEmpty(row.LobbyName) ? L10n.T("Lobby") : row.LobbyName, rows);
        }

        /// <summary>Consent given: download what's missing, build the session profile from the EXACT resolved
        /// bytes, remember the trust, and restart with the rejoin token. Hand-fetched mods (an nx: link mod or a
        /// source-less Nexus-only one) are not fetchable here yet - they ride as absent this round (their checklist
        /// is the next build step). <paramref name="offerChecklist"/> is false for a trusted rejoin that already
        /// consented to this exact manifest, so it is not re-nagged with the checklist.</summary>
        private static void StartSyncAndJoin(VanillaLobbyRow row, SyncManifest manifest, SyncDiff diff, string mhash, string hostPrefs = null, bool offerChecklist = true)
        {
            // Anything the client must fetch by hand - an nx: link mod (Manual) or a source-less Nexus-only mod
            // (Dropped) - gets the checklist: show it, and only build+restart once the player continues (resolved
            // files land in the cache the resolver reads). The dev/trusted path skips straight to the build.
            if (offerChecklist && !SyncManualInstallView.HasHandInstall(diff) && diff.Entries.Any(e => e.Status == DiffStatus.Dropped))
                Core.Log?.Msg("[sync] every unsynced mod is dropped (nothing to install by hand); skipping the checklist.");
            if (offerChecklist && SyncManualInstallView.HasHandInstall(diff)
                && _clone != null && _cloneScreen != null && _cloneScreen.IsOpen)
            {
                _back = () => ShowVanillaConsent(row, manifest, diff, mhash, hostPrefs);
                Action onContinue = () => BuildAndRestart(row, diff, mhash, hostPrefs, () => ShowVanillaConsent(row, manifest, diff, mhash, hostPrefs));
                Action onBack = () => ShowVanillaConsent(row, manifest, diff, mhash, hostPrefs);
                // The owner id the browser already read from the lobby - what turns "you cannot get this mod" into
                // "ask the person who has it".
                if (ShowManualOnPage("lobbies", L10n.T("Manual installs"), diff, row?.OwnerSteamId ?? 0UL, row?.HostName,
                        row?.AcceptsMessages ?? false, L10n.T("Sync check"), onContinue, onBack)) return;
                ClearFormHost();
                SetTmp(_clone.transform, "Title", L10n.T("Manual installs"));
                var mh = CreateFormHost("SH_ManualInstall");
                SyncManualInstallView.Build(mh, diff,
                    row?.OwnerSteamId ?? 0UL, row?.HostName, row?.AcceptsMessages ?? false, onContinue, onBack);
                return;
            }
            BuildAndRestart(row, diff, mhash, hostPrefs, () => ShowVanillaConsent(row, manifest, diff, mhash, hostPrefs));
        }

        // One pass through the checklist when a download failed; continuing a second time builds with what is there.
        private static bool _vanillaRetried;

        private static void BuildAndRestart(VanillaLobbyRow row, SyncDiff diff, string mhash, string hostPrefs,
            Action cancelBack = null)
        {
            var ct = SyncRun.Begin();
            _syncBack = cancelBack ?? ShowVanillaBrowser;
            // The UI update is optional (the dev-loop test drives this without an open hub); the download +
            // build + restart below never depend on _clone.
            if (_clone != null && _cloneScreen != null && _cloneScreen.IsOpen)
            {
                _back = null;
                // Same reasoning as the gamemode join: the wait IS the download, so the screen shows the download.
                _syncUi = ShowDownloadOnPage("lobbies", L10n.T("Joining the host"), LobbyLabel(row), L10n.T("Matching the host's mods"),
                    SyncDownloadProgress.PlanFrom(diff), diff.Unresolved, () => StopSyncDownload("cancel button"));
                if (_syncUi == null)
                {
                    ClearFormHost();
                    SetTmp(_clone.transform, "Title", L10n.T("Joining the host"));
                    var host = CreateFormHost("SH_Syncing");
                    _syncUi = InstallProgressView.Build(host, L10n.T("Matching the host's mods"),
                        SyncDownloadProgress.PlanFrom(diff), diff.Unresolved, onCancel: () => StopSyncDownload("cancel button"));
                }
            }

            var sink = _syncUi != null ? new SyncDownloadProgress(_syncUi, diff) : null;
            System.Threading.Tasks.Task.Run(async () =>
            {
                bool downloadsOk = false;
                try
                {
                    downloadsOk = await SyncResolver.DownloadMissingAsync(diff, sink, ct);
                }
                catch (OperationCanceledException) { Core.Log?.Msg("[sync] downloads stopped by the player."); }
                catch (Exception e) { Core.Log?.Warning("[sync] downloads failed: " + e.Message); }

                // Cancelled: the screen is already back where it came from, so nothing may build or restart here.
                if (ct.IsCancellationRequested) return;

                var inputs = SyncResolver.ToInputs(diff);
                // Shared libraries the synced packages bring along (their own Plugins/UserLibs + the ones they declare
                // as dependencies) - the manifest only carries mod DLLs, so this is what keeps e.g. PropHunt's
                // SteamNetworkLib from being missing in the session profile.
                SyncResolver.ResolveExtras(diff, out var pluginInputs, out var userLibInputs);
                MainThread.Post(() =>
                {
                    if (ct.IsCancellationRequested) { Core.Log?.Msg("[sync] download cancelled before the restart; not building the profile."); return; }
                    SyncRun.End(ct);
                    // A download that failed (CDN hiccup, a package pulled from the store) leaves a mod the host runs
                    // out of the session - and an enforcing host would bounce the player right back out. Show what is
                    // missing ONCE, with its links, instead of restarting into a quietly incomplete set; continuing
                    // from that checklist is the deliberate "skip missing" and proceeds.
                    if (!downloadsOk && !_vanillaRetried
                        && diff.Entries.Any(e => e.Status == DiffStatus.Manual || e.Status == DiffStatus.Dropped)
                        && _clone != null && _cloneScreen != null && _cloneScreen.IsOpen)
                    {
                        _vanillaRetried = true;
                        Core.Log?.Warning("[sync] not every mod could be fetched - showing what is still missing.");
                        SyncManualInstallView.PrefetchLinks(diff);
                        _back = null;
                        Action retry = () => BuildAndRestart(row, diff, mhash, hostPrefs, cancelBack);
                        if (ShowManualOnPage("lobbies", L10n.T("Still missing"), diff, row?.OwnerSteamId ?? 0UL, row?.HostName,
                                row?.AcceptsMessages ?? false, L10n.T("Lobbies"), retry, ShowVanillaBrowser)) return;
                        ClearFormHost();
                        SetTmp(_clone.transform, "Title", L10n.T("Still missing"));
                        var mh = CreateFormHost("SH_SyncRetry");
                        SyncManualInstallView.Build(mh, diff,
                            row?.OwnerSteamId ?? 0UL, row?.HostName, row?.AcceptsMessages ?? false,
                            onContinue: retry, onBack: ShowVanillaBrowser);
                        return;
                    }
                    if (!downloadsOk)
                        Core.Log?.Warning("[sync] not every mod could be fetched - the session runs without the missing ones.");
                    if (inputs.Count == 0)
                    {
                        Core.Log?.Error("[sync] nothing resolvable to build a profile from; not restarting.");
                        ShowVanillaBrowser();
                        return;
                    }
                    TrustStore.Trust(row.OwnerSteamId, mhash, row.HostName);
                    // Remember this lobby's mod set so the player can turn it into a permanent named profile later.
                    LastSync.Save(row.HostName, new SyncManifest { Mods = diff.Entries.Select(e => e.Mod).ToList() });

                    // The restart is the expensive half of joining, and with the boot gate on it is usually not
                    // needed at all: nothing loaded at startup, so the host's mods can simply be loaded now, out of
                    // the same package cache the profile build would have hardlinked from. The one thing that
                    // cannot be done in-process is replacing an assembly that is already running, so a version
                    // that differs from ours is what still costs a relaunch - and only that.
                    var wanted = inputs.Select(i => new KeyValuePair<string, string>(i.FileName, i.SourcePath)).ToList();
                    var clash = Mods.LateLoader.FirstCollision(wanted);
                    if (clash == null && Mods.LateLoader.Any)
                    {
                        Mods.LateLoader.LoadSet(wanted, "'" + LobbyLabel(row) + "'");
                        CloseHubScreen();
                        if (!SyncCoordinator.StartInPlaceJoin(row.LobbyId, mhash)) ShowRefusal(SyncCoordinator.LastRefusal);
                        return;
                    }
                    if (clash != null)
                        Core.Log?.Msg("[sync] restarting after all - " + clash + ".");
                    var token = ConfigCodec.Encode(new[]
                    {
                        new KeyValuePair<string, string>("lobby", row.LobbyId.ToString()),
                        new KeyValuePair<string, string>("mhash", mhash ?? ""),
                    });
                    var tokens = new Dictionary<string, string>
                    {
                        ["PendingVanillaJoin"] = token,
                        ["PendingContinue"] = "",
                        ["PendingHostOptions"] = "",
                        ["ActiveGamemodeId"] = "",
                    };
                    // The host's synced MelonPreferences categories apply ONLY inside this session profile (its
                    // cloned cfg); the client's real settings never change.
                    Func<string, string> overlay = string.IsNullOrEmpty(hostPrefs)
                        ? null
                        : cfg => PrefsSync.ApplyOverlay(cfg, hostPrefs);
                    string libNote = userLibInputs.Count + pluginInputs.Count > 0
                        ? L10n.T(" + {0} library files", userLibInputs.Count + pluginInputs.Count) : "";
                    // Same commit point as the gamemode join. This path used to relaunch with nothing on screen,
                    // which is the whole reason the notice looked intermittent between runs.
                    CommittedRestart.Then(LobbyLabel(row), () =>
                        Mods.ModSwitcher.RelaunchIntoSyncProfile("sync-" + row.OwnerSteamId, inputs, tokens,
                            overlay, string.Format("syncing {0} mod(s){1} for '{2}'", inputs.Count, libNote, LobbyLabel(row)),
                            pluginInputs, userLibInputs),
                        onCancel: cancelBack ?? ShowVanillaBrowser);
                });
            });
        }
    }
}
