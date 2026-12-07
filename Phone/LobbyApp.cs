using DooDesch.Localization;
using System;
using System.Globalization;
using Sideload.Api;

namespace SideHustle.Phone
{
    /// <summary>
    /// The in-game half of the host's lobby controls: a phone app that changes the things the host form could only
    /// ask about before the world loaded.
    ///
    /// It exists because those choices go stale. A password gets passed around, four seats turn out to be three too
    /// few, a session that started as friends-only is the one people want to join. Every one of those used to mean
    /// ending the session, going back to the menu and hosting again.
    ///
    /// Sideload is not a new dependency here - Side Hustle already requires WhatsDab, which requires Sideload - and
    /// the registration is a no-op when it is missing, so nothing about this can stop the mod loading.
    /// </summary>
    internal static class LobbyApp
    {
        internal const string AppId = "sidehustle";

        private static AppHandle _app;

        // Pushed rather than polled: the page re-renders when something it did not do itself changed - somebody
        // joined, somebody left, the session ended. Compared as a string so any change at all counts.
        private static string _pushed = "";

        internal static void Register()
        {
            try
            {
                _app = Apps.Register(
                    id: AppId,
                    bundlePrefix: "SideHustle.Assets.lobby",
                    title: L10n.T("Lobby"),
                    iconLabel: L10n.T("Lobby"));

                _app.Orientation("landscape", "portrait")
                    .OnCall("lobby.state", _ => State())
                    .OnCall("lobby.setName", name => LobbyControls.SetLobbyName(name) ? "ok" : "error")
                    .OnCall("lobby.setPassword", pw => LobbyControls.SetPassword(pw) ? "ok" : "error")
                    .OnCall("lobby.setVisibility", v => LobbyControls.SetPublic(v == "pub") ? "ok" : "error")
                    .OnCall("lobby.setMax", v => SetMax(v))
                    .OnCall("lobby.setEnforce", v => SetEnforce(v == "1"))
                    .OnCall("lobby.setDiscord", v => LobbyControls.SetDiscord(v))
                    .OnCall("lobby.openDiscord", _ => LobbyControls.OpenDiscord())
                    .OnCall("lobby.openModeDiscord", _ => LobbyControls.OpenGamemodeDiscord())
                    .OnCall("lobby.republish", _ => Sync.SyncCoordinator.RepublishModList().Length > 0 ? "ok" : "error")
                    .OnCall("lobby.togglePublish", _ => TogglePublish())
                    .OnCall("lobby.players", _ => Players())
                    .OnCall("chat.threads", _ => Threads())
                    .OnCall("chat.messages", peer => Messages(peer))
                    .OnCall("chat.send", arg => SendChat(arg))
                    .OnCall("chat.mute", peer => { if (ulong.TryParse(peer, out ulong id)) ChatRelay.Mute(id); return "ok"; })
                    .OnCall("chat.unmute", peer => { if (ulong.TryParse(peer, out ulong id)) ChatRelay.Unmute(id); return "ok"; })
                    .OnCall("chat.muted", _ => Muted())
                    .OnCall("chat.accepting", v =>
                    {
                        if (v == "1" || v == "0") LobbyControls.SetAccepting(v == "1");
                        return Config.Preferences.AcceptStrangerMessages ? "1" : "0";
                    });

                Core.Log?.Msg(Apps.Available
                    ? "[lobby] phone app registered."
                    : "[lobby] Sideload is not loaded yet - the app registration is queued.");
            }
            catch (Exception e) { Core.Log?.Warning("[lobby] could not register the phone app: " + e.Message); }
        }

        private static string SetMax(string raw)
        {
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seats)) return "error";
            // Answer with what Steam accepted, not with "ok": the page has to show the real number, and clamping
            // silently would leave a slider claiming a seat count nobody can take.
            return LobbyControls.SetMaxPlayers(seats).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Answers "ok", or the reason the page needs to say something better than "could not". A switch that
        /// fails without saying why is how a host ends up flipping it four times.
        ///
        /// The old pre-check refused whenever the lobby carried no published mod list, which made the switch one-way:
        /// off and back on left the host stuck. SetEnforce publishes a missing list itself now, so the only remaining
        /// failure is a session that genuinely has no list to publish - somebody else's lobby.</summary>
        private static string SetEnforce(bool on)
        {
            if (LobbyControls.GamemodeLobby) return "gamemode";
            if (LobbyControls.SetEnforce(on)) return "ok";
            return on ? "nolist" : "error";
        }

        private static string ModListState()
        {
            if (LobbyControls.PublishesModList) return "ok";
            return Sync.SyncCoordinator.HasModList ? "missing" : "none";
        }

        /// <summary>"1"/"0" for the new state, or "n/a" when live publishing does not apply to this lobby at all -
        /// which is the normal case for a Side Hustle session, since that publishes itself.</summary>
        private static string TogglePublish()
        {
            if (!Sync.LivePublish.CanPublish) return "n/a";
            Sync.LivePublish.TogglePublished();
            return Sync.LivePublish.IsPublished ? "1" : "0";
        }

        private static string Players()
        {
            var arr = Json.Array();
            foreach (var m in LobbyControls.Roster())
                arr.Item(Json.Object()
                    .Add("name", m.Name)
                    .Add("host", m.IsHost)
                    .Add("self", m.IsSelf)
                    .Add("friend", m.IsFriend));
            return arr.ToString();
        }

        /// <summary>Everyone muted, with the name they had. The conversation is gone by design; the name is what
        /// makes the mute undoable, which matters because it is one click next to a thread.</summary>
        private static string Muted()
        {
            var arr = Json.Array();
            foreach (ulong peer in ChatRelay.Muted())
                arr.Item(Json.Object().Add("id", peer.ToString()).Add("name", ChatRelay.NameOf(peer)));
            return arr.ToString();
        }

        private static string Threads()
        {
            var arr = Json.Array();
            foreach (ulong peer in ChatRelay.Peers())
            {
                var thread = ChatRelay.Thread(peer);
                string last = thread.Count > 0 ? thread[thread.Count - 1].Text : "";
                // Clamped here, not in CSS: the engine does not clip a text leaf, so a 240-character question
                // wraps to eight lines in a 210px column. Three full stops rather than the ellipsis character,
                // which the game's font atlas has no glyph for and draws as an empty box.
                if (last.Length > 38) last = last.Substring(0, 37).TrimEnd() + "...";
                arr.Item(Json.Object()
                    .Add("id", peer.ToString())
                    .Add("name", ChatRelay.NameOf(peer))
                    .Add("last", last)
                    .Add("unread", ChatRelay.IsUnread(peer)));
            }
            return arr.ToString();
        }

        private static string Messages(string peerId)
        {
            if (!ulong.TryParse(peerId, out ulong peer)) return "[]";
            ChatRelay.MarkRead(peer);
            var arr = Json.Array();
            foreach (var m in ChatRelay.Thread(peer))
                arr.Item(Json.Object().Add("mine", m.Mine).Add("text", m.Text));
            return arr.ToString();
        }

        /// <summary>
        /// Steam id and text, separated by a newline. Flat rather than JSON because the payload is two flat fields -
        /// and a SECOND newline is refused rather than folded in, so a pasted block cannot arrive as one unreadable
        /// line in somebody else's app.
        /// </summary>
        private static string SendChat(string arg)
        {
            var parts = (arg ?? "").Split('\n');
            if (parts.Length != 2) return "error";
            if (!ulong.TryParse(parts[0], out ulong peer)) return "error";
            return ChatRelay.Send(peer, parts[1]) ? "ok" : "error";
        }

        private static string State()
        {
            bool host = LobbyControls.IsHost;
            var j = Json.Object()
                .Add("host", host)
                // Whose game this is and what it runs on: a client's whole first tab, and useless to a host.
                .Add("hostName", LobbyControls.HostName)
                .Add("runtime", LobbyControls.Runtime)
                // The page shows only whether the host runs another game version, never the branch names.
                .Add("otherVersion", !string.IsNullOrEmpty(LobbyControls.Runtime)
                    && !string.Equals(LobbyControls.Runtime, Multiplayer.LobbyCoordinator.ThisRuntime, StringComparison.OrdinalIgnoreCase))
                .Add("joinable", LobbyControls.JoinableNow)
                .Add("inLobby", LobbyControls.InLobby)
                .Add("name", LobbyControls.LobbyName)
                .Add("hasPassword", LobbyControls.HasPassword)
                // Only ever the plaintext this session set. After a restart the lobby carries a hash and nothing
                // else, so the page shows "set" and cannot show what - which beats inventing something.
                .Add("password", LobbyControls.KnownPassword)
                .Add("public", LobbyControls.IsPublic)
                .Add("members", LobbyControls.Members)
                .Add("max", LobbyControls.MaxPlayers)
                .Add("ceiling", LobbyControls.SeatCeiling)
                .Add("enforce", LobbyControls.Enforcing)
                // A lobby a gamemode started: the mod-set requirement is not offered there (SyncGate.CanEnforce refuses
                // it for the same lobbies).
                .Add("gamemode", LobbyControls.GamemodeLobby)
                .Add("discord", LobbyControls.DiscordCode)
                .Add("modeDiscord", LobbyControls.GamemodeDiscordCode)
                // Whether a joiner can read this session's mod list: "ok" when the lobby advertises the hash they
                // check it against, "missing" when this session holds a list the lobby is not carrying, "none" when
                // there is no list in this process to publish. The middle case is a session nobody can join, and it
                // is fixable in one tap, so the page has to be able to tell it from the other two.
                .Add("modlist", host ? ModListState() : "none")
                .Add("canPublish", Sync.LivePublish.CanPublish)
                .Add("published", Sync.LivePublish.IsPublished)
                .Add("unread", ChatRelay.UnreadCount)
                // Whether the Chat tab has anything behind it. The page needs this outside a session, where it
                // draws no tab strip at all: a message can land with no lobby running, and the badge and the
                // notification both pointed at a screen with no way through to the conversation. Muted people
                // count - the unmute lives on that tab and is the only way back from a misclick.
                .Add("hasChat", ChatRelay.Peers().Count > 0 || ChatRelay.Muted().Count > 0)
                .Add("accepting", Config.Preferences.AcceptStrangerMessages);
            return j.ToString();
        }

        /// <summary>Pumped from Core.OnUpdate. One event when the session state actually moved, so the page is not
        /// asking every frame and not stale either.</summary>
        internal static void Tick()
        {
            if (_app == null) return;
            TellPageItOpened();
            // Also for a client: their Players tab is the whole reason they opened this, and somebody arriving or
            // leaving is exactly what they want to see without poking at it.
            // Auch ausserhalb einer Lobby: eine Nachricht kann eintreffen, waehrend gar keine Sitzung laeuft.
            string now = LobbyControls.InLobby || ChatRelay.Revision > 0
                ? $"{LobbyControls.IsHost}/{LobbyControls.Members}/{LobbyControls.MaxPlayers}/{LobbyControls.IsPublic}/{LobbyControls.HasPassword}/{LobbyControls.Enforcing}/{LobbyControls.GamemodeLobby}/{LobbyControls.DiscordCode}/{Sync.LivePublish.IsPublished}/{ChatRelay.Revision}"
                : "-/" + ChatRelay.Revision;
            if (now == _pushed) return;
            _pushed = now;
            // The page catches up on its next open, so a missed push only delays the update.
            Menu.Safe.Try("telling the Lobby app the session changed", () => _app.Emit("lobby.changed", now));

            // The badge is the number a player sees without opening anything, so it carries the same count the
            // Chat tab shows. Set on every change rather than tracked: the framework remembers it across a phone
            // rebuild, and re-setting the same value costs nothing.
            Menu.Safe.Try("updating the Lobby app badge", () => _app.Badge(ChatRelay.UnreadCount));

            NotifyIfUnseen();
        }

        private static bool _wasOnScreen;

        /// <summary>
        /// The page hears no open or close of its own, so the frame the app comes on screen is told here. With a
        /// message waiting, the page then shows that conversation: the badge on the icon is what the player tapped.
        /// </summary>
        private static void TellPageItOpened()
        {
            bool on = _app.IsOnScreen;
            if (on == _wasOnScreen) return;
            _wasOnScreen = on;
            if (!on || ChatRelay.UnreadCount <= 0) return;
            Core.Log?.Msg($"[lobby] app opened with {ChatRelay.UnreadCount} unread; showing the conversation.");
            Menu.Safe.Try("sending the Lobby app to the unread conversation", () => _app.Emit("lobby.opened", ""));
        }

        /// <summary>
        /// Interrupt the host only for a message they are not already watching arrive.
        ///
        /// The app being on screen is enough to stay quiet - they are looking at the thread, so the new bubble IS
        /// the notification. With the phone in their pocket nothing else would tell them, and this is the whole
        /// point of the feature: somebody outside the session is asking to be let in, and a host who never notices
        /// is exactly the case the chat exists to fix.
        /// </summary>
        private static void NotifyIfUnseen()
        {
            ulong from = ChatRelay.TakeArrival();
            if (from == 0UL) return;
            if (_app == null || _app.IsOnScreen) return;

            string text = ChatRelay.LastText(from);
            if (string.IsNullOrEmpty(text)) return;

            // No phone to draw on yet is a normal early state; the message stays in the Chat tab.
            Menu.Safe.Try("notifying the host of a message", () => _app.Notify(ChatRelay.NameOf(from), text));
        }
    }
}
