using System.Text;
using System.Text.Json;
using GameServer.Core;

namespace ItemForge.Tools;

/// <summary>
/// Writes reference/legacy from what extract.py collected: how uniques, gems, passives and masteries were in past versions,
/// as entries of Item Forge. Each entry is read by the mod's own readers first: what they can't take now stays as a comment.
/// </summary>
public sealed class Legacy(string source, string target, Uniques uniques, Gems gems, Passives passives, Masteries masteries, ModText text)
{
    delegate List<ForgeError> Check(string toml, out bool changes);

    readonly SortedDictionary<string, StringBuilder> _files = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _counts = [];

    /// <param name="only">uniques, gems or trees (passives and masteries), to run them side by side; null for all.</param>
    public void Run(string? only = null)
    {
        if (only is null or "uniques") WriteUniques();
        if (only is null or "gems") WriteGems();
        if (only is null or "trees") WriteTrees();
        foreach (var (name, body) in _files)
        {
            string path = Path.Combine(target, name + ".toml");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, body.ToString());
        }
        foreach (var (what, n) in _counts.OrderBy(c => c.Key, StringComparer.Ordinal)) Console.WriteLine($"{what}: {n}");
    }

    void Count(string what) => _counts[what] = _counts.GetValueOrDefault(what) + 1;

    void Add(string file, string about, string entry)
    {
        if (!_files.TryGetValue(file, out var body))
            _files[file] = body = new(about + "# An entry works as it is: copy one into a .toml file in the edits folder. Take one version of a thing, not two.\n"
                + "# What the game can't do any more is only a comment. Numbers were balanced for their own time.\n");
        body.Append('\n').Append(entry);
    }

    JsonElement Load(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(source, name + ".json"))).RootElement;

    /// <summary>The entry with the lines that can't be read turned into comments, "" when it changes nothing, or null when it can't be written.</summary>
    /// <param name="unread">Lines known to be unreadable: looking for what one is close to takes long.</param>
    static string? Checked(string header, List<string> lines, Check check, Func<List<string>, int, bool>? mend = null, HashSet<string>? unread = null)
    {
        lines = [.. lines];
        for (int i = 0; unread is not null && i < lines.Count; i++)
            if (unread.Contains(lines[i]) && mend?.Invoke(lines, i) != true) lines[i] = Gone(lines[i]);
            else if (unread.Contains(lines[i])) i--;
        for (int tries = 0; tries < 60; tries++)
        {
            var errors = check(header + "\n" + string.Join("\n", lines) + "\n", out bool changes);
            if (errors.Count == 0) return !changes ? "" : header + "\n" + string.Join("\n", lines) + "\n";
            int at = errors[0].Line - 2;
            if (at < 0 || at >= lines.Count || lines[at].TrimStart().StartsWith('#') || lines[at] is "]") return null;
            if (lines[at].EndsWith("= [", StringComparison.Ordinal)) return null;
            unread?.Add(lines[at]);
            if (mend?.Invoke(lines, at) == true) continue;
            lines[at] = Gone(lines[at]);
        }
        return null;

        static string Gone(string line) => (line.StartsWith('\t') ? "\t" : "") + "# Not in the game now: " + line.TrimStart('\t').TrimEnd(',').Replace("\n", " / ");
    }

    readonly HashSet<string> _unread = new(StringComparer.Ordinal);

    /// <summary>Lines the game had as one can be several now.</summary>
    static bool Split(List<string> lines, int at)
    {
        string[] parts = lines[at].Split("\\n");
        if (parts.Length < 2 || !lines[at].StartsWith("\t\"", StringComparison.Ordinal)) return false;
        lines.RemoveAt(at);
        lines.InsertRange(at, parts.Select((p, i) => (i == 0 ? "" : "\t\"") + p + (i == parts.Length - 1 ? "" : "\",")));
        return true;
    }

    static bool Works([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? entry) =>
        entry?.Split('\n').Any(l => l.StartsWith("\t\"", StringComparison.Ordinal)) == true;

    static string Commented(string title, IEnumerable<string> lines) =>
        $"# {title}\n{string.Concat(lines.SelectMany(l => l.Split('\n')).Select(l => $"#   {l.Trim()}\n"))}";

    static Check With(string section, Func<string, TomlTable, int, List<ForgeError>, bool> read) => (string toml, out bool changes) =>
    {
        changes = false;
        var errors = new List<ForgeError>();
        try
        {
            foreach (var (key, value) in ((TomlTable)TomlReader.Parse(toml).Items[section].Value).Items)
                changes = read(key, (TomlTable)value.Value, value.Line, errors);
        }
        catch (ForgeError e) { errors.Add(e); }
        return [.. errors.OrderBy(e => e.Line)];
    };

    static string Until(string from, string to) => from == to ? $"In {from}" : $"From {from} to {to}";

    // ---- Uniques ----

    void WriteUniques()
    {
        var check = With("uniques", (key, fields, line, errors) =>
        {
            if (uniques.Read(key, fields, line, errors) is not { } made) return false;
            var stock = uniques.Stock[key];
            return !made.Definition.Mods.SequenceEqual(stock.Mods) || !(made.Definition.Ranges ?? []).SequenceEqual(stock.Ranges ?? [])
                || !(made.Definition.Implicits ?? []).SequenceEqual(stock.Implicits ?? []) || made.BaseTypeId is not null;
        });
        var bases = Program.Items.All.Where(t => t.Supported).GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First());
        const string about = "# How uniques were in past versions of the game, from the lists of Path of Building (see README.txt here).\n";
        foreach (var one in Load("uniques").EnumerateArray())
        {
            string name = one.GetProperty("name").GetString()!, variant = one.GetProperty("variant").GetString()!, baseName = one.GetProperty("base").GetString()!;
            string when = variant.StartsWith("Pre ", StringComparison.Ordinal) ? "Before " + variant[4..] : variant.Replace("Pre ", "before ");
            var mods = Joined(one.GetProperty("lines"));
            string file = "uniques/" + Uniques.Snake(bases.GetValueOrDefault(baseName)?.Class ?? "other");
            string[] keys = [.. uniques.Stock.Where(s => s.Value.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(s => s.Key)];
            if (keys.Length == 0)
            {
                Add(file, about, Commented($"{when}: {name}, {baseName}. It is not among the uniques the server has.", mods));
                Count("uniques without an entry");
                continue;
            }
            string key = keys.Contains(Uniques.Snake(name)) ? Uniques.Snake(name) : keys[0];
            var stock = uniques.Stock[key];
            var lines = new List<string> { $"# {when}." };
            var type = Program.Items.Find(stock.BaseTypeId);
            if (type is not null && type.Name != baseName && bases.ContainsKey(baseName)) lines.Add($"base = {TomlReader.Quote(baseName)}");
            lines.Add("mods = [");
            lines.AddRange(mods.Select(m => $"\t{TomlReader.Quote(m)},".Replace("\"\"\"\n", "\"").Replace("\n", "\\n").Replace("\"\"\"", "\"")));
            lines.Add("]");
            // One modifier can show two of the listed lines.
            bool Mend(List<string> all, int at)
            {
                if (!all[at].StartsWith("\t\"", StringComparison.Ordinal)) return false;
                foreach (int with in new[] { at + 1, at - 1 })
                {
                    if (with <= 0 || with >= all.Count || !all[with].StartsWith("\t\"", StringComparison.Ordinal)) continue;
                    int first = Math.Min(at, with);
                    var tried = all.ToList();
                    tried[first] = all[first][..^2] + "\\n" + all[first + 1][2..];
                    tried.RemoveAt(first + 1);
                    if (check($"[uniques.{key}]\n{string.Join("\n", tried)}\n", out _).Any(e => e.Line == first + 2)) continue;
                    all.Clear();
                    all.AddRange(tried);
                    return true;
                }
                return false;
            }
            string? entry = Checked($"[uniques.{key}]", lines, check, Mend);
            if (Works(entry))
            {
                Add(file, about, entry);
                Count("uniques");
                if (entry.Contains("Not in the game now")) Count("uniques with lines the game lacks");
            }
            else if (mods.Count > 0 && entry != "")
            {
                Add(file, about, Commented($"{when}: {name}, {baseName}. These can't be written as an edit.", mods));
                Count("uniques only as a comment");
            }
        }
    }

    /// <summary>Lines put together where one description of the game has several.</summary>
    List<string> Joined(JsonElement list)
    {
        string[] lines = [.. list.EnumerateArray().Select(l => l.GetString()!)];
        var result = new List<string>();
        for (int i = 0; i < lines.Length;)
        {
            int take = Math.Min(ModText.LongestDescription, lines.Length - i);
            while (take > 1 && !text.Parse(ModText.Read(string.Join(' ', lines, i, take))).Any()) take--;
            result.Add(string.Join('\n', lines, i, take));
            i += take;
        }
        return result;
    }

    // ---- Passives and masteries ----

    void WriteTrees()
    {
        var trees = Load("trees").EnumerateObject().OrderBy(t => Version.Parse(t.Name)).ToList();
        const string about = "# How keystones, notables and ascendancies were in past versions, from the skill trees in Path of Building (see README.txt here).\n";
        var graph = passives.Keys.GroupBy(k => passives.At(k).Graph).ToDictionary(g => (int)g.Key, g => g.First());
        var table = ClientTables.Table(DatTable.Passives.Name);
        var read = With("passives", (key, fields, line, errors) => passives.Read(key, fields, line, errors) is { Changes.Count: > 0 });

        // By name: a node's number can go to another passive in a later version.
        var history = new SortedDictionary<string, List<(string Version, string Node, string Kind, string? Ascendancy, string[] Lines)>>(StringComparer.Ordinal);
        foreach (var tree in trees)
            foreach (var node in tree.Value.GetProperty("nodes").EnumerateObject())
            {
                string name = node.Value.GetProperty("name").GetString()!;
                string? ascendancy = node.Value.GetProperty("ascendancy").ValueKind == JsonValueKind.String ? node.Value.GetProperty("ascendancy").GetString() : null;
                string kind = node.Value.GetProperty("kind").GetString()!;
                string id = $"{ascendancy}/{name}" + (kind == "small" ? "/" + node.Name : "");
                if (!history.TryGetValue(id, out var all)) history[id] = all = [];
                all.Add((tree.Name, node.Name, kind, ascendancy, [.. node.Value.GetProperty("lines").EnumerateArray().Select(l => l.GetString()!.Trim())]));
            }
        foreach (var (_, all) in history)
        {
            var latest = all.Where(a => a.Version == trees[^1].Name).Select(a => string.Join('\n', a.Lines)).ToHashSet();
            foreach (var same in Runs(all, trees.Select(t => t.Name).ToList(), a => string.Join('\n', a.Lines)))
            {
                var one = same.First;
                if (latest.Contains(string.Join('\n', one.Lines))) continue;
                string file = "passives/" + (one.Ascendancy is { } a ? "ascendancy_" + Uniques.Snake(a) : one.Kind + "s"), title = same.Name;
                string? key = graph.TryGetValue(int.Parse(one.Node), out string? k) && table[passives.At(k).Row].Text("Name") == title ? k
                    : one.Kind != "small" && passives.Keys.Contains(Uniques.Snake(title)) ? Uniques.Snake(title) : null;
                string when = Until(same.From, same.To);
                var lines = new List<string> { $"# {title}{(one.Ascendancy is { } of ? $" of the {of}" : "")}. {when}.", "effects = [" };
                lines.AddRange(one.Lines.Select(l => $"\t{TomlReader.Quote(l)},".Replace("\"\"\"\n", "\"").Replace("\n", "\\n").Replace("\"\"\"", "\"")));
                lines.Add("]");
                string? entry = key is null ? null : Checked($"[passives.{key}]", lines, read, Split, _unread);
                if (Works(entry))
                {
                    Add(file, about, entry);
                    Count("passives");
                    if (entry.Contains("Not in the game now")) Count("passives with lines the game lacks");
                }
                else if (entry != "")
                {
                    Add(file, about, Commented($"{when}: {title}{(one.Ascendancy is { } asc ? $" of the {asc}" : "")}. "
                        + (key is null ? "The game no longer has it: put its effects on another passive." : "These can't be written as an edit."), one.Lines));
                    Count("passives only as a comment");
                }
            }
        }

        const string aboutMasteries = "# How the choices of masteries were in past versions, from the skill trees in Path of Building (see README.txt here).\n";
        var effects = ClientTables.Table(DatTable.Masteries.Name);
        var byHash = masteries.Keys.ToDictionary(k => effects[masteries.At(k)].Int("HASH16"));
        var readMastery = With("masteries", (key, fields, line, errors) => masteries.Read(key, fields, line, errors) is { Changes.Count: > 0 });
        var choices = trees.Where(t => t.Value.GetProperty("masteries").EnumerateObject().Any())
            .SelectMany(t => t.Value.GetProperty("masteries").EnumerateObject().Select(m => (Version: t.Name, Id: m.Name, Mastery: m.Value.GetProperty("mastery").GetString()!,
                Lines: m.Value.GetProperty("lines").EnumerateArray().Select(l => l.GetString()!.Trim()).ToArray())));
        foreach (var choice in choices.GroupBy(c => c.Id).OrderBy(g => g.First().Mastery, StringComparer.Ordinal).ThenBy(g => int.Parse(g.Key)))
        {
            var latest = choice.Where(c => c.Version == trees[^1].Name).Select(a => string.Join('\n', a.Lines)).FirstOrDefault();
            foreach (var run in Runs([.. choice.Select(c => (c.Version, Node: c.Id, Kind: "", Ascendancy: (string?)null, c.Lines))], trees.Select(t => t.Name).ToList(), a => string.Join('\n', a.Lines)))
            {
                if (string.Join('\n', run.First.Lines) == latest) continue;
                string mastery = choice.First().Mastery, when = Until(run.From, run.To);
                string? key = byHash.GetValueOrDefault(int.Parse(choice.Key));
                bool offered = latest is not null;
                var lines = new List<string> { $"# {mastery}. {when}." + (offered ? "" : " No mastery offers this choice now: put its effects on one that is offered."), "effects = [" };
                lines.AddRange(run.First.Lines.Select(l => $"\t{TomlReader.Quote(l)},".Replace("\"\"\"\n", "\"").Replace("\n", "\\n").Replace("\"\"\"", "\"")));
                lines.Add("]");
                string? entry = offered && key is not null ? Checked($"[masteries.{key}]", lines, readMastery, Split, _unread) : null;
                if (Works(entry))
                {
                    Add("masteries/masteries", aboutMasteries, entry);
                    Count("masteries");
                }
                else if (entry != "")
                {
                    Add("masteries/masteries", aboutMasteries, Commented($"{when}: {mastery}. " + (offered ? "These can't be written as an edit." : "No mastery offers it now: its effects can go on a choice that is offered."), run.First.Lines));
                    Count("masteries only as a comment");
                }
            }
        }
    }

    sealed record Run_((string Version, string Node, string Kind, string? Ascendancy, string[] Lines) First, string From, string To, string Name);

    /// <summary>The versions in which something was the same, one after the other, as one.</summary>
    IEnumerable<Run_> Runs(List<(string Version, string Node, string Kind, string? Ascendancy, string[] Lines)> all, List<string> versions,
        Func<(string Version, string Node, string Kind, string? Ascendancy, string[] Lines), string> of)
    {
        foreach (var group in all.GroupBy(of))
        {
            var at = group.Select(g => versions.IndexOf(g.Version)).Distinct().Order().ToList();
            for (int i = 0; i < at.Count;)
            {
                int end = i;
                while (end + 1 < at.Count && at[end + 1] == at[end] + 1) end++;
                var first = group.First(g => g.Version == versions[at[i]]);
                yield return new(first, versions[at[i]], versions[at[end]], _names.GetValueOrDefault((first.Version, first.Node)) ?? first.Node);
                i = end + 1;
            }
        }
    }

    readonly Dictionary<(string, string), string> _names = JsonDocument.Parse(File.ReadAllText(Path.Combine(source, "trees.json"))).RootElement.EnumerateObject()
        .SelectMany(t => t.Value.GetProperty("nodes").EnumerateObject().Select(n => (Key: (t.Name, n.Name), Name: n.Value.GetProperty("name").GetString()!)))
        .ToDictionary(n => n.Key, n => n.Name);

    // ---- Gems ----

    sealed record Old(Dictionary<string, decimal[]> Numbers, Dictionary<string, decimal[]> Stats, Dictionary<string, decimal> Quality);

    void WriteGems()
    {
        var versions = Load("gems").EnumerateObject().OrderBy(t => Version.Parse(t.Name)).ToList();
        var effects = ClientTables.Table("GrantedEffects");
        var stats = ClientTables.Table("Stats").Select(r => r.Text("Id") ?? "").ToHashSet(StringComparer.Ordinal);
        var check = With("gems", (key, fields, line, errors) => gems.Read(key, fields, line, errors) is { Changes.Count: > 0 });
        const string about = "# How gems were in past versions, from the data of Path of Building since 3.9 (see README.txt here). A list has a number for\n"
            + "# each level. Only what differs from the game now is written, so an entry brings back those numbers and keeps the rest.\n";
        var groups = new (string File, Func<string, bool> In)[]
        {
            ("supports", k => k.StartsWith("Support", StringComparison.Ordinal)), ("vaal", k => k.StartsWith("Vaal", StringComparison.Ordinal)), ("skills", _ => true),
        };
        foreach (string key in gems.Keys.Order(StringComparer.Ordinal))
        {
            var (effect, _, count, have, _) = gems.StatsAt(key);
            string id = effects[effect].Text("Id") ?? "";
            int top = gems.TopOf(key), levels = have.Count > 0 ? have[0].Values.Length : count;
            if (!versions[^1].Value.TryGetProperty(id, out var latest) || Read(latest) is not { } now) continue;
            // What Path of Building works out for the game as it is has to be what the game says, or its old numbers mean something else.
            var good = now.Stats.Where(s => have.FirstOrDefault(h => h.Stat == s.Key).Values is { } real && s.Value.Zip(real).Take(top).All(p => Math.Abs(p.First - p.Second) <= Math.Max(1, Math.Abs(p.Second) * 0.004m)))
                .Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var stat in now.Stats.Keys.Except(good)) Count("gem stats that don't compare");
            string? last = null, from = null, to = null;
            foreach (var version in versions.Take(versions.Count - 1).Append(default))
            {
                string? body = version.Value.ValueKind == JsonValueKind.Object && version.Value.TryGetProperty(id, out var then) && Read(then) is { } old ? Body(old) : null;
                if (body == last && body is not null) { to = version.Name; continue; }
                if (last is { Length: > 0 }) Emit(last, from!, to!);
                if (version.Value.ValueKind == JsonValueKind.Object) (last, from, to) = (body, version.Name, version.Name);
            }

            void Emit(string body, string first, string final)
            {
                var lines = body.TrimEnd('\n').Split('\n').ToList();
                lines.Insert(0, $"# {Until(first, final)}.");
                if (Checked($"[gems.{key}]", lines, check) is { Length: > 0 } entry && entry.Split('\n').Skip(1).Any(l => l.Length > 0 && !l.TrimStart().StartsWith('#') && l is not "}"))
                {
                    Add("gems/" + groups.First(g => g.In(id)).File, about, entry);
                    Count("gems");
                }
                else Count("gems left out");
            }

            string Body(Old old)
            {
                var text = new StringBuilder();
                foreach (var (field, values) in old.Numbers)
                {
                    decimal[] shown = field == "added_effectiveness" && old.Numbers.TryGetValue("attack_damage", out var damage) && damage.Zip(values).All(p => Math.Abs(p.First - p.Second) <= 0.5m) ? damage : values;
                    if (now.Numbers.TryGetValue(field, out var present) ? Same(present, values) : values.All(v => v == 0)) continue;
                    if (Fitting(shown) is { } fit) text.Append(field == "cost" ? fit.Distinct().Count() == 1 ? $"cost = \"{fit[0]:0.##} Mana\"\n" : $"cost = {{ text = \"# Mana\", values = {Steps.List(fit)} }}\n" : $"{field} = {Value(fit)}\n");
                }
                var changed = old.Stats.Where(s => good.Contains(s.Key) && !Same(now.Stats[s.Key], s.Value) && Fitting(s.Value) is not null).ToList();
                if (changed.Count > 0)
                {
                    int at = Math.Min(top, changed.Min(c => c.Value.Length)) - 1;
                    foreach (string line in gems.WordsOf(key).Word([.. changed.Select(c => new StatRange(c.Key, (int)c.Value[at], (int)c.Value[at]))]))
                        text.Append($"# At level {at + 1}: {line}\n");
                    text.Append("stats = {\n");
                    foreach (var (stat, values) in changed) text.Append($"\t{TomlReader.Quote(stat)} = {Value(Fitting(values)!)},\n");
                    text.Append("}\n");
                }
                var quality = old.Quality.Where(q => stats.Contains(q.Key) && now.Quality.GetValueOrDefault(q.Key) != q.Value).ToList();
                var gone = now.Quality.Keys.Except(old.Quality.Keys).ToList();
                if (quality.Count + gone.Count > 0 && old.Quality.Count > 0)
                {
                    foreach (string line in gems.WordsOf(key).Word([.. old.Quality.Where(q => stats.Contains(q.Key)).Select(q => new StatRange(q.Key, (int)q.Value, (int)q.Value))]))
                        text.Append($"# At 20% quality: {line}\n");
                    text.Append($"quality_stats = {{ {string.Join(", ", quality.Select(q => $"{TomlReader.Quote(q.Key)} = {Steps.Show(q.Value)}").Concat(gone.Select(g => $"{TomlReader.Quote(g)} = 0")))} }}\n");
                }
                if (text.Length == 0) return "";
                // What came or went since can have a new name, so it is only told.
                var lost = old.Stats.Where(s => !now.Stats.ContainsKey(s.Key) && s.Value.Any(v => v != 0) && !s.Key.Contains("display")).ToList();
                if (lost.Count > 0) text.Append($"# It also had: {string.Join(", ", lost.Select(s => $"{s.Key} = {Range(s.Value)}"))}\n");
                var added = now.Stats.Where(s => !old.Stats.ContainsKey(s.Key) && s.Value.Any(v => v != 0) && !s.Key.Contains("display") && !s.Key.Contains("area_of_effect_radius") && !s.Key.Contains("description_mode")).ToList();
                if (added.Count > 0) text.Append($"# It did not have: {string.Join(", ", added.Select(s => s.Key))}\n");
                return text.ToString();
            }

            bool Same(decimal[] a, decimal[] b) => a.Zip(b).Take(top).All(p => p.First == p.Second);

            decimal[]? Fitting(decimal[] values) => values.Length >= levels ? values[..levels] : values.Length >= top && top > 1 ? values[..top] : null;

            static string Value(decimal[] values) => values.All(v => v == values[0]) ? Steps.Show(values[0]) : Steps.List(values);

            string Range(decimal[] values) => values[0] == values[Math.Min(top, values.Length) - 1] ? Steps.Show(values[0]) : $"{Steps.Show(values[0])} to {Steps.Show(values[Math.Min(top, values.Length) - 1])}";
        }
    }

    /// <summary>A gem of Path of Building's data with the numbers a gem of the game shows, or null when it has none for its levels.</summary>
    static Old? Read(JsonElement gem)
    {
        var levels = gem.GetProperty("levels").EnumerateArray().ToList();
        if (levels.Count == 0) return null;
        bool support = gem.TryGetProperty("support", out var s) && s.ValueKind == JsonValueKind.True;
        var numbers = new Dictionary<string, decimal[]>();
        void Field(string name, string from, decimal times, decimal plus = 0)
        {
            decimal?[] at = [.. levels.Select(l => Number(l, from))];
            if (at.Any(v => v is not null)) numbers[name] = [.. at.Select(v => Math.Round((v ?? 0) * times + plus, 3))];
        }
        if (levels.All(l => l.TryGetProperty("cost", out var cost) && cost.EnumerateObject().Count() == 1 && cost.TryGetProperty("Mana", out _)))
            numbers["cost"] = [.. levels.Select(l => l.GetProperty("cost").GetProperty("Mana").GetDecimal())];
        else if (levels.All(l => l.TryGetProperty("manaCost", out _))) Field("cost", "manaCost", 1);
        if (support) Field("cost_multiplier", "manaMultiplier", 1, 100);
        if (gem.TryGetProperty("castTime", out var cast) && !support) numbers["cast_time"] = [cast.GetDecimal()];
        Field("cooldown", "cooldown", 1);
        Field("uses", "storedUses", 1);
        Field("crit_chance", "critChance", 1);
        Field("attack_speed", "attackSpeedMultiplier", 1, 100);
        Field("attack_damage", "baseMultiplier", 100);
        Field("added_effectiveness", "damageEffectiveness", 100);
        if (numbers.TryGetValue("cast_time", out var one)) numbers["cast_time"] = [.. Enumerable.Repeat(one[0], levels.Count)];

        double basis = Real(gem, "baseEffectiveness") ?? 1, growth = Real(gem, "incrementalEffectiveness") ?? 0;
        var stats = new Dictionary<string, decimal[]>(StringComparer.Ordinal);
        var names = gem.GetProperty("stats").EnumerateArray().Select(n => n.ValueKind == JsonValueKind.String ? n.GetString()! : "").ToList();
        for (int i = 0; i < names.Count; i++)
        {
            var values = new decimal[levels.Count];
            for (int l = 0; l < levels.Count; l++)
            {
                double? value = Real(levels[l], (i + 1).ToString());
                // Stats after those with numbers are only on or off.
                if (value is null) { values[l] = levels.All(x => Real(x, (i + 1).ToString()) is null) ? 1 : 0; continue; }
                double kind = levels[l].TryGetProperty("statInterpolation", out var how) ? Real(how, (i + 1).ToString()) ?? 1 : 1, required = Real(levels[l], "levelRequirement") ?? 1;
                values[l] = kind == 3 ? (decimal)Math.Round((3.885209 + 0.360246 * (required - 1)) * basis * Math.Pow(1 + growth, required - 1) * value.Value, MidpointRounding.AwayFromZero) : Math.Round((decimal)value.Value, 3);
            }
            if (names[i].Length > 0) stats[names[i]] = values;
        }
        foreach (var constant in gem.GetProperty("constantStats").EnumerateArray().Select(c => c.EnumerateArray().ToArray()).Where(c => c is [{ ValueKind: JsonValueKind.String }, { ValueKind: JsonValueKind.Number }]))
            stats[constant[0].GetString()!] = [.. Enumerable.Repeat(constant[1].GetDecimal(), levels.Count)];
        var quality = gem.GetProperty("qualityStats").EnumerateArray().Select(c => c.EnumerateArray().ToArray()).Where(c => c is [{ ValueKind: JsonValueKind.String }, { ValueKind: JsonValueKind.Number }])
            .GroupBy(c => c[0].GetString()!).ToDictionary(g => g.Key, g => Math.Round(g.First()[1].GetDecimal() * 20, 2));
        return new(numbers, stats, quality);
    }

    static decimal? Number(JsonElement from, string name) => from.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
    static double? Real(JsonElement from, string name) => from.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
