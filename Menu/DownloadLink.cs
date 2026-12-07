using DooDesch.Localization;
using System;
using System.Reflection;
using Il2CppSteamworks;   // SteamFriends (Steam overlay web page)
using UnityEngine;         // Application.OpenURL

namespace SideHustle.Menu
{
    /// <summary>
    /// Opens a gamemode's download page for the "not installed" advertisement. The URL is published by whoever
    /// hosts the lobby (untrusted), so it is only ever opened when it points at a known mod host (Thunderstore,
    /// Nexus, GitHub, or DooDesch support); anything else is shown to the player but never auto-opened. Opens in the
    /// Steam in-game overlay browser, falling back to the external browser when the overlay is unavailable.
    /// </summary>
    internal static class DownloadLink
    {
        // Trusted hosts a "Download Mod" link may point at. Matched as an exact host or a subdomain suffix, so
        // e.g. www.nexusmods.com and thunderstore.io both pass.
        private static readonly string[] AllowedHosts =
        {
            "thunderstore.io",
            "nexusmods.com",
            "github.com",
            "doodesch.de",
        };

        /// <summary>True if <paramref name="url"/> is an https link to one of the trusted mod hosts.</summary>
        internal static bool IsAllowed(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttps) return false;
            string host = uri.Host;
            foreach (var h in AllowedHosts)
                if (string.Equals(host, h, StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>Open a trusted download URL - Steam overlay first, external browser as a fallback. No-op (with a
        /// warning) when the url is not on the trusted-host allowlist.</summary>
        internal static void Open(string url)
        {
            if (!IsAllowed(url))
            {
                Core.Log?.Warning("[hub] refusing to open a download link that is not on a trusted host: " + url);
                return;
            }
            Launch(url);
        }

        /// <summary>Open a URL the caller built itself from validated parts, with no allowlist check - the Steam overlay
        /// first, the external browser as a fallback. Never pass a URL that came off the network.</summary>
        internal static void Launch(string url)
        {
            if (TryOverlay(url)) { Core.Log?.Msg("[hub] opened in the Steam overlay: " + url); return; }
            try { Application.OpenURL(url); Core.Log?.Msg("[hub] opened in the browser: " + url); }
            catch (Exception e) { Core.Log?.Warning("[hub] could not open link: " + e.Message); }
        }

        /// <summary>A Nexus search URL for a mod NAME - the fallback for a manual/nx: mod whose exact download page we
        /// do not have. Lands on nexusmods.com (already a trusted host), so it opens through the normal path.</summary>
        internal static string SearchUrl(string modName) =>
            "https://www.nexusmods.com/games/" + Sync.NexusLookup.GameDomain + "/search?keyword="
            + Uri.EscapeDataString(SearchTerm(modName));

        /// <summary>A clean Nexus search keyword (shared with the API lookup, which needs the same cleanup).</summary>
        internal static string SearchTerm(string name) => Sync.NexusLookup.SearchTerm(name);

        /// <summary>Where to send a player for a mod we only know by NAME: its own Nexus page when the API lookup
        /// identified the mod unambiguously, else the search. Never null, so a button using it is never dead.</summary>
        internal static string NexusUrl(string modName) => Sync.NexusLookup.CachedPageUrlOrNull(modName) ?? SearchUrl(modName);

        /// <summary>The mod's own page for a manifest row, or null: the name+version+hash lookup first (it can tell
        /// "More Guns" from "More Guns Forked" by version), then the name-only lookup. Only trusted hosts.</summary>
        internal static string PageFor(Sync.ManifestMod m)
        {
            var a = Sync.SourceLookup.CachedOrNull(Sync.SourceLookup.For(m));
            if (a != null && (a.Resolution == "nexus" || a.Resolution == "thunderstore") && IsAllowed(a.Url)) return a.Url;
            return Sync.NexusLookup.CachedPageUrlOrNull(Sync.SourceLookup.DisplayName(m));
        }

        /// <summary>Where to send a player for a manifest row we have no host link for: its page, else the search.</summary>
        internal static string UrlFor(Sync.ManifestMod m) => PageFor(m) ?? SearchUrl(Sync.SourceLookup.DisplayName(m));

        /// <summary>Open a Nexus search for a mod name (Steam overlay first, external browser fallback).</summary>
        internal static void OpenSearch(string modName) => Open(SearchUrl(modName));

        /// <summary>Open a trusted URL in the EXTERNAL browser only (skips the Steam overlay). Used for "open all",
        /// where the single overlay would collapse to the last page - separate external tabs let every mod open.</summary>
        internal static void OpenExternal(string url)
        {
            if (!IsAllowed(url)) { Core.Log?.Warning("[hub] refusing to open a link that is not on a trusted host: " + url); return; }
            try { Application.OpenURL(url); }
            catch (Exception e) { Core.Log?.Warning("[hub] could not open link: " + e.Message); }
        }

        // Open the URL in the Steam overlay browser. Invoked via reflection because the Il2Cpp binding of
        // SteamFriends.ActivateGameOverlayToWebPage may or may not keep the optional overlay-mode parameter; this
        // binds to whichever arity exists and returns false (falling back to the external browser) on any failure.
        // Guarded by IsOverlayEnabled first: without a working overlay (a Steam-emulated launch, or the overlay
        // turned off in Steam) the call is a SILENT no-op that would otherwise swallow the click - so we skip it and
        // let the caller fall back to the external browser.
        private static bool TryOverlay(string url)
        {
            if (!OverlayEnabled()) return false;
            try
            {
                foreach (var m in typeof(SteamFriends).GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name != "ActivateGameOverlayToWebPage") continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 0 || ps[0].ParameterType != typeof(string)) continue;
                    if (ps.Length == 1) { m.Invoke(null, new object[] { url }); return true; }
                    if (ps.Length == 2)
                    {
                        object mode = Enum.ToObject(ps[1].ParameterType, 0);   // 0 = default overlay mode
                        m.Invoke(null, new object[] { url, mode });
                        return true;
                    }
                }
            }
            catch (Exception e) { Core.Log?.Warning("[hub] Steam overlay web page failed (" + e.Message + "); using external browser."); }
            return false;
        }

        // Whether the Steam overlay is actually available. Reflected because SteamUtils.IsOverlayEnabled is not
        // present on every binding; a missing method or any throw (Steam not initialised, emulated Steam) counts as
        // "no overlay" so we fall back to the external browser.
        private static bool OverlayEnabled()
        {
            try
            {
                var mi = typeof(SteamUtils).GetMethod("IsOverlayEnabled", BindingFlags.Public | BindingFlags.Static);
                return mi != null && mi.Invoke(null, null) is bool ok && ok;
            }
            catch (Exception e)
            {
                Core.Log?.Warning("[hub] could not ask Steam whether the overlay is on; using the external browser: " + e.Message);
                return false;
            }
        }
    }
}
