using DooDesch.Localization;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace SideHustle.Sync
{
    /// <summary>
    /// Client for the Side Hustle backend (SideHustle.doodesch.de) - a public lobby directory + manifest cache.
    ///
    /// This is a FALLBACK, never the primary path. Steam lobby data carries the manifest by default (no external
    /// dependency, lower latency, fine for normal mod lists). The backend only rescues the worst case - a mod list
    /// too large for Steam's lobby metadata to propagate - so a big host is still joinable. A host publishes to BOTH
    /// (Steam is the trust anchor + primary read; the backend is the safety copy + the filterable directory), and a
    /// joiner reads Steam first and only asks the backend when Steam can't produce a valid manifest.
    ///
    /// Trust: the backend is untrusted. The manifest it returns is only accepted after the caller verifies its hash
    /// equals the mhash the host wrote to the real Steam lobby (Steam-authenticated to the owner). Pure BCL +
    /// HttpClient, always driven off the main thread.
    /// </summary>
    internal static class LobbyDirectory
    {
        internal const string DefaultBase = "https://SideHustle.doodesch.de";

        /// <summary>Base URL (a MelonPreferences override lets a private deployment or "off" be set without a rebuild).</summary>
        internal static string BaseUrl = DefaultBase;
        internal static bool Enabled = true;

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };

        private static readonly HttpClient Http = MakeClient();

        private static HttpClient MakeClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("SideHustle/2.0");
            return c;
        }

        // --- host side ---

        /// <summary>Publish (or refresh) this lobby's directory entry + manifest. Fire-and-forget; a failure just means
        /// the backend fallback won't be available for this lobby (Steam still works). Returns false on any error.</summary>
        internal static async Task<bool> PublishAsync(DirPublish p)
        {
            if (!Enabled) { DisabledNote(); return false; }
            try
            {
                using var body = new StringContent(JsonSerializer.Serialize(p, Json), Encoding.UTF8, "application/json");
                using var r = await Http.PostAsync(BaseUrl + "/api/lobbies", body).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode)
                {
                    Log($"publish rejected with HTTP {(int)r.StatusCode} for lobby {p?.LobbyId}");
                    return false;
                }
                Core.Log?.Msg($"[dir] lobby {p?.LobbyId} published to the directory ({p?.Visibility ?? "public"}).");
                _heartbeatFailing = false;
                return true;
            }
            catch (Exception e) { Log("publish failed: " + e.Message); return false; }
        }

        /// <summary>Keep the directory entry alive + update the live member count. Silent best-effort.
        ///
        /// Returns FALSE when the backend does not know this lobby (404). That happens after a backend redeploy - the
        /// directory is held in memory, so every listing is gone while the hosts are still playing. Swallowing it left
        /// those lobbies invisible on the website until someone re-hosted; the caller re-publishes instead.</summary>
        internal static async Task<bool> HeartbeatAsync(string lobbyId, string secret, int members)
        {
            if (!Enabled) { DisabledNote(); return true; }
            if (string.IsNullOrEmpty(lobbyId)) { Log("heartbeat skipped: no lobby id"); return true; }
            try
            {
                using var body = new StringContent(JsonSerializer.Serialize(new { secret, members }, Json), Encoding.UTF8, "application/json");
                using var r = await Http.PostAsync(string.Format("{0}/api/lobbies/{1}/heartbeat", BaseUrl, lobbyId), body).ConfigureAwait(false);
                if (r.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    Core.Log?.Msg($"[dir] the backend no longer lists lobby {lobbyId}; re-publishing.");
                    return false;
                }
                if (!r.IsSuccessStatusCode) HeartbeatFailed(string.Format("HTTP {0}", (int)r.StatusCode));
                else _heartbeatFailing = false;
                return true;
            }
            catch (Exception e)
            {
                HeartbeatFailed(e.Message);   // a network hiccup is not proof the entry is gone
                return true;
            }
        }

        /// <summary>Stop advertising this lobby (host left / went private). Silent best-effort.</summary>
        internal static async Task RemoveAsync(string lobbyId, string secret)
        {
            if (!Enabled) { DisabledNote(); return; }
            if (string.IsNullOrEmpty(lobbyId)) { Log("remove skipped: no lobby id"); return; }
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Delete, string.Format("{0}/api/lobbies/{1}", BaseUrl, lobbyId))
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { secret }, Json), Encoding.UTF8, "application/json"),
                };
                using var r = await Http.SendAsync(req).ConfigureAwait(false);
                if (r.IsSuccessStatusCode) Core.Log?.Msg($"[dir] lobby {lobbyId} withdrawn from the directory.");
                else Log($"withdraw rejected with HTTP {(int)r.StatusCode} for lobby {lobbyId}");
            }
            catch (Exception e) { Log("withdraw failed: " + e.Message); }
        }

        // --- joiner side ---

        /// <summary>List directory lobbies (optionally filtered). Empty list on any error - the caller merges these
        /// with the Steam lobby-list, so the backend being down just means fewer discovery sources.</summary>
        internal static async Task<List<DirRow>> BrowseAsync(string kind = null, string gamemode = null, string search = null)
        {
            if (!Enabled) { DisabledNote(); return new List<DirRow>(); }
            try
            {
                var q = new List<string>();
                if (!string.IsNullOrEmpty(kind)) q.Add("kind=" + Uri.EscapeDataString(kind));
                if (!string.IsNullOrEmpty(gamemode)) q.Add("gamemode=" + Uri.EscapeDataString(gamemode));
                if (!string.IsNullOrEmpty(search)) q.Add("search=" + Uri.EscapeDataString(search));
                string url = BaseUrl + "/api/lobbies" + (q.Count > 0 ? "?" + string.Join("&", q) : "");
                string s = await Http.GetStringAsync(url).ConfigureAwait(false);
                var resp = JsonSerializer.Deserialize<DirListResponse>(s, Json);
                return resp?.Lobbies ?? new List<DirRow>();
            }
            catch (Exception e) { Log("browse failed: " + e.Message); return new List<DirRow>(); }
        }

        /// <summary>Fetch the full manifest + prefs for a lobby (the fallback when Steam couldn't produce it). The
        /// caller MUST verify the returned mhash against the Steam-lobby mhash before trusting it. Null on any error.</summary>
        internal static async Task<DirManifestResponse> FetchManifestAsync(string lobbyId)
        {
            if (!Enabled) { DisabledNote(); return null; }
            if (string.IsNullOrEmpty(lobbyId)) { Log("manifest fetch skipped: no lobby id"); return null; }
            try
            {
                string s = await Http.GetStringAsync($"{BaseUrl}/api/lobbies/{lobbyId}/manifest").ConfigureAwait(false);
                return JsonSerializer.Deserialize<DirManifestResponse>(s, Json);
            }
            catch (Exception e) { Log("manifest fetch failed: " + e.Message); return null; }
        }

        private static void Log(string m) => Core.Log?.Warning("[dir] " + m);

        private static bool _disabledNoted;
        private static void DisabledNote()
        {
            if (_disabledNoted) return;
            _disabledNoted = true;
            Core.Log?.Msg("[dir] the backend directory is switched off; lobbies are not listed on the web.");
        }

        // A dead backend would otherwise log every 30s heartbeat; one line per outage is enough.
        private static bool _heartbeatFailing;
        private static void HeartbeatFailed(string why)
        {
            if (_heartbeatFailing) return;
            _heartbeatFailing = true;
            Log("heartbeat failed (" + why + "); will keep trying quietly.");
        }
    }

    // --- payloads (System.Text.Json, camelCase to match the backend) ---

    internal sealed class DirPublish
    {
        public string LobbyId { get; set; }
        public string OwnerSteamId { get; set; }
        public string Secret { get; set; }
        public string HostName { get; set; }
        public string LobbyName { get; set; }
        public string Kind { get; set; }          // "vanilla" | "gamemode"
        public string Visibility { get; set; }    // "public" | "private"; the backend leaves private lobbies out of its list
        public string Gamemode { get; set; }
        public string GamemodeName { get; set; }
        public bool Enforce { get; set; }
        public int MaxPlayers { get; set; }
        public int Members { get; set; }
        public bool HasPassword { get; set; }
        public string PwHash { get; set; }
        public string ModSummary { get; set; }
        public string GameVersion { get; set; }
        public string AppBuild { get; set; }
        public string Mhash { get; set; }
        public string Manifest { get; set; }
        public string Prefs { get; set; }
    }

    internal sealed class DirRow
    {
        public string LobbyId { get; set; }
        public string OwnerSteamId { get; set; }
        public string HostName { get; set; }
        public string LobbyName { get; set; }
        public string Kind { get; set; }
        public string Gamemode { get; set; }
        public string GamemodeName { get; set; }
        public bool Enforce { get; set; }
        public int MaxPlayers { get; set; }
        public int Members { get; set; }
        public bool HasPassword { get; set; }
        public string ModSummary { get; set; }
        public string GameVersion { get; set; }
        public string Mhash { get; set; }
    }

    internal sealed class DirListResponse
    {
        public bool Ok { get; set; }
        public int Count { get; set; }
        public List<DirRow> Lobbies { get; set; }
    }

    internal sealed class DirManifestResponse
    {
        public bool Ok { get; set; }
        public string LobbyId { get; set; }
        public string OwnerSteamId { get; set; }
        public string Mhash { get; set; }
        public string Manifest { get; set; }
        public string Prefs { get; set; }
    }

    /// <summary>A backend manifest that has already been validated against the Steam-lobby mhash (safe to use).</summary>
    internal sealed class DirManifest
    {
        public SyncManifest Manifest;
        public string Prefs;
        public string Mhash;
    }
}
