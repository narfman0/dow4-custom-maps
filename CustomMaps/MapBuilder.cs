using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoW4CustomMaps
{
    /// <summary>A recipe cannot be applied to the map it names (bad recipe, or the game's map has changed).</summary>
    internal sealed class RecipeException : Exception
    {
        public RecipeException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// A recipe describes a custom map as a list of changes to a map that ships with the game. It holds no game
    /// data, so it can be shared freely; the map itself is built on the player's machine from their own game files.
    ///
    /// {
    ///   "id": "Biome_MasterScene_Custom_Name",       id of the new map (same Biome_MasterScene as the source)
    ///   "source": "Biome_MasterScene_...",           id of the game map it is made from
    ///   "baseTemplate": "XX_YY_6P_01_BP_Template_01", the source map's base layout (needed for remapSlots/addSlots)
    ///   "title": "...", "description": "...",
    ///   "art": "...",                                 optional: map whose pictures to show (default: source)
    ///   "expect": {"configs": "hex", "baseTemplate": "hex"},   optional fingerprints of the source data the recipe
    ///                                                 was written for; a mismatch is reported in the log
    ///   "remapSlots": {"1": 4, "4": 1},               optional: players trade starting positions
    ///   "addSlots": [{"slot": 7, "like": 3, "team": 1, "hq": [x, y], "muster": [x, y], "cameraRotation": 45,
    ///                 "color": [r, g, b], "turretPlots": [ids], "heavyTurretPlots": [ids]}],
    ///   "standardTurrets": [ids], "heavyTurrets": [ids], optional: the structures turretPlots and heavyTurretPlots start
    ///                                                 with (one per faction), for maps that differ from the usual
    ///   "removePlots": {"buildings": [49], "connectors": [494], "fortifications": []},
    ///                                                 optional: plots to take out of the base layout, for example
    ///                                                 the building plot a new headquarters stands on
    ///   "teams": 8,                                   optional: number of teams players may choose from
    ///   "resources": [{"kind": "requisition|power_edge|power_open|power_corner", "at": [x, y], "facing": 180}],
    ///   "dominionMaxIncomeModifier": "scale"         optional: a number, or "scale" (see below)
    /// }
    ///
    /// addSlots: the new player is a copy of player "like" (starting units, hero, faction choices). "hq" is where the
    /// headquarters goes, "muster" where the hero and starting units appear. turretPlots / heavyTurretPlots are ids
    /// of existing fortification plots nobody owns; they get the starting turrets. Open ground on a map is usually
    /// covered in building plots, so a new headquarters tends to stand on one: list it in removePlots.
    ///
    /// dominionMaxIncomeModifier: sets the scenario's DominionIncomeOverrides.DominionMaxIncomeModifier, which decides
    /// at what Necron scarab coverage Dominion income stops rising (coverage = team's scarab area / battlefield area /
    /// players in the team; the cap is the base value times 1 + modifier). A number is used as it is. "scale" keeps
    /// the source map's cap per player: new (1 + m) = old (1 + m) * old team size / new team size, rounded to three
    /// decimals, where team size = players / teams in use with the default teams (ChosenTeam), before and after the
    /// recipe's added players. "scale" leaves a map without DominionIncomeOverrides as it is; a number adds the
    /// section if it is missing. Without the field the source value is copied unchanged.
    /// </summary>
    internal sealed class Recipe
    {
        internal sealed class NewSlot
        {
            internal long Slot, Like, Team;
            internal double HqX, HqY, MusterX, MusterY, CameraRotation;
            internal double[] Color;
            internal List<long> TurretPlots = new List<long>(), HeavyTurretPlots = new List<long>();
        }

        internal sealed class ResourcePoint
        {
            internal string Kind;
            internal double X, Y, FacingDegrees;
        }

        internal string Id, Source, BaseTemplate, Title, Description, Art, ExpectConfigs, ExpectBaseTemplate;
        internal Dictionary<long, long> RemapSlots = new Dictionary<long, long>();
        internal List<KeyValuePair<string, long>> RemovePlots = new List<KeyValuePair<string, long>>();
        internal List<NewSlot> AddSlots = new List<NewSlot>();
        internal List<ResourcePoint> Resources = new List<ResourcePoint>();
        internal int Teams;

        /// <summary>"dominionMaxIncomeModifier" as a number (null when absent or "scale").</summary>
        internal double? DominionMaxIncomeModifier;

        /// <summary>"dominionMaxIncomeModifier": "scale".</summary>
        internal bool ScaleDominionMaxIncome;

        internal List<string> StandardTurrets = new List<string>
        {
            "bdg_spm_turretsmall_base_s1", "bdg_ork_banner_s1", "bdg_nec_turretsmall_gaussexterminator_s1",
            "bdg_adm_turretsmall_cognishvystubber_s1",
        };

        internal List<string> HeavyTurrets = new List<string>
        {
            "bdg_adm_turretsmall_cognishvystubber_s1", "bdg_ork_mekgun_megakannon_s1",
        };

        /// <summary>Id (and file name) of this map's own copy of the base layout.</summary>
        internal string TemplateId => Id + "_BP_Template_01";

        internal bool EditsBaseTemplate => RemapSlots.Count > 0 || AddSlots.Count > 0 || RemovePlots.Count > 0;

        internal static Recipe Parse(string json)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(MapBuilder.Clean(json),
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            }
            catch (JsonException e)
            {
                throw new RecipeException("not valid JSON: " + e.Message);
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new RecipeException("a recipe must be a JSON object");
                }

                var r = new Recipe
                {
                    Id = Text(root, "id", true),
                    Source = Text(root, "source", true),
                    BaseTemplate = Text(root, "baseTemplate", false),
                    Art = Text(root, "art", false),
                };
                r.Title = Text(root, "title", false) ?? r.Id;
                r.Description = Text(root, "description", false) ?? "";
                foreach (var c in r.Id)
                {
                    if (!(char.IsLetterOrDigit(c) || c == '_') || c > 'z')
                    {
                        throw new RecipeException("\"id\" may only hold letters, digits and underscores");
                    }
                }

                if (r.Id == r.Source)
                {
                    throw new RecipeException("\"id\" must differ from \"source\"");
                }

                if (root.TryGetProperty("expect", out var expect) && expect.ValueKind == JsonValueKind.Object)
                {
                    r.ExpectConfigs = Text(expect, "configs", false);
                    r.ExpectBaseTemplate = Text(expect, "baseTemplate", false);
                }

                if (root.TryGetProperty("remapSlots", out var remap))
                {
                    foreach (var p in remap.EnumerateObject())
                    {
                        r.RemapSlots[long.Parse(p.Name)] = p.Value.GetInt64();
                    }
                }

                if (root.TryGetProperty("addSlots", out var slots))
                {
                    foreach (var s in slots.EnumerateArray())
                    {
                        var hq = Pair(s, "hq");
                        var muster = Pair(s, "muster");
                        var slot = new NewSlot
                        {
                            Slot = s.GetProperty("slot").GetInt64(), Like = s.GetProperty("like").GetInt64(),
                            Team = s.GetProperty("team").GetInt64(), HqX = hq[0], HqY = hq[1], MusterX = muster[0],
                            MusterY = muster[1],
                            CameraRotation = s.TryGetProperty("cameraRotation", out var rot) ? rot.GetDouble() : 0,
                            Color = Numbers(s, "color", 3),
                        };
                        if (s.TryGetProperty("turretPlots", out var tp))
                        {
                            foreach (var id in tp.EnumerateArray())
                            {
                                slot.TurretPlots.Add(id.GetInt64());
                            }
                        }

                        if (s.TryGetProperty("heavyTurretPlots", out var hp))
                        {
                            foreach (var id in hp.EnumerateArray())
                            {
                                slot.HeavyTurretPlots.Add(id.GetInt64());
                            }
                        }

                        if (slot.Slot < 1 || slot.Like < 1 || slot.Slot == slot.Like)
                        {
                            throw new RecipeException("addSlots: \"slot\" and \"like\" must be different player numbers");
                        }

                        r.AddSlots.Add(slot);
                    }
                }

                if (root.TryGetProperty("removePlots", out var remove))
                {
                    foreach (var kind in remove.EnumerateObject())
                    {
                        foreach (var id in kind.Value.EnumerateArray())
                        {
                            r.RemovePlots.Add(new KeyValuePair<string, long>(kind.Name, id.GetInt64()));
                        }
                    }
                }

                if (root.TryGetProperty("teams", out var teams))
                {
                    r.Teams = teams.GetInt32();
                }

                if (root.TryGetProperty("resources", out var resources))
                {
                    foreach (var p in resources.EnumerateArray())
                    {
                        var at = Pair(p, "at");
                        var point = new ResourcePoint
                        {
                            Kind = Text(p, "kind", true), X = at[0], Y = at[1],
                            FacingDegrees = p.TryGetProperty("facing", out var f) ? f.GetDouble() : 0,
                        };
                        if (!MapBuilder.ResourceStructures.ContainsKey(point.Kind))
                        {
                            throw new RecipeException("resources: unknown kind \"" + point.Kind + "\"");
                        }

                        r.Resources.Add(point);
                    }
                }

                if (root.TryGetProperty("dominionMaxIncomeModifier", out var dominion))
                {
                    if (dominion.ValueKind == JsonValueKind.Number && dominion.GetDouble() > -1)
                    {
                        r.DominionMaxIncomeModifier = dominion.GetDouble();
                    }
                    else if (dominion.ValueKind == JsonValueKind.String && dominion.GetString() == "scale")
                    {
                        r.ScaleDominionMaxIncome = true;
                    }
                    else
                    {
                        throw new RecipeException("\"dominionMaxIncomeModifier\" must be a number above -1 or \"scale\"");
                    }
                }

                if (root.TryGetProperty("standardTurrets", out var st))
                {
                    r.StandardTurrets = Strings(st);
                }

                if (root.TryGetProperty("heavyTurrets", out var ht))
                {
                    r.HeavyTurrets = Strings(ht);
                }

                if (r.EditsBaseTemplate && string.IsNullOrEmpty(r.BaseTemplate))
                {
                    throw new RecipeException("\"baseTemplate\" is needed when remapSlots, addSlots or removePlots is used");
                }

                return r;
            }
        }

        static string Text(JsonElement o, string name, bool required)
        {
            if (o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString().Length > 0)
            {
                return v.GetString();
            }

            if (required)
            {
                throw new RecipeException("\"" + name + "\" is missing");
            }

            return null;
        }

        static double[] Pair(JsonElement o, string name)
        {
            return Numbers(o, name, 2);
        }

        static double[] Numbers(JsonElement o, string name, int count)
        {
            if (!o.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != count)
            {
                throw new RecipeException("\"" + name + "\" must be a list of " + count + " numbers");
            }

            var result = new double[count];
            for (var i = 0; i < count; i++)
            {
                result[i] = v[i].GetDouble();
            }

            return result;
        }

        static List<string> Strings(JsonElement list)
        {
            var result = new List<string>();
            foreach (var s in list.EnumerateArray())
            {
                result.Add(s.GetString());
            }

            return result;
        }
    }

    /// <summary>
    /// Applies a recipe to the JSON form of a game map (the form the game's own serializer reads and writes).
    /// Plain text in, plain text out: no game types, so it can be run and checked outside the game.
    /// </summary>
    internal static class MapBuilder
    {
        internal static readonly Dictionary<string, string> ResourceStructures = new Dictionary<string, string>
        {
            { "requisition", "bdg_com_requisition_s1" },
            { "power_edge", "bdg_com_powernode_edge_s1" },     // generator sites on the side opposite to "facing"
            { "power_open", "bdg_com_powernode_open_s1" },     // generator sites all around
            { "power_corner", "bdg_com_powernode_corner_s1" },
        };

        static readonly string[] NumberWords =
        {
            "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve",
        };

        static readonly JsonDocumentOptions DocOptions = new JsonDocumentOptions { MaxDepth = 256 };

        static readonly JsonWriterOptions WriterOptions = new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false,
        };

        /// <summary>Fresh ids for new scripting objects, above everything the source map uses.</summary>
        sealed class Counter
        {
            long _next;

            internal Counter(long first)
            {
                _next = first;
            }

            internal long Next()
            {
                return _next++;
            }
        }

        // ---------------------------------------------------------------- entry points

        /// <summary>The map's own copy of the source map's base layout (HQ, fortification and building plots).</summary>
        internal static string BuildBaseTemplate(Recipe recipe, string sourceTemplateJson)
        {
            var template = ParseObject(sourceTemplateJson, "base template");
            template["Identifier"] = JsonValue.Create(recipe.TemplateId);
            template["BattlefieldIdentifier"] = JsonValue.Create(recipe.Id);
            var plots = Arr(template, "Plots", "base template");
            if (recipe.RemapSlots.Count > 0)
            {
                Remap(plots, recipe.RemapSlots);
            }

            foreach (var remove in recipe.RemovePlots)
            {
                var found = new List<JsonNode>();
                foreach (var node in plots)
                {
                    if (node is JsonObject p && Str(p["Identifier"]) == "plot_" + remove.Key && IntIs(p["Id"], remove.Value))
                    {
                        found.Add(node);
                    }
                }

                if (found.Count != 1)
                {
                    throw new RecipeException("removePlots: " + found.Count + " " + remove.Key + " plots have id " + remove.Value);
                }

                plots.Remove(found[0]);
            }

            foreach (var slot in recipe.AddSlots)
            {
                AddSlotToTemplate(recipe, plots, slot);
            }

            return ToJson(template);
        }

        internal static void BuildConfigs(Recipe recipe, string sourceScenario, string sourceBattlefield, string sourceBattlePlan,
            out string scenarioJson, out string battlefieldJson, out string battlePlanJson)
        {
            var scenario = ParseObject(sourceScenario, "scenario");
            var battlefield = ParseObject(sourceBattlefield, "battlefield");
            var plan = ParseObject(sourceBattlePlan, "battle plan");
            var data = Obj(plan, "Data", "battle plan");
            var slots = Arr(Obj(Obj(scenario, "BattleSlotsConfig", "scenario"), "BattleSlotConfigs", "scenario"), "items", "scenario");

            if (recipe.RemapSlots.Count > 0)
            {
                Remap(data, recipe.RemapSlots);
                SwapCameras(slots, recipe.RemapSlots);
            }

            // The plan names the base layout each player uses; point it at this map's own copy.
            if (data["BattleSlotBaseTemplates"] is JsonArray links)
            {
                foreach (var link in links)
                {
                    var name = Str(link?["TemplateIdentifier"]);
                    if (!recipe.EditsBaseTemplate)
                    {
                        continue; // untouched layout: keep using the game's own
                    }

                    if (name != recipe.BaseTemplate)
                    {
                        throw new RecipeException("the source map uses base layout '" + name + "', the recipe names '"
                            + recipe.BaseTemplate + "'");
                    }

                    link["TemplateIdentifier"] = JsonValue.Create(recipe.TemplateId);
                }
            }

            var sourceTeamSize = TeamSize(slots);
            if (recipe.AddSlots.Count > 0 || recipe.Teams > 0 || recipe.Resources.Count > 0)
            {
                long next = 0;
                TryInt(data["NextSUID"], out next);
                var suids = new Counter(Math.Max(next, 80000));
                foreach (var slot in recipe.AddSlots)
                {
                    AddSlot(scenario, data, slots, suids, slot);
                }

                if (recipe.Teams > 0)
                {
                    SetTeams(scenario, slots, suids, recipe.Teams);
                }

                foreach (var point in recipe.Resources)
                {
                    AddResource(data, suids, point);
                }

                data["NextSUID"] = JsonValue.Create(suids.Next() + 1);
            }

            SetDominionMaxIncome(recipe, scenario, sourceTeamSize, TeamSize(slots));

            scenario["Identifier"] = JsonValue.Create(recipe.Id);
            battlefield["Identifier"] = JsonValue.Create(recipe.Id);
            plan["Identifier"] = JsonValue.Create(recipe.Id);
            scenarioJson = ToJson(scenario);
            battlefieldJson = ToJson(battlefield);
            battlePlanJson = ToJson(plan);
        }

        /// <summary>
        /// A short fingerprint of JSON texts that ignores layout (spaces, line ends, escaping) but not content.
        /// Used to tell whether the game's map still is the one a recipe was written for.
        /// </summary>
        internal static string Fingerprint(params string[] jsonTexts)
        {
            var sb = new StringBuilder(1 << 20);
            foreach (var text in jsonTexts)
            {
                using var doc = JsonDocument.Parse(Clean(text), DocOptions);
                Feed(sb, doc.RootElement);
                sb.Append('\n');
            }

            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
            var hex = new StringBuilder(16);
            for (var i = 0; i < 8; i++)
            {
                hex.Append(hash[i].ToString("x2"));
            }

            return hex.ToString();
        }

        static void Feed(StringBuilder sb, JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    sb.Append('{');
                    foreach (var p in e.EnumerateObject())
                    {
                        sb.Append(p.Name).Append(':');
                        Feed(sb, p.Value);
                        sb.Append(',');
                    }

                    sb.Append('}');
                    break;
                case JsonValueKind.Array:
                    sb.Append('[');
                    foreach (var item in e.EnumerateArray())
                    {
                        Feed(sb, item);
                        sb.Append(',');
                    }

                    sb.Append(']');
                    break;
                case JsonValueKind.String:
                    sb.Append('"').Append(e.GetString()).Append('"');
                    break;
                default:
                    sb.Append(e.GetRawText());
                    break;
            }
        }

        // ---------------------------------------------------------------- recipe steps

        static void SwapCameras(JsonArray slots, Dictionary<long, long> mapping)
        {
            var cameras = new Dictionary<long, KeyValuePair<JsonNode, JsonNode>>();
            var bySlot = new Dictionary<long, JsonObject>();
            foreach (var node in slots)
            {
                if (node is JsonObject slot && TryInt(slot["BattleSlotId"], out var id) && id >= 1)
                {
                    bySlot[id] = slot;
                    cameras[id] = new KeyValuePair<JsonNode, JsonNode>(slot["CameraStartPosition"], slot["CameraStartRotation"]);
                }
            }

            var moved = new List<KeyValuePair<JsonObject, KeyValuePair<JsonNode, JsonNode>>>();
            foreach (var kv in mapping)
            {
                if (!cameras.TryGetValue(kv.Key, out var camera) || !bySlot.TryGetValue(kv.Value, out var target))
                {
                    throw new RecipeException("remapSlots names player " + kv.Key + " -> " + kv.Value + ", which the map does not have");
                }

                moved.Add(new KeyValuePair<JsonObject, KeyValuePair<JsonNode, JsonNode>>(target,
                    new KeyValuePair<JsonNode, JsonNode>(Clone(camera.Key), Clone(camera.Value))));
            }

            foreach (var m in moved)
            {
                m.Key["CameraStartPosition"] = m.Value.Key;
                m.Key["CameraStartRotation"] = m.Value.Value;
            }
        }

        static void AddSlot(JsonObject scenario, JsonObject data, JsonArray slots, Counter suids, Recipe.NewSlot n)
        {
            JsonObject source = null;
            foreach (var node in slots)
            {
                if (node is JsonObject s && IntIs(s["BattleSlotId"], n.Slot))
                {
                    throw new RecipeException("the map already has player " + n.Slot);
                }

                if (source == null && node is JsonObject candidate && IntIs(candidate["BattleSlotId"], n.Like))
                {
                    source = candidate;
                }
            }

            if (source == null)
            {
                throw new RecipeException("the map has no player " + n.Like + " to copy");
            }

            // battle plan: script groups, hero, starter fortifications, base-spawn trigger, base layout link
            var word = n.Slot < NumberWords.Length ? NumberWords[n.Slot] : n.Slot.ToString();
            var groupIds = new long[2];
            var groups = Arr(data, "BattleSlotScriptGroups", "battle plan");
            var kinds = new[] { "Units", "Structures" };
            for (var i = 0; i < 2; i++)
            {
                groupIds[i] = suids.Next();
                groups.Add(new JsonObject
                {
                    ["SUID"] = JsonValue.Create(groupIds[i]),
                    ["Identifier"] = JsonValue.Create("Player" + word + "BattleSlot All " + kinds[i]),
                    ["Members"] = new JsonArray(),
                    ["IsInternal"] = JsonValue.Create(true),
                });
            }

            var actions = Arr(data, "InstantActions", "battle plan");
            JsonObject hero = null;
            foreach (var node in actions)
            {
                if (node is JsonObject a && (Str(a["$type"]) ?? "").Contains("SpawnChosenHero") && IntIs(a["BattleSlotId"], n.Like))
                {
                    hero = a;
                    break;
                }
            }

            var origin = hero == null ? null : hero["SpawnPosition"]?["Position"];
            if (origin == null)
            {
                throw new RecipeException("player " + n.Like + " has no hero spawn to copy");
            }

            var dx = n.MusterX - Num(origin["X"]);
            var dy = n.MusterY - Num(origin["Y"]);
            var like = new Dictionary<long, long> { { n.Like, n.Slot } };

            JsonNode CloneForNewSlot(JsonNode node)
            {
                var copy = Clone(node);
                Renumber(copy, suids);
                Remap(copy, like);
                Shift(copy, dx, dy);
                return copy;
            }

            var copies = new List<JsonNode>();
            foreach (var node in actions)
            {
                if (node is JsonObject a && IntIs(a["BattleSlotId"], n.Like) && (Str(a["$type"]) ?? "").Contains("Spawn"))
                {
                    copies.Add(CloneForNewSlot(a));
                }
            }

            foreach (var copy in copies)
            {
                actions.Add(copy);
            }

            var triggers = Arr(data, "Triggers", "battle plan");
            JsonObject trigger = null;
            foreach (var node in triggers)
            {
                if (trigger == null && node is JsonObject t && t["Actions"] is JsonArray triggerActions)
                {
                    foreach (var action in triggerActions)
                    {
                        if (action is JsonObject a && IntIs(a["BattleSlotId"], n.Like))
                        {
                            trigger = t;
                            break;
                        }
                    }
                }
            }

            // some maps spawn the starting units from a trigger, others from the instant actions copied above
            if (trigger != null)
            {
                var newTrigger = CloneForNewSlot(trigger);
                newTrigger["Identifier"] = JsonValue.Create("BaseSpawn_Player" + n.Slot.ToString("00"));
                triggers.Add(newTrigger);
            }

            var links = Arr(data, "BattleSlotBaseTemplates", "battle plan");
            JsonNode newLink = null;
            foreach (var node in links)
            {
                if (node is JsonObject l && IntIs(l["BattleSlotId"], n.Like))
                {
                    newLink = Clone(l);
                    break;
                }
            }

            if (newLink == null)
            {
                throw new RecipeException("player " + n.Like + " has no base layout to copy");
            }

            newLink["SUID"] = JsonValue.Create(suids.Next());
            newLink["BattleSlotId"] = JsonValue.Create(n.Slot);
            links.Add(newLink);

            // scenario: the player slot itself
            var slot = Clone(source);
            slot["BattleSlotId"] = JsonValue.Create(n.Slot);
            slot["DisplayName"] = JsonValue.Create("Player" + n.Slot + " BattleSlot");
            slot["AssignedPlayerId"] = JsonValue.Create(n.Slot);
            slot["CameraStartPosition"] = Point(n.MusterX, n.MusterY);
            slot["CameraStartRotation"] = JsonValue.Create(n.CameraRotation);
            slot["Color"] = new JsonObject
            {
                ["R"] = JsonValue.Create(n.Color[0]), ["G"] = JsonValue.Create(n.Color[1]),
                ["B"] = JsonValue.Create(n.Color[2]), ["A"] = JsonValue.Create(1.0),
            };
            slot["ChosenTeam"] = JsonValue.Create(n.Team);
            slot["DefaultTeam"] = JsonValue.Create(n.Team);
            slot["AllUnitsScriptGroupId"] = JsonValue.Create(groupIds[0]);
            slot["AllStructuresScriptGroupId"] = JsonValue.Create(groupIds[1]);
            slots.Add(slot);
        }

        static void AddSlotToTemplate(Recipe recipe, JsonArray plots, Recipe.NewSlot n)
        {
            JsonObject sourcePlot = null;
            long maxId = 0;
            foreach (var node in plots)
            {
                if (!(node is JsonObject p))
                {
                    continue;
                }

                if (TryInt(p["Id"], out var id))
                {
                    maxId = Math.Max(maxId, id);
                }

                if (sourcePlot == null && Str(p["Identifier"]) == "plot_hqs" && p["StructureLegalResults"] is JsonArray legal
                    && legal.Count > 0 && p["StartingStructures"] is JsonArray starting)
                {
                    foreach (var s in starting)
                    {
                        if (IntIs(s?["BattleSlotId"], n.Like))
                        {
                            sourcePlot = p;
                            break;
                        }
                    }
                }
            }

            if (sourcePlot == null)
            {
                throw new RecipeException("the base layout has no headquarters plot for player " + n.Like);
            }

            var hq = (JsonObject)Clone(sourcePlot);
            var position = hq["Position"];
            Shift(hq, n.HqX - Num(position["X"]), n.HqY - Num(position["Y"]));
            hq["Id"] = JsonValue.Create(maxId + 1);
            foreach (var s in (JsonArray)hq["StartingStructures"])
            {
                s["BattleSlotId"] = JsonValue.Create(n.Slot);
            }

            plots.Add(hq);

            GiveTurrets(plots, n.TurretPlots, recipe.StandardTurrets, n.Slot);
            GiveTurrets(plots, n.HeavyTurretPlots, recipe.HeavyTurrets, n.Slot);
        }

        static void GiveTurrets(JsonArray plots, List<long> plotIds, List<string> structures, long slot)
        {
            foreach (var plotId in plotIds)
            {
                JsonObject plot = null;
                foreach (var node in plots)
                {
                    if (node is JsonObject p && IntIs(p["Id"], plotId) && Str(p["Identifier"]) == "plot_fortifications")
                    {
                        plot = p;
                        break;
                    }
                }

                if (plot == null)
                {
                    throw new RecipeException("the base layout has no fortification plot " + plotId);
                }

                if (plot["StartingStructures"] is JsonArray owned && owned.Count > 0)
                {
                    throw new RecipeException("fortification plot " + plotId + " already belongs to a player");
                }

                var list = new JsonArray();
                foreach (var structure in structures)
                {
                    list.Add(new JsonObject
                    {
                        ["BattleSlotId"] = JsonValue.Create(slot), ["StructureIdentifier"] = JsonValue.Create(structure),
                    });
                }

                plot["StartingStructures"] = list;
            }
        }

        /// <summary>Every player may pick any of `count` teams (free-for-all needs one team per player).</summary>
        static void SetTeams(JsonObject scenario, JsonArray slots, Counter suids, int count)
        {
            var teams = Arr(scenario, "TeamConfigs", "scenario");
            if (teams.Count == 0)
            {
                throw new RecipeException("the map has no teams to copy");
            }

            long highest = 0;
            foreach (var t in teams)
            {
                if (TryInt(t?["TeamId"], out var id))
                {
                    highest = Math.Max(highest, id);
                }
            }

            for (var id = highest + 1; id <= count; id++)
            {
                var team = Clone(teams[teams.Count - 1]);
                team["TeamId"] = JsonValue.Create(id);
                Renumber(team, suids);
                teams.Add(team);
            }

            foreach (var node in slots)
            {
                if (node is JsonObject slot && TryInt(slot["BattleSlotId"], out var slotId) && slotId >= 1)
                {
                    var available = new JsonArray();
                    for (long id = 1; id <= count; id++)
                    {
                        available.Add(JsonValue.Create(id));
                    }

                    slot["AvailableTeams"] = available;
                }
            }
        }

        /// <summary>Players per team with the default teams: players / distinct ChosenTeam values.</summary>
        static double TeamSize(JsonArray slots)
        {
            var teams = new HashSet<long>();
            var players = 0;
            foreach (var node in slots)
            {
                if (node is JsonObject slot && TryInt(slot["BattleSlotId"], out var id) && id >= 1)
                {
                    players++;
                    teams.Add(TryInt(slot["ChosenTeam"], out var team) ? team : -id);
                }
            }

            return teams.Count == 0 ? 0 : (double)players / teams.Count;
        }

        /// <summary>The recipe's "dominionMaxIncomeModifier" (see Recipe).</summary>
        static void SetDominionMaxIncome(Recipe recipe, JsonObject scenario, double sourceTeamSize, double newTeamSize)
        {
            if (recipe.DominionMaxIncomeModifier is double value)
            {
                if (!(scenario["DominionIncomeOverrides"] is JsonObject overrides))
                {
                    overrides = new JsonObject { ["DominionMaxIncomeModifier"] = JsonValue.Create(value), ["MinIncomeModifier"] = JsonValue.Create(0.0) };
                    scenario["DominionIncomeOverrides"] = overrides;
                }

                overrides["DominionMaxIncomeModifier"] = JsonValue.Create(value);
            }
            else if (recipe.ScaleDominionMaxIncome && scenario["DominionIncomeOverrides"] is JsonObject existing
                && existing["DominionMaxIncomeModifier"] != null && sourceTeamSize > 0 && newTeamSize > 0)
            {
                var old = Num(existing["DominionMaxIncomeModifier"]);
                existing["DominionMaxIncomeModifier"] = JsonValue.Create(ScaleDominionMaxIncome(old, sourceTeamSize, newTeamSize));
            }
        }

        /// <summary>new (1 + m) = old (1 + m) * old team size / new team size, rounded to 3 decimals (as make_pack.py).</summary>
        internal static double ScaleDominionMaxIncome(double old, double sourceTeamSize, double newTeamSize)
        {
            var scaled = (1.0 + old) * sourceTeamSize / newTeamSize - 1.0;
            return Math.Round(scaled * 1000.0) / 1000.0;
        }

        /// <summary>A neutral, capturable structure spawned at battle start, copied from one the map already has.</summary>
        static void AddResource(JsonObject data, Counter suids, Recipe.ResourcePoint point)
        {
            var actions = Arr(data, "InstantActions", "battle plan");
            var prefix = point.Kind == "requisition" ? "bdg_com_requisition_s1" : "bdg_com_powernode";
            JsonNode action = null;
            foreach (var node in actions)
            {
                if (node is JsonObject a && IntIs(a["BattleSlotId"], 0)
                    && (Str(a["StructureIdentifier"]) ?? "").StartsWith(prefix, StringComparison.Ordinal))
                {
                    action = Clone(a);
                    break;
                }
            }

            if (action == null || !(action["SpawnPosition"] is JsonObject spawn))
            {
                throw new RecipeException("the map has no " + (point.Kind == "requisition" ? "requisition point" : "power node") + " to copy");
            }

            action["SUID"] = JsonValue.Create(suids.Next());
            action["StructureIdentifier"] = JsonValue.Create(ResourceStructures[point.Kind]);
            action["Direction"] = JsonValue.Create(point.FacingDegrees == 180 ? Math.PI : point.FacingDegrees * Math.PI / 180.0);
            action["Position"] = Point(point.X, point.Y);
            spawn["Position"] = Point(point.X, point.Y);
            actions.Add(action);
        }

        // ---------------------------------------------------------------- tree walks

        /// <summary>Rewrites every "BattleSlotId" in a node (spawns, base layout plots, trigger actions).</summary>
        static void Remap(JsonNode node, Dictionary<long, long> mapping)
        {
            if (node is JsonObject o)
            {
                foreach (var kv in new List<KeyValuePair<string, JsonNode>>(o))
                {
                    if (kv.Key == "BattleSlotId" && TryInt(kv.Value, out var id) && mapping.TryGetValue(id, out var to))
                    {
                        o[kv.Key] = JsonValue.Create(to);
                    }
                    else
                    {
                        Remap(kv.Value, mapping);
                    }
                }
            }
            else if (node is JsonArray a)
            {
                foreach (var item in a)
                {
                    Remap(item, mapping);
                }
            }
        }

        /// <summary>Moves every {X, Y} position inside a node. "Direction" holds a facing, not a place, and is kept.</summary>
        static void Shift(JsonNode node, double dx, double dy)
        {
            if (node is JsonObject o)
            {
                if (o.Count == 2 && o.ContainsKey("X") && o.ContainsKey("Y"))
                {
                    var x = Num(o["X"]) + dx;
                    var y = Num(o["Y"]) + dy;
                    o["X"] = JsonValue.Create(x);
                    o["Y"] = JsonValue.Create(y);
                    return;
                }

                foreach (var kv in new List<KeyValuePair<string, JsonNode>>(o))
                {
                    if (kv.Key != "Direction")
                    {
                        Shift(kv.Value, dx, dy);
                    }
                }
            }
            else if (node is JsonArray a)
            {
                foreach (var item in a)
                {
                    Shift(item, dx, dy);
                }
            }
        }

        /// <summary>Gives every scripting object in a copied node a fresh unique id.</summary>
        static void Renumber(JsonNode node, Counter suids)
        {
            if (node is JsonObject o)
            {
                if (TryInt(o["SUID"], out var id) && id >= 0)
                {
                    o["SUID"] = JsonValue.Create(suids.Next());
                }

                foreach (var kv in new List<KeyValuePair<string, JsonNode>>(o))
                {
                    Renumber(kv.Value, suids);
                }
            }
            else if (node is JsonArray a)
            {
                foreach (var item in a)
                {
                    Renumber(item, suids);
                }
            }
        }

        // ---------------------------------------------------------------- JSON helpers

        internal static string Clean(string text)
        {
            return !string.IsNullOrEmpty(text) && text[0] == '\uFEFF' ? text.Substring(1) : text;
        }

        static JsonObject ParseObject(string json, string what)
        {
            JsonNode node;
            try
            {
                node = JsonNode.Parse(Clean(json), null, DocOptions);
            }
            catch (JsonException e)
            {
                throw new RecipeException("the " + what + " is not readable: " + e.Message);
            }

            return node as JsonObject ?? throw new RecipeException("the " + what + " is not a JSON object");
        }

        static string ToJson(JsonNode node)
        {
            if (node == null)
            {
                return "null";
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                node.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        static JsonNode Clone(JsonNode node)
        {
            return node == null ? null : JsonNode.Parse(ToJson(node), null, DocOptions);
        }

        static JsonObject Point(double x, double y)
        {
            return new JsonObject { ["X"] = JsonValue.Create(x), ["Y"] = JsonValue.Create(y) };
        }

        static JsonObject Obj(JsonObject parent, string name, string what)
        {
            return parent[name] as JsonObject ?? throw new RecipeException("the " + what + " has no \"" + name + "\" section");
        }

        static JsonArray Arr(JsonObject parent, string name, string what)
        {
            return parent[name] as JsonArray ?? throw new RecipeException("the " + what + " has no \"" + name + "\" list");
        }

        static string Str(JsonNode node)
        {
            return node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        }

        /// <summary>True for whole numbers only (5, not 5.0), whether read from text or set by this class.</summary>
        static bool TryInt(JsonNode node, out long value)
        {
            value = 0;
            if (!(node is JsonValue v))
            {
                return false;
            }

            if (v.TryGetValue<JsonElement>(out var e))
            {
                return e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out value);
            }

            if (v.TryGetValue<long>(out value))
            {
                return true;
            }

            if (v.TryGetValue<int>(out var i))
            {
                value = i;
                return true;
            }

            return false;
        }

        static bool IntIs(JsonNode node, long expected)
        {
            return TryInt(node, out var value) && value == expected;
        }

        static double Num(JsonNode node)
        {
            if (node is JsonValue v)
            {
                if (v.TryGetValue<JsonElement>(out var e) && e.ValueKind == JsonValueKind.Number)
                {
                    return e.GetDouble();
                }

                if (v.TryGetValue<double>(out var d))
                {
                    return d;
                }

                if (v.TryGetValue<long>(out var l))
                {
                    return l;
                }

                if (v.TryGetValue<int>(out var i))
                {
                    return i;
                }
            }

            throw new RecipeException("a number was expected in the map data");
        }
    }
}
