// Copyright (c) 2026 DooDesch. DooDesch API License (see LICENSE.md): you may copy this file unchanged.
using System;
using UnityEngine;

namespace SideHustle
{
    /// <summary>
    /// Everything a gamemode mod tells Side Hustle about itself. Pass one of these to
    /// <see cref="API.Register"/> (usually from your mod's OnInitializeMelon). Only <see cref="Id"/>,
    /// <see cref="DisplayName"/> and the launch callback for your <see cref="Support"/> mode are required;
    /// every multiplayer field is optional so a singleplayer-only mod registers minimally.
    /// </summary>
    /// <example>
    /// A multiplayer World gamemode with one host setting:
    /// <code>
    /// var d = new GamemodeDescriptor
    /// {
    ///     Id = "you.yourmode",
    ///     DisplayName = "Your Mode",
    ///     Support = GamemodeSupport.Multiplayer,
    ///     Surface = GamemodeSurface.World,
    ///     DownloadUrl = "https://github.com/you/yourmode",
    ///     OnHostMultiplayer = Start,
    ///     OnJoinMultiplayer = Start,
    ///     OnExitToHub = Stop,
    ///     HostSettings = new[]
    ///     {
    ///         new SettingDescriptor { Key = "len", Label = "Round length", Type = SettingType.Slider,
    ///                                 Min = 10, Max = 120, Step = 10, WholeNumbers = true, Default = "30", Unit = "s" }
    ///     }
    /// };
    /// API.Register(WorldHygiene.CleanWorld(d));
    /// </code>
    /// </example>
    public sealed class GamemodeDescriptor
    {
        // --- Identity (required) ---

        /// <summary>Stable, unique key (e.g. "doodesch.inkubator"). Used for de-duplication and, later, lobby filtering.</summary>
        /// <value>3-48 characters of a-z, 0-9, '.', '_' or '-', e.g. "doodesch.prophunt". Another form logs a warning and
        /// still registers. Compared exactly, case included. Required: null or empty makes <see cref="API.Register"/> throw.</value>
        public string Id;

        /// <summary>Name shown in the gamemode list.</summary>
        /// <value>E.g. "PropHunt". Null or empty shows <see cref="Id"/> instead.</value>
        public string DisplayName;

        /// <summary>Short one-line description shown under the name.</summary>
        public string Description;

        /// <summary>Author shown in the list (optional).</summary>
        public string Author;

        // --- Presentation (optional) ---

        /// <summary>Icon sprite for the list row. If null, Side Hustle builds one from <see cref="IconTex"/>.</summary>
        public Sprite Icon;

        /// <summary>Icon texture; Side Hustle wraps it in a Sprite when <see cref="Icon"/> is null.</summary>
        public Texture2D IconTex;

        /// <summary>
        /// Name of a PNG embedded in your mod's assembly (the manifest resource name, e.g. "YourMod.icon.png"). Used
        /// only when <see cref="Icon"/> and <see cref="IconTex"/> are both null: the hub loads it into
        /// <see cref="IconTex"/> the first time it draws the row, so you need no Unity image code. A name that does
        /// not resolve is logged together with the resource names the assembly does have. Since 3.0.0.
        ///
        /// Embed the PNG as <c>&lt;AssemblyName&gt;.hub-icon.png</c> (csproj: <c>&lt;EmbeddedResource Include="icon.png"
        /// LogicalName="YourMod.hub-icon.png" /&gt;</c>) and the hub finds it without this field, and also while the
        /// boot gate holds your mod back, when none of your code has run yet.
        /// </summary>
        public string IconResource;

        // --- Behaviour ---

        /// <summary>Which play modes this gamemode supports.</summary>
        public GamemodeSupport Support = GamemodeSupport.Singleplayer;

        /// <summary>Whether the gamemode runs as a menu overlay or needs the game world.</summary>
        public GamemodeSurface Surface = GamemodeSurface.MenuSpace;

        // --- Discovery / advertising (optional; multiplayer) ---

        /// <summary>Where to get this mod (its Thunderstore/Nexus/GitHub page). When set, Side Hustle advertises this
        /// gamemode's live public lobbies to players who do NOT have it installed, with a "Download Mod" button that
        /// opens this page. Null = still advertised by name (see <see cref="Advertise"/>) but with no download link.
        /// Only links on known mod hosts (Thunderstore, Nexus, GitHub) are opened.</summary>
        /// <value>An absolute https link on thunderstore.io, nexusmods.com, github.com or doodesch.de, or a subdomain of
        /// one, e.g. "https://github.com/you/yourmode". Any other link is shown but never opened.</value>
        public string DownloadUrl;

        /// <summary>An invite to the gamemode's Discord server. The hub card and the Lobby app of everyone in this
        /// gamemode's lobby show it as a link with an Open button, which opens it in the Steam overlay. Null = none.
        /// Since 3.4.0 (<see cref="ApiFeatures.DiscordInvite"/>).</summary>
        /// <value>A discord.gg or discord.com/invite link, e.g. "https://discord.gg/abc123". Any other value is logged
        /// as an error at <see cref="API.Register"/> and not shown.</value>
        public string DiscordInvite;

        /// <summary>When true (default), this gamemode's PUBLIC lobbies are advertised in the Side Hustle menu of
        /// players who do not have it installed, so they can discover it. Set false to stay invisible to
        /// non-installers - e.g. a work-in-progress gamemode you do not want discovered during development. This only
        /// affects that discovery listing; the gamemode is always fully hostable and joinable by people who have it.</summary>
        public bool Advertise = true;

        // --- World hygiene flags (opt-in; only meaningful for Surface == World) ---

        /// <summary>When true, Side Hustle blocks every vanilla quest from starting for the duration of the session
        /// (a Harmony prefix on Quest.Begin). Keeps a clean slate - no tutorial/dealer quest chains, phone prompts,
        /// or NPC waypoints fighting the gamemode. Quests are host-authoritative so this matters on the host. Default false.</summary>
        public bool BlockVanillaQuests = false;

        /// <summary>Quest titles EXEMPT from <see cref="BlockVanillaQuests"/> - e.g. a gamemode's own guide quest.
        /// Their <c>Quest.Begin</c> is allowed through even while vanilla quests are blocked. Default none.</summary>
        /// <value>Each entry is compared exactly, case included, with the quest's <c>title</c>, e.g. "PropHunt" for
        /// PropHunt's guide quest. Null or empty entries are skipped.</value>
        public string[] AllowedQuestTitles;

        /// <summary>When true, Side Hustle skips the new-game intro cutscene + character-creator (sets the player's
        /// HasCompletedIntro before the intro gate runs), so players drop straight into the world. Default false.</summary>
        public bool SkipIntro = false;

        /// <summary>Has no effect. Side Hustle boots a clean scratch world (clears the scratch folder and copies
        /// DefaultSave) on every World launch anyway, and never touches a real save slot. Kept so mods that set it
        /// still load. Default false.</summary>
        [Obsolete("Has no effect.")]
        public bool ForceNewGame = false;

        /// <summary>When true, Side Hustle blocks every vanilla save (both SaveManager.Save overloads) for the duration
        /// of the session. A gamemode runs on a throwaway scratch world and mutates transient state (teleports, locked
        /// doors, swapped appearances); persisting that to disk would corrupt the save. The Save button still appears
        /// but does nothing. Saving works normally again once the session ends. Default false.</summary>
        public bool BlockSaveDuringSession = false;

        /// <summary>When true, Side Hustle stops NPCs from reacting to hunter/player GUNFIRE for the session (no
        /// panic/flee/cover, no civilian police-call, no WANTED pursuit, no bystander weapon-impact) - so a gamemode
        /// can fire weapons without derailing the NPC schedule. Purely subtractive (prefixes on NPCAwareness
        /// NoiseEvent/VisionEvent for the gunshot/discharge cases, NPC.SendImpact, and the ranged-weapon aim scan);
        /// every other NPC awareness (footsteps, deals, vandalism) is untouched. Default false.</summary>
        public bool SuppressNpcCombatReactions = false;

        /// <summary>When true, Side Hustle cancels all vanilla PLAYER death for the session (prefix on
        /// PlayerHealth.TakeDamage + SendDie) - players cannot die to real weapon damage while the session runs.
        /// Use this when elimination is the gamemode's own concern (e.g. a host-validated catch) and vanilla death +
        /// medical-centre respawn would eject a player from the play area. Damage to NPCs/props is untouched. Default false.</summary>
        public bool DisableVanillaPlayerDeath = false;

        // --- Launch callbacks ---

        /// <summary>Invoked to start singleplayer. Required for Singleplayer/Hybrid gamemodes.</summary>
        public Action<LaunchContext> OnLaunchSingleplayer;

        /// <summary>Invoked to start hosting a multiplayer session. Optional.</summary>
        public Action<LaunchContext> OnHostMultiplayer;

        /// <summary>Invoked to join a multiplayer session. Optional.</summary>
        public Action<LaunchContext> OnJoinMultiplayer;

        /// <summary>Invoked when Side Hustle tears the gamemode down (e.g. the player backs out). Optional.</summary>
        public Action<LaunchContext> OnExitToHub;

        // --- Mod policy (optional) ---

        /// <summary>
        /// Optional policy controlling which other mods may stay loaded while this gamemode runs. Null = no
        /// restriction (default). See <see cref="ModPolicy"/>.
        /// </summary>
        public ModPolicy Policy;

        /// <summary>When true, the Host form defaults the mod-set choice to "Required mods only" (an isolated profile
        /// with just this gamemode's mods) instead of "Current installed mods" - e.g. a multiplayer gamemode that
        /// wants everyone on an identical, clean set. The host can still switch it before starting. Only takes effect
        /// when <see cref="Policy"/> is declared and would actually change the set (and is not blocked). Default false.</summary>
        public bool DefaultRequiredModsOnly = false;

        /// <summary>
        /// Optional host-configurable settings. Side Hustle renders these as a form on the Host screen and ships the
        /// chosen values to your launch callbacks via <see cref="LaunchContext.Multiplayer"/>'s config blob. Null = none.
        /// See <see cref="SettingDescriptor"/>.
        /// </summary>
        /// <value>Shown in array order. Each <see cref="SettingDescriptor.Key"/> must be unique; a repeated key logs a
        /// warning and both controls write the same value.</value>
        public SettingDescriptor[] HostSettings;

        /// <summary>
        /// Optional one-click presets for <see cref="HostSettings"/>. Side Hustle shows a picker above the form;
        /// selecting a preset cascades its values into the matching controls (the host can still tweak after).
        /// Null/empty = no picker. See <see cref="SettingPreset"/>.
        /// </summary>
        /// <value>The form opens on the preset marked <see cref="SettingPreset.DefaultSelected"/>, else on the best fit for
        /// the lobby size, else on the first entry.</value>
        public SettingPreset[] Presets;

        /// <summary>The assembly that registered this descriptor; its DLL is always kept by a mod policy. Set by
        /// <see cref="API.Register"/>.</summary>
        internal System.Reflection.Assembly OwnerAssembly;

        /// <summary>The display name in the player's language, from the registering mod's own translation tables.</summary>
        internal string TName => DooDesch.Localization.L10n.TFor(OwnerAssembly, DisplayName ?? Id);

        /// <summary>The description in the player's language, from the registering mod's own translation tables.</summary>
        internal string TDesc => DooDesch.Localization.L10n.TFor(OwnerAssembly, Description);

        /// <summary>True when this descriptor can be launched in singleplayer.</summary>
        public bool AllowsSingleplayer => Support == GamemodeSupport.Singleplayer || Support == GamemodeSupport.Hybrid;

        /// <summary>True when this descriptor exposes multiplayer (host/join).</summary>
        public bool AllowsMultiplayer => Support == GamemodeSupport.Multiplayer || Support == GamemodeSupport.Hybrid;
    }
}
