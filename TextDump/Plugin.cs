using System;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using KingArt.GameCore;
using KingArt.Localization.Internal;
using KingArt.Localization.Internal.Text;
using KingArt.Localization.Public;

namespace DoW4TextDump
{
    /// <summary>
    /// One-shot text dump: every text key of the language the game runs in, with its text, to
    /// BepInEx/dumps/TextDump/texts.tsv (key, tab, text with \n and \t escaped). Written the first time the game asks
    /// for a text after its table is filled; reads the table only, changes nothing. Then every other language the game has, each read by
    /// the game's own loader into a table of its own: texts-&lt;code&gt;.tsv. The language in use stays as it is. Then idle. Game data: never publish.
    /// </summary>
    [BepInPlugin("local.dow4.textdump", "DoW4 Text Dump", "0.2.0")]
    public sealed class Plugin : BasePlugin
    {
        internal static ManualLogSource L;
        static int _best;
        static int _asked;
        static bool _others;

        public override void Load()
        {
            L = Log;
            new Harmony("local.dow4.textdump").Patch(AccessTools.Method(typeof(LocalizationTextManager), "LocalizeString"),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(Asked)));
            L.LogInfo("text dump armed");
        }

        public static void Asked(LocalizationTextManager __instance)
        {
            // the table can still grow while the game starts: look again now and then, write when there is more
            if (_asked++ % 200 != 0) return;
            try
            {
                var t = __instance._baseTable;
                int n = t == null ? 0 : t.Count;
                if (n > 1000 && !_others) Others(__instance);
                if (n <= _best) return;
                _best = n;
                Write("texts", t);
                L.LogInfo($"text dump: {n} texts written");
            }
            catch (Exception x)
            {
                L.LogError("text dump: " + x);
                _best = int.MaxValue;
            }
        }

        static void Others(LocalizationTextManager m)
        {
            var all = ServiceLocator.GetService<ILocalizationService>()?.TryCast<LocalizationService>()?._languageInfos;
            if (all == null || all.Count == 0) return;   // not there yet
            _others = true;
            for (int i = 0; i < all.Count; i++)
            {
                var info = all[i];
                try
                {
                    var t = new Il2CppSystem.Collections.Generic.Dictionary<string, LocalizedTextData>();
                    m.UpdateLanguageTable(t, info);
                    Write("texts-" + info.LanguageId, t);
                    L.LogInfo($"text dump: {info.LanguageId} ({info.LanguageDisplayName}): {t.Count} texts written, {info.Fonts?.Length ?? 0} fonts of its own");
                }
                catch (Exception x)
                {
                    L.LogError($"text dump: {info.LanguageId}: {x}");
                }
            }
        }

        static void Write(string name, Il2CppSystem.Collections.Generic.Dictionary<string, LocalizedTextData> t)
        {
            var dir = Path.Combine(Paths.BepInExRootPath, "dumps", "TextDump");
            Directory.CreateDirectory(dir);
            using var w = new StreamWriter(Path.Combine(dir, name + ".tsv"), false, new UTF8Encoding(false));
            foreach (var e in t)
            {
                var text = e.Value?.LocalizedText ?? "";
                w.Write(e.Key + "\t" + text.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n").Replace("\t", "\\t") + "\n");
            }
        }
    }
}
