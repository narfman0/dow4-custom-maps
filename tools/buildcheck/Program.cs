using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using DoW4CustomMaps;

/// <summary>
/// Checks the plugin's in-game map builder against the reference packs written by tools/make_pack.py.
/// For every recipe it builds the map from the dumped game data and compares all four files with the pack of the
/// same id: same keys in the same order, same values (numbers to 1e-9). Also prints the source fingerprints that go
/// into a recipe's "expect".
/// Usage: buildcheck <repo root> [dump folder] [folder to write built files to]
/// </summary>
static class Program
{
    static int Main(string[] args)
    {
        var root = args.Length > 0 ? args[0] : ".";
        var dump = args.Length > 1 ? args[1] : Path.Combine(root, "dumps", "build-27288060");
        var outDir = args.Length > 2 ? args[2] : null;
        var failures = 0;
        var files = new List<string>();
        foreach (var dir in new[] { "recipes", "recipes-dev" })
        {
            if (Directory.Exists(Path.Combine(root, dir)))
            {
                files.AddRange(Directory.GetFiles(Path.Combine(root, dir), "*.json"));
            }
        }

        foreach (var file in files)
        {
            Console.WriteLine("== " + Path.GetFileName(file));
            try
            {
                var recipe = Recipe.Parse(File.ReadAllText(file));
                var scenario = File.ReadAllText(Path.Combine(dump, "scenarios", recipe.Source + ".json"));
                var battlefield = File.ReadAllText(Path.Combine(dump, "battlefields", recipe.Source + ".json"));
                var plan = File.ReadAllText(Path.Combine(dump, "battleplans", recipe.Source + ".json"));
                var configs = MapBuilder.Fingerprint(scenario, battlefield, plan);
                Console.WriteLine("   source fingerprint: configs " + configs + Verdict(recipe.ExpectConfigs, configs));
                MapBuilder.BuildConfigs(recipe, scenario, battlefield, plan, out var s, out var b, out var p);
                var built = new Dictionary<string, string> { { "scenario.json", s }, { "battlefield.json", b }, { "battleplan.json", p } };
                if (recipe.EditsBaseTemplate)
                {
                    var template = File.ReadAllText(Path.Combine(dump, "raw", "ScriptingTemplates", "BaseTemplates", recipe.BaseTemplate + ".json"));
                    var print = MapBuilder.Fingerprint(template);
                    Console.WriteLine("   source fingerprint: baseTemplate " + print + Verdict(recipe.ExpectBaseTemplate, print));
                    built["config/ScriptingTemplates/BaseTemplates/" + recipe.TemplateId + ".json"] = MapBuilder.BuildBaseTemplate(recipe, template);
                }

                var pack = Path.Combine(root, "packs", recipe.Id);
                foreach (var kv in built)
                {
                    if (outDir != null)
                    {
                        var target = Path.Combine(outDir, recipe.Id, kv.Key);
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        File.WriteAllText(target, kv.Value);
                    }

                    var reference = Path.Combine(pack, kv.Key);
                    if (!File.Exists(reference))
                    {
                        Console.WriteLine("   " + kv.Key + ": no reference pack file (" + kv.Value.Length + " chars built)");
                        failures++;
                        continue;
                    }

                    var diffs = new List<string>();
                    using var mine = JsonDocument.Parse(kv.Value);
                    using var theirs = JsonDocument.Parse(File.ReadAllText(reference));
                    Compare(mine.RootElement, theirs.RootElement, "", diffs);
                    Console.WriteLine("   " + kv.Key + ": " + (diffs.Count == 0 ? "identical" : diffs.Count + "+ differences") + " (" + kv.Value.Length + " chars)");
                    foreach (var d in diffs)
                    {
                        Console.WriteLine("      " + d);
                    }

                    failures += diffs.Count == 0 ? 0 : 1;
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("   FAILED: " + e.GetType().Name + ": " + e.Message);
                failures++;
            }
        }

        Console.WriteLine(failures == 0 ? "ALL IDENTICAL" : failures + " problem(s)");
        return failures == 0 ? 0 : 1;
    }

    static string Verdict(string expected, string actual)
    {
        return string.IsNullOrEmpty(expected) ? " (recipe has none)" : expected == actual ? " (matches recipe)" : " (RECIPE SAYS " + expected + ")";
    }

    static void Compare(JsonElement a, JsonElement b, string path, List<string> diffs)
    {
        if (diffs.Count >= 12)
        {
            return;
        }

        if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number)
        {
            double x = a.GetDouble(), y = b.GetDouble();
            if (Math.Abs(x - y) > 1e-9 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y))))
            {
                diffs.Add(path + ": " + a.GetRawText() + " vs " + b.GetRawText());
            }

            return;
        }

        if (a.ValueKind != b.ValueKind)
        {
            diffs.Add(path + ": " + a.ValueKind + " vs " + b.ValueKind);
            return;
        }

        switch (a.ValueKind)
        {
            case JsonValueKind.Object:
                var pa = new List<JsonProperty>(a.EnumerateObject());
                var pb = new List<JsonProperty>(b.EnumerateObject());
                if (pa.Count != pb.Count)
                {
                    diffs.Add(path + ": " + pa.Count + " vs " + pb.Count + " keys");
                    return;
                }

                for (var i = 0; i < pa.Count; i++)
                {
                    if (pa[i].Name != pb[i].Name)
                    {
                        diffs.Add(path + ": key #" + i + " '" + pa[i].Name + "' vs '" + pb[i].Name + "'");
                        return;
                    }

                    Compare(pa[i].Value, pb[i].Value, path + "/" + pa[i].Name, diffs);
                }

                break;
            case JsonValueKind.Array:
                if (a.GetArrayLength() != b.GetArrayLength())
                {
                    diffs.Add(path + ": " + a.GetArrayLength() + " vs " + b.GetArrayLength() + " items");
                    return;
                }

                for (var i = 0; i < a.GetArrayLength(); i++)
                {
                    Compare(a[i], b[i], path + "[" + i + "]", diffs);
                }

                break;
            case JsonValueKind.String:
                if (a.GetString() != b.GetString())
                {
                    diffs.Add(path + ": '" + a.GetString() + "' vs '" + b.GetString() + "'");
                }

                break;
        }
    }
}
