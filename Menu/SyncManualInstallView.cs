using DooDesch.Localization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DooDesch.UI;
using S1API.UI;
using SideHustle.Phone;
using SideHustle.Sync;
using UnityEngine;
using UnityEngine.UI;

namespace SideHustle.Menu
{
    /// <summary>
    /// The manual-install checklist for a sync join: one row per nx: mod the host sourced from a download link.
    /// "Open next" walks the player link by link; each download is picked up automatically by the folder watcher
    /// (Downloads folder, Vortex downloads, the drop/staging folder), hash-verified against the manifest and
    /// toasted when it lands. Near-miss files (wrong version, unreadable archive) surface as per-row hints.
    /// Continue is enabled once nothing is pending (the player may also proceed, leaving unresolved mods to
    /// drop). Ticked from Core.OnUpdate while open, so the folder poll runs without a watcher.
    /// </summary>
    internal static class SyncManualInstallView
    {
        private static readonly List<DiffEntry> _pending = new List<DiffEntry>();
        private static Action _refresh;
        private static bool _active;
        private static int _notesSeen;
        private static int _lookupsSeen;

        internal static bool IsActive => _active;

        /// <summary>The checklist is no longer on screen. Every way off it funnels through the hub's screen swap, which
        /// calls this - the Back and Continue buttons used to be the only exits that cleared the flag, so ESC or a
        /// right-click left the poller running against a screen that was gone.</summary>
        internal static void Deactivate()
        {
            if (!_active) return;
            _active = false;
            _refresh = null;
            Core.Log?.Msg("[sync] manual-install checklist closed.");
        }

        /// <summary>Start resolving the exact Nexus page for every mod this diff can only offer by name, so the
        /// checklist's links point at the mod itself instead of a search. Called from the consent screen too - the
        /// answers are usually in by the time the checklist opens, and a repeat call is free.</summary>
        internal static void PrefetchLinks(SyncDiff diff)
        {
            if (diff?.Entries == null) return;
            SourceLookup.Prefetch(diff.Entries.Where(NeedsLookup).Select(e => SourceLookup.For(e.Mod)));
        }

        internal static void Tick()
        {
            if (!_active) return;
            if (!Hub.ScreenOpen) { Deactivate(); return; }   // the hub closed under the checklist
            var resolved = ManualInstall.Poll(_pending);
            // A new watcher hint or a landed Nexus lookup both change what a row shows, so either repaints.
            bool rowsChanged = _notesSeen != ManualInstall.NotesVersion || _lookupsSeen != LookupsVersion;
            _notesSeen = ManualInstall.NotesVersion;
            _lookupsSeen = LookupsVersion;
            if (resolved.Count > 0)
            {
                if (resolved.Count <= 3)
                    foreach (var e in resolved) ShowToast(L10n.T("{0} - found and verified.", Label(e)), Severity.Success);
                else
                    ShowToast(L10n.T("{0} mods found and verified.", resolved.Count), Severity.Success);
                if (!_pending.Any(Pending)) ShowToast(L10n.T("All mods are in."), Severity.Success);
            }
            if (resolved.Count > 0 || rowsChanged) _refresh?.Invoke();
        }

        /// <summary>
        /// Who this checklist belongs to, and whether they take messages. Parameters rather than a static that a
        /// caller sets first: the static version was only ever written and never cleared, and the two gamemode
        /// call sites never wrote it at all - so a player who opened a vanilla host's checklist, went back, and
        /// then joined a gamemode session got a column headed with the earlier host's name and sent their question
        /// to a stranger. On the signature the compiler asks every caller.
        /// </summary>
        private static string _folders = "";

        /// <summary>Start the checklist: the rows, the folder watch and the chat column. The classic screen and the
        /// hub page both start here.</summary>
        internal static void Begin(SyncDiff diff, ulong hostSteamId, string hostName, bool hostAcceptsMessages)
        {
            _pending.Clear();
            _pending.AddRange(diff.Entries.Where(Pending));
            ManualInstall.BeginSession();
            _notesSeen = ManualInstall.NotesVersion;
            _lookupsSeen = LookupsVersion;
            PrefetchLinks(diff);
            _folders = ManualInstall.WatchedFoldersLabel();
            _active = true;
            Core.Log?.Msg($"[sync] manual-install checklist open: {_pending.Count} mod(s) to install by hand.");

            // The conversation, as a column down the right rather than a button that could only ever send. This is
            // the screen where a mod nobody can download stops the whole thing, so the answer has to be readable
            // here - not on a phone the player does not have in a menu.
            // The else is what stops a column mounted by an earlier screen riding along under a new host's name.
            if (ChatPanel.Possible(hostSteamId, hostAcceptsMessages)) ChatPanel.Show(hostSteamId, hostName);
            else ChatPanel.Hide();
        }

        /// <summary>The checklist on the hub page. The page redraws it on every state push, so a landed file or a
        /// found Nexus page shows without a refresh of its own.</summary>
        internal static void BuildPage(PageView pv, string title, ulong hostSteamId, string hostName, bool hostAcceptsMessages,
            string backLabel, Action onContinue, Action onBack)
        {
            pv.Frame = "board";
            int total = _pending.Count;
            int done = _pending.Count(e => !Pending(e));
            bool anyPending = _pending.Any(Pending);
            var chat = ChatPanel.Possible(hostSteamId, hostAcceptsMessages)
                ? pv.Btn(L10n.T("Chat"), () => ChatPanel.Toggle(hostSteamId, hostName), "sm", "chat")
                : null;
            pv.Add(pv.Head(title, total > 0 ? L10n.T("Install these manually - {0} of {1} ready", done, total) : L10n.T("Install these manually"),
                backLabel, onBack == null ? (Action)null : () => { _active = false; onBack(); }, chat));
            pv.Add(pv.Quiet(L10n.T("Side Hustle picks up downloads from {0}.", _folders)));
            if (anyPending)
                pv.Add(pv.Row(new[]
                {
                    pv.Btn(L10n.T("Open next link"), OpenNext, "go", "link"),
                    pv.Btn(L10n.T("Open all in browser"), OpenAll),
                    pv.Btn(L10n.T("Open the drop folder"), OpenStaging, "", "folder"),
                    pv.Sp(),
                }));

            var rows = new List<Json>();
            foreach (var e in _pending)
            {
                var entry = e;
                bool ready = !Pending(entry);
                string state = ready ? L10n.T("ready") : entry.ManualNote ?? L10n.T("waiting for the download...");
                string tone = ready ? "ok" : entry.ManualNote != null ? "need" : "";
                Json link = null;
                if (!ready)
                {
                    // Never a dead button: the host's exact link when it is a trusted URL, else the mod's own Nexus
                    // page once the name lookup has identified it, else a Nexus search for the name.
                    bool hasDirect = DownloadLink.IsAllowed(LinkUrl(entry));
                    string page = hasDirect ? null : DownloadLink.PageFor(entry.Mod);
                    string label = hasDirect ? L10n.T("Open link")
                        : page == null ? L10n.T("Find online")
                        : page.IndexOf("thunderstore.io", StringComparison.OrdinalIgnoreCase) >= 0 ? L10n.T("Open page") : L10n.T("Open Nexus");
                    link = pv.Btn(label, () => OpenFor(entry), "sm", "link");
                }
                rows.Add(pv.Item(Label(entry), null, state, tone, acts: link != null ? new[] { link } : null));
            }
            pv.Add(pv.Scroll(rows));

            // While anything is still missing, giving up is not the primary action - "Open next link" is.
            pv.Add(pv.Foot(null, null, new[]
            {
                pv.Btn(anyPending ? L10n.T("Skip missing and continue") : L10n.T("Continue"), () =>
                {
                    _active = false;
                    ChatPanel.Hide();
                    Core.Log?.Msg($"[sync] manual installs: continuing with {done} of {total} ready.");
                    onContinue?.Invoke();
                }, anyPending ? "" : "go"),
            }));
        }

        internal static void Build(Transform formHost, SyncDiff diff, ulong hostSteamId, string hostName,
                                   bool hostAcceptsMessages, Action onContinue, Action onBack)
        {
            Begin(diff, hostSteamId, hostName, hostAcceptsMessages);

            var page = Scaffold.Create(formHost);
            var content = page.Content;

            Button continueBtn = null;

            void Render()
            {
                if (content == null) return;
                UIFactory.ClearChildren(content);
                int total = _pending.Count;
                int done = _pending.Count(e => !Pending(e));
                Components.SectionHeader(content, total > 0 ? L10n.T("Install these manually - {0} of {1} ready", done, total) : L10n.T("Install these manually"));
                Scaffold.Note(content, L10n.T("Side Hustle picks up downloads from {0}.", _folders));

                if (_pending.Any(Pending))
                {
                    var allRow = UIFactory.Panel("openAll", content, Theme.Clear);
                    var arle = allRow.AddComponent<LayoutElement>();
                    arle.minHeight = 44f; arle.preferredHeight = 44f; arle.flexibleWidth = 1;
                    var (nextGO, nextBtn, _n) = UIFactory.ButtonWithLabel("openNextBtn", L10n.T("Open next link"), allRow.transform, Theme.Accent, 170f, 36f);
                    var nrt = nextGO.GetComponent<RectTransform>();
                    nrt.anchorMin = new Vector2(0, 0.5f); nrt.anchorMax = new Vector2(0, 0.5f); nrt.pivot = new Vector2(0, 0.5f);
                    nrt.anchoredPosition = new Vector2(12f, 0f);
                    nextBtn.onClick.AddListener((UnityEngine.Events.UnityAction)(OpenNext));
                    var (allGO, allBtn, _a) = UIFactory.ButtonWithLabel("openAllBtn", L10n.T("Open all in browser"), allRow.transform, Theme.Button, 200f, 36f);
                    var art = allGO.GetComponent<RectTransform>();
                    art.anchorMin = new Vector2(0, 0.5f); art.anchorMax = new Vector2(0, 0.5f); art.pivot = new Vector2(0, 0.5f);
                    art.anchoredPosition = new Vector2(194f, 0f);
                    allBtn.onClick.AddListener((UnityEngine.Events.UnityAction)(OpenAll));

                    // One folder button for the screen, not one per row: OpenStaging takes no argument, so all four
                    // opened the same folder while eating the width the mod's version needed. 190f, because the
                    // label needs about 152 and a button's own Text wraps and truncates - which is this exact bug.
                    var (fGO, fBtn, _f) = UIFactory.ButtonWithLabel("folder", L10n.T("Open the drop folder"), allRow.transform, Theme.Button, 190f, 36f);
                    var frt = fGO.GetComponent<RectTransform>();
                    frt.anchorMin = new Vector2(0, 0.5f); frt.anchorMax = new Vector2(0, 0.5f); frt.pivot = new Vector2(0, 0.5f);
                    frt.anchoredPosition = new Vector2(402f, 0f);
                    fBtn.onClick.AddListener((UnityEngine.Events.UnityAction)(OpenStaging));
                }

                foreach (var e in _pending)
                {
                    var entry = e;
                    bool done2 = !Pending(entry);
                    var row = UIFactory.Panel("m_" + entry.Mod.File, content, Theme.BgElevated);
                    var rle = row.AddComponent<LayoutElement>();
                    rle.minHeight = 54f; rle.preferredHeight = 54f; rle.flexibleWidth = 1;

                    var title = UIFactory.Text("name", Label(entry), row.transform, Theme.H3, TextAnchor.UpperLeft, FontStyle.Bold);
                    // Truncate rather than wrap. A uGUI Text draws OUTSIDE its rect by default, anchored by its own
                    // alignment - so a second line of the status (anchored LowerLeft) grows upward straight through
                    // the mod's name, which is exactly what a long note used to do here. Both texts are clipped to
                    // their half of the row instead, and the notes themselves were shortened to fit one line.
                    title.horizontalOverflow = HorizontalWrapMode.Wrap;
                    title.verticalOverflow = VerticalWrapMode.Truncate;
                    Place(title, new Vector2(12, -RowPad), new Vector2(0.8f, 1f), bottom: 26f);

                    string statusText = done2 ? L10n.T("ready") : entry.ManualNote ?? L10n.T("waiting for the download...");
                    var status = UIFactory.Text("status", statusText, row.transform, Theme.Body, TextAnchor.LowerLeft);
                    status.color = done2 ? Theme.Success : entry.ManualNote != null ? Theme.WarningText : Theme.TextMuted;
                    status.horizontalOverflow = HorizontalWrapMode.Wrap;
                    status.verticalOverflow = VerticalWrapMode.Truncate;
                    Place(status, new Vector2(12, 2), new Vector2(0.8f, 0.46f), bottom: RowPad);

                    if (!done2)
                    {
                        // Never a dead button: the host's exact link when it is a trusted URL, else the mod's own Nexus
                        // page once the name lookup has identified it, else a Nexus search for the name.
                        bool hasDirect = DownloadLink.IsAllowed(LinkUrl(entry));
                        string page = hasDirect ? null : DownloadLink.PageFor(entry.Mod);
                        string label = hasDirect ? L10n.T("Open link")
                            : page == null ? L10n.T("Find online")
                            : page.IndexOf("thunderstore.io", StringComparison.OrdinalIgnoreCase) >= 0 ? L10n.T("Open page") : L10n.T("Open Nexus");
                        var (linkGO, linkBtn, _) = UIFactory.ButtonWithLabel("link", label, row.transform, Theme.Button, 110f, 34f);
                        var lrt2 = linkGO.GetComponent<RectTransform>();
                        lrt2.anchorMin = new Vector2(1, 0.5f); lrt2.anchorMax = new Vector2(1, 0.5f); lrt2.pivot = new Vector2(1, 0.5f);
                        lrt2.anchoredPosition = new Vector2(-8f, 0f);
                        linkBtn.onClick.AddListener((UnityEngine.Events.UnityAction)(() => OpenFor(entry)));
                    }
                }

                bool anyPending = _pending.Any(Pending);
                if (continueBtn != null)
                {
                    var lbl = continueBtn.GetComponentInChildren<Text>();
                    if (lbl != null) lbl.text = anyPending ? L10n.T("Skip missing and continue") : L10n.T("Continue");

                    // While anything is still missing, giving up is not the primary action - "Open next link" is.
                    // Rewritten each Render rather than once, which also stops PolishButtons stacking its lighten.
                    var img = (continueBtn.targetGraphic as Image) ?? continueBtn.GetComponent<Image>();
                    if (img != null) img.color = anyPending ? Theme.Button : Theme.Accent;
                }
                Interactions.PolishButtons(formHost);
            }
            _refresh = Render;

            Scaffold.FooterButton(page.Footer, "Back", Theme.Button, left: true, onClick: () => { _active = false; onBack?.Invoke(); });

            // The way back to a column the player closed - this is the screen where the host is the only remaining
            // move, so a one-way X here would be the worst place to have one. Toggles, like the card's button.
            if (ChatPanel.Possible(hostSteamId, hostAcceptsMessages))
            {
                Scaffold.FooterButton(page.Footer, L10n.T("Chat"), Theme.Button, left: true, onClick: () => ChatPanel.Toggle(hostSteamId, hostName),
                    offsetX: Scaffold.SecondaryWidth + 8f, width: 120f);
            }

            continueBtn = Scaffold.FooterButton(page.Footer, L10n.T("Continue"), Theme.Accent, left: false,
                onClick: () => { _active = false; ChatPanel.Hide(); onContinue?.Invoke(); }, width: 220f);

            Render();
        }

        private static void OpenStaging()
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + ManualInstall.StagingDir() + "\"") { UseShellExecute = true }); }
            catch (Exception e) { Core.Log?.Warning("[sync] open folder failed: " + e.Message); }
        }

        private static string Label(DiffEntry e) => string.IsNullOrEmpty(e.Mod.Name) ? e.Mod.File : $"{e.Mod.Name} {e.Mod.Version}";

        // Downloads need the player's real browser (login/cookies + an actual file download the Steam overlay
        // can't do), so every link here opens externally.
        private static void OpenFor(DiffEntry e)
        {
            string u = LinkUrl(e);
            DownloadLink.OpenExternal(DownloadLink.IsAllowed(u) ? u : DownloadLink.UrlFor(e.Mod));
        }

        // Either lookup landing changes which link a row offers.
        private static int LookupsVersion => NexusLookup.ResultsVersion + SourceLookup.ResultsVersion;

        // The URL the host published for this mod ("nx:<url>"), or null when the mod came without a source.
        private static string LinkUrl(DiffEntry e) =>
            e.Mod.Source != null && e.Mod.Source.StartsWith("nx:", StringComparison.Ordinal) ? e.Mod.Source.Substring(3) : null;

        // A row that has no usable link of its own, so it needs the name -> Nexus page lookup.
        private static bool NeedsLookup(DiffEntry e) => Pending(e) && !DownloadLink.IsAllowed(LinkUrl(e));

        // The guided flow: one click opens the first still-pending mod's page; once its file lands, the next
        // click opens the next one.
        private static void OpenNext()
        {
            var e = _pending.FirstOrDefault(Pending);
            if (e != null) OpenFor(e);
        }

        private static void OpenAll()
        {
            foreach (var e in _pending.Where(Pending)) OpenFor(e);
        }

        // A row still to satisfy: an nx: link mod (Manual) or a source-less Nexus-only mod (Dropped). Both are
        // fetched by hand and verified by hash; a resolved one flips to Cached and no longer counts as pending.
        private static bool Pending(DiffEntry e) => e.Status == DiffStatus.Manual || e.Status == DiffStatus.Dropped;

        /// <summary>Whether the checklist has anything the player could install by hand: it lists Manual and Dropped
        /// entries, and a Dropped one has no source to fetch from, so a list of only those is just a dead end.</summary>
        internal static bool HasHandInstall(SyncDiff diff) => diff.Entries.Any(e => e.Status == DiffStatus.Manual);

        private static void ShowToast(string message, Severity sev)
        {
            if (Hub.PageToast(message, sev)) return;
            try
            {
                Toast.Init(Hub.DialogRootStatic());
                Toast.Show(message, sev);
            }
            catch (Exception e) { Core.Log?.Warning("[sync] could not show a toast (menu mid-transition?): " + e.Message); }
        }

        // Both texts in a row are anchored to a row EDGE (title top-left, status bottom-left), so each needs its own
        // inset from that edge - without them the title sticks to the row's top border and the status to its bottom.
        private const float RowPad = 8f;

        private static void Place(Text t, Vector2 offset, Vector2 anchorMax, float bottom = 0f)
        {
            var rt = t.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0, 0); rt.anchorMax = anchorMax; rt.pivot = new Vector2(0, 1);
            rt.offsetMin = new Vector2(offset.x, bottom); rt.offsetMax = new Vector2(0, offset.y);
        }
    }
}
