// Runs the MapEditor plugin's own logic without the game (see editorcheck.csproj). The plugin's calls into the game
// fail here, as they must, and the plugin is expected to carry on.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
var repo = args[0];
AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
    var n = new AssemblyName(e.Name).Name + ".dll";
    foreach (var d in new[] { "ref/interop", "ref/core", "build/MapEditor" }) { var p = Path.Combine(repo, d, n); if (File.Exists(p)) return Assembly.LoadFrom(p); }
    return null;
};
var root = Path.Combine(Path.GetTempPath(), "metest-game");
if (Directory.Exists(root)) Directory.Delete(root, true);
var exeDir = Path.Combine(root, "DawnOfWar4", "DawnOfWar4");
Directory.CreateDirectory(Path.Combine(exeDir, "BepInEx", "plugins"));
Directory.CreateDirectory(Path.Combine(root, "DawnOfWar4", "Config"));
File.WriteAllText(Path.Combine(root, "DawnOfWar4", "Config", "config.dat"), "x");
var core = Assembly.LoadFrom(Path.Combine(repo, "ref/core/BepInEx.Core.dll"));
var paths = core.GetType("BepInEx.Paths", true);
paths.GetMethod("SetExecutablePath", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
     .Invoke(null, new object[] { Path.Combine(exeDir, "DawnOfWar4.exe"), null, null, null, null });
Console.WriteLine("GameRootPath " + paths.GetProperty("GameRootPath").GetValue(null) + " | BepInExRootPath " + paths.GetProperty("BepInExRootPath").GetValue(null));
var me = Assembly.LoadFrom(Path.Combine(repo, "build/MapEditor/DoW4MapEditor.dll"));
var guard = me.GetType("DoW4MapEditor.Guard", true);
var isGame = guard.GetMethod("IsGameData", BindingFlags.NonPublic | BindingFlags.Static);
int bad = 0;
void T(string path, bool want, string wantRel) {
    var a = new object[] { path, null };
    var got = (bool)isGame.Invoke(null, a);
    var ok = got == want && (string)a[1] == wantRel;
    if (!ok) bad++;
    Console.WriteLine((ok ? "ok   " : "FAIL ") + path + " -> " + got + " " + a[1]);
}
T(@"\\config\Scenarios\Iceland_RuinedForest_mp_4p_01.json", true, "config/Scenarios/Iceland_RuinedForest_mp_4p_01.json");
T(@"\\config\BattlePlans\X\Dialog", true, "config/BattlePlans/X/Dialog");
T("//config/ScriptingTemplates/BaseTemplates/T.json", true, "config/ScriptingTemplates/BaseTemplates/T.json");
T(@"\\config\..\..\evil.json", true, "config/evil.json");
T(@"\\", false, "");
T(null, false, null);
T("", false, null);
T(Path.Combine(root, "DawnOfWar4", "Config", "config.dat"), true, "game/Config/config.dat");
T(Path.Combine(exeDir, "DawnOfWar4_Data", "ScenarioImages", "a.png"), true, "game/DawnOfWar4/DawnOfWar4_Data/ScenarioImages/a.png");
T(Path.Combine(exeDir, "BepInEx", "mapeditor", "x.json"), false, null);
T(Path.Combine(root, "elsewhere", "Documents", "DawnOfWar4", "UserProfile.bytes"), false, null);
T("/home/user/Documents/DawnOfWar4/Replays/r.json", false, null);
var keys = me.GetType("DoW4MapEditor.Keys", true);
foreach (var k in new[] { "Ctrl+Shift+E", "F8", "ctrl + shift + Backquote", "f11" }) {
    foreach (var f in keys.GetFields(BindingFlags.NonPublic | BindingFlags.Static)) if (f.FieldType == typeof(bool)) f.SetValue(null, false);
    keys.GetMethod("Parse", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { k });
    Console.WriteLine("key '" + k + "' -> " + keys.GetMethod("Describe", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null));
}
// ---- keep / read-back flow, with the game calls failing (no game here)
var store = me.GetType("DoW4MapEditor.Store", true);
var bepinex = (string)paths.GetProperty("BepInExRootPath").GetValue(null);
store.GetMethod("Start", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { Path.Combine(bepinex, "mapeditor") });
var session = (string)store.GetField("Session", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
FieldInfo F(string n) => guard.GetField(n, BindingFlags.NonPublic | BindingFlags.Static);
object Call(string n, params object[] a) => guard.GetMethod(n, BindingFlags.Public | BindingFlags.Static).Invoke(null, a);
void Check(string what, bool ok) { if (!ok) bad++; Console.WriteLine((ok ? "ok   " : "FAIL ") + what); }
var vp = @"\\config\Scenarios\Map_A.json";
Check("not armed: write passes through", (bool)Call("WriteText", vp, "{}"));
Check("not armed: delete passes through", (bool)Call("Delete", vp));
var rd = new object[] { vp, null };
Check("not armed: read passes through", (bool)Call("ReadText", rd));
F("Armed").SetValue(null, true);
Check("armed: game-data write is answered (not passed on)", !(bool)Call("WriteText", vp, "{\"v\":1}"));
Check("  kept under opened/", File.Exists(Path.Combine(session, "opened", "config", "Scenarios", "Map_A.json")) && File.ReadAllText(Path.Combine(session, "opened", "config", "Scenarios", "Map_A.json")) == "{\"v\":1}");
Check("armed: user-folder write passes through", (bool)Call("WriteText", "/home/user/Documents/DawnOfWar4/x.json", "{}"));
Check("armed: BepInEx write passes through", (bool)Call("WriteText", Path.Combine(bepinex, "x.json"), "{}"));
Check("armed: install-folder write is answered", !(bool)Call("WriteText", Path.Combine(root, "DawnOfWar4", "Config", "new.json"), "{}"));
Check("armed: mkdir answered", !(bool)Call("CreateDirectory", @"\\config\BattlePlans\Map_A\Dialog"));
Check("armed: WriteLines answered", !(bool)Call("WriteLines", vp));
F("_wasActive").SetValue(null, true); F("_activeSince").SetValue(null, DateTime.Now.AddSeconds(-60));
Check("editor up for a minute: write answered", !(bool)Call("WriteText", vp, "{\"v\":2}"));
Check("  kept under saved/", File.Exists(Path.Combine(session, "saved", "config", "Scenarios", "Map_A.json")) && File.ReadAllText(Path.Combine(session, "saved", "config", "Scenarios", "Map_A.json")) == "{\"v\":2}");
Check("  opened/ copy untouched", File.ReadAllText(Path.Combine(session, "opened", "config", "Scenarios", "Map_A.json")) == "{\"v\":1}");
rd = new object[] { "//CONFIG/scenarios/map_a.JSON", null };
Check("read of the saved file is answered with the saved text (any case, any slashes)", !(bool)Call("ReadText", rd) && (string)rd[1] == "{\"v\":2}");
var ex = new object[] { vp, false }; Call("ExistsAfter", ex); Check("exists -> true for a kept file", (bool)ex[1]);
ex = new object[] { @"\\config\Scenarios\Other.json", true }; Call("ExistsAfter", ex); Check("exists untouched for other files", (bool)ex[1]);
Check("delete answered", !(bool)Call("Delete", vp));
ex = new object[] { vp, true }; Call("ExistsAfter", ex); Check("exists -> false after the editor deleted it", !(bool)ex[1]);
rd = new object[] { vp, null }; Check("read passes through after delete", (bool)Call("ReadText", rd));
Console.WriteLine("--- mapeditor.log"); Console.WriteLine(File.ReadAllText(Path.Combine(bepinex, "mapeditor", "mapeditor.log")));
Console.WriteLine(bad == 0 ? "ALL CHECKS PASS" : bad + " CHECKS FAILED");
return bad == 0 ? 0 : 1;
