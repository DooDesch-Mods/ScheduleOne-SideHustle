using System;
using System.Reflection;
using DooDesch.Compat;
using Il2CppScheduleOne.Persistence;   // LoadManager, SaveManager, SaveInfo

namespace SideHustle.Multiplayer
{
    /// <summary>
    /// The LoadManager and SaveManager members whose shape differs between game 0.4.7 and 0.4.8, reached by name so one
    /// DLL binds on both:
    /// <list type="bullet">
    /// <item><c>LoadStatus</c> is typed <c>LoadManager.ELoadStatus</c> on 0.4.7 and <c>ELoadStatus</c> on 0.4.8 (same
    /// member names), so it is read and written as a boxed enum and compared by name.</item>
    /// <item><c>StartGame</c> is (SaveInfo, bool, bool) on 0.4.7 and (SaveInfo, bool) on 0.4.8.</item>
    /// <item><c>ExitToMenu</c> is (SaveInfo, MainMenuPopup.Data, bool) on 0.4.7 and (bool) on 0.4.8.</item>
    /// <item>The save container folder is <c>IndividualSavesContainerPath</c> on 0.4.7 and <c>SaveGamesFolderPath</c>
    /// on 0.4.8.</item>
    /// </list>
    /// Every failure is logged; nothing here throws into the caller except where documented.
    /// </summary>
    internal static class LoadCompat
    {
        private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static PropertyInfo _statusProp;
        private static MethodInfo _startGame;
        private static bool _startGameHasBackupFlag;
        private static MethodInfo _exitToMenu;
        private static bool _exitToMenuTakesSaveInfo;

        /// <summary>The load status as its enum member name ("None", "LoadingScene", ...), or "?" when unreadable.</summary>
        internal static string StatusName(LoadManager lm)
        {
            if (lm == null) return "?";
            var status = GameCompat.Get<object>(lm, "LoadStatus");
            return status != null ? status.ToString() : "?";
        }

        internal static bool IsStatus(LoadManager lm, string name) => StatusName(lm) == name;

        /// <summary>Sets LoadStatus back to None (the setter is non-public on both versions).</summary>
        internal static bool ClearStatus(LoadManager lm)
        {
            try
            {
                _statusProp ??= typeof(LoadManager).GetProperty("LoadStatus", Inst);
                if (_statusProp == null || !_statusProp.CanWrite)
                {
                    Core.Log?.Warning("[compat] LoadManager.LoadStatus has no setter in this game build; load status not reset.");
                    return false;
                }
                _statusProp.SetValue(lm, Enum.Parse(_statusProp.PropertyType, "None"));
                return true;
            }
            catch (Exception e) { Core.Log?.Warning("[compat] could not reset LoadManager.LoadStatus: " + e.Message); return false; }
        }

        /// <summary>Starts a world from <paramref name="info"/>. <paramref name="allowSaveBackup"/> only applies on 0.4.7;
        /// 0.4.8 decides the backup from the player's AutoBackupSaves setting. Throws when no StartGame overload
        /// matches or the game call throws, so the caller's existing catch reports it.</summary>
        internal static void StartGame(LoadManager lm, SaveInfo info, bool allowSaveBackup)
        {
            if (_startGame == null)
            {
                // 0.4.8 (SaveInfo, bool useTugboat) is looked up first; the 0.4.7 (SaveInfo, bool, bool) form is the other.
                _startGame = GameCompat.FindMethodByShape(typeof(LoadManager), "StartGame",
                    new[] { "SaveInfo", "Boolean" }, new[] { "SaveInfo", "Boolean", "Boolean" });
                if (_startGame == null) throw new MissingMethodException("LoadManager.StartGame(SaveInfo, bool[, bool]) not found in this game build.");
                _startGameHasBackupFlag = _startGame.GetParameters().Length == 3;
            }
            var args = _startGameHasBackupFlag ? new object[] { info, false, allowSaveBackup } : new object[] { info, false };
            try { _startGame.Invoke(lm, args); }
            catch (TargetInvocationException e) { throw e.InnerException ?? e; }
        }

        /// <summary>Leaves the loaded world for the menu and the lobby with it (the same as the argument-less call on 0.4.7).</summary>
        internal static void ExitToMenu(LoadManager lm)
        {
            if (_exitToMenu == null)
            {
                // 0.4.8 public ExitToMenu(bool stayInLobby) first; 0.4.7 has only (SaveInfo, MainMenuPopup.Data, bool).
                _exitToMenu = GameCompat.FindMethodByShape(typeof(LoadManager), "ExitToMenu", new[] { "Boolean" });
                _exitToMenuTakesSaveInfo = false;
                if (_exitToMenu == null)
                {
                    _exitToMenu = ExitToMenuImplementation();
                    _exitToMenuTakesSaveInfo = _exitToMenu != null;
                }
                if (_exitToMenu == null) throw new MissingMethodException("LoadManager.ExitToMenu not found in this game build.");
            }
            object[] args;
            if (!_exitToMenuTakesSaveInfo) args = new object[] { false };
            else
            {
                // 0.4.7: (SaveInfo autoLoadSave, MainMenuPopup.Data mainMenuPopup, bool preventLeaveLobby) = (null, null, false).
                args = new object[_exitToMenu.GetParameters().Length];
                var ps = _exitToMenu.GetParameters();
                for (int i = 0; i < ps.Length; i++)
                    args[i] = ps[i].ParameterType == typeof(bool) ? (object)false : null;
            }
            try { _exitToMenu.Invoke(lm, args); }
            catch (TargetInvocationException e) { throw e.InnerException ?? e; }
        }

        /// <summary>
        /// The ExitToMenu overload that does the work, for a Harmony patch: 0.4.7 has exactly one (SaveInfo first),
        /// 0.4.8 has the public (bool) forwarder plus a (SaveInfo, bool) implementation that every exit path ends in.
        /// Null when the game has none.
        /// </summary>
        internal static MethodInfo ExitToMenuImplementation()
        {
            foreach (var m in typeof(LoadManager).GetMethods(Inst | BindingFlags.DeclaredOnly))
            {
                if (m.Name != "ExitToMenu") continue;
                var ps = m.GetParameters();
                if (ps.Length >= 2 && ps[0].ParameterType == typeof(SaveInfo)) return m;
            }
            return null;
        }

        /// <summary>The folder that holds the SaveGame_N slot folders, or null when the game does not expose it.</summary>
        internal static string SaveContainerPath(SaveManager sm)
        {
            if (sm == null) return null;
            var path = GameCompat.Get<string>(sm, "SaveGamesFolderPath", "IndividualSavesContainerPath");
            return string.IsNullOrEmpty(path) ? null : path;
        }
    }
}
