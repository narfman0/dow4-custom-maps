using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using KingArt.BattleLib.Control.Actions;
using KingArt.DebugCommands.Services;
using KingArt.GameCore;
using Il2Task = Il2CppSystem.Threading.Tasks.Task<Il2CppSystem.Object>;

namespace DoW4AutoPlay
{
    /// <summary>
    /// Runs the game without a person at the keyboard, for testing maps.
    ///
    /// Does nothing unless BepInEx/autoplay/request.json exists when the game starts. The request is renamed to
    /// request.taken.json straight away, so the next normal launch is not affected.
    ///
    /// request.json:
    ///   { "scenario": "id",        scenario to start once the main menu is up (omit to stay in the menu)
    ///     "mode": "direct",        "direct" starts the scenario with the game's Start_Scenario command;
    ///                              "lobby" goes the way the skirmish menu does (builds the lobby, then starts),
    ///                              and logs what every slot in the lobby is set to
    ///     "difficulty": {"7": 0},  lobby mode: AI difficulty per slot (0 very easy .. 4 very hard)
    ///     "campaign": "campaign_x",  start this campaign from the campaign screen and press Continue on result screens
    ///     "start": true,           lobby mode: false = open the lobby screen, screenshot it (shots/lobby.png)
    ///                              and quit without playing
    ///     "holdLobby": 40,         lobby mode without "fast": seconds to stay in the lobby before that (at least 4)
    ///     "seconds": 120,          how long to let the match run before quitting (0 = until told to quit)
    ///     "maxSeconds": 1800,      hard limit for the whole run; the game is closed when it is reached
    ///     "endingGrace": 25,       a cutscene longer than this counts as the end of the match (own missions have long ones)
    ///     "untilFinished": true,   quit 25 s after the game decides the match (logged as "finished: ..."), if that
    ///                              comes before "seconds" are up
    ///     "shotEvery": 20,         seconds between screenshots (0 = none)
    ///     "editor": 30,            that many seconds into the match, open the game's own scripting editor (needs the
    ///                              MapEditor plugin) and screenshot it (shots/editor_*.png);
    ///     "editorEdit": true,      20 s later change one value (the scenario's ShowOrder, +7), to follow it through;
    ///     "editorSave": true,      then make it save everything;
    ///     "editorClose": true,     30 s after opening close it again (the map reloads; allow 60 s in all)
    ///     "views": [[x, y, "name", yaw]],  map positions to screenshot (shots/view_name.png); yaw in degrees is
    ///                              optional (0 looks north, 180 south; the camera cannot reach the map edge it
    ///                              is looking away from, so look south at southern spots)
    ///     "viewBack": 26,          how far behind the spot the camera aims, so the spot lands mid-screen (the
    ///                              floor lies below the camera's own reference height)
    ///     "viewsAt": 20,           seconds into the match at which the views are taken
    ///     "fast": true,            shorten the way to the battle: skip the logos, no frame rate cap or vsync and
    ///                              high-priority asset loading until the battle runs, no shader warmup (the first
    ///                              seconds of the battle may stutter), and menu steps that go on as soon as the
    ///                              screen is there instead of after fixed waits
    ///     "speed": 5,              game speed once the battle runs, one of the game's own steps (0.1 0.5 0.7 0.8 0.9
    ///                              1 1.25 2 5); "seconds" and "viewsAt" then count game time, "maxSeconds" real time.
    ///                              The log's "speed:" lines say what it really was
    ///     "slow": [[120, 135]],    with "speed": game speed 1 between these seconds of play (pictures and films of moves)
    ///     "ticksPerFrame": 8,      the game does at most one simulation tick (1/16 s) per frame and drops the rest of the
    ///                              time, so in a big match speed 5 was really 2. This makes up for it with more ticks in
    ///                              the same frame, the same ticks as ever. Default 8 with "speed", 1 without
    ///     "tickStats": true }      time every simulation tick (Battle.ComputeTick) and write a summary every 30 s
    ///                              and at quit to ticks.tsv (median / p95 / max ms, ticks over the 62.5 ms budget)
    ///
    /// While running, text files dropped into BepInEx/autoplay/cmd/ are executed line by line and deleted:
    ///   shot [name]                      save a screenshot
    ///   cam x y                          point the camera at a map position
    ///   yaw degrees                      turn the camera (do this before cam)
    ///   exec CommandName [arg ...]       run one of the game's debug commands
    ///   quit                             close the game
    ///
    /// Output in BepInEx/autoplay/: status.json (current phase), autoplay.log, spawns.tsv (every structure and
    /// unit spawn with its slot and position), shots/*.png, ticks.tsv (with "tickStats").
    /// </summary>
    [BepInPlugin("local.dow4.autoplay", "DoW4 Auto Play", "0.1.0")]
    public sealed class Plugin : BasePlugin
    {
        internal static ManualLogSource L;

        public override void Load()
        {
            L = Log;
            var dir = Path.Combine(Paths.BepInExRootPath, "autoplay");
            var request = Path.Combine(dir, "request.json");
            if (!File.Exists(request))
            {
                return;
            }

            Run.Dir = dir;
            string badRequest = null;
            try
            {
                var text = File.ReadAllText(request);
                var taken = Path.Combine(dir, "request.taken.json");
                File.Delete(taken);
                File.Move(request, taken);
                using var doc = JsonDocument.Parse(text);
                var r = doc.RootElement;
                Run.Scenario = r.TryGetProperty("scenario", out var s) ? s.GetString() : null;
                Run.Seconds = r.TryGetProperty("seconds", out var n) ? n.GetDouble() : 120;
                Run.MaxSeconds = r.TryGetProperty("maxSeconds", out var m) ? m.GetDouble() : 1800;
                Run.ShotEvery = r.TryGetProperty("shotEvery", out var e) ? e.GetDouble() : 20;
                Run.Lobby = r.TryGetProperty("mode", out var mode) && mode.GetString() == "lobby";
                Run.Campaign = r.TryGetProperty("campaign", out var camp) ? camp.GetString() : null;
                Run.StartMatch = !r.TryGetProperty("start", out var st) || st.GetBoolean();
                Run.HoldLobby = r.TryGetProperty("holdLobby", out var hl) ? hl.GetInt32() : 0;
                if (r.TryGetProperty("difficulty", out var diffs))
                {
                    foreach (var d in diffs.EnumerateObject())
                    {
                        Run.Difficulty[int.Parse(d.Name)] = d.Value.GetInt32();
                    }
                }

                Run.ViewsAt = r.TryGetProperty("viewsAt", out var va) ? va.GetDouble() : 20;
                Run.EditorAt = r.TryGetProperty("editor", out var ed) ? ed.GetDouble() : -1;
                Run.UntilFinished = r.TryGetProperty("untilFinished", out var uf) && uf.GetBoolean();
                Run.EndingGrace = r.TryGetProperty("endingGrace", out var eg) ? eg.GetDouble() : 25;
                Run.EditorSave = r.TryGetProperty("editorSave", out var es) && es.GetBoolean();
                Run.EditorClose = r.TryGetProperty("editorClose", out var ec) && ec.GetBoolean();
                Run.EditorEdit = r.TryGetProperty("editorEdit", out var ee) && ee.GetBoolean();
                Run.ViewBack = r.TryGetProperty("viewBack", out var vb) ? (float)vb.GetDouble() : 26f;
                Run.Fast = r.TryGetProperty("fast", out var fa) && fa.GetBoolean();
                Run.Speed = r.TryGetProperty("speed", out var sp) ? sp.GetDouble() : 1;
                Run.TicksPerFrame = r.TryGetProperty("ticksPerFrame", out var tf) ? Math.Max(1, tf.GetInt32()) : Run.Speed != 1 ? 8 : 1;
                if (r.TryGetProperty("slow", out var slow))
                {
                    foreach (var span in slow.EnumerateArray())
                    {
                        Run.Slow.Add((span[0].GetDouble(), span[1].GetDouble()));
                    }
                }

                Run.TickStatsWanted = r.TryGetProperty("tickStats", out var ts) && ts.GetBoolean();
                if (r.TryGetProperty("views", out var views))
                {
                    foreach (var v in views.EnumerateArray())
                    {
                        Run.Views.Add(new Run.View
                        {
                            X = (float)v[0].GetDouble(), Y = (float)v[1].GetDouble(),
                            Name = v.GetArrayLength() > 2 ? v[2].GetString() : Run.Views.Count.ToString("00"),
                            Yaw = v.GetArrayLength() > 3 ? (float)v[3].GetDouble() : 0f,
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                // This launch was meant to run unattended, so do not leave the game sitting in the menu.
                Log.LogError("Auto play request could not be read: " + ex.Message);
                badRequest = ex.Message;
                Run.Scenario = null;
                Run.Seconds = 5;
                Run.MaxSeconds = 300;
                Run.ShotEvery = 0;
            }

            Directory.CreateDirectory(Path.Combine(dir, "cmd"));
            var shots = Path.Combine(dir, "shots");
            if (Directory.Exists(shots))
            {
                Directory.Delete(shots, true);
            }

            Directory.CreateDirectory(shots);
            File.WriteAllText(Path.Combine(dir, "autoplay.log"), "");
            File.WriteAllText(Path.Combine(dir, "spawns.tsv"), "seconds\tkind\tidentifier\tslot\tx\ty\tentity\n");
            File.Delete(Path.Combine(dir, "ticks.tsv")); // a stale one from an earlier run would mislead

            var h = new Harmony("local.dow4.autoplay");
            var type = Type.GetType(
                "KingArt.GameCore.Internal.ApplicationUpdater.ApplicationUpdateBehaviour, KingArt.GameCore.Internal", false);
            var update = type == null ? null : AccessTools.Method(type, "Update");
            if (update == null)
            {
                Log.LogError("Auto play: no update hook, cannot run.");
                return;
            }

            h.Patch(update, postfix: new HarmonyMethod(typeof(Run), nameof(Run.Tick)));
            if (Run.TickStatsWanted || Run.Speed != 1) // the tick count is the clock of a fast match
            {
                TickStats.Install(h, dir);
            }

            if (Run.TicksPerFrame > 1)
            {
                try
                {
                    h.Patch(AccessTools.Method(typeof(KingArt.GameLib.Game), "Update", new[] { typeof(float) }),
                        prefix: new HarmonyMethod(typeof(Run), nameof(Run.MoreTicks)));
                    h.Patch(AccessTools.Method(typeof(KingArt.BattleLib.BattleView), "Interpolate"),
                        prefix: new HarmonyMethod(typeof(Run), nameof(Run.PoseOnce)));
                }
                catch (Exception e)
                {
                    Run.TicksPerFrame = 1;
                    Run.Note("could not hook Game.Update or BattleView.Interpolate, so one tick per frame: " + e.Message);
                }
            }

            if (Run.Fast)
            {
                try
                {
                    h.Patch(AccessTools.Method(typeof(Code.ShaderWarmup.ShaderWarmupControl), "ProvideTask"),
                        prefix: new HarmonyMethod(typeof(Run), nameof(Run.NoWarmup)));
                }
                catch (Exception e)
                {
                    Run.Note("could not switch off the shader warmup: " + e.Message);
                }
            }

            TryPatch(h, typeof(SpawnStructureAction), nameof(Run.StructureSpawn));
            TryPatch(h, typeof(SpawnUnitAction), nameof(Run.UnitSpawn));
            try
            {
                h.Patch(AccessTools.Method(typeof(KingArt.BattleLib.Factions.BattleParticipantSystem), "DoesBattleSlotHaveValidOperator"),
                    prefix: new HarmonyMethod(typeof(Run), nameof(Run.SeeParticipants)));
            }
            catch (Exception e)
            {
                Run.Note("could not hook BattleParticipantSystem: " + e.Message);
            }

            try
            {
                var results = typeof(Assets.Code.Gameplay.GameResultService);
                h.Patch(AccessTools.Method(results, "HandleGameFinished"), prefix: new HarmonyMethod(typeof(Run), nameof(Run.GameFinished)));
                if (Run.Campaign != null)
                {
                    // The test copy has two of the game's map sets; the menu preloads a painter scene from a third and
                    // never opens without it. Skipped only where that map set is missing, and only in campaign tests.
                    h.Patch(AccessTools.Method(typeof(Assets.Code.ArmyPainter.ArmyPainterSceneManager), "PreloadArmyPainterScene"),
                        prefix: new HarmonyMethod(typeof(Run), nameof(Run.PainterScene)));

                    h.Patch(AccessTools.Method(typeof(KingArt.UI.ViewModels.MatchResultViewModel), "SetUpButtonStates"),
                        postfix: new HarmonyMethod(typeof(Run), nameof(Run.ResultsOpened)));
                }

                h.Patch(AccessTools.Method(results, "NavigateToResult"), prefix: new HarmonyMethod(typeof(Run), nameof(Run.ResultScreen)));
            }
            catch (Exception e)
            {
                Run.Note("could not hook GameResultService (the end of a match will not be noticed): " + e.Message);
            }

            if (badRequest != null)
            {
                Run.Note("REQUEST UNREADABLE (" + badRequest + "); the game will close once the menu is up");
            }

            Run.Note("armed: scenario " + (Run.Scenario ?? "(none)") + ", " + Run.Seconds + " s, limit " + Run.MaxSeconds + " s");
            Log.LogInfo("Auto play armed for this launch.");
        }

        static void TryPatch(Harmony h, Type type, string prefix)
        {
            try
            {
                h.Patch(AccessTools.Method(type, "Execute"), prefix: new HarmonyMethod(typeof(Run), prefix));
            }
            catch (Exception e)
            {
                Run.Note("could not hook " + type.Name + ".Execute: " + e.Message);
            }
        }
    }

    internal static class Run
    {
        internal static string Dir, Scenario;

        /// <summary>Id of a campaign to start through the campaign screen; its missions are then clicked through.</summary>
        internal static string Campaign;
        static KingArt.UI.ViewModels.MatchResultViewModel _results;
        static double _resultsAt = -1;
        static int _missionsDone;

        public static void ResultsOpened(KingArt.UI.ViewModels.MatchResultViewModel __instance)
        {
            _results = __instance;
            _resultsAt = Now;
        }

        /// <summary>Campaign runs: presses Continue on every result screen, which is what leads to the next mission.</summary>
        static void StepCampaign(double now)
        {
            if (Campaign == null || _results == null || _resultsAt < 0 || now - _resultsAt < Pause(14, 4))
            {
                return;
            }

            _resultsAt = -1;
            _missionsDone++;
            Shot("result" + _missionsDone);
            try
            {
                foreach (var name in new[] { "_continueButton", "_returnToMenuButton", "_playAgainButton", "_openSaveGamesButton" })
                {
                    var b = (KingArt.UI.DataBindingItems.MainMenuNavigation.MenuButtonViewModel)typeof(KingArt.UI.ViewModels.MatchResultViewModel)
                        .GetProperty(name).GetValue(_results);
                    Note("campaign: result screen " + _missionsDone + ": " + name + (b == null ? " missing" : " visible " + b.IsVisible + ", usable " + b.IsInteractable));
                }

                _results._continueButton.OnClick();
                Note("campaign: continue pressed");
            }
            catch (Exception e)
            {
                Note("campaign: continue failed: " + e.Message);
            }
        }

        public static bool PainterScene(ref Il2CppSystem.Threading.Tasks.Task __result)
        {
            if (Directory.Exists(Path.Combine(Paths.GameRootPath, "..", "biomes", "Highlands")))
            {
                return true;
            }

            Note("painter scene: not in this copy, preload skipped");
            __result = Il2CppSystem.Threading.Tasks.Task.CompletedTask;
            return false;
        }

        static double _nextGroups;
        static string _groupsLook, _varsLook;

        /// <summary>Missions: which named script groups still have members (what "group is dead" conditions look at).</summary>
        static void StepGroups(double now)
        {
            if (Lobby || now < _nextGroups)
            {
                return;
            }

            _nextGroups = now + 5;
            try
            {
                var plan = KingArt.BattleLib.Battle.Instance == null ? null : KingArt.BattleLib.Battle.BattlePlanSystem;
                var groups = plan?.GetAllScriptGroups();
                if (groups == null)
                {
                    return;
                }

                var look = "";
                foreach (var pair in groups)
                {
                    var g = pair.Value;
                    if (g != null && g.SUID >= 1000000 && g.HasHadMembers)
                    {
                        look += " " + g.Identifier + "=" + g.MemberEntityIds.Count;
                    }
                }

                var vars = "";
                var all = plan.GetAllGlobalVariables(); // the starting values; the running ones only by name
                for (var i = 0; all != null && i < all.Count; i++)
                {
                    var id = all[i]?.Identifier;
                    if (id == null || all[i].SUID < 1000000 || !plan.TryGetGlobalVarialbe(id, out var v) || v?.Value == null) continue;
                    var b = v.Value.TryCast<KingArt.BattleLib.BattlePlan.BooleanScriptingVariableValue>();
                    var n = v.Value.TryCast<KingArt.BattleLib.BattlePlan.IntScriptingVariableValue>();
                    if (b != null && b.Value) vars += " " + id;
                    if (n != null) vars += " " + id + "=" + n.Value;
                }

                if (vars != _varsLook)
                {
                    _varsLook = vars;
                    Note("variables:" + vars);
                }

                if (look != _groupsLook && look.Length > 0 && look.Length < 600)
                {
                    _groupsLook = look;
                    Note("groups:" + look);
                }
            }
            catch (Exception e)
            {
                _nextGroups = double.MaxValue;
                Note("groups: not readable: " + e.Message);
            }
        }

        static void StartCampaign()
        {
            try
            {
                var manager = ServiceLocator.GetService<Assets.Code.Campaign.CampaignManager>();
                var config = manager.GetCampaignConfig(Campaign);
                Note("campaign: " + manager.CampaignConfigs.Count + " known; " + Campaign + (config == null ? " NOT FOUND" : " has " + config.Entries.Count + " missions"));
                if (config != null)
                {
                    manager.InitializeNewCampaign(config, KingArt.BattleLib.Config.GameDifficulty.Normal);
                }
            }
            catch (Exception e)
            {
                Note("campaign: could not start: " + e);
            }
        }
        internal static double Seconds, MaxSeconds, ShotEvery, ViewsAt, EditorAt = -1;
        internal static double EndingGrace = 25;
        internal static bool EditorSave, EditorClose, EditorEdit, UntilFinished, TickStatsWanted, Fast;
        internal static double Speed = 1;
        internal static readonly List<(double From, double To)> Slow = new List<(double, double)>();
        static bool _slowNow;
        internal static int TicksPerFrame = 1;
        static double _finishedAt = -1;
        static double _endingSince = -1;
        static string _lastScreen;
        static double _nextScreenCheck;

        /// <summary>The game has decided the match for the local player (its result service is about to act).</summary>
        public static void GameFinished(KingArt.BattleLib.Messages.Public.GameFinishedMessage __0)
        {
            try
            {
                var teams = "";
                var ids = __0 == null ? null : __0.AffectedTeamIds;
                for (var i = 0; ids != null && i < ids.Length; i++)
                {
                    teams += (i > 0 ? ", " : "") + (int)ids[i];
                }

                Note("finished: " + (__0 == null ? "(no message)" : __0.GameFinishedResult + ", " + __0.GameFinishedType + ", teams [" + teams + "]")
                    + " at " + Math.Round(Now - _phaseStart) + " s of play");
            }
            catch (Exception e)
            {
                Note("finished (details unreadable: " + e.Message + ")");
            }

            if (_finishedAt < 0)
            {
                _finishedAt = Now;
            }
        }

        public static void ResultScreen(string __0)
        {
            Note("result screen: " + __0);
            if (_finishedAt < 0)
            {
                _finishedAt = Now;
            }
        }

        internal sealed class View
        {
            internal float X, Y, Yaw;
            internal string Name;
        }

        internal static readonly List<View> Views = new List<View>();
        internal static float ViewBack = 26f;
        static int _view = -1;
        static double _viewTime;
        static bool _viewShot, _viewAimed;

        static KingArt.RTSCamera.Public.ICameraManager Camera => ServiceLocator.GetService<KingArt.RTSCamera.Public.ICameraManager>();

        /// <summary>Aims so that the map position is mid-screen: the camera's focus point sits above the floor, so the
        /// focus is pulled back along the viewing direction.</summary>
        static void Aim(float x, float y)
        {
            var f = Camera.MainCamera.transform.forward;
            var len = Math.Sqrt(f.x * f.x + f.z * f.z);
            if (len < 0.01)
            {
                Look(x, y);
                return;
            }

            Look(x - ViewBack * (float)(f.x / len), y - ViewBack * (float)(f.z / len));
        }

        static bool Look(float x, float y)
        {
            try
            {
                var camera = Camera;
                // Map (battle) coordinates go in through LerpToPosition; FocusOnPosition takes Unity world
                // coordinates, which are not the same thing.
                camera.LerpToPosition(new Vectrics.Vector2D(x, y), 0f, null, true, false);
                return true;
            }
            catch (Exception e)
            {
                Note("camera move failed: " + e.Message);
                return false;
            }
        }

        /// <summary>Logs where the camera is and where the view's map position falls on screen for a range of ground
        /// heights (the map position is 2D; the floor height there is not known to us).</summary>
        static void DescribeView(View v)
        {
            try
            {
                var manager = ServiceLocator.GetService<KingArt.RTSCamera.Public.ICameraManager>();
                var cam = manager.MainCamera;
                var t = cam.transform;
                var rig = manager.GetPosition();
                var centre = cam.WorldToScreenPoint(rig);
                Note(string.Format(CultureInfo.InvariantCulture,
                    "view {0} map ({1:0},{2:0}): camera rig at world {3} (shown at pixel {4:0},{5:0}), camera at {6}, forward {7}, screen {8}x{9}",
                    v.Name, v.X, v.Y, rig.ToString(), centre.x, UnityEngine.Screen.height - centre.y, t.position.ToString(),
                    t.forward.ToString(), UnityEngine.Screen.width, UnityEngine.Screen.height));
            }
            catch (Exception e)
            {
                Note("view description failed: " + e.Message);
            }
        }

        /// <summary>Walks the camera through the requested views, one every few seconds, with a screenshot of each.</summary>
        static void StepViews(double now)
        {
            if (Views.Count == 0 || Played(now) < ViewsAt || _view >= Views.Count)
            {
                return;
            }

            if (_view < 0 || (_viewShot && now - _viewTime > 4.0))
            {
                _view++;
                if (_view >= Views.Count)
                {
                    Note("views done");
                    return;
                }

                _viewTime = now;
                _viewShot = false;
                _viewAimed = false;
                try
                {
                    Camera.LerpToRotation(Views[_view].Yaw, 0f, null, true);
                }
                catch (Exception e)
                {
                    Note("camera turn failed: " + e.Message);
                }
            }
            else if (!_viewAimed && now - _viewTime > 1.0)
            {
                _viewAimed = true;
                Aim(Views[_view].X, Views[_view].Y);
            }
            else if (!_viewShot && now - _viewTime > 3.0)
            {
                _viewShot = true;
                Shot("view_" + Views[_view].Name);
                DescribeView(Views[_view]);
            }
        }

        enum Phase { WaitService, WaitMenu, Settle, LobbySetup, LobbyReady, Starting, Running, Quitting }

        internal static bool Lobby, StartMatch = true;
        internal static int HoldLobby;
        static int _lobbyStep;
        internal static readonly Dictionary<int, int> Difficulty = new Dictionary<int, int>();
        static bool _sawSpawn;

        static double _stepTime;

        static string ScreenId()
        {
            try
            {
                return ServiceLocator.GetService<KingArt.Ui.Public.Services.IUiStateMachine>().CurrentStateId;
            }
            catch
            {
                return null;
            }
        }

        static double _lastPress;

        /// <summary>Does what pressing a key on the title screen does (the game signs in and opens the main menu).</summary>
        static void PressStart()
        {
            _lastPress = Now;
            try
            {
                var view = UnityEngine.Object.FindObjectOfType<Assets.Code.UI.com.kingart.dow.ui.Views.IISView>(true);
                var vm = view == null ? null : view.ViewModel;
                if (vm == null)
                {
                    Note("title screen not found; opening the main menu directly");
                    Navigate("MainMenu", null);
                    return;
                }

                if (vm.PhotosensitivityWarningActive)
                {
                    vm.PhotosensitivityInteract();
                }

                vm.Interact();
                Note("title screen: start pressed");
            }
            catch (Exception e)
            {
                Note("title screen could not be passed: " + e.Message);
            }
        }

        static void Navigate(string state, KingArt.UI.ViewModels.ScenarioSetupViewModelPayload payload)
        {
            try
            {
                var ui = ServiceLocator.GetService<KingArt.Ui.Public.Services.IUiStateMachine>();
                Note("screen " + ui.CurrentStateId + " -> " + state);
                Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<KingArt.Ui.Public.States.IStatePayload> args = null;
                if (payload != null)
                {
                    args = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<KingArt.Ui.Public.States.IStatePayload>(1);
                    args[0] = payload.Cast<KingArt.Ui.Public.States.IStatePayload>();
                }

                ui.NavigateToState(state, true, false, false, false, args);
            }
            catch (Exception e)
            {
                Note("could not open screen " + state + ": " + e.Message);
            }
        }

        static Assets.Code.GameSetupService Setup => ServiceLocator.GetService<Assets.Code.GameSetupService>();

        /// <summary>Writes the lobby as the game holds it: every slot, who sits in it, and the battle setup the
        /// game would start with (faction, team, AI and difficulty per slot).</summary>
        static void DumpLobby(string when)
        {
            try
            {
                var service = Setup;
                var setup = service.CurrentSetup;
                if (setup == null)
                {
                    Note("lobby " + when + ": no setup (state " + service.CurrentState + ")");
                    return;
                }

                var slots = setup.SetupSlots;
                Note("lobby " + when + ": state " + service.CurrentState + ", type " + setup.SetupType + ", MaxPlayers "
                    + setup.MaxPlayers + ", VisibleSlots " + setup.VisibleSlots + ", setup slots " + (slots == null ? -1 : slots.Count));
                if (slots != null)
                {
                    for (var i = 0; i < slots.Count; i++)
                    {
                        var slot = slots[i];
                        var cfg = slot.DefaultConfig;
                        var b = slot.BattleSetup;
                        Note("  lobby slot " + (cfg == null ? "?" : ((int)cfg.BattleSlotId).ToString()) + ": "
                            + (slot.IsOccupiedByLocalPlayer ? "local player" : slot.IsOccupiedByAI ? "AI" : slot.IsFree ? "free" : "other")
                            + ", ready " + slot.IsReady + ", human-capable " + slot.CanBePlayedAsHuman
                            + (b == null ? ", no battle setup" : ", faction " + b.ChosenFaction + ", team " + (int)b.ChosenTeam
                                + ", AI " + b.AIType + " " + b.AIDifficulty));
                    }
                }

                try
                {
                    var ok = service.IsReadyToStartGame(out var reason);
                    Note("  ready to start: " + ok + (string.IsNullOrEmpty(reason) ? "" : " (" + reason + ")"));
                }
                catch (Exception e)
                {
                    Note("  ready-to-start check failed: " + e.Message);
                }

                try
                {
                    var battle = setup.GetBattleSetup(KingArt.BattleLib.Config.GameDifficulty.Normal);
                    var bs = battle == null ? null : battle.Slots;
                    Note("  battle setup the game would use: " + (bs == null ? "none" : bs.Count + " slots"));
                    if (bs != null)
                    {
                        for (var i = 0; i < bs.Count; i++)
                        {
                            var b = bs[i];
                            Note("    slot " + (int)b.BattleSlotId + ": faction " + b.ChosenFaction + ", team " + (int)b.ChosenTeam
                                + ", AI " + b.AIType + " " + b.AIDifficulty);
                        }
                    }
                }
                catch (Exception e)
                {
                    Note("  battle setup could not be built: " + e.Message);
                }

                try
                {
                    var view = UnityEngine.Object.FindObjectOfType<KingArt.UI.ViewModels.PartyLobbyView>(true);
                    var rows = view == null || view.ViewModel == null ? null : view.ViewModel.PlayerSlots;
                    var line = "  lobby screen rows: " + (rows == null ? "screen not found" : rows.Count.ToString());
                    if (rows != null)
                    {
                        line += " (battle slots";
                        for (var i = 0; i < rows.Count; i++)
                        {
                            line += " " + (int)rows[i].AssignedBattleSlotId;
                        }

                        line += ")";
                    }

                    Note(line);
                }
                catch (Exception e)
                {
                    Note("  lobby screen rows unreadable: " + e.Message);
                }
            }
            catch (Exception e)
            {
                Note("lobby " + when + ": dump failed: " + e);
            }
        }

        static Phase _phase = Phase.WaitService;
        static readonly Stopwatch Clock = new Stopwatch();
        static double _phaseStart, _nextShot, _nextPoll, _nextStatus;
        static int _shot;
        static IDebugCommandsService _service;
        static Il2Task _task;
        static string _taskName;
        static readonly List<KeyValuePair<string, Il2Task>> Background = new List<KeyValuePair<string, Il2Task>>();

        static double Now => Clock.Elapsed.TotalSeconds;

        internal static void Note(string line)
        {
            try
            {
                File.AppendAllText(Path.Combine(Dir, "autoplay.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + "\n");
            }
            catch
            {
                // never break the game over a log line
            }
        }

        static void Status(string extra = null)
        {
            try
            {
                File.WriteAllText(Path.Combine(Dir, "status.json"), JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["phase"] = _phase.ToString(),
                    ["seconds"] = Math.Round(Now, 1),
                    ["phaseSeconds"] = Math.Round(Now - _phaseStart, 1),
                    ["shots"] = _shot,
                    ["note"] = extra ?? "",
                    ["time"] = DateTime.Now.ToString("HH:mm:ss"),
                }));
            }
            catch
            {
                // ignore
            }
        }

        static void Go(Phase next, string why)
        {
            _phase = next;
            _phaseStart = Now;
            Note("phase " + next + ": " + why);
            Status(why);
        }

        static void Spawn(string kind, string identifier, int slot, float x, float y, int entity)
        {
            _sawSpawn = true;
            try
            {
                File.AppendAllText(Path.Combine(Dir, "spawns.tsv"), string.Format(CultureInfo.InvariantCulture,
                    "{0:0.0}\t{1}\t{2}\t{3}\t{4:0.0}\t{5:0.0}\t{6}\n", Now, kind, identifier, slot, x, y, entity));
            }
            catch
            {
                // ignore
            }
        }

        static KingArt.BattleLib.Factions.BattleParticipantSystem _participants;
        static bool _teamsLogged;

        public static void SeeParticipants(KingArt.BattleLib.Factions.BattleParticipantSystem __instance)
        {
            _participants = __instance;
        }

        /// <summary>Writes who is on which team and who counts as whose ally, as the running battle sees it.</summary>
        static void LogTeams()
        {
            try
            {
                var p = _participants;
                if (p == null)
                {
                    Note("teams: no participant system seen");
                    return;
                }

                Note("teams: local team " + (int)p.LocalTeamId);
                var teams = p.Teams;
                var list = new Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Factions.BattleSlotId>();
                for (var i = 0; i < teams.Count; i++)
                {
                    var team = teams[i];
                    p.GetTeamBattleSlots(team, list, true);
                    var members = "";
                    for (var k = 0; k < list.Count; k++)
                    {
                        members += (k > 0 ? ", " : "") + (int)list[k];
                    }

                    Note("teams: team " + (int)team + " = slots " + members);
                }

                var one = (KingArt.BattleLib.Factions.BattleSlotId)1;
                var line = "teams: seen from slot 1:";
                for (var slot = 2; slot <= 10; slot++)
                {
                    var other = (KingArt.BattleLib.Factions.BattleSlotId)slot;
                    if (!p.DoesBattleSlotHaveValidOperator(other))
                    {
                        continue;
                    }

                    line += " slot " + slot + (p.IsAlly(one, other) ? " ally" : p.IsEnemy(one, other) ? " enemy" : " neither")
                        + " (" + p.GetRelationship(one, other) + ");";
                }

                Note(line);
            }
            catch (Exception e)
            {
                Note("teams: could not be read: " + e.Message);
            }
        }

        public static void StructureSpawn(SpawnStructureAction __instance)
        {
            try
            {
                var p = __instance._position;
                Spawn("structure", __instance._identifier, (int)__instance._battleSlotId, p.X, p.Y, __instance._entityId);
            }
            catch
            {
                // ignore
            }
        }

        public static void UnitSpawn(SpawnUnitAction __instance)
        {
            try
            {
                var p = __instance.Position;
                Spawn("unit", __instance.Identifier, (int)__instance.BattleSlotId, p.X, p.Y, __instance.EntityId);
            }
            catch
            {
                // ignore
            }
        }

        static Il2Task Exec(string name, params object[] args)
        {
            var values = new Il2CppSystem.Object[args.Length];
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case string s: values[i] = s; break;
                    case bool b: values[i] = b; break;
                    case int n: values[i] = n; break;
                    case float f: values[i] = f; break;
                    default: values[i] = args[i]?.ToString(); break;
                }
            }

            return _service.ExecuteCommand(name, values);
        }

        static string Describe(Il2Task task)
        {
            try
            {
                if (task == null)
                {
                    return "no task returned";
                }

                if (task.IsFaulted)
                {
                    return "FAILED: " + task.Exception?.ToString();
                }

                if (task.IsCanceled)
                {
                    return "cancelled";
                }

                var result = task.Result;
                return "ok: " + (result == null ? "(no result)" : result.ToString());
            }
            catch (Exception e)
            {
                return "result unreadable: " + e.Message;
            }
        }

        static void Shot(string name = null)
        {
            try
            {
                var file = Path.Combine(Dir, "shots", (name ?? (++_shot).ToString("000") + "_" + _phase + "_" + (int)Now + "s") + ".png");
                UnityEngine.ScreenCapture.CaptureScreenshot(file);
            }
            catch (Exception e)
            {
                Note("screenshot failed: " + e.Message);
            }
        }

        static int _editorStep;

        /// <summary>
        /// Test of the game's own scripting editor ("editor": seconds into the match). Opens it through the game's
        /// toggle (what the MapEditor plugin's hotkey does), screenshots it, optionally saves ("editorSave": true) and
        /// closes it again ("editorClose": true), which reloads the map. Needs the MapEditor plugin: without it the
        /// editor would write to the game's files as soon as it opens.
        /// </summary>
        static void StepEditor(double now)
        {
            if (EditorAt < 0 || _editorStep > 4)
            {
                return;
            }

            var t = now - _phaseStart - EditorAt;
            try
            {
                if (_editorStep == 0 && t > 0)
                {
                    _editorStep = 1;
                    if (!BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins.ContainsKey("narfman0.dow4.mapeditor"))
                    {
                        _editorStep = 99;
                        Note("editor: skipped, the MapEditor plugin is not installed (it keeps the editor from writing game files)");
                        return;
                    }

                    var editor = KingArt.ScriptingEditor.ScriptingEditor.Instance;
                    Note("editor: instance " + (editor == null ? "missing" : "present") + "; IsActive " + KingArt.ScriptingEditor.ScriptingEditor.IsActive);
                    if (editor == null)
                    {
                        _editorStep = 99;
                        return;
                    }

                    Shot("editor_before");
                    Note("editor: the game's toggle returned " + editor.ToggleScriptingEditor(true, false));
                }
                else if (_editorStep == 1 && t > 8)
                {
                    _editorStep = 2;
                    Note("editor: 8 s after the toggle, IsActive " + KingArt.ScriptingEditor.ScriptingEditor.IsActive);
                    Shot("editor_08s");
                }
                else if (_editorStep == 2 && t > 20)
                {
                    _editorStep = 3;
                    var saves = KingArt.ScriptingEditor.ScriptingEditor.SaveSystem;
                    Note("editor: 20 s after the toggle, IsActive " + KingArt.ScriptingEditor.ScriptingEditor.IsActive
                        + ", unsaved changes " + (saves == null ? "?" : saves.UnsavedChangesAmount().ToString()));
                    Shot("editor_20s");
                    if (EditorEdit)
                    {
                        // A change that is easy to find again: the map's place in the menu order.
                        var edited = KingArt.ScriptingEditor.ScriptingEditor.ScenarioConfig;
                        var before = edited.ShowOrder;
                        edited.ShowOrder = before + 7;
                        Note("editor: changed the scenario's ShowOrder from " + before + " to " + edited.ShowOrder);
                    }

                    if (EditorSave && saves != null)
                    {
                        saves.SaveAll();
                        Note("editor: SaveAll returned");
                    }
                }
                else if (_editorStep == 3 && t > 30)
                {
                    _editorStep = 4;
                    if (!EditorClose)
                    {
                        _editorStep = 99;
                        return;
                    }

                    var editor = KingArt.ScriptingEditor.ScriptingEditor.Instance;
                    Note("editor: closing, the game's toggle returned " + editor.ToggleScriptingEditor(true, false));
                }
                else if (_editorStep == 4 && t > 55)
                {
                    _editorStep = 5;
                    Note("editor: 25 s after closing, IsActive " + KingArt.ScriptingEditor.ScriptingEditor.IsActive);
                    if (EditorEdit)
                    {
                        var reloaded = KingArt.BattleLib.Util.BattleSerializationUtil.LoadScenarioConfig(Scenario, false, true);
                        Note("editor: the scenario the game now loads has ShowOrder " + (reloaded == null ? "(none)" : reloaded.ShowOrder.ToString()));
                    }
                    Shot("editor_closed");
                }
            }
            catch (Exception e)
            {
                _editorStep = 99;
                Note("editor test failed: " + e);
            }
        }

        static object Parse(string token)
        {
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                return n;
            }

            if (float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var f))
            {
                return f;
            }

            if (bool.TryParse(token, out var b))
            {
                return b;
            }

            return token;
        }

        static void PollCommands()
        {
            foreach (var file in Directory.GetFiles(Path.Combine(Dir, "cmd"), "*.txt"))
            {
                string[] lines;
                try
                {
                    lines = File.ReadAllLines(file);
                    File.Delete(file);
                }
                catch
                {
                    continue; // still being written
                }

                foreach (var raw in lines)
                {
                    var line = raw.Trim();
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    try
                    {
                        if (parts[0] == "shot")
                        {
                            Shot(parts.Length > 1 ? parts[1] : null);
                            Note("cmd shot");
                        }
                        else if (parts[0] == "cam" && parts.Length > 2)
                        {
                            Aim(float.Parse(parts[1], CultureInfo.InvariantCulture), float.Parse(parts[2], CultureInfo.InvariantCulture));
                            Note("cmd cam done");
                        }
                        else if (parts[0] == "yaw" && parts.Length > 1)
                        {
                            Camera.LerpToRotation(float.Parse(parts[1], CultureInfo.InvariantCulture), 0f, null, true);
                            Note("cmd yaw done");
                        }
                        else if (parts[0] == "pace" && parts.Length > 1) // "pace normal", "pace fast": only in a run with "speed"
                        {
                            _askedNormal = parts[1] == "normal";
                            Note("cmd pace " + parts[1]);
                        }
                        else if (parts[0] == "quit")
                        {
                            Go(Phase.Quitting, "asked to quit");
                        }
                        else if (parts[0] == "exec" && parts.Length > 1 && _service != null)
                        {
                            var args = new object[parts.Length - 2];
                            for (var i = 2; i < parts.Length; i++)
                            {
                                args[i - 2] = Parse(parts[i]);
                            }

                            Background.Add(new KeyValuePair<string, Il2Task>(line, Exec(parts[1], args)));
                            Note("cmd started: " + line);
                        }
                        else
                        {
                            Note("cmd not understood: " + line);
                        }
                    }
                    catch (Exception e)
                    {
                        Note("cmd '" + line + "' failed: " + e.Message);
                    }
                }
            }

            for (var i = Background.Count - 1; i >= 0; i--)
            {
                var t = Background[i].Value;
                if (t == null || t.IsCompleted)
                {
                    Note("cmd finished: " + Background[i].Key + " -> " + Describe(t));
                    Background.RemoveAt(i);
                }
            }
        }

        static bool _quitSent, _failed;

        static bool _uncapped;
        static long _ticksAtStart;
        static int _speedIndex = -1;
        static bool _askedNormal;
        static double _nextSpeedCheck, _speedNote, _playTime;
        static int _framesSinceNote;
        static double _gameSinceNote;

        /// <summary>Loading goes one step per frame, so the game's 60 fps cap (its settings apply it again at several
        /// points of the start) is what most of the loading time consists of.</summary>
        static void Uncap(bool loading)
        {
            if (UnityEngine.QualitySettings.vSyncCount != 0)
            {
                UnityEngine.QualitySettings.vSyncCount = 0;
            }

            if (UnityEngine.Application.targetFrameRate != -1)
            {
                Note("frame rate cap was " + UnityEngine.Application.targetFrameRate + ", now off");
                UnityEngine.Application.targetFrameRate = -1;
            }

            var wanted = loading ? UnityEngine.ThreadPriority.High : UnityEngine.ThreadPriority.BelowNormal;
            if (loading != _uncapped)
            {
                Note("asset loading priority was " + UnityEngine.Application.backgroundLoadingPriority + ", now " + wanted);
                _uncapped = loading;
            }

            if (UnityEngine.Application.backgroundLoadingPriority != wanted)
            {
                UnityEngine.Application.backgroundLoadingPriority = wanted;
            }
        }

        const float TickLength = 1f / 16f;
        const long MostMs = 150; // of ticks in one frame
        static bool _inMore;
        static int _tickErrors;

        static float _notPosed;

        /// <summary>LocalCommandHandler.Update cuts the frame's time down to one tick, so the rest is played here, tick by tick,
        /// before the game's own one. The hook sits on its caller: that function starts with a conditional jump, which a hook
        /// does not survive. As in the game's catching up online, units are posed once a frame, after the last tick (posing after
        /// each one filled the log with beams that were not there yet).</summary>
        public static void MoreTicks(KingArt.GameLib.Game __instance, float __0)
        {
            if (_inMore || _phase != Phase.Running || _tickErrors > 3)
            {
                return;
            }

            _inMore = true;
            try
            {
                var from = System.Diagnostics.Stopwatch.GetTimestamp();
                var left = __0 - TickLength;
                for (var n = 1; n < TicksPerFrame && left > 0.0001f; n++, left -= TickLength)
                {
                    if ((System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000 / System.Diagnostics.Stopwatch.Frequency > MostMs)
                    {
                        break;
                    }

                    __instance.Update(Math.Min(left, TickLength));
                }
            }
            catch (Exception e)
            {
                _tickErrors++;
                Note("more ticks per frame: " + e.Message);
            }
            finally
            {
                _inMore = false;
            }
        }

        /// <summary>BattleView.Interpolate(frameProgress, deltaTime): not between the ticks of one frame; the last gets all the time.</summary>
        public static bool PoseOnce(ref float __1)
        {
            if (_inMore)
            {
                _notPosed += __1;
                return false;
            }

            __1 += _notPosed;
            _notPosed = 0;
            return true;
        }

        /// <summary>Keeps the asked game speed (the game sets its own back at the start of a battle) and logs every
        /// 30 s how fast the game really ran.</summary>
        static void KeepSpeed(double now)
        {
            _framesSinceNote++;
            var slow = _askedNormal;
            foreach (var s in Slow)
            {
                slow |= Played(now) >= s.From && Played(now) < s.To;
            }

            if (slow != _slowNow)
            {
                _slowNow = slow;
                _speedIndex = -1;
                _nextSpeedCheck = 0;
            }

            if (now > _nextSpeedCheck)
            {
                _nextSpeedCheck = now + 0.5;
                var scale = ServiceLocator.GetService<KingArt.TimeScale.ITimeScaleManager>();
                if (_speedIndex < 0)
                {
                    var all = scale.PossibleTimeScales;
                    for (var i = 0; i < all.Length; i++)
                    {
                        var wanted = slow ? 1 : Speed;
                        if (_speedIndex < 0 || Math.Abs(all[i] - wanted) < Math.Abs(all[_speedIndex] - wanted))
                        {
                            _speedIndex = i;
                        }
                    }

                    Note("game speed: step " + _speedIndex + " = " + all[_speedIndex]);
                }

                if (scale.CurrentTimeIndex != _speedIndex)
                {
                    scale.SetTimeIndex(_speedIndex);
                }
            }

            if (now - _speedNote > 30)
            {
                if (_speedNote > 0)
                {
                    var real = now - _speedNote;
                    Note(string.Format(CultureInfo.InvariantCulture, "speed: {0:0} s of game time in {1:0} s = {2:0.0}x, {3:0} fps",
                        Played(now) - _gameSinceNote, real, (Played(now) - _gameSinceNote) / real, _framesSinceNote / real));
                }

                _speedNote = now;
                _gameSinceNote = Played(now);
                _framesSinceNote = 0;
            }
        }

        /// <summary>What the game's own -disableshaderwarmup switch does.</summary>
        public static void NoWarmup(Code.ShaderWarmup.ShaderWarmupControl __instance)
        {
            __instance._shouldPrewarmShaders = false;
        }

        static bool _logosSkipped;

        /// <summary>The logos run 13 s and the game loads nothing meanwhile; its own skip flag ends them.</summary>
        static void SkipLogos()
        {
            if (_logosSkipped || ScreenId() != "SplashScreen")
            {
                return;
            }

            var view = UnityEngine.Object.FindObjectOfType<Assets.Code.UI.com.kingart.dow.ui.Views.SplashScreenView>(true);
            var vm = view == null ? null : view.ViewModel;
            if (vm != null)
            {
                vm.Skip = true;
                _logosSkipped = true;
                Note("logos skipped");
            }
        }

        /// <summary>The title screen is up and everything behind it has been loaded.</summary>
        static bool TitleReady()
        {
            try
            {
                return ScreenId() == "IIS"
                    && ServiceLocator.GetService<KingArt.GameCore.ApplicationState.IApplicationStateHandler>().CurrentState
                        == KingArt.GameCore.ApplicationState.ApplicationState.MainMenu
                    && ServiceLocator.GetService<KingArt.GameCore.ApplicationSequences.IApplicationSequenceService>().IsDone;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Back to the game's own frame rate settings once the battle is there (unless it runs fast).</summary>
        static void Loaded()
        {
            _playTime = 0;
            _ticksAtStart = TickStats.Count;
            if (Fast && Speed == 1)
            {
                UnityEngine.Application.targetFrameRate = 60;
                UnityEngine.Application.backgroundLoadingPriority = UnityEngine.ThreadPriority.BelowNormal;
            }
        }

        /// <summary>Seconds of play: real time, or simulated time when a speed was asked for.</summary>
        static double Played(double now) => Speed == 1 ? now - _phaseStart
            : TickStats.Enabled ? (TickStats.Count - _ticksAtStart) / 16.0 : _playTime;

        /// <summary>Fixed waits between menu steps; the fast way only waits a moment for the screen to settle.</summary>
        static double Pause(double normal, double fast) => Fast ? fast : normal;

        static string _lobbyLook;
        static double _lobbyLookSince;

        /// <summary>The lobby is ready to start, its player rows are on the screen and nothing in its slots has changed
        /// for two seconds. The rows matter: other plugins change a slot when its row is made (the faction packs'
        /// LobbySlots), and a match started in between crashes with half of the change.</summary>
        static bool LobbySettled(double now)
        {
            string look = null;
            try
            {
                var setup = Setup.CurrentSetup;
                var view = UnityEngine.Object.FindObjectOfType<KingArt.UI.ViewModels.PartyLobbyView>(true);
                var rows = view == null || view.ViewModel == null ? null : view.ViewModel.PlayerSlots;
                if (setup != null && setup.SetupSlots != null && setup.SetupSlots.Count > 0 && rows != null && rows.Count > 0
                    && Setup.IsReadyToStartGame(out _))
                {
                    look = rows.Count + ":";
                    for (var i = 0; i < rows.Count; i++)
                    {
                        look += (int)rows[i].AssignedBattleSlotId + ",";
                    }

                    for (var i = 0; i < setup.SetupSlots.Count; i++)
                    {
                        var b = setup.SetupSlots[i].BattleSetup;
                        look += "|" + (b == null ? "-" : (int)b.ChosenFaction + " " + (int)b.ChosenTeam + " " + b.AIDifficulty + " "
                            + b.ModelVariantScheme + " " + b.SubFactionOverride);
                    }
                }
            }
            catch
            {
                // not there yet
            }

            if (look != _lobbyLook)
            {
                _lobbyLook = look;
                _lobbyLookSince = now;
            }

            return look != null && now - _lobbyLookSince > 2;
        }

        static bool LobbyCanStart()
        {
            try
            {
                var setup = Setup.CurrentSetup;
                return setup != null && setup.SetupSlots != null && setup.SetupSlots.Count > 0 && Setup.IsReadyToStartGame(out _);
            }
            catch
            {
                return false;
            }
        }

        public static void Tick()
        {
            if (_failed)
            {
                return;
            }

            try
            {
                Step();
            }
            catch (Exception e)
            {
                _failed = true;
                Note("auto play stopped on an error: " + e);
                try
                {
                    TickStats.Finish(Now);
                    UnityEngine.Application.Quit();
                }
                catch
                {
                    // ignore
                }
            }
        }

        static void Step()
        {
            if (!Clock.IsRunning)
            {
                Clock.Start();
                Status("game starting");
            }

            var now = Now;
            if (now > _nextStatus)
            {
                _nextStatus = now + 5;
                Status();
            }

            if (now > _nextPoll)
            {
                _nextPoll = now + 0.25;
                PollCommands();
            }

            TickStats.Step(now);

            if (_phase == Phase.Running)
            {
                _playTime += UnityEngine.Time.deltaTime;
                if (Speed != 1)
                {
                    Uncap(false);
                    KeepSpeed(now);
                }
            }
            else if (Fast && _phase < Phase.Running)
            {
                Uncap(true);
                if (_phase <= Phase.WaitMenu)
                {
                    SkipLogos();
                }
            }

            if (ShotEvery > 0 && now > _nextShot && _phase >= Phase.Settle && _phase < Phase.Quitting)
            {
                _nextShot = now + ShotEvery;
                Shot();
            }

            if (now > MaxSeconds && _phase != Phase.Quitting)
            {
                Go(Phase.Quitting, "time limit reached");
            }

            switch (_phase)
            {
                case Phase.WaitService:
                    if (now - _phaseStart < Pause(5, 0.5))
                    {
                        return;
                    }

                    _phaseStart = now;
                    try
                    {
                        _service = ServiceLocator.GetService<IDebugCommandsService>();
                    }
                    catch
                    {
                        _service = null;
                    }

                    if (_service != null)
                    {
                        _task = Exec("WaitForMainMenu");
                        Go(Phase.WaitMenu, "debug command service found");
                    }

                    break;

                case Phase.WaitMenu:
                    // the command notices the menu some seconds late
                    if (Fast && TitleReady())
                    {
                        Go(Phase.Settle, "title screen ready");
                    }
                    else if (_task == null || _task.IsCompleted || now - _phaseStart > 180)
                    {
                        Go(Phase.Settle, "main menu: " + (now - _phaseStart > 180 ? "gave up waiting" : Describe(_task)));
                        _nextShot = now + 6;
                    }

                    break;

                case Phase.Settle:
                    if (now - _phaseStart < Pause(10, 0.5))
                    {
                        return;
                    }

                    if (Campaign != null)
                    {
                        // title screen, main menu, campaign screen (one picture), then the campaign itself
                        if (_lobbyStep == 0)
                        {
                            _lobbyStep = 1;
                            _stepTime = now;
                            PressStart();
                        }
                        else if (_lobbyStep == 1 && now - _stepTime > Pause(12, 3))
                        {
                            _lobbyStep = 2;
                            _stepTime = now;
                            Navigate("CampaignSelection", null);
                        }
                        else if (_lobbyStep == 2 && now - _stepTime > Pause(8, 4))
                        {
                            Shot("campaigns");
                            _lobbyStep = 3;
                            _stepTime = now;
                        }
                        else if (_lobbyStep == 3 && now - _stepTime > 2)
                        {
                            StartCampaign();
                            Go(Phase.Running, "campaign " + Campaign);
                        }
                    }
                    else if (string.IsNullOrEmpty(Scenario))
                    {
                        Go(Phase.Running, "no scenario asked for; staying in the menu");
                    }
                    else if (Lobby)
                    {
                        _lobbyStep = 0;
                        Go(Phase.LobbySetup, "opening the skirmish lobby for " + Scenario + " through the menus");
                    }
                    else
                    {
                        _taskName = "Start_Scenario " + Scenario;
                        _task = Exec("Start_Scenario", Scenario);
                        Go(Phase.Starting, _taskName);
                    }

                    break;

                case Phase.LobbySetup:
                    // Same screens a player goes through: title screen, main menu, map list, then the lobby for the
                    // chosen map. Each step waits for the previous screen to be up.
                    var screen = ScreenId();
                    var waited = now - _stepTime;
                    if (_lobbyStep == 0)
                    {
                        _lobbyStep = 1;
                        _stepTime = now;
                        if (screen == "IIS")
                        {
                            PressStart();
                        }
                    }
                    else if (_lobbyStep == 1 && Fast && screen == "IIS" && waited < 3 && now - _lastPress > 1)
                    {
                        // the title screen ignores a press that comes before it is done opening; with Steam in
                        // offline mode it never is, and the lobby opens without it
                        PressStart();
                    }
                    else if (_lobbyStep == 1 && ((screen == "MainMenu" && waited > Pause(4, 0.5)) || waited > Pause(45, 3)))
                    {
                        _lobbyStep = 2;
                        _stepTime = now;
                        Navigate("ScenarioSelection", null);
                    }
                    else if (_lobbyStep == 2 && ((screen == "ScenarioSelection" && waited > Pause(5, 0.5)) || waited > 30))
                    {
                        _lobbyStep = 3;
                        _stepTime = now;
                        var scenario = KingArt.BattleLib.Util.BattleSerializationUtil.LoadScenarioConfig(Scenario, true, true);
                        var field = KingArt.BattleLib.Util.BattleSerializationUtil.LoadBattlefieldConfig(Scenario, true, true);
                        if (scenario == null || field == null)
                        {
                            Go(Phase.Quitting, "scenario " + Scenario + " not found");
                            break;
                        }

                        Navigate("ScenarioSetup", new KingArt.UI.ViewModels.ScenarioSetupViewModelPayload(scenario, field));
                    }
                    // after a fast start the player rows never come (see LobbyReady), so a lobby that is ready is enough
                    else if (_lobbyStep == 3 && ((screen == "ScenarioSetup" && (Fast ? LobbySettled(now) || (waited > 3 && _lobbyLook == null && LobbyCanStart()) : waited > 8)) || waited > Pause(30, 10)))
                    {
                        _lobbyStep = 4;
                        Shot("lobby");
                        DumpLobby("on screen");
                        if (Difficulty.Count > 0)
                        {
                            var slots = Setup.CurrentSetup == null ? null : Setup.CurrentSetup.SetupSlots;
                            for (var i = 0; slots != null && i < slots.Count; i++)
                            {
                                var id = (int)slots[i].DefaultConfig.BattleSlotId;
                                if (Difficulty.TryGetValue(id, out var level))
                                {
                                    try
                                    {
                                        slots[i].ChangeAIDifficulty((KingArt.BattleLib.Config.OperatorConfigs.AIDifficulty)level);
                                        Note("slot " + id + ": difficulty set to " + (KingArt.BattleLib.Config.OperatorConfigs.AIDifficulty)level);
                                    }
                                    catch (Exception e)
                                    {
                                        Note("slot " + id + ": difficulty change failed: " + e.Message);
                                    }
                                }
                            }
                        }

                        Go(Phase.LobbyReady, "lobby open");
                    }

                    break;

                case Phase.LobbyReady:
                    // After a fast start the lobby's player rows only come once the match starts (online and offline
                    // alike; waiting 30 s for them changed nothing): nothing to wait for. A plugin that changes a slot
                    // when its row is made (the faction packs' LobbySlots) then acts after the start was asked, so a
                    // pack must sit on a slot whose own faction is its donor, or the match crashes while loading.
                    if (Fast ? !LobbySettled(now) && now - _phaseStart < (_lobbyLook == null ? 1 : 15) : now - _phaseStart < Math.Max(4, HoldLobby))
                    {
                        return;
                    }

                    if (Difficulty.Count > 0)
                    {
                        Shot("lobby_after_changes");
                        DumpLobby("after changes");
                    }

                    if (!StartMatch)
                    {
                        Go(Phase.Quitting, "lobby checked; not starting a match");
                        break;
                    }

                    if (Setup.CurrentSetup == null)
                    {
                        Go(Phase.Quitting, "no lobby was created, so there is nothing to start");
                        break;
                    }

                    _sawSpawn = false;
                    _task = null;
                    _taskName = "lobby start of " + Scenario;
                    Setup.RequestGameStart(KingArt.BattleLib.Config.GameDifficulty.Normal);
                    Go(Phase.Starting, "asked the lobby to start the match");
                    break;

                case Phase.Starting:
                    if (Lobby)
                    {
                        if (_sawSpawn)
                        {
                            Go(Phase.Running, _taskName + " -> battle running");
                            Loaded();
                            _nextShot = now + 3;
                        }
                        else if (now - _phaseStart > 300)
                        {
                            DumpLobby("at give-up");
                            Go(Phase.Quitting, "the match did not start within 5 minutes");
                        }
                    }
                    else if (_task == null || _task.IsCompleted)
                    {
                        var result = Describe(_task);
                        if (result.StartsWith("FAILED"))
                        {
                            Go(Phase.Quitting, _taskName + " -> " + result);
                            break;
                        }

                        Go(Phase.Running, _taskName + " -> " + result);
                        Loaded();
                        _nextShot = now + 3;
                    }
                    else if (now - _phaseStart > 600)
                    {
                        Go(Phase.Quitting, "scenario did not finish loading in 10 minutes");
                    }

                    break;

                case Phase.Running:
                    if (!_teamsLogged && now - _phaseStart > 15)
                    {
                        _teamsLogged = true;
                        LogTeams();
                    }

                    StepViews(now);
                    StepEditor(now);
                    StepCampaign(now);
                    StepGroups(now);
                    if (now > _nextScreenCheck)
                    {
                        _nextScreenCheck = now + 2;
                        var current = ScreenId();
                        if (current != _lastScreen)
                        {
                            Note("screen: " + (_lastScreen ?? "(none)") + " -> " + current + " at " + Math.Round(now - _phaseStart) + " s of play");
                            _endingSince = current == "IngameSequence" ? now : -1;
                            _lastScreen = current;
                            // after the last mission: credits, then the main menu; nothing more will happen
                            if (Campaign != null && _missionsDone > 0 && current == "MainMenu")
                            {
                                Go(Phase.Quitting, "the campaign is over after " + _missionsDone + " missions");
                                break;
                            }
                        }
                    }

                    // a pack's match can end without ever showing the result screen (Eldar, at any speed): the
                    // game's outcome line is in Player.log by then
                    if (UntilFinished && _finishedAt < 0 && _endingSince > 0 && now - _endingSince > EndingGrace)
                    {
                        _finishedAt = now;
                        Note("no result screen " + EndingGrace + " s after the end of the match: taking it as finished");
                    }

                    if (UntilFinished && _finishedAt > 0 && now - _finishedAt > Pause(25, 3))
                    {
                        Shot("finished");
                        Go(Phase.Quitting, "the match is over");
                        break;
                    }

                    if (Seconds > 0 && Played(now) > Seconds)
                    {
                        Shot();
                        Go(Phase.Quitting, "run time over");
                    }

                    break;

                case Phase.Quitting:
                    if (!_quitSent && now - _phaseStart > 2)
                    {
                        _quitSent = true;
                        TickStats.Finish(now);
                        Note("closing the game");
                        try
                        {
                            Exec("Shutdown");
                        }
                        catch (Exception e)
                        {
                            Note("Shutdown command failed: " + e.Message);
                        }
                    }
                    else if (_quitSent && now - _phaseStart > 12)
                    {
                        UnityEngine.Application.Quit();
                    }

                    break;
            }
        }
    }
}
