using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using KingArt.BattleLib.BattlePlan;
using KingArt.BattleLib.Util;
using KingArt.GameCore.Utils;
using NJ = Newtonsoft.Json;

namespace DoW4FileTrace
{
    /// <summary>
    /// Diagnostic plugin: records which config files the game asks its file layer for, and keeps a raw copy of the
    /// template/blueprint ones. Used to learn where base templates and other per-map pieces live and what they look
    /// like. Read-only towards the game: it only calls the file layer's read and list functions.
    ///
    /// Output: BepInEx/dumps/FileTrace/
    ///   paths.txt        the game's config folders
    ///   filetrace.log    one line per distinct (operation, path), in first-seen order
    ///   listings/*.txt   file names found by listing the template folders
    ///   raw/...          raw text of template/blueprint files (listed ones, and any the game reads while running)
    ///   typed/*.json     base templates loaded through the game's typed loader, in the game's JSON form
    /// </summary>
    [BepInPlugin("local.dow4.filetrace", "DoW4 File Trace", "0.1.0")]
    public sealed class Plugin : BasePlugin
    {
        internal static ManualLogSource L;

        public override void Load()
        {
            L = Log;
            Trace.OutDir = Path.Combine(Paths.BepInExRootPath, "dumps", "FileTrace");
            Directory.CreateDirectory(Trace.OutDir);
            File.WriteAllText(Path.Combine(Trace.OutDir, "filetrace.log"), "");

            var h = new Harmony("local.dow4.filetrace");
            Hook(h, typeof(FileUtil), "Exists", null, nameof(Trace.ExistsPostfix));
            Hook(h, typeof(FileUtil), "ReadAllText", nameof(Trace.ReadTextPrefix), null);
            Hook(h, typeof(FileUtil), "ReadAllBytes", nameof(Trace.ReadBytesPrefix), null);
            Hook(h, typeof(FileUtil), "GetAllFileNames", nameof(Trace.ListPrefix), null);
            Hook(h, typeof(FileUtil), "GetFiles", nameof(Trace.FilesPrefix), null);
            Hook(h, typeof(FileUtil), "DirectoryExists", null, nameof(Trace.DirExistsPostfix));

            var type = Type.GetType(
                "KingArt.GameCore.Internal.ApplicationUpdater.ApplicationUpdateBehaviour, KingArt.GameCore.Internal", false);
            var update = type == null ? null : AccessTools.Method(type, "Update");
            if (update != null)
            {
                h.Patch(update, postfix: new HarmonyMethod(typeof(Trace), nameof(Trace.Tick)));
            }

            L.LogInfo("File trace armed. Output: " + Trace.OutDir);
        }

        static void Hook(Harmony h, Type type, string method, string prefix, string postfix)
        {
            try
            {
                var target = AccessTools.Method(type, method);
                h.Patch(target,
                    prefix: prefix == null ? null : new HarmonyMethod(typeof(Trace), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(Trace), postfix));
            }
            catch (Exception e)
            {
                L.LogError("Could not hook FileUtil." + method + ": " + e.Message);
            }
        }
    }

    internal static class Trace
    {
        internal static string OutDir;
        const int MaxLines = 40000;
        const int StaticStepSeconds = 50;

        static readonly HashSet<string> Seen = new HashSet<string>();
        static readonly Queue<string> PendingCopies = new Queue<string>();
        static readonly HashSet<string> Copied = new HashSet<string>();
        static readonly Regex CopyWorthy = new Regex("template|blueprint|outcome", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Stopwatch Clock = new Stopwatch();
        static bool _inside, _staticDone;
        static int _lines;

        static void Record(string op, string path, string extra = null)
        {
            if (_inside || path == null)
            {
                return;
            }

            var key = op + "\t" + path;
            if (!Seen.Add(key) || _lines >= MaxLines)
            {
                return;
            }

            _lines++;
            try
            {
                File.AppendAllText(Path.Combine(OutDir, "filetrace.log"), key + (extra == null ? "" : "\t" + extra) + "\n");
            }
            catch
            {
                // diagnostics must never break the game
            }
        }

        public static void ExistsPostfix(string path, bool __result) => Record("exists", path, __result ? "yes" : "no");

        public static void DirExistsPostfix(string directory, bool __result) => Record("direxists", directory, __result ? "yes" : "no");

        public static void ReadBytesPrefix(string path) => Record("readbytes", path);

        public static void ListPrefix(string path, string extension, bool recursive) =>
            Record("list", path, extension + (recursive ? " recursive" : ""));

        public static void FilesPrefix(string path) => Record("files", path);

        public static void ReadTextPrefix(string path)
        {
            Record("readtext", path);
            if (!_inside && path != null && CopyWorthy.IsMatch(path) && Copied.Add(path))
            {
                PendingCopies.Enqueue(path);
            }
        }

        public static void Tick()
        {
            if (!Clock.IsRunning)
            {
                Clock.Start();
            }

            // A few raw copies per frame, so a burst of reads during loading does not stall the game.
            for (var i = 0; i < 3 && PendingCopies.Count > 0; i++)
            {
                Copy(PendingCopies.Dequeue());
            }

            if (!_staticDone && Clock.Elapsed.TotalSeconds > StaticStepSeconds)
            {
                _staticDone = true;
                try
                {
                    StaticStep();
                }
                catch (Exception e)
                {
                    Plugin.L.LogWarning("File trace static step failed: " + e.Message);
                }
            }
        }

        static string LocalName(string path)
        {
            var p = path.Replace('\\', '/');
            var i = p.IndexOf("/Config/", StringComparison.OrdinalIgnoreCase);
            p = i >= 0 ? p.Substring(i + 8) : p.Replace(":", "");
            foreach (var c in new[] { '<', '>', '"', '|', '?', '*' })
            {
                p = p.Replace(c, '_');
            }

            return p.TrimStart('/');
        }

        static void Copy(string path)
        {
            _inside = true;
            try
            {
                var text = FileUtil.ReadAllText(path);
                if (text == null)
                {
                    return;
                }

                var target = Path.Combine(OutDir, "raw", LocalName(path));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.WriteAllText(target, text);
            }
            catch (Exception e)
            {
                try
                {
                    File.AppendAllText(Path.Combine(OutDir, "errors.log"), "copy " + path + ": " + e.Message + "\n");
                }
                catch
                {
                    // ignore
                }
            }
            finally
            {
                _inside = false;
            }
        }

        static void Note(string line)
        {
            File.AppendAllText(Path.Combine(OutDir, "paths.txt"), line + "\n");
        }

        static void StaticStep()
        {
            File.WriteAllText(Path.Combine(OutDir, "paths.txt"), "");
            var dirs = new Dictionary<string, string>();
            void Add(string name, Func<string> get)
            {
                try
                {
                    var v = get();
                    dirs[name] = v;
                    Note(name + " = " + v);
                }
                catch (Exception e)
                {
                    Note(name + " FAILED: " + e.Message);
                }
            }

            Add("ConfigPath", () => PathUtil.ConfigPath);
            Add("ScriptingTemplatesDataPath", () => PathUtil.ScriptingTemplatesDataPath);
            Add("TemplateBaseBlueprintDataPath", () => PathUtil.TemplateBaseBlueprintDataPath);
            Add("OutcomeTemplateDataPath", () => PathUtil.OutcomeTemplateDataPath);
            Add("MissionAITemplateDataPath", () => PathUtil.MissionAITemplateDataPath);
            Add("WaveSequenceTemplateDataPath", () => PathUtil.WaveSequenceTemplateDataPath);
            Add("ScriptingConfigsDataPath", () => PathUtil.ScriptingConfigsDataPath);
            Add("BattlePlanConfigurationDataPath", () => PathUtil.BattlePlanConfigurationDataPath);
            Add("BattlefieldConfigurationDataPath", () => PathUtil.BattlefieldConfigurationDataPath);
            Add("ScenarioConfigurationDataPath", () => PathUtil.ScenarioConfigurationDataPath);
            Add("GameDataPath", () => PathUtil.GameDataPath);
            Add("PackagePath", () => PathUtil.PackagePath);
            Add("ContentPackagePath", () => PathUtil.ContentPackagePath);

            Directory.CreateDirectory(Path.Combine(OutDir, "listings"));
            foreach (var kv in dirs)
            {
                if (string.IsNullOrEmpty(kv.Value))
                {
                    continue;
                }

                var copy = kv.Key != "ConfigPath" && kv.Key != "GameDataPath" && kv.Key != "PackagePath"
                    && kv.Key != "ContentPackagePath" && kv.Key != "BattlePlanConfigurationDataPath"
                    && kv.Key != "BattlefieldConfigurationDataPath" && kv.Key != "ScenarioConfigurationDataPath";
                try
                {
                    _inside = true;
                    var names = new Il2CppSystem.Collections.Generic.List<string>(FileUtil.GetAllFileNames(kv.Value, "*", true));
                    _inside = false;
                    var lines = new List<string>();
                    for (var i = 0; i < names.Count; i++)
                    {
                        lines.Add(names[i]);
                    }

                    File.WriteAllLines(Path.Combine(OutDir, "listings", kv.Key + ".txt"), lines);
                    Note("  listed " + kv.Key + ": " + lines.Count + " files" + (copy ? " (copied)" : ""));
                    if (copy)
                    {
                        foreach (var name in lines)
                        {
                            var full = name.Replace('\\', '/').Contains("/") && (name.Contains(":") || name.StartsWith("/"))
                                ? name
                                : PathUtil.Combine(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(new[] { kv.Value, name }));
                            if (Copied.Add(full))
                            {
                                Copy(full);
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    _inside = false;
                    Note("  listing " + kv.Key + " FAILED: " + e.Message);
                }
            }

            // Typed route for base templates: ids come from the battle plans dumped earlier by ScenarioDump.
            try
            {
                var plans = Path.Combine(Path.GetDirectoryName(OutDir), "ScenarioDump", "battleplans");
                var ids = new SortedSet<string>(StringComparer.Ordinal);
                if (Directory.Exists(plans))
                {
                    var rx = new Regex("\"BattleSlotBaseTemplates\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
                    var idRx = new Regex("\"TemplateIdentifier\"\\s*:\\s*\"([^\"]+)\"");
                    foreach (var f in Directory.GetFiles(plans, "*.json"))
                    {
                        var m = rx.Match(File.ReadAllText(f));
                        if (m.Success)
                        {
                            foreach (Match id in idRx.Matches(m.Groups[1].Value))
                            {
                                ids.Add(id.Groups[1].Value);
                            }
                        }
                    }
                }

                Note("base template ids referenced by dumped battle plans: " + ids.Count);
                Directory.CreateDirectory(Path.Combine(OutDir, "typed"));
                int ok = 0, bad = 0;
                foreach (var id in ids)
                {
                    try
                    {
                        var t = BattleSerializationUtil.LoadScriptingTemplate<BaseTemplate>(id);
                        if (t == null)
                        {
                            bad++;
                            Note("  typed " + id + ": null");
                            continue;
                        }

                        File.WriteAllText(Path.Combine(OutDir, "typed", id + ".json"),
                            NJ.JsonConvert.SerializeObject(t, NJ.Formatting.Indented, BattleSerializationUtil.SerializerSettings));
                        ok++;
                    }
                    catch (Exception e)
                    {
                        bad++;
                        Note("  typed " + id + " FAILED: " + e.Message);
                    }
                }

                Note("typed base templates: " + ok + " ok, " + bad + " failed");
            }
            catch (Exception e)
            {
                Note("typed step FAILED: " + e.Message);
            }

            Plugin.L.LogInfo("File trace static step finished.");
        }
    }
}
