using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Util;
using KingArt.Serialization;
using NJ = Newtonsoft.Json;

namespace DoW4CustomMaps
{
    /// <summary>
    /// Adds extra skirmish maps to the game.
    ///
    /// Recipes (the normal way): every BepInEx/plugins/DoW4CustomMaps/recipes/*.json describes a map as a list of
    /// changes to a map that ships with the game (see <see cref="Recipe"/>). At startup the plugin reads the game's
    /// own copy of that map, applies the changes and registers the result. A recipe holds no game data.
    ///
    /// Packs (for development): a folder BepInEx/plugins/DoW4CustomMaps/maps/&lt;scenario id&gt;/ holding scenario.json,
    /// battlefield.json and battleplan.json (the three configs the game keeps per scenario, in the game's own JSON
    /// form) plus meta.json with a title and description. A pack may also hold a config/ folder: every file in it is
    /// shown to the game as if it were in the game's own config tree at the same relative path (used for base
    /// templates, config/ScriptingTemplates/BaseTemplates/&lt;id&gt;.json). Packs are made by tools/make_pack.py and
    /// contain game data, so they are not for sharing. A pack wins over a recipe with the same id.
    ///
    /// The configs are deserialized with the game's serializer and added to ConfigService's tables after the game has
    /// filled them, so the skirmish map list sees them. Nothing is written to the game's files.
    /// </summary>
    [BepInPlugin("narfman0.dow4.custommaps", "DoW4 Custom Maps", "0.4.1")]
    public sealed class Plugin : BasePlugin
    {
        internal static ManualLogSource L;
        internal static ConfigEntry<bool> LocalizeHook;
        internal static ConfigEntry<bool> Diagnostics;
        internal static ConfigEntry<bool> FixLobbyRows;
        internal static ConfigEntry<bool> FixLobbyMenus;
        internal static ConfigEntry<bool> FixLobbyScroll;

        public override void Load()
        {
            L = Log;
            LocalizeHook = Config.Bind("General", "LocalizeHook", true,
                "Give custom maps their title and description by answering the game's text lookups for them.");
            Diagnostics = Config.Bind("General", "Diagnostics", false,
                "Write every built map to BepInEx/dumps/CustomMaps (for recipe authors; the files hold game data).");
            FixLobbyRows = Config.Bind("Lobby", "FixLobbyRows", true,
                "Keep lobby rows beyond the sixth between refreshes instead of rebuilding them (stops rows 7 and 8 flickering). Turn off for the old behaviour.");
            FixLobbyMenus = Config.Bind("Lobby", "FixLobbyMenus", true,
                "Keep the players panel open while a slot menu or dropdown on a map with more than six slots is open, so menus that open below the panel (row 8) can be clicked. Turn off for the old behaviour.");
            FixLobbyScroll = Config.Bind("Lobby", "FixLobbyScroll", true,
                "Only your own scrolling moves the lobby list on a map with more than six slots; opening a slot menu, adding an AI or a player joining no longer sends it to the top. Turn off for the old behaviour.");
            Diag.Dir = Path.Combine(Paths.BepInExRootPath, "dumps", "CustomMaps");
            Directory.CreateDirectory(Diag.Dir);
            File.WriteAllText(Diag.LogPath, "");

            var home = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            Maps.Discover(Path.Combine(home, "maps"));
            Maps.DiscoverRecipes(Path.Combine(home, "recipes"));
            if (Maps.All.Count == 0)
            {
                L.LogInfo("No map recipes or packs found; nothing to do.");
                return;
            }

            var h = new Harmony("narfman0.dow4.custommaps");
            Patch(h, typeof(ConfigService), "InitAvailableScenarios", null, nameof(Hooks.InitPostfix));
            Patch(h, typeof(ConfigService), "GetFilteredScenarioConfigs", nameof(Hooks.FilterPrefix), null);
            Patch(h, typeof(BattleSerializationUtil), "LoadScenarioConfig", nameof(Hooks.LoadScenarioPrefix), null);
            Patch(h, typeof(BattleSerializationUtil), "LoadBattlefieldConfig", nameof(Hooks.LoadBattlefieldPrefix), null);
            Patch(h, typeof(BattleSerializationUtil), "LoadBattlePlanConfig", nameof(Hooks.LoadBattlePlanPrefix), null);
            // Some maps come with base blueprints (build layouts for the AI), stored in a folder named after the map.
            Patch(h, typeof(BattleSerializationUtil), "GetCustomBaseBlueprintPath", nameof(Hooks.BlueprintFolderPrefix), null);
            Patch(h, typeof(BattleSerializationUtil), "GetCustomBaseBlueprintPaths", nameof(Hooks.BlueprintFolderPrefix), null);
            if (LocalizeHook.Value)
            {
                // LocalizationService.Localize cannot be hooked (its TextReplacement[] parameter has no usable interop
                // form), so the text table one level below it is hooked instead.
                var texts = typeof(KingArt.Localization.Internal.Text.LocalizationTextManager);
                Patch(h, texts, "LocalizeString", null, nameof(Hooks.LocalizePostfix));
                Patch(h, texts, "HasKey", null, nameof(Hooks.HasKeyPostfix));
                Patch(h, typeof(KingArt.Localization.Internal.LocalizationService), "HasKey", null, nameof(Hooks.HasKeyPostfix));
            }

            // Art (list thumbnail, minimap, loading picture) is looked up by scenario id; custom maps borrow the art
            // of the map they were made from.
            var images = typeof(KingArt.Ui.Public.MVVM.ImageBinding);
            Patch(h, images, "TryLoadSynchronously", nameof(Hooks.ImageKeyPrefix), null);
            Patch(h, images, "AsyncLoadImage", nameof(Hooks.ImageKeyPrefix), null);
            Patch(h, typeof(KingArt.Application.LoadingManager), "HasKeyArtwork", nameof(Hooks.KeyArtPrefix), null);

            // The skirmish lobby draws 6 rows whatever the map; give maps with more slots a row for each.
            // The prefix keeps those rows across refreshes.
            Patch(h, typeof(KingArt.UI.ViewModels.PartyLobbyViewModel), "RefreshPlayerSlots", nameof(Hooks.LobbyRowsPrefix), nameof(Hooks.LobbyRowsPostfix));
            // Keep the players panel open while a row menu is open; rows 7+ open their menus below it.
            Patch(h, typeof(KingArt.UI.ViewModels.PartyLobbyViewModel), "IsChangingPlayerColor", null, nameof(Hooks.KeepMenusOpenPostfix));
            if (FixLobbyScroll.Value)
            {
                try
                {
                    LobbyScrollKeeper.Instance = AddComponent<LobbyScrollKeeper>();
                    LobbyScrollKeeper.Instance.enabled = false;
                }
                catch (Exception e)
                {
                    Diag.Log("could not create lobby scroll keeper: " + e);
                }

                // These five run only on actual scroll input, never on layout changes or slot menus.
                Patch(h, typeof(UnityEngine.UI.ScrollRect), "OnScroll", nameof(Hooks.PlayerScrollPrefix), null);
                Patch(h, typeof(UnityEngine.UI.ScrollRect), "OnDrag", nameof(Hooks.PlayerScrollPrefix), null);
                Patch(h, typeof(UnityEngine.UI.Scrollbar), "OnPointerDown", nameof(Hooks.PlayerScrollPrefix), null);
                Patch(h, typeof(UnityEngine.UI.Scrollbar), "OnDrag", nameof(Hooks.PlayerScrollPrefix), null);
                Patch(h, typeof(UnityEngine.UI.Scrollbar), "OnMove", nameof(Hooks.PlayerScrollPrefix), null);
            }

            if (Maps.Files.Count > 0)
            {
                var files = typeof(KingArt.GameCore.Utils.FileUtil);
                Patch(h, files, "Exists", null, nameof(Hooks.FileExistsPostfix));
                Patch(h, files, "DirectoryExists", null, nameof(Hooks.FolderExistsPostfix));
                Patch(h, files, "ReadAllText", nameof(Hooks.FileReadPrefix), null);
                Patch(h, files, "GetFiles", null, nameof(Hooks.FileListPostfix));
            }

            L.LogInfo("Custom maps armed: " + Maps.All.Count + " map(s): " + string.Join(", ", Maps.All.Keys));
        }

        static void Patch(Harmony h, Type type, string method, string prefix, string postfix)
        {
            try
            {
                // The interop assemblies carry a second, convenience overload for methods with array parameters
                // (managed array instead of Il2CppReferenceArray). The real game method is the Il2Cpp-array one.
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
                    L.LogError("Hook target missing: " + type.Name + "." + method);
                    return;
                }

                h.Patch(target,
                    prefix: prefix == null ? null : new HarmonyMethod(typeof(Hooks), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(Hooks), postfix));
                Diag.Log("hooked " + type.Name + "." + method);
            }
            catch (Exception e)
            {
                L.LogError("Could not hook " + type.Name + "." + method + ": " + e.Message);
                Diag.Log("HOOK FAILED " + type.Name + "." + method + ": " + e);
            }
        }
    }

    internal static class Diag
    {
        internal static string Dir;
        internal static string LogPath => Path.Combine(Dir, "custommaps.log");
        static readonly Dictionary<string, int> Counts = new Dictionary<string, int>();

        internal static void Log(string line)
        {
            try
            {
                File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + "\n");
            }
            catch
            {
                // diagnostics must never break the game
            }
        }

        /// <summary>Logs the first few occurrences per category, so a hook on a hot path cannot flood the file.</summary>
        internal static void LogFew(string category, string line, int max = 12)
        {
            Counts.TryGetValue(category, out var n);
            Counts[category] = n + 1;
            if (n < max)
            {
                Log(category + ": " + line);
            }
        }
    }

    internal sealed class Map
    {
        internal string Id, ScenarioJson, BattlefieldJson, BattlePlanJson, Title, Description, ArtSource;
        internal ScenarioConfig Scenario;
        internal BattlefieldConfig Battlefield;
        internal BattlePlanConfig BattlePlan;
        internal bool Ready, Failed;

        /// <summary>Set for maps that are built from the game's own data at startup.</summary>
        internal Recipe Recipe;
        internal ExtraFile TemplateFile;

        /// <summary>Set for scripted missions that come as changes to one of the game's own missions.</summary>
        internal MissionPatch Patch;
    }

    /// <summary>A file shown to the game as part of its config tree.</summary>
    internal sealed class ExtraFile
    {
        internal string Name, Content;

        /// <summary>Set when the content is built from a recipe the first time the game asks about the file.</summary>
        internal Map Owner;
        internal bool Failed;
        internal bool Ready => Content != null;
    }

    internal static class Maps
    {
        internal static readonly Dictionary<string, Map> All = new Dictionary<string, Map>(StringComparer.Ordinal);

        /// <summary>Texts a pack brings for its own keys (objectives, dialog lines, messages): lower-case key -> text.</summary>
        internal static readonly Dictionary<string, string> Texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Extra config files: normalized path below the config root -> file.</summary>
        internal static readonly Dictionary<string, ExtraFile> Files = new Dictionary<string, ExtraFile>(StringComparer.Ordinal);

        internal static void DiscoverRecipes(string root)
        {
            if (!Directory.Exists(root))
            {
                Diag.Log("no recipes folder at " + root);
                return;
            }

            var files = Directory.GetFiles(root, "*.json");
            Array.Sort(files, StringComparer.Ordinal);
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                try
                {
                    var r = Recipe.Parse(File.ReadAllText(file));
                    if (All.ContainsKey(r.Id))
                    {
                        Diag.Log("recipe " + name + ": a map with id " + r.Id + " is already there; recipe not used");
                        continue;
                    }

                    var m = new Map { Id = r.Id, Title = r.Title, Description = r.Description, ArtSource = r.Art ?? r.Source, Recipe = r };
                    if (r.EditsBaseTemplate)
                    {
                        m.TemplateFile = new ExtraFile { Name = r.TemplateId + ".json", Owner = m };
                        Files[Normalize("/config/ScriptingTemplates/BaseTemplates/" + m.TemplateFile.Name)] = m.TemplateFile;
                    }

                    All[r.Id] = m;
                    Diag.Log("recipe found: " + name + " -> " + r.Id + " (from " + r.Source + ")");
                }
                catch (Exception e)
                {
                    Plugin.L.LogError("Recipe " + name + " could not be used: " + e.Message);
                    Diag.Log("RECIPE READ FAILED " + name + ": " + e);
                }
            }
        }

        static void Fail(Map m, string step, Exception e)
        {
            m.Failed = true;
            Plugin.L.LogError("Custom map " + m.Id + " was not added (" + step + "): " + e.Message);
            Diag.Log("MAP FAILED " + m.Id + " (" + step + "): " + e);
        }

        static void CheckFingerprint(Map m, string what, string expected, string actual)
        {
            Diag.Log(m.Id + ": fingerprint of the game's " + what + " is " + actual
                + (string.IsNullOrEmpty(expected) ? "" : expected == actual ? " (as the recipe expects)" : " (the recipe expects " + expected + ")"));
            if (!string.IsNullOrEmpty(expected) && expected != actual)
            {
                Plugin.L.LogWarning("Custom map " + m.Id + ": the game's " + what + " differs from the version this recipe was "
                    + "written for (a game update?). The map is built anyway; if it misbehaves, look for an updated recipe.");
            }
        }

        static void WriteBuilt(Map m, string name, string content)
        {
            if (!Plugin.Diagnostics.Value)
            {
                return;
            }

            try
            {
                var dir = Path.Combine(Diag.Dir, "built", m.Id);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, name), content);
            }
            catch (Exception e)
            {
                Diag.Log("could not write built " + name + " for " + m.Id + ": " + e.Message);
            }
        }

        /// <summary>
        /// Makes sure a file has content. For a recipe's base layout that means reading the game's own layout (it sits
        /// in the same folder as `path`) and applying the recipe; done once, the first time the game asks.
        /// </summary>
        internal static bool Ensure(ExtraFile f, string path)
        {
            if (f.Content != null)
            {
                return true;
            }

            var m = f.Owner;
            if (f.Failed || m == null || m.Recipe == null || m.Failed)
            {
                return false;
            }

            try
            {
                var cut = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
                var sourcePath = path.Substring(0, cut + 1) + m.Recipe.BaseTemplate + ".json";
                var text = KingArt.GameCore.Utils.FileUtil.ReadAllText(sourcePath);
                if (string.IsNullOrEmpty(text))
                {
                    throw new RecipeException("the game has no base layout '" + m.Recipe.BaseTemplate + "'");
                }

                CheckFingerprint(m, "base layout", m.Recipe.ExpectBaseTemplate, MapBuilder.Fingerprint(text));
                f.Content = MapBuilder.BuildBaseTemplate(m.Recipe, text);
                Diag.Log("built base layout " + f.Name + " from " + sourcePath + " (" + f.Content.Length + " chars)");
                WriteBuilt(m, "basetemplate.json", f.Content);
                return true;
            }
            catch (Exception e)
            {
                f.Failed = true;
                Fail(m, "base layout", e);
                return false;
            }
        }

        /// <summary>The game's own scenario, battlefield and battle plan of a map, as JSON text.</summary>
        static string[] GameMap(string id)
        {
            var settings = BattleSerializationUtil.SerializerSettings;
            ScenarioConfig scenario;
            BattlefieldConfig battlefield;
            BattlePlanConfig plan;
            try
            {
                scenario = BattleSerializationUtil.LoadScenarioConfig(id, true, true);
                battlefield = BattleSerializationUtil.LoadBattlefieldConfig(id, true, true);
                plan = BattleSerializationUtil.LoadBattlePlanConfig(id);
            }
            catch (Exception e)
            {
                throw new RecipeException("the game's map '" + id + "' could not be loaded: " + e.Message);
            }

            if (scenario == null || battlefield == null || plan == null)
            {
                throw new RecipeException("this version of the game has no map '" + id + "'");
            }

            return new[] { NJ.JsonConvert.SerializeObject(scenario, NJ.Formatting.None, settings), NJ.JsonConvert.SerializeObject(battlefield, NJ.Formatting.None, settings),
                NJ.JsonConvert.SerializeObject(plan, NJ.Formatting.None, settings) };
        }

        /// <summary>
        /// A scripted mission's three configs from the game's own copy of its canvas. Unlike a map recipe it names entries by their
        /// place in a list, so on another version of that mission it could change the wrong thing: then it is not built at all.
        /// </summary>
        static void BuildFromPatch(Map m)
        {
            var canvas = GameMap(m.Patch.Canvas);
            var print = MapBuilder.Fingerprint(canvas);
            Diag.Log(m.Id + ": fingerprint of the game's mission " + m.Patch.Canvas + " is " + print);
            if (m.Patch.Expect != print)
            {
                throw new RecipeException("the game's mission '" + m.Patch.Canvas + "' differs from the version this mission was made for (a game update?). It needs an updated download");
            }

            var made = m.Patch.Apply(canvas);
            m.ScenarioJson = made[0];
            m.BattlefieldJson = made[1];
            m.BattlePlanJson = made[2];
            Diag.Log("built " + m.Id + " from " + m.Patch.Canvas);
            WriteBuilt(m, "scenario.json", made[0]);
            WriteBuilt(m, "battlefield.json", made[1]);
            WriteBuilt(m, "battleplan.json", made[2]);
        }

        /// <summary>Builds a recipe map's three configs (as JSON text) from the game's own copy of the source map.</summary>
        static void BuildFromRecipe(Map m)
        {
            var r = m.Recipe;
            var texts = GameMap(r.Source);
            string s = texts[0], b = texts[1], p = texts[2];
            CheckFingerprint(m, "map data", r.ExpectConfigs, MapBuilder.Fingerprint(s, b, p));
            MapBuilder.BuildConfigs(r, s, b, p, out var scenarioJson, out var battlefieldJson, out var planJson);
            m.ScenarioJson = scenarioJson;
            m.BattlefieldJson = battlefieldJson;
            m.BattlePlanJson = planJson;
            Diag.Log("built " + m.Id + " from " + r.Source + " (" + scenarioJson.Length + " / " + battlefieldJson.Length + " / "
                + planJson.Length + " chars)");
            WriteBuilt(m, "scenario.json", scenarioJson);
            WriteBuilt(m, "battlefield.json", battlefieldJson);
            WriteBuilt(m, "battleplan.json", planJson);
            if (Plugin.Diagnostics.Value)
            {
                WriteBlueprints(m, p);
            }
        }

        /// <summary>Diagnostics: copies of the base blueprints the source map's battle plan names.</summary>
        static void WriteBlueprints(Map m, string planJson)
        {
            try
            {
                var seen = new HashSet<string>();
                foreach (System.Text.RegularExpressions.Match match in
                    System.Text.RegularExpressions.Regex.Matches(planJson, "\"BlueprintIdentifier\"\\s*:\\s*\"([^\"]+)\""))
                {
                    var id = match.Groups[1].Value;
                    if (!seen.Add(id))
                    {
                        continue;
                    }

                    var path = BattleSerializationUtil.GetCustomBaseBlueprintPath(m.Recipe.Source, id);
                    if (!KingArt.GameCore.Utils.FileUtil.Exists(path))
                    {
                        path = BattleSerializationUtil.GetTemplateBaseBlueprintPath(id);
                    }

                    var found = KingArt.GameCore.Utils.FileUtil.Exists(path);
                    Diag.LogFew("blueprint-file", path + (found ? "" : " MISSING"), 4);
                    if (found)
                    {
                        WriteBuilt(m, "blueprint_" + id + ".json", KingArt.GameCore.Utils.FileUtil.ReadAllText(path));
                    }
                }
            }
            catch (Exception e)
            {
                Diag.Log("blueprint dump failed: " + e.Message);
            }
        }

        /// <summary>The game's map a custom map was made from, or null for any other id.</summary>
        internal static string SourceOf(string id)
        {
            if (id == null || !All.TryGetValue(id, out var m))
            {
                return null;
            }

            return m.Recipe != null ? m.Recipe.Source : m.ArtSource;
        }

        /// <summary>Asset keys that start with a custom map's id are pointed at the map whose art it borrows.</summary>
        internal static string ArtKey(string key)
        {
            if (key == null || key.Length < 12)
            {
                return key;
            }

            Map best = null;
            foreach (var m in All.Values)
            {
                if (m.ArtSource != null && key.StartsWith(m.Id, StringComparison.OrdinalIgnoreCase)
                    && (best == null || m.Id.Length > best.Id.Length))
                {
                    best = m;
                }
            }

            if (best == null)
            {
                return key;
            }

            var redirected = best.ArtSource + key.Substring(best.Id.Length);
            Diag.LogFew("art:" + key, "'" + key + "' -> '" + redirected + "'", 1);
            return redirected;
        }

        /// <summary>Lower case, forward slashes, and only the part below the game's config root.</summary>
        internal static string Normalize(string path)
        {
            if (path == null)
            {
                return "";
            }

            var p = path.Replace('\\', '/').ToLowerInvariant();
            var i = p.LastIndexOf("/config/", StringComparison.Ordinal);
            return (i >= 0 ? p.Substring(i + 8) : p).Trim('/');
        }

        internal static void Discover(string root)
        {
            if (!Directory.Exists(root))
            {
                Diag.Log("no maps folder at " + root);
                return;
            }

            foreach (var dir in Directory.GetDirectories(root))
            {
                var id = Path.GetFileName(dir);
                try
                {
                    var m = new Map { Id = id, Title = id, Description = "" };
                    var patch = Path.Combine(dir, "patch.json");
                    if (File.Exists(patch))
                    {
                        m.Patch = MissionPatch.Parse(File.ReadAllText(patch));
                    }
                    else
                    {
                        m.ScenarioJson = File.ReadAllText(Path.Combine(dir, "scenario.json"));
                        m.BattlefieldJson = File.ReadAllText(Path.Combine(dir, "battlefield.json"));
                        m.BattlePlanJson = File.ReadAllText(Path.Combine(dir, "battleplan.json"));
                    }

                    var metaPath = Path.Combine(dir, "meta.json");
                    if (File.Exists(metaPath))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                        if (doc.RootElement.TryGetProperty("title", out var t))
                        {
                            m.Title = t.GetString();
                        }

                        if (doc.RootElement.TryGetProperty("description", out var d))
                        {
                            m.Description = d.GetString();
                        }

                        // "texts": the pack's own text keys (a scripted mission's objectives, dialog lines and messages).
                        if (doc.RootElement.TryGetProperty("texts", out var texts))
                        {
                            foreach (var text in texts.EnumerateObject())
                            {
                                Texts[text.Name] = text.Value.GetString();
                            }
                        }

                        // "art" names the scenario whose pictures to use; by default the map this one was made from.
                        if (doc.RootElement.TryGetProperty("art", out var a) || doc.RootElement.TryGetProperty("source", out a))
                        {
                            m.ArtSource = a.GetString();
                        }
                    }

                    All[id] = m;
                    var extra = Path.Combine(dir, "config");
                    if (Directory.Exists(extra))
                    {
                        foreach (var f in Directory.GetFiles(extra, "*", SearchOption.AllDirectories))
                        {
                            var key = Normalize("/config/" + Path.GetRelativePath(extra, f));
                            Files[key] = new ExtraFile { Name = Path.GetFileName(f), Content = File.ReadAllText(f) };
                            Diag.Log("extra config file: " + key);
                        }
                    }

                    Diag.Log("pack found: " + id + (m.Patch != null ? " (changes to " + m.Patch.Canvas + ")" : " (" + m.ScenarioJson.Length
                        + " / " + m.BattlefieldJson.Length + " / " + m.BattlePlanJson.Length + " chars)"));
                }
                catch (Exception e)
                {
                    Plugin.L.LogError("Pack " + id + " could not be read: " + e.Message);
                    Diag.Log("PACK READ FAILED " + id + ": " + e);
                }
            }
        }

        /// <summary>Turns a pack's JSON into game objects with the game's own serializer. Safe to call repeatedly.</summary>
        internal static bool Materialize(Map m)
        {
            if (m.Ready)
            {
                return true;
            }

            if (m.Failed)
            {
                return false;
            }

            if (m.Recipe != null && m.TemplateFile != null && !m.TemplateFile.Ready)
            {
                if (m.TemplateFile.Failed)
                {
                    m.Failed = true;
                    return false;
                }

                // The game lists its base layouts once at startup, before it needs any map; the layout is built then.
                Diag.LogFew("waiting:" + m.Id, "base layout not asked for yet; the map is added once it is", 2);
                return false;
            }

            try
            {
                if (m.Recipe != null && m.ScenarioJson == null)
                {
                    BuildFromRecipe(m);
                }
                else if (m.Patch != null && m.ScenarioJson == null)
                {
                    BuildFromPatch(m);
                }

                var settings = BattleSerializationUtil.SerializerSettings;
                m.Scenario = NJ.JsonConvert.DeserializeObject(m.ScenarioJson, Il2CppType.Of<ScenarioConfig>(), settings).Cast<ScenarioConfig>();
                m.Battlefield = NJ.JsonConvert.DeserializeObject(m.BattlefieldJson, Il2CppType.Of<BattlefieldConfig>(), settings).Cast<BattlefieldConfig>();
                m.BattlePlan = NJ.JsonConvert.DeserializeObject(m.BattlePlanJson, Il2CppType.Of<BattlePlanConfig>(), settings).Cast<BattlePlanConfig>();
                if (m.Scenario == null || m.Battlefield == null || m.BattlePlan == null)
                {
                    throw new Exception("a config deserialized to null");
                }

                if (m.Scenario.Identifier != m.Id)
                {
                    throw new Exception("scenario Identifier '" + m.Scenario.Identifier + "' does not match the map's id");
                }

                m.Ready = true;
                Diag.Log("materialized " + m.Id + ": type " + m.Scenario.ScenarioType + ", show " + m.Scenario.ShowInMenu
                    + ", battlefield scenes " + (m.Battlefield.Scenes == null ? -1 : m.Battlefield.Scenes.Length));

                // Round trip for offline comparison: shows whether the serializer keeps everything.
                if (Plugin.Diagnostics.Value)
                {
                  try
                  {
                    var rt = Path.Combine(Diag.Dir, "roundtrip", m.Id);
                    Directory.CreateDirectory(rt);
                    File.WriteAllText(Path.Combine(rt, "scenario.json"), NJ.JsonConvert.SerializeObject(m.Scenario, NJ.Formatting.Indented, settings));
                    File.WriteAllText(Path.Combine(rt, "battlefield.json"), NJ.JsonConvert.SerializeObject(m.Battlefield, NJ.Formatting.Indented, settings));
                    File.WriteAllText(Path.Combine(rt, "battleplan.json"), NJ.JsonConvert.SerializeObject(m.BattlePlan, NJ.Formatting.Indented, settings));
                }
                  catch (Exception e)
                  {
                    Diag.Log("roundtrip write failed for " + m.Id + ": " + e.Message);
                  }
                }

                return true;
            }
            catch (Exception e)
            {
                Fail(m, m.Recipe != null && m.ScenarioJson == null ? "applying the recipe" : m.Patch != null && m.ScenarioJson == null ? "building the mission" : "loading", e);
                return false;
            }
        }

        internal static Map Find(string id)
        {
            return id != null && All.TryGetValue(id, out var m) && Materialize(m) ? m : null;
        }
    }

    internal static class Hooks
    {
        /// <summary>Tells the game a text exists for keys built from a custom map's id (answered by LocalizePostfix).</summary>
        public static void HasKeyPostfix(string key, ref bool __result)
        {
            if (__result || key == null)
            {
                return;
            }

            if (Maps.Texts.ContainsKey(key))
            {
                __result = true;
                return;
            }

            if (key.Length < 12)
            {
                return;
            }

            foreach (var m in Maps.All.Values)
            {
                if (key.IndexOf(m.Id, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    __result = true;
                    return;
                }
            }
        }

        /// <summary>A custom map uses the base blueprints of the map it was made from.</summary>
        public static void BlueprintFolderPrefix(ref string battlePlanIdentifier)
        {
            var source = Maps.SourceOf(battlePlanIdentifier);
            if (source != null)
            {
                Diag.LogFew("blueprint", battlePlanIdentifier + " reads the blueprints of " + source, 3);
                battlePlanIdentifier = source;
            }
        }

        public static void ImageKeyPrefix(ref string identifier)
        {
            identifier = Maps.ArtKey(identifier);
        }

        public static void KeyArtPrefix(ref string scenarioKeyArtworkIdentifier)
        {
            scenarioKeyArtworkIdentifier = Maps.ArtKey(scenarioKeyArtworkIdentifier);
        }

        /// <summary>Last state logged by <see cref="KeepMenusOpenPostfix"/>.</summary>
        static bool MenusKeptOpen;

        /// <summary>
        /// The game closes every lobby menu when the mouse leaves the players panel, unless IsChangingPlayerColor
        /// says a colour picker is open. Rows 7+ open their menus below the panel, so on lobbies with more than six
        /// rows this also answers true while any row menu or dropdown is open. The game asks every frame while the
        /// mouse is outside the panel.
        /// </summary>
        public static void KeepMenusOpenPostfix(KingArt.UI.ViewModels.PartyLobbyViewModel __instance, ref bool __result)
        {
            try
            {
                if (__result || !Plugin.FixLobbyMenus.Value)
                {
                    return;
                }

                var rows = __instance._playerSlots;
                if (rows == null || rows.Count <= LobbyRows.GameRows)
                {
                    return;
                }

                var anyMenuOpen = false;
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    if (row == null)
                    {
                        continue;
                    }

                    if ((row.EmptySlot != null && row.EmptySlot.ContextMenuVisible)
                        || (row.AssignedPlayer != null && row.AssignedPlayer.ContextMenuVisible)
                        || IsOpen(row.FactionSetting) || IsOpen(row.FactionHeroSetting)
                        || IsOpen(row.AvailablePositions) || IsOpen(row.ColorSetting) || IsOpen(row.TeamSetting))
                    {
                        anyMenuOpen = true;
                        break;
                    }
                }

                var keep = LobbyRows.KeepPanelOpen(rows.Count, anyMenuOpen);
                if (keep)
                {
                    __result = true;
                }

                // Log only changes, not every frame.
                if (keep != MenusKeptOpen)
                {
                    MenusKeptOpen = keep;
                    if (keep)
                    {
                        Diag.LogFew("lobby-menu", "panel kept open: a menu is open (rows " + rows.Count + ")", 50);
                    }
                    else
                    {
                        Diag.LogFew("lobby-menu", "panel released", 50);
                    }
                }
            }
            catch (Exception e)
            {
                Diag.LogFew("lobby-error", e.ToString(), 5);
            }
        }

        /// <summary>True when the dropdown exists and is open.</summary>
        static bool IsOpen<T>(Assets.Code.UI.com.kingart.dow.ui.Party.PlayerSlotDropDownViewModel<T> dropdown)
        {
            return dropdown != null && dropdown.OpenState;
        }

        /// <summary>
        /// The game's RefreshPlayerSlots trims the list to six rows on every refresh, so the rows the postfix adds
        /// for slots 7+ were rebuilt each time (flicker, closed dropdowns). On maps with more than six slots this
        /// does the game's steps itself for one row per slot plus two blank rows, touching only rows that are
        /// wrong, and returns false to skip the game's method.
        /// </summary>
        public static bool LobbyRowsPrefix(KingArt.UI.ViewModels.PartyLobbyViewModel __instance)
        {
            try
            {
                if (!Plugin.FixLobbyRows.Value)
                {
                    return true;
                }

                var service = __instance._gameSetupService;
                var setup = service == null ? null : service.CurrentSetup;
                var rows = __instance._playerSlots;
                if (setup == null || rows == null
                    || !LobbyRows.ShouldTakeOver(setup.SetupType == Assets.Code.GameSetupType.TLS, setup.VisibleSlots))
                {
                    return true;
                }

                // The game sets this from the setup; we only get here outside The Last Stand.
                __instance.IsTLS = false;
                var target = LobbyRows.TargetRows(setup.VisibleSlots);
                var player = Il2CppType.Of<Assets.Code.UI.com.kingart.dow.ui.Party.PlayerSlotViewModel>();
                var blank = Il2CppType.Of<Assets.Code.UI.com.kingart.dow.ui.Party.EmptyPlayerSlotViewModel>();

                var rightType = new List<bool>();
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    var want = LobbyRows.IsPlayerRow(i, setup.VisibleSlots) ? player : blank;
                    rightType.Add(row != null && row.GetIl2CppType().FullName == want.FullName);
                }

                var before = rows.Count;
                var ops = LobbyRows.Plan(rightType, target);
                foreach (var op in ops)
                {
                    // For Add and Replace, op.Index is the row's index in the finished list.
                    var want = LobbyRows.IsPlayerRow(op.Index, setup.VisibleSlots) ? player : blank;
                    switch (op.Kind)
                    {
                        case LobbyRowOpKind.RemoveAt:
                            rows.RemoveAt(op.Index);
                            break;
                        case LobbyRowOpKind.Add:
                            rows.Add(__instance.CreateSlot(want));
                            break;
                        case LobbyRowOpKind.Replace:
                            rows.RemoveAt(op.Index);
                            rows.Insert(op.Index, __instance.CreateSlot(want));
                            break;
                    }
                }

                Diag.LogFew("lobby-fix", "rows " + before + " -> " + rows.Count + " for " + setup.VisibleSlots
                    + " slots, " + ops.Count + " step(s)", 10);
                return false;
            }
            catch (Exception e)
            {
                Diag.LogFew("lobby-error", e.ToString(), 5);
                return true;
            }
        }

        /// <summary>
        /// The game builds exactly 6 lobby rows outside The Last Stand: rows below the map's slot count are player
        /// rows, the rest are blanks. Runs right after that and adds a player row for every slot beyond the sixth.
        /// The game trims the list back to 6 on its next refresh, so nothing is left behind on other maps.
        /// </summary>
        public static void LobbyRowsPostfix(KingArt.UI.ViewModels.PartyLobbyViewModel __instance)
        {
            try
            {
                var service = __instance._gameSetupService;
                var setup = service == null ? null : service.CurrentSetup;
                var rows = __instance._playerSlots;
                var wanted = setup != null && rows != null
                    && LobbyRows.ShouldTakeOver(setup.SetupType == Assets.Code.GameSetupType.TLS, setup.VisibleSlots);
                LobbyScrollKeeper.OnRefresh(rows == null ? IntPtr.Zero : rows.Pointer, wanted);
                if (setup == null || rows == null || setup.SetupType == Assets.Code.GameSetupType.TLS)
                {
                    return;
                }

                var want = Math.Min(setup.VisibleSlots, 12);
                var before = rows.Count;
                while (rows.Count < want)
                {
                    rows.Add(__instance.CreateSlot(Il2CppType.Of<Assets.Code.UI.com.kingart.dow.ui.Party.PlayerSlotViewModel>()));
                }

                if (rows.Count != before)
                {
                    Diag.LogFew("lobby", "rows " + before + " -> " + rows.Count + " for " + setup.VisibleSlots + " slots", 20);
                }
            }
            catch (Exception e)
            {
                Diag.LogFew("lobby-error", e.ToString(), 5);
            }
        }

        /// <summary>Records actual scroll input; layout changes and slot menus do not call this prefix.</summary>
        public static void PlayerScrollPrefix()
        {
            LobbyScrollKeeper.PlayerScrolled();
        }

        public static void FileExistsPostfix(string path, ref bool __result)
        {
            if (!__result && Maps.Files.TryGetValue(Maps.Normalize(path), out var file) && Maps.Ensure(file, path))
            {
                __result = true;
            }
        }

        /// <summary>A folder that only custom maps have files in (a mission's Dialog folder) exists too.</summary>
        public static void FolderExistsPostfix(string directory, ref bool __result)
        {
            if (__result)
            {
                return;
            }

            var dir = Maps.Normalize(directory) + "/";
            foreach (var key in Maps.Files.Keys)
            {
                if (key.StartsWith(dir, StringComparison.Ordinal))
                {
                    __result = true;
                    return;
                }
            }
        }

        public static bool FileReadPrefix(string path, ref string __result)
        {
            if (!Maps.Files.TryGetValue(Maps.Normalize(path), out var file) || !Maps.Ensure(file, path))
            {
                return true;
            }

            Diag.LogFew("file", "ReadAllText(" + path + ") answered", 40);
            __result = file.Content;
            return false;
        }

        /// <summary>Adds the extra files to the game's listing of a config folder.</summary>
        public static void FileListPostfix(string path, ref Il2CppSystem.Collections.Generic.IEnumerable<string> __result)
        {
            try
            {
                var dir = Maps.Normalize(path);
                List<ExtraFile> mine = null;
                foreach (var kv in Maps.Files)
                {
                    var slash = kv.Key.LastIndexOf('/');
                    if (slash >= 0 && kv.Key.Substring(0, slash) == dir)
                    {
                        (mine ??= new List<ExtraFile>()).Add(kv.Value);
                    }
                }

                if (mine == null)
                {
                    return;
                }

                var list = __result == null
                    ? new Il2CppSystem.Collections.Generic.List<string>()
                    : new Il2CppSystem.Collections.Generic.List<string>(__result);
                // Entries are added in the same form the game uses (bare names or full paths).
                var prefix = path.TrimEnd('\\', '/') + "\\";
                string first = list.Count > 0 ? list[0] : null;
                if (first != null)
                {
                    var cut = Math.Max(first.LastIndexOf('\\'), first.LastIndexOf('/'));
                    prefix = cut >= 0 ? first.Substring(0, cut + 1) : "";
                }

                var folder = path.TrimEnd('\\', '/') + "\\";
                var before = list.Count;
                string example = null;
                foreach (var file in mine)
                {
                    // A file that cannot be built is left out, so the game never trips over it.
                    if (!Maps.Ensure(file, folder + file.Name))
                    {
                        continue;
                    }

                    example = prefix + file.Name;
                    if (!list.Contains(example))
                    {
                        list.Add(example);
                    }
                }

                Diag.LogFew("file", "GetFiles(" + path + "): " + before + " game entries (like '" + first + "') + "
                    + (list.Count - before) + " added" + (example == null ? "" : " as '" + example + "'"), 40);
                __result = list.Cast<Il2CppSystem.Collections.Generic.IEnumerable<string>>();
            }
            catch (Exception e)
            {
                Diag.LogFew("file-error", "GetFiles(" + path + "): " + e);
            }
        }

        public static void InitPostfix(ConfigService __instance)
        {
            Inject(__instance, "InitAvailableScenarios");
        }

        public static void FilterPrefix(ConfigService __instance)
        {
            Inject(__instance, "GetFilteredScenarioConfigs");
        }

        static void Inject(ConfigService svc, string from)
        {
            try
            {
                var names = svc._availableScenarioConfigNames;
                var configs = svc._availableScenarioConfigs;
                var fields = svc._availableBattlefieldConfigs;
                if (names == null || configs == null || fields == null)
                {
                    Diag.LogFew("inject", from + ": lists not ready");
                    return;
                }

                Diag.LogFew("inject", from + ": available names " + names.Count + ", configs " + configs.Count + ", battlefields "
                    + fields.Count + "; loaded scenarios " + Count(svc._loadedScenarioConfigs) + ", battlefields "
                    + Count(svc._loadedBattlefieldConfigs) + ", plans " + Count(svc._loadedBattlePlans));
                if (names.Count == 0)
                {
                    return; // the game has not filled its tables yet
                }

                foreach (var m in Maps.All.Values)
                {
                    if (!Maps.Materialize(m))
                    {
                        continue;
                    }

                    if (svc._loadedScenarioConfigs != null)
                    {
                        svc._loadedScenarioConfigs[m.Id] = m.Scenario;
                    }

                    if (svc._loadedBattlefieldConfigs != null)
                    {
                        svc._loadedBattlefieldConfigs[m.Id] = m.Battlefield;
                    }

                    if (svc._loadedBattlePlans != null)
                    {
                        svc._loadedBattlePlans[m.Id] = m.BattlePlan;
                    }

                    if (!names.Contains(m.Id))
                    {
                        configs.Add(m.Scenario);
                        fields.Add(m.Battlefield);
                        names.Add(m.Id);
                        Diag.Log("registered " + m.Id + " with ConfigService (from " + from + ")");
                        Plugin.L.LogInfo("Custom map registered: " + m.Id);
                    }

                    RegisterStatic(m);
                }
            }
            catch (Exception e)
            {
                Diag.LogFew("inject-error", from + ": " + e);
            }
        }

        static int Count<T>(Il2CppSystem.Collections.Generic.Dictionary<string, T> d)
        {
            return d == null ? -1 : d.Count;
        }

        /// <summary>The static loader keeps its own tables (used when a config is asked for by id).</summary>
        static void RegisterStatic(Map m)
        {
            try
            {
                var s = BattleSerializationUtil.ScenarioConfigs;
                if (s != null)
                {
                    s[m.Id] = m.Scenario;
                }

                var s2 = BattleSerializationUtil.ScenarioConfigsWithoutSceneData;
                if (s2 != null)
                {
                    s2[m.Id] = m.Scenario;
                }

                var b = BattleSerializationUtil.BattlefieldConfigs;
                if (b != null)
                {
                    b[m.Id] = m.Battlefield;
                }

                var b2 = BattleSerializationUtil.BattlefieldConfigsWithoutSceneData;
                if (b2 != null)
                {
                    b2[m.Id] = m.Battlefield;
                }

                var all = BattleSerializationUtil._allScenarioConfigNames;
                if (all != null && all.Count > 0 && !all.Contains(m.Id))
                {
                    all.Add(m.Id);
                }
            }
            catch (Exception e)
            {
                Diag.LogFew("static-error", m.Id + ": " + e.Message);
            }
        }

        public static bool LoadScenarioPrefix(string scenarioIdentifier, ref ScenarioConfig __result)
        {
            var m = Maps.Find(scenarioIdentifier);
            if (m == null)
            {
                return true;
            }

            Diag.LogFew("load", "LoadScenarioConfig(" + scenarioIdentifier + ") answered");
            __result = m.Scenario;
            return false;
        }

        public static bool LoadBattlefieldPrefix(string identifier, ref BattlefieldConfig __result)
        {
            var m = Maps.Find(identifier);
            if (m == null)
            {
                return true;
            }

            Diag.LogFew("load", "LoadBattlefieldConfig(" + identifier + ") answered");
            __result = m.Battlefield;
            return false;
        }

        public static bool LoadBattlePlanPrefix(string battlePlanIdentifier, ref BattlePlanConfig __result)
        {
            var m = Maps.Find(battlePlanIdentifier);
            if (m == null)
            {
                return true;
            }

            Diag.LogFew("load", "LoadBattlePlanConfig(" + battlePlanIdentifier + ") answered");
            __result = m.BattlePlan;
            return false;
        }

        /// <summary>
        /// The game builds text keys from the scenario id. For ids of custom maps nothing is in the language files, so
        /// the lookup is answered here: keys that look like a description get the pack's description, the rest its
        /// title. Every such key is logged once so the key patterns are known.
        /// </summary>
        public static void LocalizePostfix(string key, ref string __result)
        {
            if (key != null && Maps.Texts.TryGetValue(key, out var own))
            {
                Diag.LogFew("text:" + key, "'" + key + "' -> '" + own + "'", 1);
                __result = own;
                return;
            }

            if (key == null || key.Length < 12)
            {
                return;
            }

            foreach (var m in Maps.All.Values)
            {
                if (key.IndexOf(m.Id, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var before = __result;
                __result = key.IndexOf("desc", StringComparison.OrdinalIgnoreCase) >= 0 ? m.Description : m.Title;
                Diag.LogFew("loc:" + key, "'" + key + "' was '" + before + "' -> '" + __result + "'", 1);
                return;
            }
        }
    }
}
