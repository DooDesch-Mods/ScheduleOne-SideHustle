using DooDesch.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using DooDesch.UI;
using Il2CppInterop.Runtime;
using Il2CppScheduleOne.UI.MainMenu;
using S1API.UI;
using SideHustle.Config;
using SideHustle.Internal;
using SideHustle.Multiplayer;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace SideHustle.Menu
{
    /// <summary>
    /// The gamemode menu. It is a clone of the vanilla "New Game" (Select Save Slot) screen, driven as a real
    /// <see cref="MenuScreen"/>, so it looks 1:1 like the game's own menu and gets ESC back for free. Every view
    /// - the gamemode list, the Singleplayer / Host / Join choice, the host size picker, and the server browser -
    /// renders as native save-slot rows in this one screen, swapping the rows in place. A "Back" row steps one level
    /// up; right-click does the same; ESC closes the whole menu (its PreviousScreen is the home screen).
    /// </summary>
    internal static partial class Hub
    {
        private static bool _initialized;
        private static MenuScreen _home;
        private static LaunchContext _activeCtx;

        // The clone of the vanilla New Game screen + its screen component.
        private static GameObject _clone;
        private static MenuScreen _cloneScreen;

        /// <summary>Whether a Side Hustle screen is what the player is looking at. The right-hand columns key off
        /// this: the state column answers a question about the MAIN menu, the chat column belongs to a hub screen,
        /// and only the frame pump sees the exits that matter - Esc is native and right-click goes through
        /// <see cref="TickInput"/>, so neither ever reaches a button handler.</summary>
        internal static bool ScreenOpen => _cloneScreen != null && _cloneScreen.IsOpen;
        private static GameObject _formHost;   // the Host-config form overlay (shown instead of the native row list)
        private static GameObject _aliasHeader;   // the "Your name" strip inserted as the first native Container child on a choice screen
        private static bool _fontWarmed;   // the Arial dynamic-font atlas is built once per session; prewarm it so the first text field doesn't hitch

        // Current view's "back" step (null on the root gamemode list, where back closes the menu) + the gamemode the
        // multiplayer sub-views belong to (for the server-browser refresh callback).
        private static Action _back;
        private static GamemodeDescriptor _mpDesc;

        // Restart countdown shown before a "Required mods only" host relaunches the game (so the restart isn't a
        // surprise): a 10s prompt with Restart now / Cancel; with no choice it restarts when the timer hits zero.
        private static GameObject _rcScrim;
        private static Text _rcLabel;
        private static float _rcRemaining;
        private static Action _rcOnRestart;
        private static Action _rcBack;           // the screen Cancel on the committed-restart notice returns to
        private static bool RestartCountdownActive => _rcScrim != null || _rcInHub;

        // The countdown runs as a station on the hub page instead of a dialog.
        private static bool _rcInHub;

        // Rows are taller than the vanilla 70px save slots so each entry gets room to breathe; the name and subtitle
        // are centred as a group. The panel is sized to the row count so it is always nicely filled, at native scale.
        private const float SlotHeight = 96f;
        private const float SlotSpacing = 8f;
        private const float NameOffsetY = 12f;
        private const float DescOffsetY = -13f;
        private const float PanelChrome = 92f;
        private const float PanelWidth = 800f;
        // Every hub screen is this tall, so moving between a choice list and a form never resizes the panel. Row
        // lists squeeze their slots to fit it (down to MinSlotHeight) and form views scroll inside it.
        private const float FormHeight = 560f;
        private const float PanelHeight = PanelChrome + FormHeight + 24f;
        private const float MinSlotHeight = 64f;
        private const float TextInset = 30f;
        private const float TextInsetWithIcon = 96f;
        // The "Your name" alias strip shown ABOVE the Host/Join/Back cards on a gamemode's choice screen.
        private const float AliasHeaderHeight = 58f;

        internal static void EnsureInit()
        {
            if (_initialized) return;
            _initialized = true;
            HubBridge.ReturnHandler = OnReturn;
        }

        internal static void RememberHome(MenuScreen home) => _home = home;

        internal static MenuScreen Home => _home;

        internal static void Teardown()
        {
            try { if (_clone != null) UnityEngine.Object.Destroy(_clone); }
            catch (Exception e) { Core.Log?.Warning("[hub] could not destroy the hub screen on teardown: " + e.Message); }
            try { DooDesch.UI.Toast.Clear(); }
            catch (Exception e) { Core.Log?.Warning("[hub] could not clear the toasts on teardown (scene objects already gone): " + e.Message); }
            HubReset();
            _clone = null;
            _cloneScreen = null;
            _formHost = null;
            _aliasHeader = null;
            _activeCtx = null;
            _back = null;
            _mpDesc = null;
        }

        /// <summary>Per-frame (menu scene): right-click steps one view back, or closes the menu at the root. ESC is native
        /// except while a download or a pending restart owns the screen (see <see cref="OnGuardedExit"/>).</summary>
        internal static void TickInput()
        {
            TickRestartCountdown();   // keep counting even if the screen state changes underneath the prompt
            if (_chromeSweepFrames > 0) { _chromeSweepFrames--; StripSaveSlotChrome(); }
            SyncDownloadProgress.Tick();   // the sync bar counts VERIFIED mods, so it has to be polled
            if (CommittedRestart.Pending)
            {
                if (Input.GetMouseButtonDown(1)) CommittedRestart.Cancel();   // the notice's own Cancel, on the mouse
                return;
            }
            if (_hubShown)
            {
                // The page steps back on its own; a dialog on top of it still closes first.
                if (Input.GetMouseButtonDown(1) && !CloseTopDialogIfAny()) HubTakeRightClick();
                return;
            }
            if (_cloneScreen == null || !_cloneScreen.IsOpen) return;
            JoinBrowserView.Tick();   // the open lobby browser's timeout, quiet refresh and live search
            if (RestartCountdownActive) return;   // modal: swallow right-click-back while the restart prompt is up
            if (Input.GetMouseButtonDown(1))
            {
                if (CloseTopDialogIfAny()) return;   // a modal dialog closes on right-click instead of the screen
                if (SyncRun.Active) { AskStopSyncDownload(); return; }   // leaving mid-download is a question, not a reflex
                if (InstallActive) return;           // no backing out mid-install; the screen's Cancel is the only exit
                if (TrySecondaryClick()) return;     // a row with its own right-click action (the solo shortcut's choice)
                if (_back != null) _back();
                else _cloneScreen.Close();
            }
        }

        // Rows on screen that do something on right-click, with their rect. Rebuilt by every ShowRows, cleared by a form.
        // The rows on screen, for the dev console's row click. Null while a form view is up.
        private static List<Row> _shownRows;

        private static readonly List<KeyValuePair<RectTransform, Action>> _secondaryTargets = new List<KeyValuePair<RectTransform, Action>>();

        private static bool TrySecondaryClick()
        {
            foreach (var t in _secondaryTargets)
            {
                var rt = t.Key;
                if (rt == null || !rt.gameObject.activeInHierarchy) continue;
                var canvas = rt.GetComponentInParent<Canvas>();
                Camera cam = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                if (!RectTransformUtility.RectangleContainsScreenPoint(rt, Input.mousePosition, cam)) continue;
                try { t.Value(); }
                catch (Exception e) { Core.Log?.Warning("[hub] row right-click failed: " + e.Message); }
                return true;
            }
            return false;
        }

        // Above every menu screen's own ESC handler (they register at 0), so the question comes first.
        private const int ExitGuardPriority = 1000;

        /// <summary>
        /// Take ESC while a sync download runs or a restart can still be called off. The menu screen's native handler
        /// would close the whole hub and leave the worker running; this asks instead. The wrapper that
        /// <c>RegisterExitListener</c> builds marks the press as used, so nothing below sees it.
        ///
        /// The game clears its exit listeners on every scene change, so this is registered with each new clone.
        /// </summary>
        private static void RegisterExitGuard()
        {
            try
            {
                Il2CppScheduleOne.GameInput.RegisterExitListener(
                    (Il2CppSystem.Action)OnGuardedExit,
                    (Il2CppSystem.Func<bool>)(Func<bool>)(() => SyncRun.Active || CommittedRestart.Pending),
                    ExitGuardPriority, false);
            }
            catch (Exception e) { Core.Log?.Warning("[hub] could not register the ESC guard for downloads: " + e.Message); }
        }

        private static void OnGuardedExit()
        {
            if (CommittedRestart.Pending) { CommittedRestart.Cancel(); return; }
            if (CloseTopDialogIfAny()) return;
            if (SyncRun.Active) AskStopSyncDownload();
        }

        // --- stopping a sync download ---

        // Where Cancel / "Stop" lands: the screen the download was started from.
        private static Action _syncBack;

        private static void AskStopSyncDownload()
        {
            AskConfirm(L10n.T("Stop the download?"), L10n.T("Finished downloads are kept."), L10n.T("Stop"),
                () => StopSyncDownload("confirmed in the dialog"), danger: true);
        }

        /// <summary>Cancel the running sync download and go back to the screen it came from. No restart.</summary>
        private static void StopSyncDownload(string why)
        {
            if (!SyncRun.Cancel(why)) return;
            SyncDownloadProgress.Clear();
            _syncUi = null;
            _installUi = null;
            var back = _syncBack;
            _syncBack = null;
            try { (back ?? ShowGamemodeList)(); }
            catch (Exception e) { Core.Log?.Warning("[sync] the screen after a cancelled download failed: " + e.Message); }
        }

        // --- open / clone ---

        /// <summary>Open the gamemode menu (called by the injected main-menu button). Closes the home screen.</summary>
        internal static void OpenScreen()
        {
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) { Core.Log?.Warning("[hub] gamemode screen unavailable."); return; }
            ShowGamemodeList();
            _cloneScreen.Open();
        }

#if DEBUG
        /// <summary>Open the manual-install checklist on a made-up diff, so its layout can be looked at without
        /// staging a whole sync join. Reached from the dev console (shmanual); compiled out of Release.</summary>
        internal static void OpenManualForTest(Sync.SyncDiff diff, ulong hostSteamId, string hostName, bool hostAcceptsMessages)
        {
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) { Core.Log?.Warning("[hub] gamemode screen unavailable."); return; }
            if (!_cloneScreen.IsOpen) _cloneScreen.Open();
            if (ShowManualOnPage("lobbies", "Manual installs", diff, hostSteamId, hostName, hostAcceptsMessages, "Sync check",
                    ShowGamemodeList, ShowGamemodeList)) return;
            ClearFormHost();
            SetTmp(_clone.transform, "Title", "Manual installs");
            var host = CreateFormHost("SH_ManualDemo");
            SyncManualInstallView.Build(host, diff, hostSteamId, hostName, hostAcceptsMessages,
                onContinue: OpenScreen, onBack: OpenScreen);
        }

        /// <summary>The sync check on a made-up diff (shconsent). Sync and join opens the manual-install sample.</summary>
        internal static void OpenConsentForTest(Sync.SyncManifest manifest, Sync.SyncDiff diff, bool enforced)
        {
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) { Core.Log?.Warning("[hub] gamemode screen unavailable."); return; }
            if (!_cloneScreen.IsOpen) _cloneScreen.Open();
            Action again = () => OpenConsentForTest(manifest, diff, enforced);
            if (!ShowConsentOnPage("lobbies", "A test lobby", manifest, diff, enforced, hasPrefs: true, 0UL, "", false,
                    onSyncJoin: () => ShowManualOnPage("lobbies", "Manual installs", diff, 0UL, "", false, "Sync check", ShowGamemodeList, again),
                    onPlainJoin: () => { Core.Log?.Msg("[dev] shconsent: join without syncing."); ShowGamemodeList(); },
                    onBack: ShowGamemodeList, backLabel: "Lobbies"))
                Core.Log?.Warning("[dev] shconsent: the hub page could not take the sync check.");
        }
#endif

        /// <summary>Open the gamemode menu and jump straight to one gamemode's selection - identical to opening
        /// Side Hustle and picking it. Used by the direct main-menu entry shown while that gamemode's profile is
        /// running (so the player lands on the same Singleplayer / Host / Join choice).</summary>
        internal static void OpenGamemode(GamemodeDescriptor desc)
        {
            if (desc == null) { OpenScreen(); return; }
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) { Core.Log?.Warning("[hub] gamemode screen unavailable."); return; }
            if (!_cloneScreen.IsOpen) { ShowGamemodeList(); _cloneScreen.Open(); }
            OnSelectGamemode(desc);
        }

        internal static void EnsureClone()
        {
            if (_clone != null && _cloneScreen != null) return;
            try
            {
                var screens = UnityEngine.Object.FindObjectsOfType<NewGameScreen>(true);
                if (screens == null || screens.Length == 0) { Core.Log?.Warning("[hub] NewGameScreen not found; cannot build the gamemode screen."); return; }
                NewGameScreen ng = screens[0];

                _clone = UnityEngine.Object.Instantiate(ng.gameObject, ng.transform.parent, false).Cast<GameObject>();
                _clone.name = "SideHustle_GamemodeScreen";
                _cloneScreen = _clone.GetComponent<MenuScreen>();
                if (_cloneScreen != null && _home != null) _cloneScreen.PreviousScreen = _home;

                // Remove SaveDisplay before Awake so our labels are not overwritten / slots not re-bound to save files.
                try
                {
                    var displays = _clone.GetComponentsInChildren<SaveDisplay>(true);
                    for (int i = 0; i < displays.Length; i++)
                        if (displays[i] != null) UnityEngine.Object.DestroyImmediate(displays[i]);
                }
                catch (Exception e) { Core.Log?.Warning("[hub] remove SaveDisplay: " + e.Message); }

                // Run Awake once now (it self-deactivates and registers the ESC exit listener) so later Open() behaves.
                _clone.SetActive(true);
                PrewarmInputFont();   // build the Arial glyph atlas during this menu-open so the first text field on a choice screen renders without a one-time hitch
                RegisterExitGuard();
                Core.Log?.Msg("[hub] cloned NewGameScreen -> gamemode screen.");
            }
            catch (Exception e) { Core.Log?.Warning("[hub] EnsureClone failed: " + e); }
        }

        // --- the views (each one swaps the screen's rows in place) ---

        private sealed class Row
        {
            public string Name;
            public string Subtitle;
            public string Corner;
            public Sprite Icon;
            public Action OnClick;
            public bool Disabled;   // render greyed (e.g. Host/Join on a not-installed gamemode). OnClick is null then.
            public Action OnSecondary;   // right-click on the row; null = right-click means Back as everywhere else
        }

        // Advertised not-installed-gamemode lobbies are queried ONCE when the menu scene loads (Prewarm) and cached,
        // so opening Side Hustle builds the whole gamemode list - installed rows PLUS discovered ghost rows - in a
        // single render. Previously the list rendered instantly and the async result appended a moment later, which
        // resized the panel and made the content visibly jump every time the player opened Side Hustle.
        private static List<LobbyRow> _advertisedCache;
        private static bool _advertisedQueried;
        private static int _advGen;               // bumped per menu visit so a stale Steam callback is dropped
        private static bool _gamemodeListShowing;  // the gamemode list is the currently rendered view

        private static float _advertisedAt = -999f;   // when the last query was STARTED (unscaled seconds)
        private const float AdvertisedAgeOnOpen = 8f;    // re-query when the player opens the list and the set is older
        private const float AdvertisedAgeWhileOpen = 15f; // ...and keep it live while the list stays open

        /// <summary>Kick off the advertised-lobby query so the cache is warm before the player opens Side Hustle.
        /// Safe to call every Menu-scene load.</summary>
        internal static void PrewarmAdvertised() => RefreshAdvertised(AdvertisedAgeOnOpen);

        /// <summary>
        /// Re-query the advertised lobbies when the cached set is older than <paramref name="maxAgeSeconds"/>.
        /// Somebody can start hosting while the player sits in this menu, so a once-per-visit scan would hide that
        /// lobby until a full restart. The list still renders from the cache instantly and is only re-rendered when
        /// the discovered set actually CHANGED - so it never jumps just because a refresh ran.
        /// </summary>
        private static void RefreshAdvertised(float maxAgeSeconds)
        {
            if (!Preferences.ShowUninstalledGamemodes) return;
            float now = UnityEngine.Time.unscaledTime;
            if (_advertisedQueried && now - _advertisedAt < maxAgeSeconds) return;
            _advertisedQueried = true;
            _advertisedAt = now;
            int gen = ++_advGen;
            try
            {
                ServerBrowser.BeginQueryAdvertised(results =>
                {
                    try
                    {
                        if (gen != _advGen) return;   // a stale query from a previous menu visit - drop it
#if DEBUG
                        results = DebugSeedAdvertised(results);
#endif
                        bool changed = GhostSignature(results) != GhostSignature(_advertisedCache);
                        _advertisedCache = results;
                        if (changed && _gamemodeListShowing && _cloneScreen != null && _cloneScreen.IsOpen)
                            ShowGamemodeList();
                    }
                    catch (Exception e) { Core.Log?.Warning("[hub] advertised refresh failed: " + e.Message); }
                });
            }
            catch (Exception e) { Core.Log?.Warning("[hub] advertised query start failed: " + e.Message); }
        }

        // What the ghost rows would show, as one string - used to re-render only on a real change.
        private static string GhostSignature(List<LobbyRow> lobbies)
        {
            if (lobbies == null || lobbies.Count == 0) return "";
            return string.Join("|", lobbies
                .Where(l => !string.IsNullOrEmpty(l.GamemodeId))
                .OrderBy(l => l.GamemodeId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(l => l.LobbyId)
                .Select(l => l.GamemodeId + ":" + l.LobbyId + ":" + l.Members));
        }

        /// <summary>Pumped while the gamemode list is on screen: keeps discovered lobbies current without a reopen.</summary>
        internal static void TickAdvertised()
        {
            if (_gamemodeListShowing && _cloneScreen != null && _cloneScreen.IsOpen)
                RefreshAdvertised(AdvertisedAgeWhileOpen);
        }

        /// <summary>Drop the advertised cache when the menu unloads so a stale set never shows on the next visit; the
        /// generation bump also invalidates any Steam callback still in flight from this visit.</summary>
        internal static void ResetAdvertised() { _advertisedCache = null; _advertisedQueried = false; _advGen++; }

        private static void ShowGamemodeList()
        {
            _back = null;
            _mpDesc = null;
            // Leaving for the list abandons any join being checked, so a comparison finishing afterwards must not act.
            InvalidateJoinChecks();
            if (RouteToHub("play", null, false)) return;

            // Somebody may have started hosting since the last scan - refresh in the background (renders from the
            // cache now, and only re-renders if the discovered set really changed).
            RefreshAdvertised(AdvertisedAgeOnOpen);

            // One render: installed rows plus any ghost rows for not-installed gamemodes with live public lobbies,
            // taken from the cache the menu warmed on entry. No async second render, so the list never jumps.
            var rows = BuildGamemodeListRows();
            if (Preferences.ShowUninstalledGamemodes)
            {
                if (_advertisedCache != null) rows.AddRange(BuildGhostRows(_advertisedCache));
                rows.AddRange(BuildCatalogueRows(_advertisedCache));
            }
            rows.Add(new Row { Name = L10n.T("Settings"), Subtitle = L10n.T("Menus, messages and when mods load."), OnClick = ShowSettings });
            ShowRows(L10n.T("Choose a gamemode"), rows);
        }

        // The installed gamemode rows (recently played first) + the "Restore my mods" row when a profile is active.
        private static List<Row> BuildGamemodeListRows()
        {
            var recent = Preferences.RecentlyPlayed;
            var modes = API.Registered
                .OrderBy(m => { int i = recent.IndexOf(m.Id); return i < 0 ? int.MaxValue : i; })
                .ToList();

            var rows = new List<Row>();

            // "Restore my mods" now lives on the main menu itself (MenuInjector) as a back-arrow entry, not tucked
            // inside this panel - so it is reachable without opening Side Hustle first.

            rows.Add(BuildVanillaRow());   // pinned above the gamemodes: vanilla co-op is a session type too

            foreach (var d in modes)
            {
                GamemodeDescriptor desc = d;
                string author = string.IsNullOrWhiteSpace(desc.Author) ? "" : "by " + desc.Author.Trim() + "   ";
                // Last played solo: the row starts solo again and right-click opens the Host / Join choice. A player
                // who always plays alone otherwise passes the same choice screen every single time.
                bool soloAgain = desc.AllowsSingleplayer && desc.AllowsMultiplayer
                                 && Preferences.GetLastMode(desc.Id) == Preferences.ModeSolo;
                rows.Add(new Row
                {
                    Name = desc.TName,
                    Subtitle = desc.TDesc,
                    Corner = author + (soloAgain ? L10n.T("Solo - right-click for lobbies") : SupportBadge(desc.Support)),
                    Icon = IconOf(desc),
                    OnClick = soloAgain ? (Action)(() => LaunchSelected(desc)) : () => OnSelectGamemode(desc),
                    OnSecondary = soloAgain ? (Action)(() => ShowModeChoice(desc)) : null
                });
            }

            // Gamemodes the boot gate held back. They have not run, so there is no descriptor to read - the row
            // carries what the file itself says and loading it on click fills in the rest. Without this the list
            // is empty on a machine with four gamemodes installed, which is the whole reason the gate needs it.
            foreach (var candidate in Mods.GamemodeProbe.Waiting())
            {
                var waiting = candidate;
                string by = string.IsNullOrWhiteSpace(waiting.Author) ? "" : "by " + waiting.Author.Trim() + "   ";
                rows.Add(new Row
                {
                    Name = waiting.Name,
                    Subtitle = L10n.T("Click to start."),
                    Corner = by + (string.IsNullOrWhiteSpace(waiting.Version) ? L10n.T("Ready") : waiting.Version),
                    OnClick = () => StartWaitingGamemode(waiting)
                });
            }
            return rows;
        }

        // One click, not two. Loading the mod is a step the player did not ask for and should not have to notice - it
        // takes under a second and ends with the gamemode's own descriptor registered, which is what they clicked for.
        // Whatever is new in the registry afterwards is it; matching by identity beats matching by name, which a mod is
        // free to differ on.
        private static void StartWaitingGamemode(Mods.GamemodeProbe.Candidate waiting)
        {
            var before = new HashSet<string>(API.Registered.Select(d => d.Id));
            if (!Mods.GamemodeProbe.Load(waiting))
            {
                Core.Log?.Warning($"[hub] gamemode '{waiting.Name}' failed to load.");
                ShowRows(L10n.T("Choose a gamemode"), new List<Row>
                {
                    new Row { Name = L10n.T("{0} could not be started", waiting.Name), Subtitle = L10n.T("The mod failed to load."), Disabled = true },
                    new Row { Name = L10n.T("Try again"), Subtitle = L10n.T("Load it again."), OnClick = () => StartWaitingGamemode(waiting) },
                    new Row { Name = L10n.T("Back"), Subtitle = L10n.T("Back to the gamemode list."), OnClick = ShowGamemodeList }
                });
                return;
            }
            var fresh = API.Registered.FirstOrDefault(d => !before.Contains(d.Id));
            if (fresh != null) OnSelectGamemode(fresh);
            else ShowGamemodeList();   // loaded but registered nothing: show what there is
        }

        // Group advertised public lobbies of NOT-installed gamemodes into one row each (name + live lobby/player count)
        // that opens a download-only choice screen. Installed gamemodes and lobbies without a gamemode id are skipped.
        private static List<Row> BuildGhostRows(List<LobbyRow> lobbies)
        {
            var rows = new List<Row>();
            if (lobbies == null || lobbies.Count == 0) return rows;

            var installed = new HashSet<string>(API.Registered.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
            var byId = new Dictionary<string, Ghost>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in lobbies)
            {
                if (string.IsNullOrEmpty(l.GamemodeId) || installed.Contains(l.GamemodeId)) continue;
                if (!byId.TryGetValue(l.GamemodeId, out var g))
                {
                    g = new Ghost
                    {
                        Name = string.IsNullOrEmpty(l.GamemodeName) ? l.GamemodeId : l.GamemodeName,
                        Url = l.DownloadUrl,
                        GamemodeId = l.GamemodeId,
                    };
                    byId[l.GamemodeId] = g;
                }
                g.Players += Mathf.Max(1, l.Members);
                if (string.IsNullOrEmpty(g.Url) && !string.IsNullOrEmpty(l.DownloadUrl)) g.Url = l.DownloadUrl;
                g.Rows.Add(l);
            }

            foreach (var kv in byId)
            {
                Ghost ghost = kv.Value;
                string live = L10n.T("{0} live now", Words.Plural(ghost.Rows.Count, L10n.T("public lobby"), L10n.T("public lobbies")))
                             + (ghost.Players > 0 ? " - " + Words.Plural(ghost.Players, L10n.T("player"), L10n.T("players")) : "");
                rows.Add(new Row
                {
                    Name = ghost.Name,
                    Subtitle = live,
                    Corner = L10n.T("Not installed"),
                    // Live lobbies are why the row is here: open them directly. Download and profile install sit in
                    // the browser's footer.
                    OnClick = ghost.Rows.Count > 0 ? (Action)(() => ShowGhostBrowser(ghost)) : () => ShowUninstalledChoice(ghost)
                });
            }
            return rows;
        }

        private sealed class Ghost
        {
            public string Name;
            public string Url;
            public int Players;
            /// <summary>The gamemode id and the lobby the "join and install" flow targets - the fullest lobby of this
            /// gamemode, so a player who joins blind lands where the others are.</summary>
            public string GamemodeId;
            /// <summary>This gamemode's live public lobbies - the same cards an installed player would browse.</summary>
            public List<LobbyRow> Rows = new List<LobbyRow>();
        }

#if DEBUG
        // Debug-only: inject a fake advertised lobby so the "not installed" discovery UI (the ghost row, the
        // download-only choice screen with greyed Host/Join, the allowlist check, and the Steam-overlay open) can be
        // exercised solo, without a second real-Steam instance hosting a public lobby. Excluded from Release builds.
        private static List<LobbyRow> DebugSeedAdvertised(List<LobbyRow> results)
        {
            var seeded = results != null ? new List<LobbyRow>(results) : new List<LobbyRow>();
            seeded.Add(new LobbyRow
            {
                GamemodeId = "debug.testmode",
                GamemodeName = "Test Gamemode (debug)",
                DownloadUrl = "https://thunderstore.io/c/schedule-i/",
                HostName = "DebugHost",
                LobbyName = "DebugHost's lobby",
                Members = 3,
                MaxPlayers = 6
            });
            return seeded;
        }
#endif

        // The choice screen for a gamemode the player does not have installed: Host and Join are greyed out and a
        // "Download Mod" button opens the advertised page (only when it is on a trusted mod host).
        private static void ShowUninstalledChoice(Ghost g)
        {
            _mpDesc = null;
            _back = ShowGamemodeList;
            if (RouteToHub("lobbies", g.GamemodeId, false)) return;
            bool canDownload = DownloadLink.IsAllowed(g.Url);
            // No trusted link from the host is not a dead end: look the gamemode's name up on Nexus (its own page when
            // the name identifies exactly one mod, a search otherwise). The lookup runs in the background - a first
            // click may still land on the search, a later one on the exact page.
            bool canLookUp = !canDownload && Sync.NexusLookup.CanLookUp(g.Name);
            if (canLookUp) Sync.NexusLookup.Prefetch(new[] { g.Name });
            // Joining without the mod: the host advertises the exact files this gamemode needs, so Side Hustle can
            // install them (Thunderstore automatically, anything else via the checklist) and drop the player into the
            // lobby after the restart. Same two steps an installed player takes - pick a lobby, then join - only the
            // install runs in between. Hosting still needs the mod up front.
            bool canJoinAndInstall = g.Rows.Count > 0;
            var catalogued = GamemodeCatalogue.Find(g.GamemodeId);
            var rows = new List<Row>
            {
                new Row { Name = L10n.T("Host a lobby"), Subtitle = L10n.T("Install the mod to host."), Disabled = true },
                new Row
                {
                    Name = L10n.T("Join a lobby"),
                    Subtitle = canJoinAndInstall
                        ? L10n.T("Installs {0}, then joins.", g.Name)
                        : L10n.T("Install the mod to join."),
                    OnClick = canJoinAndInstall ? (Action)(() => ShowGhostBrowser(g)) : null,
                    Disabled = !canJoinAndInstall
                },
                new Row
                {
                    Name = canDownload ? L10n.T("Download the mod") : L10n.T("Find it on Nexus"),
                    Subtitle = canDownload ? g.Url
                        : canLookUp ? L10n.T("The host gave no download link.")
                        : L10n.T("No trusted download link."),
                    OnClick = canDownload ? (Action)(() => DownloadLink.Open(g.Url))
                        : canLookUp ? (Action)(() => DownloadLink.Open(DownloadLink.NexusUrl(g.Name))) : null,
                    Disabled = !canDownload && !canLookUp,
                },
                new Row { Name = L10n.T("Back"), Subtitle = L10n.T("Back to the gamemode list."), OnClick = ShowGamemodeList }
            };
            if (catalogued != null)
                rows.Insert(rows.Count - 1, new Row
                {
                    Name = L10n.T("Install into a profile"),
                    Subtitle = L10n.T("Adds {0} to one of your profiles.", catalogued.Name),
                    OnClick = () => StartCatalogueInstall(catalogued, () => ShowUninstalledChoice(g))
                });
            ShowRows(g.Name, rows);
        }

        // The in-game form for the preferences players otherwise edit in the config file.
        private static void ShowSettings()
        {
            if (_clone == null) return;
            _mpDesc = null;
            _back = ShowGamemodeList;
            if (ShowOnPage("settings", "settings", pv => SettingsView.BuildPage(pv, ShowGamemodeList), SettingsView.LeavePage)) return;
            ClearFormHost();
            SetTmp(_clone.transform, "Title", L10n.T("Settings"));
            var host = CreateFormHost("SH_Settings");
            SettingsView.Build(host, ShowGamemodeList);
        }

        private static void ShowModeChoice(GamemodeDescriptor desc)
        {
            _mpDesc = desc;
            _back = ShowGamemodeList;
            if (RouteToHub("play", desc.Id, false)) return;
            var rows = new List<Row>();
            if (desc.AllowsSingleplayer)
                rows.Add(new Row { Name = L10n.T("Singleplayer"), Subtitle = L10n.T("Play on your own."), OnClick = () => LaunchSelected(desc) });
            rows.Add(new Row { Name = L10n.T("Host a lobby"), Subtitle = L10n.T("Configure and open a lobby."), OnClick = () => ShowHostConfig(desc) });
            var again = Preferences.GetHost(desc.Id);
            if (again != null)
                rows.Add(new Row { Name = L10n.T("Host again"), Subtitle = HostAgainSummary(again), OnClick = () => HostAgain(desc) });
            else
            {
                var defaults = DefaultHost(desc);
                rows.Add(new Row { Name = L10n.T("Host with defaults"), Subtitle = HostAgainSummary(defaults), OnClick = () => HostWith(desc, defaults, L10n.T("Host with defaults")) });
            }
            // Join goes straight to the browser: the mod policy is the host's decision (made on the host form), and a
            // client runs the gamemode host-authoritatively, so it keeps its own mods - no client-side mod gate here.
            rows.Add(new Row { Name = L10n.T("Join a lobby"), Subtitle = L10n.T("Browse and join an open lobby."), OnClick = () => ShowBrowser(desc) });
            rows.Add(new Row { Name = L10n.T("Back"), Subtitle = L10n.T("Back to the gamemode list."), OnClick = ShowGamemodeList });
            ShowRows(desc.TName, rows, desc.Id);   // desc.Id -> the "Your name" strip binds to THIS gamemode's alias
        }

        // "3 players - public - Dennis Lobby", the remembered settings a Host again row would reuse.
        private static string HostAgainSummary(Preferences.RememberedHost h)
        {
            string name = string.IsNullOrWhiteSpace(h.LobbyName) ? "" : " - " + h.LobbyName.Trim();
            return $"{Words.Plural(h.MaxPlayers, "player", "players")} - {(h.Visibility == 1 ? "private" : "public")}{name}";
        }

        // Starts a session straight from the settings remembered for this gamemode: same players, visibility, lobby
        // name and mod mode, the gamemode's default preset, no password.
        private static void HostAgain(GamemodeDescriptor desc)
        {
            var saved = Preferences.GetHost(desc.Id);
            if (saved == null)
            {
                Core.Log?.Warning($"[hub] Host again for '{desc.Id}' but nothing is remembered; opening the host form.");
                ShowHostConfig(desc);
                return;
            }
            HostWith(desc, saved, L10n.T("Host again"));
        }

        // What the host form would start with for a first host: up to 4 players, public, the default lobby name and
        // the gamemode's own mod-mode default.
        private static Preferences.RememberedHost DefaultHost(GamemodeDescriptor desc) => new Preferences.RememberedHost
        {
            MaxPlayers = Mathf.Min(4, Mathf.Max(2, LobbyCaps.MaxClients())),
            Visibility = 0,
            LobbyName = HostConfigView.DefaultLobbyName(desc),
        };

        private static void HostWith(GamemodeDescriptor desc, Preferences.RememberedHost saved, string label)
        {
            _mpDesc = desc;
            int players = Mathf.Clamp(saved.MaxPlayers >= 2 ? saved.MaxPlayers : 4, 2, Mathf.Max(2, LobbyCaps.MaxClients()));
            var plan = desc.Policy != null ? Mods.ModPolicyResolver.Resolve(desc) : null;
            bool hasPolicy = plan != null && plan.HasChanges;
            int policyMode = (hasPolicy && !plan.Blocked && desc.DefaultRequiredModsOnly) ? 1 : 0;
            if (hasPolicy && !plan.Blocked && saved.PolicyMode >= 0) policyMode = saved.PolicyMode;
            var opts = new HostOptions
            {
                MaxPlayers = players,
                Visibility = saved.Visibility == 1 ? LobbyVisibility.Private : LobbyVisibility.Public,
                ConfigBlob = HostConfigView.DefaultConfig(desc, players, out var modeLabel),
                LobbyName = string.IsNullOrWhiteSpace(saved.LobbyName) ? null : saved.LobbyName,
                ModeLabel = modeLabel,
                DiscordCode = DiscordInvite.IsCode(saved.DiscordCode) ? saved.DiscordCode : null,
            };
            Core.Log?.Msg($"[hub] {label} '{desc.Id}': {players} players, {(opts.Visibility == LobbyVisibility.Private ? "private" : "public")}, mod mode {policyMode}.");
            StartHostConfigured(desc, opts, policyMode, plan);
        }

        // The Host-config screen: a custom form (player count, visibility/password, optional mod policy, and the
        // gamemode's declared settings) rendered on the native panel background instead of the row list.
        private static void ShowHostConfig(GamemodeDescriptor desc)
        {
            if (_clone == null) return;
            _mpDesc = desc;
            _back = () => ShowModeChoice(desc);
            if (RouteToHub("play", desc.Id, true)) return;
            ClearFormHost();
            SetTmp(_clone.transform, "Title", L10n.T("Host {0}", (desc.TName)));

            var host = CreateFormHost("SH_HostForm");
            var plan = desc.Policy != null ? Mods.ModPolicyResolver.Resolve(desc) : null;
            HostConfigView.Build(host, desc, plan, LobbyCaps.MaxClients(),
                () => ShowModeChoice(desc),
                (opts, policyMode) => StartHostConfigured(desc, opts, policyMode, plan));
        }

        // Build a custom view-host on the cloned panel (used by the host form + the join browser): size the panel to
        // PanelHeight, hide the native row list, and add a full-width form-host of FormHeight as a layout child. The
        // container's VerticalLayoutGroup does not control child heights, so the rect is set explicitly (the native
        // rows do the same); returns its transform for the view to fill.
        private static Transform CreateFormHost(string name)
        {
            const float formH = FormHeight;
            _gamemodeListShowing = false;   // a form view is up, not the gamemode row list
            _secondaryTargets.Clear();
            _shownRows = null;
            var rootRt = _clone.GetComponent<RectTransform>();
            if (rootRt != null) rootRt.sizeDelta = new Vector2(PanelWidth, PanelHeight);

            var container = _clone.transform.Find("Container");
            if (container != null)
                for (int i = 0; i < container.childCount; i++) container.GetChild(i).gameObject.SetActive(false);

            _formHost = new GameObject(name);
            _formHost.transform.SetParent(container != null ? container : _clone.transform, false);
            var fhrt = _formHost.AddComponent<RectTransform>();
            fhrt.anchorMin = new Vector2(0, 1); fhrt.anchorMax = new Vector2(1, 1); fhrt.pivot = new Vector2(0.5f, 1);
            fhrt.sizeDelta = new Vector2(0, formH);
            var fle = _formHost.AddComponent<LayoutElement>();
            fle.minHeight = formH; fle.preferredHeight = formH; fle.flexibleWidth = 1;
            return _formHost.transform;
        }

        private static void ShowBrowser(GamemodeDescriptor desc)
        {
            if (_clone == null) return;
            _mpDesc = desc;
            _back = () => ShowModeChoice(desc);
            if (RouteToHub("lobbies", desc.Id, false)) return;
            ClearFormHost();
            SetTmp(_clone.transform, "Title", L10n.T("Join {0}", (desc.TName)));

            var host = CreateFormHost("SH_JoinBrowser");
            // The advertised lobbies the gamemode list already fetched show at once; the browser's own search follows.
            var known = _advertisedCache?.Where(l => string.Equals(l.GamemodeId, desc.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            JoinBrowserView.Build(host, new JoinBrowserView.Options
            {
                Initial = known != null && known.Count > 0 ? known : null,
                Query = done => ServerBrowser.BeginQuery(desc.Id, results =>
                {
                    // Only apply if this gamemode's browser is still the active view.
                    if (_cloneScreen != null && _cloneScreen.IsOpen && _mpDesc == desc && _formHost != null) done(results);
                    else Core.Log?.Msg("[browser] dropped a lobby answer for a screen that is gone.");
                }),
                OnJoin = row => StartJoin(desc, row),
                OnBack = () => ShowModeChoice(desc),
                LocalBuild = LobbyCoordinator.BuildIdOf(desc),
                OnHost = () => ShowHostConfig(desc),
            });
        }

        // --- render a row set into the cloned screen's slots ---

        // Destroy the Host-config form overlay (if any) and re-show the native row container before a row view renders.
        private static void ClearFormHost()
        {
            // Every screen change funnels through here, so this is the one place that can tell the chat column its
            // screen is gone. Marked rather than hidden: the next screen may re-show the SAME host in this frame
            // (checklist -> Back -> consent), and taking the page down would throw away a half-typed reply.
            ChatPanel.MarkStale();
            SyncManualInstallView.Deactivate();
            DropPageScreen();
            _hubView = false;   // a classic view is being built; RouteToHub sets it again for a view the page draws

            if (_formHost != null) { Safe.Try("destroying the old form", () => UnityEngine.Object.Destroy(_formHost)); _formHost = null; }

            // Remove the choice-screen alias strip. Detach BEFORE Destroy (Destroy is deferred to end of frame) so a
            // same-frame ShowRows re-entry never picks the dead strip as its GetChild(0) clone template.
            if (_aliasHeader != null)
            {
                Safe.Try("destroying the alias strip", () => { _aliasHeader.transform.SetParent(null, false); UnityEngine.Object.Destroy(_aliasHeader); });
                _aliasHeader = null;
            }

            var container = _clone != null ? _clone.transform.Find("Container") : null;
            if (container != null) container.gameObject.SetActive(true);
        }

        private static void ShowRows(string title, List<Row> rows, string aliasForGamemodeId = null)
        {
            if (_clone == null) return;
            ClearFormHost();
            _secondaryTargets.Clear();
            _shownRows = rows;
            _gamemodeListShowing = title == "Choose a gamemode";   // tracked so a late advertised query can refresh it
            try
            {
                SetTmp(_clone.transform, "Title", title);

                Transform container = _clone.transform.Find("Container");
                if (container == null) { Core.Log?.Warning("[hub] slot container not found."); return; }

                var vlg = container.GetComponent<VerticalLayoutGroup>();
                if (vlg != null) vlg.spacing = SlotSpacing;

                // Slots shrink to keep the panel at PanelHeight; past MinSlotHeight the panel grows instead.
                float aliasBand = string.IsNullOrEmpty(aliasForGamemodeId) ? 0f : AliasHeaderHeight + SlotSpacing;
                int count = Mathf.Max(1, rows.Count);
                float slotH = Mathf.Clamp((PanelHeight - PanelChrome - aliasBand - (count - 1) * SlotSpacing) / count, MinSlotHeight, SlotHeight);

                // Make sure there are at least as many slot rows as entries (clone the first slot as a template).
                if (container.childCount > 0)
                {
                    GameObject template = container.GetChild(0).gameObject;
                    int guard = 0;
                    while (container.childCount < rows.Count && guard++ < 64)
                        UnityEngine.Object.Instantiate(template, container, false);
                }

                for (int i = 0; i < container.childCount; i++)
                {
                    Transform slot = container.GetChild(i);
                    if (i < rows.Count)
                    {
                        RepurposeRow(slot, rows[i], slotH);
                        slot.gameObject.SetActive(true);
                        var srt = slot as RectTransform;
                        if (rows[i].OnSecondary != null && srt != null) _secondaryTargets.Add(new KeyValuePair<RectTransform, Action>(srt, rows[i].OnSecondary));
                    }
                    else
                    {
                        slot.gameObject.SetActive(false);
                    }
                }

                StripSaveSlotChrome();
                _chromeSweepFrames = 30;   // and keep wiping for a moment - the screen re-enables them as it opens

                // Alias strip: a non-slot child inserted at the TOP of the native Container AFTER the slots above are
                // built, so the clone-template pick + RepurposeRow loop only ever see real slots. The VLG then lays it
                // out above the cards; the cards keep their exact native size/spacing and only the panel grows to fit it.
                float band = 0f;
                if (!string.IsNullOrEmpty(aliasForGamemodeId)) { BuildAliasHeader(container, aliasForGamemodeId); band = AliasHeaderHeight + SlotSpacing; }

                int n = Mathf.Max(1, rows.Count);
                float height = Mathf.Max(PanelHeight, PanelChrome + n * slotH + (n - 1) * SlotSpacing + band);
                var rootRt = _clone.GetComponent<RectTransform>();
                if (rootRt != null) rootRt.sizeDelta = new Vector2(PanelWidth, height);
            }
            catch (Exception e) { Core.Log?.Warning("[hub] ShowRows failed: " + e); }
        }

        // The "Your name" alias strip shown above the Host / Join / Back cards on a gamemode's choice screen. It is a
        // normal VerticalLayoutGroup child of the native Container (sized like CreateFormHost's form host, which renders
        // full-width here), placed at the top via SetAsFirstSibling so the group lays it out above the cards with no
        // manual offset math. The name is stored PER GAMEMODE, so each gamemode can show a different name; empty => the
        // player's Steam name is used for that gamemode's session. Bound to the same persisted preference everywhere.
        private static void BuildAliasHeader(Transform container, string gamemodeId)
        {
            _aliasHeader = new GameObject("SH_AliasHeader");
            _aliasHeader.transform.SetParent(container, false);
            var brt = _aliasHeader.AddComponent<RectTransform>();
            brt.anchorMin = new Vector2(0, 1); brt.anchorMax = new Vector2(1, 1); brt.pivot = new Vector2(0.5f, 1);
            brt.sizeDelta = new Vector2(0, AliasHeaderHeight);
            var le = _aliasHeader.AddComponent<LayoutElement>();
            le.minHeight = AliasHeaderHeight; le.preferredHeight = AliasHeaderHeight; le.flexibleWidth = 1;
            _aliasHeader.transform.SetAsFirstSibling();

            var label = UIFactory.Text("label", L10n.T("Your name"), _aliasHeader.transform, Theme.Label, TextAnchor.LowerLeft, FontStyle.Bold);
            label.color = Theme.TextPrimary; label.raycastTarget = false;
            var lrt = label.rectTransform;
            lrt.anchorMin = new Vector2(0, 1); lrt.anchorMax = new Vector2(1, 1); lrt.pivot = new Vector2(0.5f, 1);
            lrt.offsetMin = new Vector2(TextInset, -20); lrt.offsetMax = new Vector2(-TextInset, 0);

            var field = Components.TextInput(_aliasHeader.transform, Config.Preferences.GetAlias(gamemodeId),
                s => Config.Preferences.SetAlias(gamemodeId, s), L10n.T("Shown to other players. Empty = your Steam name."), 24);
            var frt = field.GetComponent<RectTransform>();
            frt.anchorMin = new Vector2(0, 0); frt.anchorMax = new Vector2(1, 1); frt.pivot = new Vector2(0.5f, 0.5f);
            frt.offsetMin = new Vector2(TextInset, 0); frt.offsetMax = new Vector2(-TextInset, -22);
        }

        // Unity builds the Arial dynamic-font atlas the first time a text field renders with it, which is a one-time
        // hitch. The alias field is the first such field in the menu flow, so we request its glyphs up front - during
        // the menu-open clone - to pay that cost there instead of on the first choice screen. Runs once per session.
        private static void PrewarmInputFont()
        {
            if (_fontWarmed) return;
            _fontWarmed = true;
            try
            {
                var arial = Resources.GetBuiltinResource<Font>("Arial.ttf");
                if (arial == null) return;
                const string glyphs = " ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-.'";
                arial.RequestCharactersInTexture(glyphs, Theme.Label);
                arial.RequestCharactersInTexture(glyphs, Theme.Label, FontStyle.Bold);
            }
            catch (Exception e) { Safe.Report("warming the input font (the first text field may hitch once)", e); }
        }

        // One native save-slot card -> one row, reusing the SAME native widgets in their native positions: the name
        // where the save's organisation name is (top), the subtitle where the save's stat row is (bottom grey
        // sub-text), an optional corner badge in the bottom-right "Version" corner, and an optional left icon.
        private static void RepurposeRow(Transform slot, Row row, float slotH)
        {
            // A row nobody can click is information, not an action: it gets no button look.
            bool inert = row.OnClick == null;
            Transform info = slot.Find("Container/Info");
            if (info != null) info.gameObject.SetActive(true);

            // A semi-opaque backing behind the row content so the name/subtitle/corner stay legible over the bright
            // 3D scene, without making the whole panel opaque (the native transparent chrome is kept). Added once per
            // reused native slot, behind everything, and never intercepts the row's click.
            Transform container = slot.Find("Container");
            if (container != null && container.Find("SH_RowBacking") == null)
            {
                var backing = UIFactory.Panel("SH_RowBacking", container, Theme.ScrimRow, fullAnchor: true);
                var bimg = backing.GetComponent<Image>();
                if (bimg != null) { bimg.sprite = Theme.RoundedSprite(); bimg.type = Image.Type.Sliced; bimg.raycastTarget = false; }
                backing.transform.SetAsFirstSibling();
            }
            if (container != null)
            {
                var bimg = container.Find("SH_RowBacking")?.GetComponent<Image>();
                if (bimg != null) bimg.color = inert ? Theme.WithAlpha(Theme.BgDeep, 0.5f) : Theme.ScrimRow;
            }

            var slotRt = slot.GetComponent<RectTransform>();
            if (slotRt != null) slotRt.sizeDelta = new Vector2(slotRt.sizeDelta.x, slotH);
            var le = slot.GetComponent<LayoutElement>();
            if (le == null) le = slot.gameObject.AddComponent<LayoutElement>();
            le.minHeight = slotH;
            le.preferredHeight = slotH;

            float inset = SetIcon(slot, row.Icon) ? TextInsetWithIcon : TextInset;

            Transform orgT = slot.Find("Container/Info/Organisation");
            if (orgT != null)
            {
                CentreRow(orgT, NameOffsetY, inset);
                var tmp = orgT.GetComponent<Il2CppTMPro.TextMeshProUGUI>();
                if (tmp != null)
                {
                    tmp.text = row.Name ?? "";
                    tmp.color = row.Disabled ? Theme.TextDisabled : Theme.TextPrimary;   // explicit both ways so a reused slot resets
                }
            }

            Transform nwT = slot.Find("Container/Info/NetWorth");
            if (nwT != null)
            {
                CentreRow(nwT, DescOffsetY, inset);
                var tmp = nwT.GetComponent<Il2CppTMPro.TextMeshProUGUI>();
                if (tmp != null)
                {
                    tmp.text = string.IsNullOrWhiteSpace(row.Subtitle) ? "" : row.Subtitle.Trim();
                    tmp.color = row.Disabled ? Theme.TextDisabled : Theme.WithAlpha(Theme.TextPrimary, 0.8f);   // brighter over the scene, on the row backing
                    tmp.enableWordWrapping = false;
                    tmp.overflowMode = Il2CppTMPro.TextOverflowModes.Ellipsis;
                }
                HideChild(slot, "Container/Info/NetWorth/Text");
            }

            Transform verT = slot.Find("Container/Info/Version");
            if (verT != null)
            {
                var vtmp = verT.GetComponent<Il2CppTMPro.TextMeshProUGUI>();
                if (vtmp != null)
                {
                    bool has = !string.IsNullOrWhiteSpace(row.Corner);
                    vtmp.text = has ? row.Corner : "";
                    vtmp.color = Theme.TextMuted;   // legible corner badge on the row backing (was the dim native Version colour)
                    verT.gameObject.SetActive(has);
                }
            }

            HideChild(slot, "Container/Info/Created");
            HideChild(slot, "Container/Info/LastPlayed");
            // The native slot number ("1", "2", ...) would show faintly at the row's left edge.
            HideChild(slot, "Container/Index");

            // Export/Import are NOT hidden here - they are not children of a row. See StripSaveSlotChrome, which
            // sweeps the whole panel once the rows are built.

            WireRowButton(slot, "Button", row.OnClick);
            WireRowButton(slot, "Container/Button", row.OnClick);
        }

        // The button's own transition as the prefab shipped it, by instance id, so a reused slot can get it back
        // after it served as an info row.
        private static readonly Dictionary<int, Selectable.Transition> _nativeTransitions = new Dictionary<int, Selectable.Transition>();

        private static void WireRowButton(Transform slot, string path, Action onClick)
        {
            Transform t = slot.Find(path);
            if (t == null) return;
            Button b = t.GetComponent<Button>();
            if (b == null) return;
            NeutralizeClick(b);
            int id = b.GetInstanceID();
            if (!_nativeTransitions.ContainsKey(id)) _nativeTransitions[id] = b.transition;
            // No tint, no hover and no pointer target on a row that does nothing.
            bool inert = onClick == null;
            b.transition = inert ? Selectable.Transition.None : _nativeTransitions[id];
            if (!inert) SoftenRowTint(b, id);
            if (b.targetGraphic != null) b.targetGraphic.raycastTarget = !inert;
            Action cb = onClick;
            b.onClick.AddListener((UnityAction)(() => { try { cb?.Invoke(); } catch (Exception e) { Core.Log?.Warning("[hub] row click failed: " + e.Message); } }));
            b.interactable = cb != null;
        }

        private static readonly Dictionary<int, Color> _nativeNormalTints = new Dictionary<int, Color>();

        // The save-slot prefab tints a hovered or selected row pure white, which suits its own dark labels. The rows
        // carry light labels, so hover and selection lift the row's own colour a little instead.
        private static void SoftenRowTint(Button b, int id)
        {
            try
            {
                if (b.transition != Selectable.Transition.ColorTint) return;
                var cb = b.colors;
                if (!_nativeNormalTints.TryGetValue(id, out Color normal)) _nativeNormalTints[id] = normal = cb.normalColor;
                Color lift, press;
                if (normal.a < 0.05f)
                {
                    // The tint graphic is an overlay that is invisible at rest: a faint white sheet marks the row.
                    lift = new Color(1f, 1f, 1f, 0.10f);
                    press = new Color(1f, 1f, 1f, 0.06f);
                }
                else
                {
                    lift = Color.Lerp(normal, Color.white, 0.18f);
                    lift.a = normal.a;
                    press = Color.Lerp(normal, Color.white, 0.10f);
                    press.a = normal.a;
                }
                cb.highlightedColor = lift;
                cb.selectedColor = lift;
                cb.pressedColor = press;
                b.colors = cb;
            }
            catch (Exception e) { Core.Log?.Warning("[hub] row hover tint stays vanilla white: " + e.Message); }
        }

        // --- selection / launch ---

        private static void OnSelectGamemode(GamemodeDescriptor desc)
        {
            // Multiplayer gamemodes choose whether to apply the policy on the Host form (and gate it on Join), so the
            // policy is NOT forced here - go straight to the mode choice.
            if (desc.AllowsMultiplayer) { ShowModeChoice(desc); return; }

            // Singleplayer with a mod policy: confirm + restart first; after the restart the resolver reports no changes.
            if (desc.Policy != null)
            {
                var plan = Mods.ModPolicyResolver.Resolve(desc);
                if (plan.Blocked || plan.HasChanges) { ShowModCheck(desc, plan); return; }
            }
            LaunchSelected(desc);
        }

        /// <summary>Continue into a gamemode after a mod-policy restart (mods are already in the right state). When a
        /// host payload is present (the restart was triggered from the Host form), host directly with those options.</summary>
        internal static void ContinueGamemode(string id, string hostPayload = "")
        {
            EnsureInit();
            EnsureClone();
            if (_cloneScreen == null) return;
            if (!_cloneScreen.IsOpen) { ShowGamemodeList(); _cloneScreen.Open(); }
            var desc = API.Registered.FirstOrDefault(d => d.Id == id);
            if (desc == null)
            {
                Core.Log?.Warning($"[hub] could not continue into '{id}' after restart (gamemode not registered). The gamemode list (with 'Restore my mods') is shown so you are not stuck.");
                return;
            }
            if (!string.IsNullOrEmpty(hostPayload))
            {
                CloseHubScreen();
                if (!MultiplayerCoordinator.StartHost(desc, DecodeHostIntent(hostPayload))) ShowRefusal(MultiplayerCoordinator.LastRefusal, desc);
                return;
            }
            OnSelectGamemode(desc);
        }

        private static void ShowModCheck(GamemodeDescriptor desc, Mods.ModPlan plan)
        {
            _mpDesc = desc;
            _back = ShowGamemodeList;
            var rows = new List<Row>();

            if (plan.MissingRequired.Count > 0)
                rows.Add(new Row { Name = L10n.T("Missing - install first"), Subtitle = string.Join(", ", plan.MissingRequired) });
            if (plan.ToDisable.Count > 0)
                rows.Add(new Row { Name = $"Paused for this session ({plan.ToDisable.Count})", Subtitle = FriendlyNames(plan.ToDisable) });
            if (plan.ToEnable.Count > 0)
                rows.Add(new Row { Name = $"Enabled for this session ({plan.ToEnable.Count})", Subtitle = string.Join(", ", plan.ToEnable.Select(StripDll)) });

            if (plan.Blocked)
            {
                rows.Add(new Row { Name = L10n.T("Cannot start yet"), Subtitle = L10n.T("Install the missing mods first.") });
            }
            else
            {
                rows.Add(new Row
                {
                    Name = L10n.T("Confirm and launch"),
                    Subtitle = L10n.T("Restarts the game with just these mods."),
                    // Same notice as the host path: the relaunch has to be visibly deliberate, or it reads as a crash.
                    OnClick = () =>
                    {
                        Preferences.RecordLaunch(desc.Id);
                        CommittedRestart.ForHost(() => Mods.ModSwitcher.ApplyPolicyAndRestart(desc, plan),
                            onCancel: () => ShowModCheck(desc, plan));
                    }
                });
            }
            rows.Add(new Row { Name = L10n.T("Cancel"), Subtitle = L10n.T("Back to the gamemode list."), OnClick = ShowGamemodeList });
            ShowRows(L10n.T("Mods for {0}", desc.TName), rows);
        }

        private static string StripDll(string f) =>
            f != null && f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? f.Substring(0, f.Length - 4) : f;

        private static string FriendlyNames(List<string> files)
        {
            var loaded = Mods.ModInventory.Loaded();
            return string.Join(", ", files.Select(f =>
                loaded.FirstOrDefault(m => string.Equals(m.File, f, StringComparison.OrdinalIgnoreCase))?.Name ?? StripDll(f)));
        }

        /// <summary>Launch a gamemode in singleplayer: a MenuSpace overlay, or a World boot for World gamemodes.</summary>
        internal static void LaunchSelected(GamemodeDescriptor desc)
        {
            Preferences.RecordLaunch(desc.Id);
            Preferences.SetLastMode(desc.Id, Preferences.ModeSolo);
            if (desc.Surface == GamemodeSurface.World)
            {
                CloseHubScreen();
                if (!MultiplayerCoordinator.StartWorldSingleplayer(desc)) ShowRefusal(MultiplayerCoordinator.LastRefusal, desc);
            }
            else
            {
                LaunchSingleplayer(desc);
            }
        }

        private static void StartHostConfigured(GamemodeDescriptor desc, HostOptions opts, int policyMode, Mods.ModPlan plan)
        {
            // "Required mods only" + the plan actually changes the set -> build the curated profile and relaunch,
            // carrying the chosen host options across so the post-relaunch continue hosts directly. Else host in place.
            if (policyMode == 1 && plan != null && plan.HasChanges && !plan.Blocked)
            {
                // Don't restart out from under the host - show a 10s "about to restart" prompt (Restart now / Cancel;
                // restarts automatically when the timer runs out). The actual relaunch happens in the fire path below.
                ShowRestartCountdown(desc, plan, opts);
                return;
            }
            Preferences.RecordLaunch(desc.Id);
            Preferences.SetLastMode(desc.Id, Preferences.ModeLobby);
            CloseHubScreen();
            if (!MultiplayerCoordinator.StartHost(desc, opts)) ShowRefusal(MultiplayerCoordinator.LastRefusal, desc);
        }

        // --- restart countdown (Required-mods-only host) ---

        private static void ShowRestartCountdown(GamemodeDescriptor desc, Mods.ModPlan plan, HostOptions opts)
        {
            _rcOnRestart = () =>
            {
                Preferences.RecordLaunch(desc.Id);
                Preferences.SetLastMode(desc.Id, Preferences.ModeLobby);
                Mods.ModSwitcher.ApplyPolicyAndRestart(desc, plan, EncodeHostIntent(opts));
            };
            _rcBack = () => ShowHostConfig(desc);

            if (HubCountdownAsStation())
            {
                _rcInHub = true;
                _rcRemaining = 10f;
                Core.Log?.Msg("[hub] restart countdown runs on the hub page.");
                return;
            }

            var canvas = _clone != null ? _clone.GetComponentInParent<Canvas>() : null;
            Transform root = canvas != null ? canvas.transform : (_clone != null ? _clone.transform : null);
            if (root == null) { var a = _rcOnRestart; _rcOnRestart = null; a(); return; }   // no UI to host the prompt -> just restart

            _rcRemaining = 10f;
            _rcScrim = Components.CountdownDialog(root,
                L10n.T("Restarting to load the required mods"),
                L10n.T("This gamemode runs with only its required mods, so the game has to restart. Your installed mods are left untouched."),
                L10n.T("Restart now"), L10n.T("Cancel"), RestartCountdownFire, RestartCountdownCancel, out _rcLabel);
            if (_rcScrim == null) { var a = _rcOnRestart; _rcOnRestart = null; a(); return; }
            if (_rcLabel != null) _rcLabel.text = L10n.T("Restarting in 10s...");
        }

        private static void RestartCountdownClose()
        {
            if (_rcScrim != null) { Safe.Try("closing the restart prompt", () => UnityEngine.Object.Destroy(_rcScrim)); _rcScrim = null; }
            _rcLabel = null;
            _rcInHub = false;
        }

        /// <summary>
        /// Swap the prompt for the same full-screen notice a joining player gets, then restart a moment later.
        ///
        /// The host used to get nothing here: the prompt vanished and the process relaunched, which from the outside is
        /// indistinguishable from the game crashing. A player who does not know a restart is expected assumes it broke.
        /// The notice carries a Cancel for the moment before the relaunch is handed to the process.
        /// </summary>
        private static void RestartCountdownFire()
        {
            var a = _rcOnRestart;
            var back = _rcBack;
            _rcOnRestart = null;
            _rcBack = null;
            if (a == null) { RestartCountdownClose(); Core.Log?.Warning("[hub] restart countdown fired with no restart action."); return; }
            // The prompt stays up and says "Restarting..." until the process quits: one overlay for one restart, and the
            // screen never goes blank in a way that looks like a crash. The relaunch runs a frame later so that text is drawn.
            if (_rcLabel != null) Safe.Try("updating the restart prompt", () => _rcLabel.text = "Restarting...");
            _rcFire = a;
            _rcFireBack = back;
            _rcFireFrames = 2;
        }

        private static Action _rcFire;
        private static Action _rcFireBack;
        private static int _rcFireFrames;

        private static void RestartCountdownCancel() { _rcOnRestart = null; _rcBack = null; _rcFire = null; RestartCountdownClose(); }   // stay on the host form

        private static void TickRestartCountdown()
        {
            if (_rcFire != null && --_rcFireFrames <= 0)
            {
                var fire = _rcFire; var back = _rcFireBack;
                _rcFire = null; _rcFireBack = null;
                try { fire(); }
                catch (Exception e) { Core.Log?.Error("[hub] the restart failed: " + e); }
                // The relaunch is synchronous: in flight means the process is quitting and "Restarting..." stays up.
                // Otherwise it did not start, and the host gets the form back.
                if (!Mods.ModSwitcher.RelaunchInFlight)
                {
                    RestartCountdownClose();
                    Core.Log?.Warning("[hub] the restart did not start; back to the host form.");
                    back?.Invoke();
                }
                return;
            }
            if (_rcFire != null) return;   // "Restarting..." is showing; the countdown is over
            if (_rcScrim == null && !_rcInHub) return;
            _rcRemaining -= Time.unscaledDeltaTime;
            int secs = Mathf.Max(0, Mathf.CeilToInt(_rcRemaining));
            if (_rcLabel != null) Safe.Try("updating the restart countdown", () => _rcLabel.text = secs > 0 ? $"Restarting in {secs}s..." : "Restarting...");
            if (_rcRemaining <= 0f) RestartCountdownFire();
        }

        // Encode/decode the host's chosen lobby options so they survive a mod-policy relaunch (the relaunch is local,
        // so the raw password is fine here). Nesting is safe: ConfigCodec escapes the already-encoded ConfigBlob.
        // Everything the host chose on the form has to survive the "Required mods only" restart - the lobby is only
        // created afterwards. A dropped field is not cosmetic: without the name the lobby falls back to the host's
        // persona name everywhere (browser card, website listing), and without the label the chosen preset is lost.
        private static string EncodeHostIntent(HostOptions o) => ConfigCodec.Encode(new[]
        {
            new KeyValuePair<string, string>("max", o.MaxPlayers.ToString()),
            new KeyValuePair<string, string>("vis", o.Visibility == LobbyVisibility.Private ? "1" : "0"),
            new KeyValuePair<string, string>("pw", o.Password ?? ""),
            new KeyValuePair<string, string>("cfg", o.ConfigBlob ?? ""),
            new KeyValuePair<string, string>("name", o.LobbyName ?? ""),
            new KeyValuePair<string, string>("mode", o.ModeLabel ?? ""),
            new KeyValuePair<string, string>("dc", o.DiscordCode ?? "")
        });

        private static HostOptions DecodeHostIntent(string s)
        {
            var m = ConfigCodec.Decode(s);
            int.TryParse(m.TryGetValue("max", out var mx) ? mx : "4", out int max);
            return new HostOptions
            {
                MaxPlayers = Math.Max(2, max),
                Visibility = (m.TryGetValue("vis", out var v) && v == "1") ? LobbyVisibility.Private : LobbyVisibility.Public,
                Password = m.TryGetValue("pw", out var pw) && pw.Length > 0 ? pw : null,
                ConfigBlob = m.TryGetValue("cfg", out var c) && c.Length > 0 ? c : null,
                LobbyName = m.TryGetValue("name", out var n) && n.Length > 0 ? n : null,
                ModeLabel = m.TryGetValue("mode", out var md) && md.Length > 0 ? md : null,
                DiscordCode = m.TryGetValue("dc", out var dc) && DiscordInvite.IsCode(dc) ? dc : null
            };
        }

        private static void StartJoin(GamemodeDescriptor desc, LobbyRow row)
        {
            // A locked lobby: prompt for the password and verify it (client-side hash compare against the lobby's
            // advertised hash - a casual gate, not strong) before joining. Open lobbies join straight away.
            if (row != null && row.HasPassword && !string.IsNullOrEmpty(row.PwHash))
            {
                var canvas = _clone != null ? _clone.GetComponentInParent<Canvas>() : null;
                Transform root = canvas != null ? canvas.transform : (_clone != null ? _clone.transform : null);
                if (root != null)
                {
                    Components.PromptDialog(root, L10n.T("Password required"),
                        (string.IsNullOrEmpty(row.HostName) ? L10n.T("Enter the password for this lobby.") : L10n.T("Enter the password for {0}'s lobby.", row.HostName)),
                        "password", L10n.T("Join"),
                        entered => string.Equals(LobbyCoordinator.HashPassword(entered ?? ""), row.PwHash, StringComparison.Ordinal)
                                   ? JoinAndAccept(desc, row)
                                   : "Incorrect password.");
                    return;
                }
            }
            JoinNow(desc, row);
        }

        // PromptDialog success path: start the join and return null so the dialog closes.
        private static string JoinAndAccept(GamemodeDescriptor desc, LobbyRow row) { JoinNow(desc, row); return null; }

        private static void JoinNow(GamemodeDescriptor desc, LobbyRow row)
        {
            // Compare our mod set against the host's first. A host running "required mods only" curates its set for
            // a reason, and a joiner arriving with everything else still loaded silently undoes that - see
            // BeginModCheckedJoin. It hands control back through JoinDirect once the player has decided.
            if (BeginModCheckedJoin(desc, row, () => JoinDirect(desc, row))) return;
            JoinDirect(desc, row);
        }

        private static void JoinDirect(GamemodeDescriptor desc, LobbyRow row)
        {
            Preferences.RecordLaunch(desc.Id);
            Preferences.SetLastMode(desc.Id, Preferences.ModeLobby);
            CloseHubScreen();
            if (!MultiplayerCoordinator.StartJoin(desc, row)) ShowRefusal(MultiplayerCoordinator.LastRefusal, desc);
        }

        /// <summary>Close the gamemode screen without reopening the home menu (used when a session is launching).</summary>
        internal static void CloseHubScreen()
        {
            _closedForLaunch = true;
            if (_cloneScreen != null) _cloneScreen.Close();
        }

        /// <summary>Reopen the gamemode list after a session that did NOT reload the scene (MenuSpace multiplayer).</summary>
        /// <summary>A start call that refused before anything happened: the hub was already closed for the launch, so
        /// put it back and say why.</summary>
        internal static void ShowRefusal(string why, GamemodeDescriptor desc = null)
        {
            if (desc != null) MultiplayerCoordinator.NoteReturnGamemode(desc.Id);
            string text = string.IsNullOrEmpty(why) ? L10n.T("The lobby could not start.") : why;
            Core.Log?.Warning("[hub] session start refused: " + text);
            RejoinNotice.Hide();
            bool onPage = HubFlowRefused(text);   // before the reopen, which would drop a flow that never launched
            ReopenAfterSession();
            if (onPage) return;
            try { DooDesch.UI.Toast.Init(DialogRootStatic()); DooDesch.UI.Toast.Show(text, DooDesch.UI.Severity.Warning); }
            catch (Exception e) { Core.Log?.Warning("[hub] could not show the refusal toast: " + e.Message); }
        }

        internal static void ReopenAfterSession()
        {
            try
            {
                EnsureClone();
                ShowReturnPage(MultiplayerCoordinator.TakeReturnGamemode());
                if (_cloneScreen != null) _cloneScreen.Open();
            }
            catch (Exception e) { Core.Log?.Warning("[hub] reopen failed: " + e.Message); }
        }

        /// <summary>The hub after a session that reloaded the menu scene (World gamemodes, vanilla co-op).</summary>
        internal static void OpenScreenAfterSession()
        {
            if (Preferences.HubFolded)
            {
                MultiplayerCoordinator.TakeReturnGamemode();
                Core.Log?.Msg("[hub3] back from a session: the hub stays folded away.");
                return;
            }
            OpenScreen();
            if (_cloneScreen != null && _cloneScreen.IsOpen) ShowReturnPage(MultiplayerCoordinator.TakeReturnGamemode());
        }

        // After a session: that gamemode's mode choice, so a rematch is one click. The list for a singleplayer-only
        // gamemode (its row already starts it), a vanilla session or a gamemode that is gone.
        private static void ShowReturnPage(string gamemodeId)
        {
            var desc = string.IsNullOrEmpty(gamemodeId) ? null : API.Registered.FirstOrDefault(d => d.Id == gamemodeId);
            if (desc != null && desc.AllowsMultiplayer)
            {
                Core.Log?.Msg($"[hub] back from '{desc.Id}'; showing its page.");
                ShowModeChoice(desc);
                return;
            }
            if (!string.IsNullOrEmpty(gamemodeId) && desc == null) Core.Log?.Msg($"[hub] '{gamemodeId}' is no longer registered; showing the list.");
            ShowGamemodeList();
        }

        private static void LaunchSingleplayer(GamemodeDescriptor desc)
        {
            if (desc.OnLaunchSingleplayer == null)
            {
                Core.Log?.Warning($"Gamemode '{desc.Id}' has no singleplayer launch callback.");
                return;
            }
            _activeCtx = new LaunchContext { Descriptor = desc, IsHost = null, LobbyId = 0 };
            CloseHubScreen();
            Core.Log?.Msg($"Launching gamemode '{desc.DisplayName}' (singleplayer).");
            try { desc.OnLaunchSingleplayer(_activeCtx); SessionEvents.RaiseStarted(_activeCtx); }
            catch (Exception e)
            {
                Core.Log?.Error($"Gamemode '{desc.Id}' launch threw: {e}");
                OnReturn(_activeCtx);
            }
        }

        private static void OnReturn(LaunchContext ctx)
        {
            SessionEvents.Exit(ctx);   // OnExitToHub once per session, then SessionEnded

            EnsureClone();
            ShowReturnPage(ctx?.Descriptor?.Id);
            if (_cloneScreen != null) _cloneScreen.Open();
            _activeCtx = null;
        }

        // --- helpers ---

        private static string SupportBadge(GamemodeSupport s)
        {
            switch (s)
            {
                case GamemodeSupport.Multiplayer: return L10n.T("Multiplayer");
                case GamemodeSupport.Hybrid: return "SP + MP";
                default: return L10n.T("Singleplayer");
            }
        }

        /// <summary>Resolve a row icon from the descriptor (wrapping IconTex into a Sprite once, cached on the descriptor).</summary>
        private static Sprite IconOf(GamemodeDescriptor desc)
        {
            IconResources.Fill(desc);   // an embedded IconResource becomes IconTex, once per descriptor
            if (desc.Icon != null) return desc.Icon;
            if (desc.IconTex != null)
            {
                try
                {
                    desc.Icon = Sprite.Create(desc.IconTex, new Rect(0, 0, desc.IconTex.width, desc.IconTex.height), new Vector2(0.5f, 0.5f));
                    return desc.Icon;
                }
                catch (Exception e) { Safe.Report("building a gamemode icon", e); }
            }
            return null;
        }

        /// <summary>Show/hide a left-aligned icon image on the row. Returns true when an icon is shown.</summary>
        private static bool SetIcon(Transform slot, Sprite sprite)
        {
            Transform info = slot.Find("Container/Info");
            Transform parent = info != null ? info : slot;
            Transform iconT = parent.Find("SH_Icon");
            if (sprite == null)
            {
                if (iconT != null) iconT.gameObject.SetActive(false);
                return false;
            }
            Image img;
            if (iconT == null)
            {
                var go = new GameObject("SH_Icon");
                go.transform.SetParent(parent, false);
                img = go.AddComponent<Image>();
                var rt = go.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0f, 0.5f);
                rt.anchorMax = new Vector2(0f, 0.5f);
                rt.pivot = new Vector2(0f, 0.5f);
                rt.sizeDelta = new Vector2(56f, 56f);
                rt.anchoredPosition = new Vector2(28f, 0f);
            }
            else
            {
                img = iconT.GetComponent<Image>();
                iconT.gameObject.SetActive(true);
            }
            if (img != null) { img.sprite = sprite; img.preserveAspect = true; }
            return true;
        }

        private static void SetTmp(Transform root, string path, string text)
        {
            Transform t = root.Find(path);
            if (t == null) return;
            var tmp = t.GetComponent<Il2CppTMPro.TextMeshProUGUI>();
            if (tmp != null) tmp.text = text;
        }

        private static void HideChild(Transform root, string path)
        {
            Transform t = root.Find(path);
            if (t != null) { t.gameObject.SetActive(false); return; }

            // The path is the vanilla save-slot hierarchy, which this screen only borrows - so a game update that
            // moves an element makes the exact-path lookup miss and the element reappears, with nothing to say it
            // failed. Fall back to the leaf name anywhere under the row, which survives being reparented.
            string leaf = path;
            int slash = leaf.LastIndexOf('/');
            if (slash >= 0 && slash < leaf.Length - 1) leaf = leaf.Substring(slash + 1);
            HideDescendantsNamed(root, leaf);
        }

        /// <summary>
        /// Take the game's save-slot furniture off this screen, panel-wide.
        ///
        /// Export and Import belong to save slots; the hub only borrows that prefab, and there is nothing here to write
        /// to a zip. Three attempts missed them and each failure taught something:
        ///   - an exact path under a row: matched nothing,
        ///   - the leaf name under a row: they are not named "Export"/"Import",
        ///   - their components under a row: they are not children of a row at all.
        /// The evidence for the last one was that the type-based search threw nothing and still changed nothing. So the
        /// search runs over the WHOLE panel, and it counts what it hid - a silent zero is what let this ship twice.
        /// </summary>
        private static void StripSaveSlotChrome()
        {
            if (_clone == null) return;
            int n = HideComponentInChildren<Il2CppScheduleOne.UI.MainMenu.SaveExportButton>(_clone.transform)
                  + HideComponentInChildren<Il2CppScheduleOne.UI.MainMenu.SaveImportButton>(_clone.transform);
            if (n > 0) Core.Log?.Msg($"[hub] hid {n} save-slot export/import control(s) on the panel.");
        }

        /// <summary>
        /// Frames left to keep re-hiding the save-slot controls after a screen is built.
        ///
        /// One sweep is not enough, and the shape of the bug says why: the buttons were visible on the FIRST visit to
        /// the gamemode list and gone on every later one. The native screen switches them back on as part of opening -
        /// which happens after our rows are laid out - and that only runs once per open. So the sweep has to outlive the
        /// build by a few frames rather than fire in the middle of it.
        ///
        /// A short window instead of a permanent per-frame sweep: GetComponentsInChildren allocates across the interop
        /// boundary, and paying that every frame for the whole time a menu is open buys nothing after the screen has
        /// settled.
        /// </summary>
        private static int _chromeSweepFrames;

        /// <summary>
        /// Hide every descendant carrying this component, including inactive ones. Returns how many were switched off,
        /// so a caller can tell "nothing to do" from "looked in the wrong place".</summary>
        ///
        /// Identity by type is what makes this stick where a path or a name did not: the component travels with the
        /// object however the prefab is reorganised. Whole GameObjects are switched off rather than the components
        /// themselves, because a disabled script leaves its button and label sitting there, visible and dead.
        /// </summary>
        private static int HideComponentInChildren<T>(Transform root) where T : Component
        {
            if (root == null) return 0;
            int n = 0;
            try
            {
                var found = root.GetComponentsInChildren<T>(true);
                if (found == null) return 0;
                for (int i = 0; i < found.Length; i++)
                {
                    var c = found[i];
                    if (c == null || c.gameObject == null) continue;
                    // Count what CHANGED, not what was found. Counting finds made the sweep report its ten controls on
                    // every frame of its window, and the caller logs a non-zero count - thirty identical lines per
                    // screen open. A repeat sweep that changes nothing is now silent, and a line still appears if the
                    // native screen really did switch them back on.
                    if (!c.gameObject.activeSelf) continue;
                    c.gameObject.SetActive(false);
                    n++;
                }
            }
            catch (Exception e) { Core.Log?.Warning($"[hub] could not hide {typeof(T).Name}: {e.Message}"); }
            return n;
        }

        /// <summary>Hide every descendant with this exact name. Used as the fallback above, so a decoration the
        /// screen does not own cannot come back just because the game moved it.</summary>
        private static void HideDescendantsNamed(Transform root, string name)
        {
            if (root == null || string.IsNullOrEmpty(name)) return;
            for (int i = 0; i < root.childCount; i++)
            {
                var c = root.GetChild(i);
                if (c == null) continue;
                if (string.Equals(c.name, name, StringComparison.Ordinal)) { c.gameObject.SetActive(false); continue; }
                HideDescendantsNamed(c, name);
            }
        }

        private static void CentreRow(Transform t, float dy, float inset)
        {
            var rt = t.GetComponent<RectTransform>();
            if (rt == null) return;
            rt.anchorMin = new Vector2(0f, 0.5f);
            rt.anchorMax = new Vector2(1f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(inset, dy);
            rt.sizeDelta = new Vector2(-(inset + 30f), 25f);
        }

        private static void NeutralizeClick(Button btn)
        {
            try
            {
                btn.onClick.RemoveAllListeners();
                int n = btn.onClick.GetPersistentEventCount();
                for (int i = 0; i < n; i++)
                    btn.onClick.SetPersistentListenerState(i, UnityEventCallState.Off);
            }
            catch (Exception e) { Core.Log?.Warning("[hub] neutralize click failed: " + e.Message); }
        }
    }
}
