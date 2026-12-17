using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Util;
using KingArt.GameCore.Utils;
using UnityEngine.InputSystem;
using Editor = KingArt.ScriptingEditor.ScriptingEditor;
using NJ = Newtonsoft.Json;

namespace DoW4MapEditor
{
    /// <summary>
    /// Opens the scripting editor the developers left in the game (their in-game mission and map editor), and keeps
    /// it from writing to the game's files.
    ///
    /// A hotkey (Ctrl+Shift+E unless changed in BepInEx/config/narfman0.dow4.mapeditor.cfg) opens and closes the editor
    /// during a single-player match, through the game's own toggle. Not F5 or F9: those are the game's quick save and
    /// quick load, and the game acts on them as well.
    ///
    /// The editor saves by writing into the game's config tree, and it does so by itself the moment it opens. From
    /// the first time the editor opens until the game quits, this plugin answers every write, delete and new folder
    /// aimed at the game's data instead of letting it through. What the editor wanted to write is kept under
    /// BepInEx/mapeditor/sessions/&lt;start time&gt;/: opened/ holds what it wrote by itself on opening (the map as it
    /// was), saved/ holds what a later save wrote. tools/editor_import.py turns a save into a map pack.
    ///
    /// For the rest of that run of the game, reads of a saved file get the saved text back, so closing the editor
    /// (which reloads the map) plays the edited map. Nothing carries over to the next start of the game.
    ///
    /// If any of the write hooks cannot be installed, the editor is refused altogether.
    /// </summary>
    [BepInPlugin("narfman0.dow4.mapeditor", "DoW4 Map Editor", "0.1.0")]
    public sealed class Plugin : BasePlugin
    {
        internal static ManualLogSource L;
        internal static ConfigEntry<string> Hotkey;
        internal static ConfigEntry<bool> OpenAnyway, PlaySavedEdits, BakeMinimap;

        public override void Load()
        {
            L = Log;
            Hotkey = Config.Bind("General", "Hotkey", "Ctrl+Shift+E",
                "Key that opens and closes the editor during a single-player match. Unity Input System key names "
                + "(A..Z, F1..F12, Backquote, Pause, ...), optionally with Ctrl+, Shift+ or Alt+ in front. The game still "
                + "acts on the key itself, so avoid its own keys: F5 is quick save and F9 is quick load.");
            OpenAnyway = Config.Bind("General", "OpenAnyway", false,
                "The game only opens its editor in a local match that is running. Set this to open it even when the "
                + "game says no. Never use it in multiplayer.");
            PlaySavedEdits = Config.Bind("General", "PlaySavedEdits", true,
                "Until the game is closed, hand the editor's saved files back when the game reads them, so that closing "
                + "the editor plays the edited map.");
            BakeMinimap = Config.Bind("General", "BakeMinimap", false,
                "Let the editor render a minimap picture when it saves. It writes DawnOfWar4_Data/ScenarioImages/<map>.png "
                + "into the game folder, which is why this is off.");

            Store.Start(Path.Combine(Paths.BepInExRootPath, "mapeditor"));
            Keys.Parse(Hotkey.Value);

            var h = new Harmony("narfman0.dow4.mapeditor");
            var files = typeof(FileUtil);
            var guarded = Patch(h, files, "WriteAllText", nameof(Guard.WriteText), null)
                & Patch(h, files, "WriteAllBytes", nameof(Guard.WriteBytes), null)
                & Patch(h, files, "WriteAllLines", nameof(Guard.WriteLines), null)
                & Patch(h, files, "Delete", nameof(Guard.Delete), null)
                & Patch(h, files, "CreateDirectory", nameof(Guard.CreateDirectory), null)
                & Patch(h, typeof(Editor), "GenerateMinimap", nameof(Guard.Minimap), null)
                & Patch(h, typeof(Editor), "Open", nameof(Guard.EditorOpens), null);
            Guard.Ready = guarded;

            if (PlaySavedEdits.Value)
            {
                Patch(h, files, "Exists", null, nameof(Guard.ExistsAfter));
                Patch(h, files, "ReadAllText", nameof(Guard.ReadText), null);
                var loader = typeof(BattleSerializationUtil);
                Patch(h, loader, "LoadScenarioConfig", nameof(Guard.LoadScenario), null);
                Patch(h, loader, "LoadBattlefieldConfig", nameof(Guard.LoadBattlefield), null);
                Patch(h, loader, "LoadBattlePlanConfig", nameof(Guard.LoadBattlePlan), null);
            }

            var ticking = false;
            try
            {
                var type = Type.GetType("KingArt.GameCore.Internal.ApplicationUpdater.ApplicationUpdateBehaviour, KingArt.GameCore.Internal", false);
                var update = type == null ? null : AccessTools.Method(type, "Update");
                if (update != null)
                {
                    h.Patch(update, postfix: new HarmonyMethod(typeof(Keys), nameof(Keys.Tick)));
                    ticking = true;
                }
            }
            catch (Exception e)
            {
                Store.Log("HOOK FAILED update: " + e);
            }

            if (!guarded)
            {
                L.LogError("Map editor: the hooks that keep it from writing game files could not all be installed. "
                    + "The editor stays closed. See BepInEx/mapeditor/mapeditor.log.");
            }
            else if (!ticking)
            {
                L.LogError("Map editor: no per-frame hook, so the hotkey cannot work.");
            }
            else
            {
                L.LogInfo("Map editor ready: " + Keys.Describe() + " during a single-player match.");
            }

            Store.Log("ready: guards " + (guarded ? "installed" : "INCOMPLETE") + ", hotkey " + Keys.Describe()
                + (ticking ? "" : " (NO UPDATE HOOK)"));
        }

        static bool Patch(Harmony h, Type type, string method, string prefix, string postfix)
        {
            try
            {
                // Methods with array parameters have a second, convenience overload in the interop assemblies
                // (managed array). The real game method is the other one.
                System.Reflection.MethodInfo target = null;
                foreach (var candidate in AccessTools.GetDeclaredMethods(type))
                {
                    if (candidate.Name != method)
                    {
                        continue;
                    }

                    var managedArray = false;
                    foreach (var p in candidate.GetParameters())
                    {
                        managedArray |= p.ParameterType.IsArray;
                    }

                    if (target == null || !managedArray)
                    {
                        target = candidate;
                    }
                }

                if (target == null)
                {
                    Store.Log("HOOK TARGET MISSING " + type.Name + "." + method);
                    return false;
                }

                h.Patch(target,
                    prefix: prefix == null ? null : new HarmonyMethod(typeof(Guard), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(Guard), postfix));
                Store.Log("hooked " + type.Name + "." + method);
                return true;
            }
            catch (Exception e)
            {
                Store.Log("HOOK FAILED " + type.Name + "." + method + ": " + e);
                return false;
            }
        }
    }

    /// <summary>The hotkey.</summary>
    internal static class Keys
    {
        static Key _key = Key.E;
        static bool _ctrl, _shift, _alt;
        static int _frame = -1;
        static bool _noKeyboardNoted;

        internal static void Parse(string text)
        {
            var parts = (text ?? "").Split('+');
            for (var i = 0; i < parts.Length - 1; i++)
            {
                var m = parts[i].Trim().ToLowerInvariant();
                _ctrl |= m == "ctrl" || m == "control";
                _shift |= m == "shift";
                _alt |= m == "alt";
            }

            if (!Enum.TryParse(parts[parts.Length - 1].Trim(), true, out _key) || _key == Key.None)
            {
                Plugin.L.LogWarning("Map editor: '" + text + "' is not a key name; using Ctrl+Shift+E.");
                _key = Key.E;
                _ctrl = _shift = true;
                _alt = false;
            }

            if (_key == Key.F5 || _key == Key.F9)
            {
                Plugin.L.LogWarning("Map editor: " + _key + " is also the game's quick " + (_key == Key.F5 ? "save" : "load")
                    + "; the game will do that too when you press it. Pick another Hotkey.");
            }
        }

        internal static string Describe()
        {
            return (_ctrl ? "Ctrl+" : "") + (_shift ? "Shift+" : "") + (_alt ? "Alt+" : "") + _key;
        }

        /// <summary>Runs after the game's own per-frame update.</summary>
        public static void Tick()
        {
            try
            {
                Guard.Watch();
                var frame = UnityEngine.Time.frameCount;
                if (frame == _frame)
                {
                    return;
                }

                _frame = frame;
                var keyboard = Keyboard.current;
                if (keyboard == null)
                {
                    if (!_noKeyboardNoted)
                    {
                        _noKeyboardNoted = true;
                        Store.Log("no keyboard device yet; the hotkey waits for one");
                    }

                    return;
                }

                if (!keyboard[_key].wasPressedThisFrame
                    || (_ctrl && !keyboard.ctrlKey.isPressed)
                    || (_shift && !keyboard.shiftKey.isPressed)
                    || (_alt && !keyboard.altKey.isPressed))
                {
                    return;
                }

                Toggle();
            }
            catch (Exception e)
            {
                Store.LogFew("tick-error", e.ToString(), 5);
            }
        }

        static void Toggle()
        {
            if (!Guard.Ready)
            {
                Tell("the editor stays closed: the hooks that keep it from writing game files are not all in place", true);
                return;
            }

            var editor = Editor.Instance;
            if (editor == null)
            {
                Tell("the game has not created its editor yet (still starting up?)", true);
                return;
            }

            var wasOpen = Editor.IsActive;
            // The game's own handler for its "ToggleScriptingEditor" input: opens in a running local match, closes
            // (asking about unsaved changes) when open.
            var done = editor.ToggleScriptingEditor(true, false);
            if (done)
            {
                Tell(wasOpen ? "hotkey: asked the editor to close" : "hotkey: editor opening", false);
                return;
            }

            if (wasOpen)
            {
                Tell("hotkey: the editor did not close (a pop-up or a text box in it is open?)", true);
                return;
            }

            if (Plugin.OpenAnyway.Value)
            {
                Tell("hotkey: the game declined to open the editor; opening it anyway (OpenAnyway)", true);
                editor.Open(KingArt.ScriptingEditor.ScriptingEditorTarget.Default);
                return;
            }

            Tell("hotkey: the game declined to open the editor. It opens only while a single-player match is running "
                + "(not in the menus, a replay or multiplayer).", true);
        }

        static void Tell(string line, bool warn)
        {
            Store.Log(line);
            if (warn)
            {
                Plugin.L.LogWarning("Map editor: " + line);
            }
            else
            {
                Plugin.L.LogInfo("Map editor: " + line);
            }
        }
    }

    /// <summary>Where the editor's output is kept, and the plugin's own log.</summary>
    internal static class Store
    {
        internal static string Root, Session;
        static readonly Dictionary<string, int> Counts = new Dictionary<string, int>();

        internal static void Start(string root)
        {
            Root = root;
            Session = Path.Combine(root, "sessions", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            try
            {
                Directory.CreateDirectory(root);
                File.WriteAllText(Path.Combine(root, "mapeditor.log"), "");
            }
            catch
            {
                // logging is best effort
            }
        }

        internal static void Log(string line)
        {
            try
            {
                File.AppendAllText(Path.Combine(Root, "mapeditor.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + "\n");
            }
            catch
            {
                // never break the game over a log line
            }
        }

        /// <summary>Logs the first few lines per category, so a hook on a busy path cannot flood the file.</summary>
        internal static void LogFew(string category, string line, int max = 12)
        {
            Counts.TryGetValue(category, out var n);
            Counts[category] = n + 1;
            if (n < max)
            {
                Log(category + ": " + line);
            }
        }

        /// <summary>Writes one kept file; `part` is "opened" or "saved". Returns false if it could not be written.</summary>
        internal static bool Keep(string part, string rel, string text, byte[] bytes)
        {
            try
            {
                var target = Path.Combine(Session, part, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (bytes != null)
                {
                    File.WriteAllBytes(target, bytes);
                }
                else
                {
                    File.WriteAllText(target, text ?? "");
                }

                return true;
            }
            catch (Exception e)
            {
                Log("COULD NOT KEEP " + part + "/" + rel + ": " + e.Message);
                return false;
            }
        }
    }

    internal sealed class Kept
    {
        internal string Text;

        /// <summary>Made by this plugin from the editor's live data, not written by the editor.</summary>
        internal bool Snapshot;

        /// <summary>For a snapshot: the game has no file of its own at that path.</summary>
        internal bool OnlyCopy;
    }

    internal static class Guard
    {
        /// <summary>Every write hook is installed. Without that the editor is not allowed to open.</summary>
        internal static bool Ready;

        /// <summary>The editor has been opened in this run of the game; writes to game data are answered here.</summary>
        internal static bool Armed;

        /// <summary>Kept text files by lower-case path below the game's data root ("config/scenarios/x.json").</summary>
        static readonly Dictionary<string, Kept> Files = new Dictionary<string, Kept>(StringComparer.Ordinal);
        static readonly HashSet<string> Deleted = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Paths already looked for in memory (see Materialize), found or not.</summary>
        static readonly HashSet<string> Tried = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Lower-case ids of maps the game has no files for (maps another plugin built in memory).</summary>
        static readonly HashSet<string> MemoryOnly = new HashSet<string>(StringComparer.Ordinal);
        static bool _resolving;
        static string _installRoot, _bepInExRoot;
        static DateTime _activeSince = DateTime.MaxValue;
        static bool _wasActive;

        /// <summary>
        /// The editor writes the map back by itself while it opens. Those writes are the map as it was, not an edit:
        /// anything written before the editor is up, or in its first seconds, counts as that.
        /// </summary>
        static bool Automatic
        {
            get
            {
                Watch();
                return !_wasActive || (DateTime.Now - _activeSince).TotalSeconds < 3;
            }
        }

        internal static void Watch()
        {
            if (!Armed)
            {
                return;
            }

            bool active;
            try
            {
                active = Editor.IsActive;
            }
            catch
            {
                return;
            }

            if (active && !_wasActive)
            {
                _activeSince = DateTime.Now;
                Store.Log("the editor is open");
            }
            else if (!active && _wasActive)
            {
                _activeSince = DateTime.MaxValue;
                Store.Log("the editor is closed");
            }

            _wasActive = active;
        }

        /// <summary>
        /// Is `path` game data? Then `rel` is its place below the kept-files folder. Game data means the game's
        /// virtual folders (paths starting with two slashes, like \\config\Scenarios\x.json) and anything inside
        /// the game's install folder other than BepInEx. The user's own folders (saves, settings) are left alone.
        /// </summary>
        internal static bool IsGameData(string path, out string rel)
        {
            rel = null;
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            var p = path.Replace('\\', '/');
            if (p.StartsWith("//", StringComparison.Ordinal))
            {
                rel = Clean(p.TrimStart('/'));
                return rel.Length > 0;
            }

            try
            {
                if (_installRoot == null)
                {
                    var exeFolder = Path.GetFullPath(Paths.GameRootPath).Replace('\\', '/').TrimEnd('/');
                    var parent = Path.GetDirectoryName(Paths.GameRootPath);
                    // The game's Config and Lang folders sit one level above the folder with the exe.
                    _installRoot = parent != null && File.Exists(Path.Combine(parent, "Config", "config.dat"))
                        ? Path.GetFullPath(parent).Replace('\\', '/').TrimEnd('/')
                        : exeFolder;
                    _bepInExRoot = Path.GetFullPath(Paths.BepInExRootPath).Replace('\\', '/').TrimEnd('/');
                }

                var full = Path.GetFullPath(path).Replace('\\', '/');
                if (full.StartsWith(_bepInExRoot + "/", StringComparison.OrdinalIgnoreCase)
                    || !full.StartsWith(_installRoot + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                rel = Clean("game/" + full.Substring(_installRoot.Length + 1));
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Keeps a path inside the kept-files folder: no "..", no drive letters.</summary>
        static string Clean(string rel)
        {
            var parts = new List<string>();
            foreach (var part in rel.Split('/'))
            {
                if (part.Length == 0 || part == "." || part == "..")
                {
                    continue;
                }

                parts.Add(part.Replace(':', '_'));
            }

            return string.Join("/", parts);
        }

        public static bool EditorOpens()
        {
            if (!Ready)
            {
                Store.Log("REFUSED: the editor tried to open without the write hooks in place");
                Plugin.L.LogError("Map editor: the editor was kept closed because its writes cannot be intercepted.");
                return false;
            }

            if (!Armed)
            {
                Armed = true;
                Store.Log("the editor is opening for the first time in this run: from now on its writes to game data are "
                    + "kept in " + Store.Session + " and not written");
                Plugin.L.LogWarning("Map editor: the editor has been opened. Restart the game before playing multiplayer "
                    + "or anything that should use the unedited maps.");
            }
            else
            {
                Store.Log("the editor is opening");
            }

            return true;
        }

        public static bool Minimap()
        {
            if (Plugin.BakeMinimap.Value)
            {
                Store.Log("minimap: the editor renders one into DawnOfWar4_Data/ScenarioImages (BakeMinimap is on)");
                return true;
            }

            Store.LogFew("minimap", "the editor wanted to render a minimap picture into the game folder; skipped (BakeMinimap is off)", 3);
            return false;
        }

        public static bool WriteText(string __0, string __1)
        {
            if (!Armed || !IsGameData(__0, out var rel))
            {
                return true;
            }

            try
            {
                var part = Automatic ? "opened" : "saved";
                var kept = Store.Keep(part, rel, __1, null);
                var key = rel.ToLowerInvariant();
                Files[key] = new Kept { Text = __1 ?? "" };
                Deleted.Remove(key);
                Store.Log((part == "saved" ? "SAVED " : "written on opening: ") + rel + " (" + (__1 == null ? 0 : __1.Length)
                    + " chars)" + (kept ? "" : " - NOT KEPT ON DISK"));
                SnapshotBattlefield(rel, part);
            }
            catch (Exception e)
            {
                Store.Log("write of " + __0 + " blocked; keeping it failed: " + e);
            }

            return false;
        }

        public static bool WriteBytes(string __0, Il2CppStructArray<byte> __1)
        {
            if (!Armed || !IsGameData(__0, out var rel))
            {
                return true;
            }

            try
            {
                var n = __1 == null ? 0 : __1.Length;
                var data = new byte[n];
                for (var i = 0; i < n; i++)
                {
                    data[i] = __1[i];
                }

                var part = Automatic ? "opened" : "saved";
                var kept = Store.Keep(part, rel, null, data);
                Store.Log((part == "saved" ? "SAVED " : "written on opening: ") + rel + " (" + n + " bytes)" + (kept ? "" : " - NOT KEPT ON DISK"));
            }
            catch (Exception e)
            {
                Store.Log("write of " + __0 + " blocked; keeping it failed: " + e);
            }

            return false;
        }

        public static bool WriteLines(string __0)
        {
            if (!Armed || !IsGameData(__0, out var rel))
            {
                return true;
            }

            Store.Log("blocked a line-by-line write of " + rel + " (its content was not kept)");
            return false;
        }

        public static bool Delete(string __0)
        {
            if (!Armed || !IsGameData(__0, out var rel))
            {
                return true;
            }

            var key = rel.ToLowerInvariant();
            Files.Remove(key);
            Deleted.Add(key);
            Store.Log("blocked the deletion of " + rel);
            return false;
        }

        public static bool CreateDirectory(string __0)
        {
            if (!Armed || !IsGameData(__0, out var rel))
            {
                return true;
            }

            Store.LogFew("mkdir", "blocked a new folder " + rel, 20);
            return false;
        }

        /// <summary>
        /// The editor writes the scenario and the battle plan when it opens, but the battlefield only when it was
        /// changed. Keep a copy of the battlefield it is working on next to them, so a session folder is a whole map
        /// (and so a map that is not in the game's own files can be reloaded when the editor closes).
        /// </summary>
        static void SnapshotBattlefield(string rel, string part)
        {
            try
            {
                var lower = rel.ToLowerInvariant();
                if (!lower.StartsWith("config/scenarios/", StringComparison.Ordinal) || !lower.EndsWith(".json", StringComparison.Ordinal))
                {
                    return;
                }

                var id = Path.GetFileNameWithoutExtension(rel);
                var battlefield = Editor.BattlefieldConfig;
                if (battlefield == null || battlefield.Identifier != id)
                {
                    Store.Log("no battlefield copy for " + id + ": the editor holds "
                        + (battlefield == null ? "none" : "'" + battlefield.Identifier + "'"));
                    return;
                }

                var path = BattleSerializationUtil.GetBattlefieldConfigPath(id);
                if (!IsGameData(path, out var battlefieldRel))
                {
                    Store.Log("no battlefield copy for " + id + ": unexpected path " + path);
                    return;
                }

                var key = battlefieldRel.ToLowerInvariant();
                if (Files.TryGetValue(key, out var have) && !have.Snapshot)
                {
                    return; // the editor saved the battlefield itself; that is the one to keep
                }

                // Asked before the copy is registered, so the answer is about the game's own files.
                var gameHasIt = FileUtil.Exists(path);
                var json = NJ.JsonConvert.SerializeObject(battlefield, NJ.Formatting.Indented, BattleSerializationUtil.SerializerSettings);
                Files[key] = new Kept { Text = json, Snapshot = true, OnlyCopy = !gameHasIt };
                Store.Keep(part, battlefieldRel, json, null);
                Store.Log("battlefield copy kept: " + battlefieldRel + " (" + json.Length + " chars"
                    + (gameHasIt ? "" : "; the game has no file of its own for this map") + ")");
            }
            catch (Exception e)
            {
                Store.Log("battlefield copy failed: " + e.Message);
            }
        }

        /// <summary>
        /// The editor loads the map it opens from files. A map that another plugin built in memory (CustomMaps does
        /// that) has none, and the editor would open an empty battle plan and then refuse to close. So when the game
        /// asks for a scenario, battlefield or battle plan file that does not exist, but the game can load a config
        /// of that name, that config is written out as text and handed over as the file.
        /// </summary>
        static bool Materialize(string path, string rel)
        {
            var key = rel.ToLowerInvariant();
            if (_resolving || !key.EndsWith(".json", StringComparison.Ordinal))
            {
                return false;
            }

            var kind = 0;
            var folders = new[] { "config/scenarios/", "config/battlefields/", "config/battleplans/" };
            for (var i = 0; i < folders.Length; i++)
            {
                if (key.StartsWith(folders[i], StringComparison.Ordinal) && key.IndexOf('/', folders[i].Length) < 0)
                {
                    kind = i + 1;
                }
            }

            if (kind == 0 || !Tried.Add(key))
            {
                return false;
            }

            _resolving = true;
            try
            {
                if (FileUtil.Exists(path))
                {
                    return false; // the game has this file itself
                }

                var id = Path.GetFileNameWithoutExtension(rel);
                Il2CppSystem.Object config = null;
                string named = null;
                if (kind == 1)
                {
                    var c = BattleSerializationUtil.LoadScenarioConfig(id, false, true);
                    config = c;
                    named = c == null ? null : c.Identifier;
                }
                else if (kind == 2)
                {
                    var c = BattleSerializationUtil.LoadBattlefieldConfig(id, false, true);
                    config = c;
                    named = c == null ? null : c.Identifier;
                }
                else
                {
                    var c = BattleSerializationUtil.LoadBattlePlanConfig(id);
                    config = c;
                    named = c == null ? null : c.Identifier;
                }

                if (config == null || named != id)
                {
                    return false;
                }

                var json = NJ.JsonConvert.SerializeObject(config, NJ.Formatting.Indented, BattleSerializationUtil.SerializerSettings);
                Files[key] = new Kept { Text = json, Snapshot = true, OnlyCopy = true };
                MemoryOnly.Add(id.ToLowerInvariant());
                Store.Log("the game has no file " + rel + "; made one from the map in memory (" + json.Length + " chars)");
                return true;
            }
            catch (Exception e)
            {
                Store.LogFew("materialize", rel + ": " + e.Message, 10);
                return false;
            }
            finally
            {
                _resolving = false;
            }
        }

        /// <summary>
        /// For a map that exists only in memory, the plugin that built it answers these loads itself, with the map as
        /// it built it. Once the editor has written that map, its version is the newer one.
        /// </summary>
        static bool Written<T>(string folder, string id, out T config) where T : Il2CppObjectBase
        {
            config = null;
            if (!Armed || _resolving || string.IsNullOrEmpty(id) || !MemoryOnly.Contains(id.ToLowerInvariant())
                || !Files.TryGetValue(folder + id.ToLowerInvariant() + ".json", out var kept) || kept.Snapshot)
            {
                return false;
            }

            try
            {
                var loaded = NJ.JsonConvert.DeserializeObject(kept.Text, Il2CppType.Of<T>(), BattleSerializationUtil.SerializerSettings);
                config = loaded == null ? null : loaded.Cast<T>();
                Store.LogFew("load", "the game loaded " + folder + id + " and got the editor's version", 40);
                return config != null;
            }
            catch (Exception e)
            {
                Store.LogFew("load-error", folder + id + ": " + e.Message, 10);
                return false;
            }
        }

        [HarmonyPriority(Priority.First)]
        public static bool LoadScenario(string __0, ref ScenarioConfig __result)
        {
            if (!Written("config/scenarios/", __0, out ScenarioConfig config))
            {
                return true;
            }

            __result = config;
            return false;
        }

        [HarmonyPriority(Priority.First)]
        public static bool LoadBattlefield(string __0, ref BattlefieldConfig __result)
        {
            if (!Written("config/battlefields/", __0, out BattlefieldConfig config))
            {
                return true;
            }

            __result = config;
            return false;
        }

        [HarmonyPriority(Priority.First)]
        public static bool LoadBattlePlan(string __0, ref BattlePlanConfig __result)
        {
            if (!Written("config/battleplans/", __0, out BattlePlanConfig config))
            {
                return true;
            }

            __result = config;
            return false;
        }

        // Other plugins hook the same two methods (CustomMaps adds files of its own); the editor's version of a file
        // is the newer one, so these answer last (Exists) and first (ReadAllText).
        [HarmonyPriority(Priority.Last)]
        public static void ExistsAfter(string __0, ref bool __result)
        {
            if (!Armed || !IsGameData(__0, out var rel))
            {
                return;
            }

            var key = rel.ToLowerInvariant();
            if (Files.ContainsKey(key))
            {
                __result = true;
            }
            else if (Deleted.Contains(key))
            {
                __result = false;
            }
            else if (!__result && Materialize(__0, rel))
            {
                __result = true;
            }
        }

        [HarmonyPriority(Priority.First)]
        public static bool ReadText(string __0, ref string __result)
        {
            if (!Armed || !IsGameData(__0, out var rel))
            {
                return true;
            }

            var key = rel.ToLowerInvariant();
            if (!Files.TryGetValue(key, out var kept) && (!Materialize(__0, rel) || !Files.TryGetValue(key, out kept)))
            {
                return true;
            }

            if (kept.Snapshot && !kept.OnlyCopy)
            {
                return true; // the game's own file says the same thing
            }

            Store.LogFew("read", "the game read " + rel + " and got the editor's version", 40);
            __result = kept.Text;
            return false;
        }
    }
}
