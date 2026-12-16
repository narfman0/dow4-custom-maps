using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Util;
using NJ = Newtonsoft.Json;

namespace DoW4ScenarioDump
{
    /// <summary>
    /// One-shot data dump: writes every scenario, battlefield and (skirmish/multiplayer) battle plan config to JSON
    /// under BepInEx/dumps/ScenarioDump, using the game's own loader and serializer settings. Read-only: it never
    /// calls a Save* method and changes no game state. Runs once, at the main menu, then stays idle. Delete
    /// BepInEx/dumps/ScenarioDump/DONE to dump again (after a game update, for example).
    /// </summary>
    [BepInPlugin("local.dow4.scenariodump", "DoW4 Scenario Dump", "0.1.0")]
    public sealed class Plugin : BasePlugin
    {
        internal static ManualLogSource L;

        public override void Load()
        {
            L = Log;
            Dumper.OutDir = Path.Combine(Paths.BepInExRootPath, "dumps", "ScenarioDump");
            if (File.Exists(Path.Combine(Dumper.OutDir, "DONE")))
            {
                L.LogInfo("Scenario dump already present; idle. Delete dumps/ScenarioDump/DONE to dump again.");
                return;
            }

            var type = Type.GetType(
                "KingArt.GameCore.Internal.ApplicationUpdater.ApplicationUpdateBehaviour, KingArt.GameCore.Internal", false);
            var update = type == null ? null : AccessTools.Method(type, "Update");
            if (update == null)
            {
                L.LogError("ApplicationUpdateBehaviour.Update not found; nothing will be dumped.");
                return;
            }

            new Harmony("local.dow4.scenariodump").Patch(update, postfix: new HarmonyMethod(typeof(Dumper), nameof(Dumper.Tick)));
            L.LogInfo("Scenario dump armed: first attempt " + Dumper.FirstAttemptSeconds + " s after start.");
        }
    }

    internal static class Dumper
    {
        internal const int FirstAttemptSeconds = 45;
        const int RetrySeconds = 15;
        const int MaxAttempts = 12;

        internal static string OutDir;
        static readonly Stopwatch Clock = new Stopwatch();
        static double _nextAttempt = FirstAttemptSeconds;
        static int _attempts;
        static bool _finished;

        // Campaign missions carry large scripted battle plans; only skirmish/multiplayer plans are wanted here.
        static readonly Regex WantedPlan = new Regex(@"(^|_)(mp|skirmish)_|_\d+p(_|$)|_\d+pffa|ffa|laststand|wavedefense",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static void Tick()
        {
            if (_finished)
            {
                return;
            }

            if (!Clock.IsRunning)
            {
                Clock.Start();
            }

            if (Clock.Elapsed.TotalSeconds < _nextAttempt)
            {
                return;
            }

            _attempts++;
            _nextAttempt = Clock.Elapsed.TotalSeconds + RetrySeconds;
            try
            {
                if (Run())
                {
                    _finished = true;
                }
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning("Dump attempt " + _attempts + " failed: " + e.GetType().Name + ": " + e.Message);
            }

            if (!_finished && _attempts >= MaxAttempts)
            {
                _finished = true;
                Plugin.L.LogError("Giving up after " + _attempts + " attempts.");
            }
        }

        static void Progress(string line)
        {
            // Written straight to disk so a native crash still leaves a trail of what was being processed.
            File.AppendAllText(Path.Combine(OutDir, "progress.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + "\n");
        }

        static string Json(Il2CppSystem.Object o)
        {
            return NJ.JsonConvert.SerializeObject(o, NJ.Formatting.Indented, BattleSerializationUtil.SerializerSettings);
        }

        static string Safe(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            return name;
        }

        static bool Run()
        {
            var names = BattleSerializationUtil.GetAllScenarioConfigNames();
            if (names == null || names.Count == 0)
            {
                Plugin.L.LogInfo("Attempt " + _attempts + ": no scenario names yet.");
                return false;
            }

            Directory.CreateDirectory(Path.Combine(OutDir, "scenarios"));
            Directory.CreateDirectory(Path.Combine(OutDir, "battlefields"));
            Directory.CreateDirectory(Path.Combine(OutDir, "battleplans"));
            Progress("start: " + names.Count + " scenario names");

            // ---- scenarios
            var index = new StringBuilder("id\tscenarioType\tshowInMenu\tshowOrder\tbiome\tselectedGameMode\tavailableGameModes\tmissionType\n");
            int ok = 0, bad = 0;
            for (var i = 0; i < names.Count; i++)
            {
                var id = names[i];
                try
                {
                    Progress("scenario " + id);
                    var cfg = BattleSerializationUtil.LoadScenarioConfig(id, true, true);
                    if (cfg == null)
                    {
                        index.Append(id).Append("\tNULL\n");
                        bad++;
                        continue;
                    }

                    index.Append(id).Append('\t').Append(cfg.ScenarioType).Append('\t').Append(cfg.ShowInMenu).Append('\t')
                        .Append(cfg.ShowOrder).Append('\t').Append(cfg.Biome).Append('\t').Append(cfg.SelectedGameMode).Append('\t')
                        .Append(cfg.AvailableGameModes).Append('\t').Append(cfg.MissionType).Append('\n');
                    File.WriteAllText(Path.Combine(OutDir, "scenarios", Safe(id) + ".json"), Json(cfg));
                    ok++;
                }
                catch (Exception e)
                {
                    bad++;
                    Progress("  FAILED " + id + ": " + e.GetType().Name + ": " + e.Message);
                }
            }

            File.WriteAllText(Path.Combine(OutDir, "scenarios.tsv"), index.ToString());
            Progress("scenarios done: " + ok + " ok, " + bad + " failed");

            // ---- battlefields
            int bfOk = 0, bfBad = 0;
            try
            {
                var all = BattleSerializationUtil.LoadAllBattlefieldConfigs();
                var keys = new Il2CppStringArray(all.Count);
                all.Keys.CopyTo(keys, 0);
                Progress("battlefields: " + keys.Length);
                for (var i = 0; i < keys.Length; i++)
                {
                    var id = keys[i];
                    try
                    {
                        Progress("battlefield " + id);
                        File.WriteAllText(Path.Combine(OutDir, "battlefields", Safe(id) + ".json"), Json(all[id]));
                        bfOk++;
                    }
                    catch (Exception e)
                    {
                        bfBad++;
                        Progress("  FAILED " + id + ": " + e.GetType().Name + ": " + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Progress("battlefields FAILED: " + e.GetType().Name + ": " + e.Message);
            }

            Progress("battlefields done: " + bfOk + " ok, " + bfBad + " failed");

            // ---- battle plans (skirmish / multiplayer only)
            int bpOk = 0, bpBad = 0, bpSkipped = 0;
            try
            {
                var plans = BattleSerializationUtil.GetAllBattlePlanConfigNames();
                var list = new StringBuilder();
                for (var i = 0; i < plans.Count; i++)
                {
                    var id = plans[i];
                    list.Append(id).Append('\n');
                    if (!WantedPlan.IsMatch(id))
                    {
                        bpSkipped++;
                        continue;
                    }

                    try
                    {
                        Progress("battleplan " + id);
                        var plan = BattleSerializationUtil.LoadBattlePlanConfig(id);
                        if (plan == null)
                        {
                            bpBad++;
                            continue;
                        }

                        File.WriteAllText(Path.Combine(OutDir, "battleplans", Safe(id) + ".json"), Json(plan));
                        bpOk++;
                    }
                    catch (Exception e)
                    {
                        bpBad++;
                        Progress("  FAILED " + id + ": " + e.GetType().Name + ": " + e.Message);
                    }
                }

                File.WriteAllText(Path.Combine(OutDir, "battleplan-names.txt"), list.ToString());
            }
            catch (Exception e)
            {
                Progress("battleplans FAILED: " + e.GetType().Name + ": " + e.Message);
            }

            Progress("battleplans done: " + bpOk + " ok, " + bpBad + " failed, " + bpSkipped + " skipped (campaign)");
            File.WriteAllText(Path.Combine(OutDir, "DONE"),
                "scenarios " + ok + "/" + names.Count + ", battlefields " + bfOk + ", battleplans " + bpOk + "\n");
            Plugin.L.LogInfo("Scenario dump finished: scenarios " + ok + "/" + names.Count + ", battlefields " + bfOk
                + ", battle plans " + bpOk + ". Output: " + OutDir);
            return true;
        }
    }
}
