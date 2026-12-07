using DooDesch.Localization;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MelonLoader;
using SideHustle.Multiplayer;

namespace SideHustle.Config
{
    /// <summary>
    /// MelonPreferences wrapper. The category id is prefixed with the mod name ("SideHustle_...") so it is
    /// auto-detected by the "Mod Manager &amp; Phone App" settings UI. Besides the visibility toggle it
    /// remembers the recently launched gamemodes so the hub can surface them first.
    /// </summary>
    internal static class Preferences
    {
        // Internal: ModSwitcher injects the pending-session tokens into a profile's CLONED cfg under this
        // section id (text-level merge), so the live cfg never carries them.
        internal const string CategoryId = "SideHustle_01_Main";
        private const int RecentMax = 10;

        // Delimiters for the per-gamemode alias map (see GetAlias/SetAlias). Both are stripped from aliases on set,
        // and neither occurs in a gamemode id, so a single-line "id=alias|id2=alias2" value is unambiguous.
        private const char AliasRecordSep = '|';
        private const char AliasPairSep = '=';

        private static MelonPreferences_Category _category;
        private static MelonPreferences_Entry<bool> _enabled;
        private static MelonPreferences_Entry<bool> _showUninstalled;
        private static MelonPreferences_Entry<bool> _askHostOnContinue;
        private static MelonPreferences_Entry<int> _hubSizePercent;
        private static MelonPreferences_Entry<bool> _hubFolded;
        private static MelonPreferences_Entry<string> _recent;
        private static MelonPreferences_Entry<string> _modNameMap;
        private static MelonPreferences_Entry<string> _pendingContinue;
        private static MelonPreferences_Entry<string> _restoreOps;
        private static MelonPreferences_Entry<string> _activeAltBase;
        private static MelonPreferences_Entry<string> _activeGamemodeId;
        private static MelonPreferences_Entry<string> _pendingHostOptions;
        private static MelonPreferences_Entry<string> _pendingVanillaJoin;
        private static MelonPreferences_Entry<string> _pendingGamemodeJoin;
        private static MelonPreferences_Entry<string> _aliases;
        private static MelonPreferences_Entry<string> _lastSessionError;
        private static MelonPreferences_Entry<bool> _acceptStrangerMessages;
        private static MelonPreferences_Entry<bool> _sharePlayCounts;
        private static MelonPreferences_Entry<bool> _menuPanel;
        private static MelonPreferences_Entry<bool> _joinChatPanel;
        private static MelonPreferences_Entry<string> _hostConfigs;
        private static MelonPreferences_Entry<string> _lastModes;
        private static MelonPreferences_Entry<bool> _browserHideFull;
        private static MelonPreferences_Entry<bool> _browserHideLocked;
        private static MelonPreferences_Entry<bool> _browserHideOtherVersion;
        private static MelonPreferences_Entry<bool> _browserSortByName;

        internal static void Initialize()
        {
            if (_category != null) return;

            _category = MelonPreferences.CreateCategory(CategoryId, L10n.T("Side Hustle (Gamemode Hub)"));

            _enabled = _category.CreateEntry("Enabled", true, L10n.T("Show the Side Hustle menu entry"),
                L10n.T("When ON, Side Hustle adds its entry to the main menu and lists installed gamemodes. Turn OFF to hide it without uninstalling. Requires returning to the main menu to take effect."));

            _showUninstalled = _category.CreateEntry("ShowUninstalledGamemodes", true, L10n.T("Show gamemodes you don't have"),
                L10n.T("When ON, the Side Hustle menu also lists gamemodes you do not have: released DooDesch gamemodes and any with live public lobbies, most played first. Turn OFF to show only installed gamemodes."));

            _askHostOnContinue = _category.CreateEntry("AskHostOnContinue", true, L10n.T("Ask to host publicly on Continue"),
                L10n.T("When ON, clicking Continue or a save slot asks whether to open it as a public Side Hustle lobby. Turn OFF to always just play the save."));

            _hubSizePercent = _category.CreateEntry("HubSizePercent", 100, L10n.T("Hub size (percent)"),
                L10n.T("How large the Side Hustle hub draws in the main menu: 100, 90 or 80. Text and buttons scale with it."));
            _hubFolded = _category.CreateEntry("HubFolded", false, L10n.T("Hub folded away"),
                L10n.T("When ON, the main menu starts with the hub folded away. The grip on the right screen edge sets this."));

            _acceptStrangerMessages = _category.CreateEntry("AcceptStrangerMessages", true,
                L10n.T("Let strangers message you"),
                L10n.T("When ON, anyone looking at your published lobby can send you a short message, and it appears in the Lobby app on your phone. Turn OFF to refuse them silently."));

            _sharePlayCounts = _category.CreateEntry("SharePlayCounts", true, L10n.T("Share play counts"),
                L10n.T("When ON, starting a gamemode as host or solo tells the Side Hustle server which gamemode it was. Nothing else is sent: no Steam id, no name. The counts order the gamemodes you do not have yet."));

            _menuPanel = _category.CreateEntry("MenuStatePanel", true, L10n.T("Show the info column in the main menu"),
                L10n.T("When ON, a column down the right of the main menu says which mod set the game booted with, how many published sessions are taking players right now, and whether anyone messaged you. Needs Sideload 1.13.0 or newer; older versions simply show nothing."));

            _joinChatPanel = _category.CreateEntry("JoinChatPanel", true, L10n.T("Show the chat column while joining"),
                L10n.T("When ON, the screens you pass through while joining a session carry a chat column on the right, so you can ask the host about a mod you cannot download and read their answer. Only appears when that host allows messages. Needs Sideload 1.13.0 or newer."));

            _recent = _category.CreateEntry("RecentlyPlayed", "", L10n.T("Recently played gamemodes"),
                L10n.T("Internal: a list of recently launched gamemode ids so the hub can list them first. Managed automatically."));

            _modNameMap = _category.CreateEntry("ModNameMap", "", L10n.T("Mod name map (internal)"),
                L10n.T("Internal: a mod name to DLL file map so the mod-policy feature can resolve disabled mods. Managed automatically."));
            _pendingContinue = _category.CreateEntry("PendingContinue", "", L10n.T("Pending gamemode (internal)"),
                L10n.T("Internal: a gamemode id to auto-continue into after a mod-policy restart. Managed automatically."));
            _restoreOps = _category.CreateEntry("RestoreModOps", "", L10n.T("Restore mod ops (legacy, internal)"),
                L10n.T("Internal: legacy field from an older mod-policy mechanism. No longer used; cleared automatically."));
            _activeAltBase = _category.CreateEntry("ActiveAltBase", "", L10n.T("Active gamemode profile (internal)"),
                L10n.T("Internal: the temporary profile folder a mod-policy gamemode is running from, so it can be cleaned up. Managed automatically."));
            _activeGamemodeId = _category.CreateEntry("ActiveGamemodeId", "", L10n.T("Active gamemode (internal)"),
                L10n.T("Internal: the id of the gamemode whose profile is currently running, so the main menu can offer it directly. Managed automatically."));
            _pendingHostOptions = _category.CreateEntry("PendingHostOptions", "", L10n.T("Pending host options (internal)"),
                L10n.T("Internal: the host's chosen lobby options to apply after a mod-policy restart, so it hosts directly. Managed automatically."));
            _pendingVanillaJoin = _category.CreateEntry("PendingVanillaJoin", "", L10n.T("Pending vanilla join (internal)"),
                L10n.T("Internal: the lobby to auto-rejoin after a mod-sync restart (only ever present in a profile's cloned config). Managed automatically."));
            _pendingGamemodeJoin = _category.CreateEntry("PendingGamemodeJoin", "", L10n.T("Pending gamemode join (internal)"),
                L10n.T("Internal: the gamemode lobby to join after installing that gamemode's mods (only ever present in a profile's cloned config). Managed automatically."));

            _lastSessionError = _category.CreateEntry("LastSessionError", "", L10n.T("Last session error (internal)"),
                L10n.T("Internal: why the last session ended badly, shown once in the menu and cleared when acknowledged. Persisted because half the ways a session dies end in a restart. Managed automatically."));

            _hostConfigs = _category.CreateEntry("HostConfigs", "", L10n.T("Remembered host settings (internal)"),
                L10n.T("Internal: the player count, visibility, lobby name and mod requirement last used for each gamemode and for vanilla co-op, so the host form starts filled in. Passwords are never stored. Managed automatically."));
            _lastModes = _category.CreateEntry("LastModes", "", L10n.T("Last chosen mode per gamemode (internal)"),
                L10n.T("Internal: whether each gamemode was last played solo or in a lobby, so a solo player starts it with one click. Managed automatically."));

            _browserHideFull = _category.CreateEntry("BrowserHideFull", false, L10n.T("Lobby browser: hide full lobbies"),
                L10n.T("Internal: the lobby browser's Hide full switch. Managed automatically."));
            _browserHideLocked = _category.CreateEntry("BrowserHideLocked", false, L10n.T("Lobby browser: hide locked lobbies"),
                L10n.T("Internal: the lobby browser's Hide locked switch. Managed automatically."));
            _browserHideOtherVersion = _category.CreateEntry("BrowserHideOtherVersion", false, L10n.T("Lobby browser: hide other game versions"),
                L10n.T("Internal: the lobby browser's Hide other game version switch. Managed automatically."));
            _browserSortByName = _category.CreateEntry("BrowserSortByName", false, L10n.T("Lobby browser: sort by name"),
                L10n.T("Internal: the lobby browser's sort order (off = most players first). Managed automatically."));

            _aliases = _category.CreateEntry("Aliases", "", L10n.T("Display names (internal)"),
                L10n.T("Internal: your chosen display name for each gamemode, shown to other players instead of your Steam name during that gamemode's session. Set it on the gamemode's Host/Join screen. Managed automatically."));
        }

        internal static bool Enabled => _enabled?.Value ?? true;

        /// <summary>Whether the menu also lists not-installed gamemodes that currently have live public lobbies.</summary>
        internal static bool ShowUninstalledGamemodes
        {
            get => _showUninstalled?.Value ?? true;
            set { if (_showUninstalled != null) _showUninstalled.Value = value; }
        }

        /// <summary>Whether clicking Continue / a save slot prompts to host it as a public Side Hustle lobby.</summary>
        internal static bool AskHostOnContinue
        {
            get => _askHostOnContinue?.Value ?? true;
            set { if (_askHostOnContinue != null) _askHostOnContinue.Value = value; }
        }

        /// <summary>How large the hub page draws, in percent of the room it has in the main menu.</summary>
        internal static int HubSizePercent
        {
            get => _hubSizePercent?.Value ?? 100;
            set { if (_hubSizePercent != null) _hubSizePercent.Value = value; }
        }

        /// <summary>Whether the player folded the hub away, so the next menu starts without it.</summary>
        internal static bool HubFolded
        {
            get => _hubFolded?.Value ?? false;
            set { if (_hubFolded != null) _hubFolded.Value = value; }
        }

        /// <summary>Whether a stranger who cannot join this host's lobby may send them a short message. The one
        /// switch that turns the whole relay off - a host who does not want to be reached should not have to mute
        /// people one at a time.</summary>
        /// <summary>Whether a started gamemode is reported to the play counter.</summary>
        internal static bool SharePlayCounts
        {
            get => _sharePlayCounts?.Value ?? true;
            set { if (_sharePlayCounts != null) _sharePlayCounts.Value = value; }
        }

        internal static bool AcceptStrangerMessages
        {
            get => _acceptStrangerMessages?.Value ?? true;
            set { if (_acceptStrangerMessages != null) _acceptStrangerMessages.Value = value; }
        }

        /// <summary>Whether the main menu carries the Side Hustle state column. Only the player's own switch writes
        /// it: an older Sideload is a condition that can change under a config value that cannot, so the state
        /// panel decides on its own whether it can draw and leaves this alone.</summary>
        internal static bool MenuPanel
        {
            get => _menuPanel?.Value ?? true;
            set { if (_menuPanel != null) _menuPanel.Value = value; }
        }

        /// <summary>Whether the join screens carry the ask-the-host chat column.</summary>
        internal static bool JoinChatPanel
        {
            get => _joinChatPanel?.Value ?? true;
            set { if (_joinChatPanel != null) _joinChatPanel.Value = value; }
        }

        /// <summary>Your chosen display name for a given gamemode ("" = use the real Steam persona name). Stored
        /// per-gamemode so you can appear under a different name in each. Applied to the in-game player name for the
        /// duration of that gamemode's session.</summary>
        internal static string GetAlias(string gamemodeId)
        {
            if (string.IsNullOrEmpty(gamemodeId)) return "";
            return DecodeAliases().TryGetValue(gamemodeId, out var v) ? v : "";
        }

        /// <summary>Set (or clear, when blank) the display name for one gamemode. Trimmed, capped at 24 chars, and
        /// stripped of the map delimiters and newlines; persisted immediately.</summary>
        internal static void SetAlias(string gamemodeId, string name)
        {
            if (_aliases == null || string.IsNullOrEmpty(gamemodeId)) return;
            var v = (name ?? "").Trim();
            if (v.Length > 24) v = v.Substring(0, 24);
            v = v.Replace(AliasRecordSep, ' ').Replace(AliasPairSep, ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();
            var map = DecodeAliases();
            if (string.IsNullOrEmpty(v)) map.Remove(gamemodeId); else map[gamemodeId] = v;
            var sb = new StringBuilder();
            foreach (var kv in map)
            {
                if (string.IsNullOrEmpty(kv.Key) || string.IsNullOrEmpty(kv.Value)) continue;
                if (sb.Length > 0) sb.Append(AliasRecordSep);
                sb.Append(kv.Key).Append(AliasPairSep).Append(kv.Value);
            }
            _aliases.Value = sb.ToString();
        }

        // gamemodeId -> alias, encoded on one line as "id=alias|id2=alias2". Both delimiters are stripped from
        // aliases on set and neither occurs in a gamemode id, so the split back is unambiguous and stays single-line.
        private static Dictionary<string, string> DecodeAliases()
        {
            var map = new Dictionary<string, string>();
            var raw = _aliases?.Value;
            if (string.IsNullOrEmpty(raw)) return map;
            foreach (var rec in raw.Split(AliasRecordSep))
            {
                if (string.IsNullOrEmpty(rec)) continue;
                int i = rec.IndexOf(AliasPairSep);
                if (i <= 0) continue;
                map[rec.Substring(0, i)] = rec.Substring(i + 1);
            }
            return map;
        }

        // Only the tokens a relaunch must find on the other side still flush at once. Everything else is set on the
        // entry alone and MelonLoader writes it at shutdown: a Save fires every mod's preference listeners, and a
        // player toggling a switch should not run them.
        private static void Save()
        {
            try { MelonPreferences.Save(); }
            catch (System.Exception e) { Core.Log?.Warning("[prefs] could not write the preferences: " + e.Message); }
        }

        /// <summary>Mod name -> DLL file map (delimited), used by the mod policy to resolve disabled mods.</summary>
        internal static string ModNameMap
        {
            get => _modNameMap?.Value ?? "";
            set { if (_modNameMap != null) { _modNameMap.Value = value ?? ""; Save(); } }
        }

        /// <summary>A gamemode id to auto-continue into after a mod-policy restart ("" = none).</summary>
        internal static string PendingContinue
        {
            get => _pendingContinue?.Value ?? "";
            set { if (_pendingContinue != null) { _pendingContinue.Value = value ?? ""; Save(); } }
        }

        /// <summary>Legacy field from the older rename-based mechanism; retained only so it can be cleared on upgrade.</summary>
        internal static string RestoreModOps
        {
            get => _restoreOps?.Value ?? "";
            set { if (_restoreOps != null) { _restoreOps.Value = value ?? ""; Save(); } }
        }

        /// <summary>The temporary profile folder a mod-policy gamemode is running from ("" = no policy session active).</summary>
        internal static string ActiveAltBase
        {
            get => _activeAltBase?.Value ?? "";
            set { if (_activeAltBase != null) { _activeAltBase.Value = value ?? ""; Save(); } }
        }

        /// <summary>The id of the gamemode whose profile is currently running ("" = no policy session active). Unlike
        /// <see cref="PendingContinue"/> this is durable for the whole session, so the main menu can offer the gamemode
        /// directly even after the auto-continue has already fired (or the player has returned from a session).</summary>
        internal static string ActiveGamemodeId
        {
            get => _activeGamemodeId?.Value ?? "";
            set { if (_activeGamemodeId != null) { _activeGamemodeId.Value = value ?? ""; Save(); } }
        }

        /// <summary>Encoded host options to apply after a mod-policy restart so the gamemode hosts directly ("" = none).</summary>
        internal static string PendingHostOptions
        {
            get => _pendingHostOptions?.Value ?? "";
            set { if (_pendingHostOptions != null) { _pendingHostOptions.Value = value ?? ""; Save(); } }
        }

        internal static string PendingVanillaJoin
        {
            get => _pendingVanillaJoin?.Value ?? "";
            set { if (_pendingVanillaJoin != null) { _pendingVanillaJoin.Value = value ?? ""; Save(); } }
        }

        /// <summary>The gamemode lobby to join once its mods are installed ("" = none): encoded lobby + gamemode id +
        /// manifest hash, written into the session profile's cloned config before the restart.</summary>
        internal static string PendingGamemodeJoin
        {
            get => _pendingGamemodeJoin?.Value ?? "";
            set { if (_pendingGamemodeJoin != null) { _pendingGamemodeJoin.Value = value ?? ""; Save(); } }
        }

        /// <summary>Why the last session ended badly ("" = nothing to report). Survives the restarts that several
        /// abort paths trigger, so the explanation still reaches the player on the other side of one.</summary>
        internal static string LastSessionError
        {
            get => _lastSessionError?.Value ?? "";
            set { if (_lastSessionError != null) { _lastSessionError.Value = value ?? ""; Save(); } }
        }

        /// <summary>The ids of recently launched gamemodes, most recent first.</summary>
        internal static List<string> RecentlyPlayed
        {
            get
            {
                string raw = _recent?.Value;
                if (string.IsNullOrEmpty(raw)) return new List<string>();
                return raw.Split(',').Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            }
        }

        /// <summary>Record that a gamemode was just launched (moves it to the front of the recent list).</summary>
        internal static void RecordLaunch(string id)
        {
            if (_recent == null || string.IsNullOrWhiteSpace(id)) return;
            var list = RecentlyPlayed;
            list.RemoveAll(s => s == id);
            list.Insert(0, id);
            if (list.Count > RecentMax) list = list.Take(RecentMax).ToList();
            _recent.Value = string.Join(",", list);
        }

        // --- the gate (read by SideHustle.Boot before any mod loads, so changes apply on the next start) ---

        private const string GateDeferId = "DeferModsUntilLobby";
        private const string GateKeepId = "AlwaysLoadMods";

        private static MelonPreferences_Entry<T> GateEntry<T>(string id)
        {
            try { return _category?.GetEntry<T>(id); }
            catch (System.Exception e)
            {
                Core.Log?.Warning($"[prefs] gate entry '{id}' unreadable: {e.Message}");
                return null;
            }
        }

        /// <summary>Whether mods wait for a lobby instead of loading at startup. The entry is created by the boot
        /// plugin; null here means it has not run, which reads as off.</summary>
        internal static bool DeferModsUntilLobby
        {
            get => GateEntry<bool>(GateDeferId)?.Value ?? false;
            set
            {
                var e = GateEntry<bool>(GateDeferId);
                if (e == null) { Core.Log?.Warning("[prefs] the mod gate entry does not exist yet; the switch was not saved."); return; }
                e.Value = value;
            }
        }

        /// <summary>Comma-separated file names that load at startup even when the rest waits.</summary>
        internal static string AlwaysLoadMods
        {
            get => GateEntry<string>(GateKeepId)?.Value ?? "";
            set
            {
                var e = GateEntry<string>(GateKeepId);
                if (e == null) { Core.Log?.Warning("[prefs] the always-load entry does not exist yet; the list was not saved."); return; }
                e.Value = value ?? "";
            }
        }

        // --- lobby browser filters ---

        internal static bool BrowserHideFull { get => _browserHideFull?.Value ?? false; set { if (_browserHideFull != null) _browserHideFull.Value = value; } }
        internal static bool BrowserHideLocked { get => _browserHideLocked?.Value ?? false; set { if (_browserHideLocked != null) _browserHideLocked.Value = value; } }
        internal static bool BrowserHideOtherVersion { get => _browserHideOtherVersion?.Value ?? false; set { if (_browserHideOtherVersion != null) _browserHideOtherVersion.Value = value; } }
        internal static bool BrowserSortByName { get => _browserSortByName?.Value ?? false; set { if (_browserSortByName != null) _browserSortByName.Value = value; } }

        // --- remembered host settings ---

        /// <summary>What the host form starts with for one gamemode (its id) or "vanilla". The password is never part
        /// of it.</summary>
        internal sealed class RememberedHost
        {
            public int MaxPlayers;
            public int Visibility;          // 0 = public, 1 = private
            public string LobbyName = "";
            public bool Enforce = true;     // vanilla only
            public string DiscordCode = "";
            public int PolicyMode = -1;     // gamemodes only: -1 = never chosen, 0 = keep all mods, 1 = required mods only
            public string Save = "";        // vanilla only: the save slot number last hosted
        }

        /// <summary>The key for vanilla co-op in <see cref="GetHost"/>.</summary>
        internal const string VanillaHostKey = "vanilla";

        internal static RememberedHost GetHost(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (!DecodeHosts().TryGetValue(key, out var raw) || string.IsNullOrEmpty(raw)) return null;
            var f = ConfigCodec.Decode(raw);
            var h = new RememberedHost();
            if (f.TryGetValue("max", out var mx) && int.TryParse(mx, out int max)) h.MaxPlayers = max;
            if (f.TryGetValue("vis", out var v)) h.Visibility = v == "1" ? 1 : 0;
            if (f.TryGetValue("name", out var n)) h.LobbyName = n ?? "";
            if (f.TryGetValue("enf", out var e)) h.Enforce = e != "0";
            if (f.TryGetValue("dc", out var dc)) h.DiscordCode = dc ?? "";
            if (f.TryGetValue("pm", out var pm) && int.TryParse(pm, out int mode)) h.PolicyMode = mode;
            if (f.TryGetValue("save", out var sv)) h.Save = sv ?? "";
            return h;
        }

        internal static bool HasHost(string key) => GetHost(key) != null;

        internal static void SetHost(string key, RememberedHost h)
        {
            if (_hostConfigs == null || string.IsNullOrEmpty(key) || h == null) return;
            var map = DecodeHosts();
            map[key] = ConfigCodec.Encode(new[]
            {
                new KeyValuePair<string, string>("max", h.MaxPlayers.ToString()),
                new KeyValuePair<string, string>("vis", h.Visibility == 1 ? "1" : "0"),
                new KeyValuePair<string, string>("name", h.LobbyName ?? ""),
                new KeyValuePair<string, string>("enf", h.Enforce ? "1" : "0"),
                new KeyValuePair<string, string>("dc", h.DiscordCode ?? ""),
                new KeyValuePair<string, string>("pm", h.PolicyMode.ToString()),
                new KeyValuePair<string, string>("save", h.Save ?? ""),
            });
            _hostConfigs.Value = ConfigCodec.Encode(map);
            Core.Log?.Msg($"[prefs] remembered the host settings for '{key}'.");
        }

        private static Dictionary<string, string> DecodeHosts() => ConfigCodec.Decode(_hostConfigs?.Value);

        // --- last chosen mode ---

        internal const string ModeSolo = "sp";
        internal const string ModeLobby = "mp";

        /// <summary>How a gamemode was last played: <see cref="ModeSolo"/>, <see cref="ModeLobby"/> or "" when never.</summary>
        internal static string GetLastMode(string gamemodeId)
        {
            if (string.IsNullOrEmpty(gamemodeId)) return "";
            return ConfigCodec.Decode(_lastModes?.Value).TryGetValue(gamemodeId, out var m) ? m ?? "" : "";
        }

        internal static void SetLastMode(string gamemodeId, string mode)
        {
            if (_lastModes == null || string.IsNullOrEmpty(gamemodeId)) return;
            var map = ConfigCodec.Decode(_lastModes.Value);
            if (map.TryGetValue(gamemodeId, out var old) && old == mode) return;
            map[gamemodeId] = mode ?? "";
            _lastModes.Value = ConfigCodec.Encode(map);
            Core.Log?.Msg($"[prefs] '{gamemodeId}' was last played as '{mode}'.");
        }
    }
}
