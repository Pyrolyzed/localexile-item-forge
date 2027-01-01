using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace ItemForge.Client;

/// <summary>
/// The client half of Item Forge. The server half, which starts first, leaves data/mods/itemforge/client.json: the
/// mistakes in the player's files, shown in a window from the main menu on. The file is looked at again every two
/// seconds, so a mistake made or corrected while the game runs shows too.
/// </summary>
public sealed class ItemForgeClientMod : IClientMod
{
    IClientContext _context = null!;
    string _path = "";
    DateTime _read;
    long _nextLook;
    IReadOnlyList<string> _errors = [];
    bool _open;

    public void Load(IClientContext context)
    {
        _context = context;
        try
        {
            // This half lives in <LocalExile>/Client/Mods/itemforge/.
            _path = Path.GetFullPath(Path.Combine(context.ModDirectory, "..", "..", "..", "data", "mods", "itemforge", "client.json"));
            Look();
            KeepStock();
            ShowPassives();
            if (!context.Game.Overlay.IsAvailable)
                context.Logger.Warn("Item Forge: no overlay in this renderer (it needs DirectX 12 or Vulkan); mistakes are only in the logs.");
            context.TrackDisposable(context.Game.Overlay.RegisterRenderer("itemforge.mistakes", Draw, drawWhenHidden: true));
            context.Logger.Info($"Item Forge: client half loaded, {_errors.Count} mistake(s) to show.");
        }
        catch (Exception ex)
        {
            context.Logger.Error("Item Forge: the client half failed; the game is unchanged.", ex);
        }
    }

    public void Unload() { }

    // What the server half changes or reads (its ClientTexts and TextFiles of Gems, Passives and ModTexts).
    static readonly string[] Tables =
    [
        "Words", "FlavourText", "GrantedEffectsPerLevel", "GrantedEffectStatSetsPerLevel", "GrantedEffectStatSets", "GrantedEffects",
        "GrantedEffectQualityStats", "ActiveSkills", "GemEffects", "BaseItemTypes", "PassiveSkillMasteryEffects",
        "Mods", "WeaponTypes", "ArmourTypes", "ShieldTypes", "ComponentAttributeRequirements", "ComponentCharges", "Flasks", "Tinctures", "MapFragmentMods",
        "BuffDefinitions", "ClientStrings", "UniqueJewelLimits",
    ];

    static readonly string[] Descriptions =
    [
        "skillpopup_stat_filters", "skill_stat_descriptions", "active_skill_gem_stat_descriptions", "gem_stat_descriptions",
        "minion_spell_skill_stat_descriptions", "debuff_skill_stat_descriptions", "buff_skill_stat_descriptions", "aura_skill_stat_descriptions",
        "curse_skill_stat_descriptions", "minion_attack_skill_stat_descriptions", "brand_skill_stat_descriptions",
        "secondary_debuff_skill_stat_descriptions", "offering_skill_stat_descriptions", "single_minion_spell_skill_stat_descriptions",
        "minion_skill_stat_descriptions", "banner_aura_skill_stat_descriptions", "variable_duration_skill_stat_descriptions",
        "beam_skill_stat_descriptions", "minion_spell_damage_skill_stat_descriptions",
        "passive_skill_stat_descriptions", "atlas_stat_descriptions", "map_stat_descriptions",
        "sanctum_relic_stat_descriptions", "leaguestone_stat_descriptions", "heist_equipment_stat_descriptions", "expedition_relic_stat_descriptions",
        "primordial_altar_stat_descriptions", "sentinel_stat_descriptions", "tincture_stat_descriptions", "graft_stat_descriptions",
    ];

    /// <summary>The game's own tables and gem descriptions, for the server half: it can't read them itself.</summary>
    void KeepStock()
    {
        string folder = Path.Combine(Path.GetDirectoryName(_path)!, "client", "stock");
        foreach (string file in Tables.Select(t => $"Data/{t}.datc64").Concat(Descriptions.Select(d => $"Metadata/StatDescriptions/{d}.txt")))
            try
            {
                string path = Path.Combine(folder, Path.GetFileName(file));
                if (_context.Game.Files.ReadStockGameFile(file) is not { } bytes)
                {
                    _context.Logger.Warn($"Item Forge: the game has no {file}");
                    continue;
                }
                if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) continue;
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(path + ".tmp", bytes);
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _context.Logger.Warn($"Item Forge: could not keep {file}: {ex.Message}");
            }
    }

    /// <summary>The edited passives, which the server half leaves in client/passives.json, put into the table the client
    /// reads. One that another mod already changed (Raider Ascendancy's) keeps its changes, and a mod that loads later
    /// (Pyro's Tweaks, which multiplies passives) finds the edited ones. They are served now, for a client that reads them
    /// after its mods load, and from files/ (<see cref="PassiveFiles"/>) from the next start's first read on.</summary>
    void ShowPassives()
    {
        try
        {
            string kept = Path.Combine(Path.GetDirectoryName(_path)!, "client"), mods = Path.GetFullPath(Path.Combine(_context.ModDirectory, ".."));
            var changes = PassiveFiles.Read(Path.Combine(kept, "passives.json"));
            foreach (string language in PassiveFiles.Languages)
                try { ShowPassives(language, changes, mods, kept); }
                catch (Exception ex) { _context.Logger.Error($"Item Forge: {PassiveFiles.Name(language)} may show the game's values.", ex); }
            _context.Game.DatTables.InvalidateCache(DatTable.Passives.Name);
            foreach (string failed in PassiveFiles.Write(mods, kept)) _context.Logger.Warn($"Item Forge: could not write {failed}");
        }
        catch (Exception ex)
        {
            _context.Logger.Error("Item Forge: passives may show the game's values (the server still uses the changed ones).", ex);
        }
    }

    void ShowPassives(string language, Dictionary<string, Dictionary<string, object>> changes, string mods, string kept)
    {
        var files = _context.Game.Files;
        string file = PassiveFiles.Name(language);
        if (language.Length > 0 && !files.Exists(file)) return;
        if (PassiveFiles.Original(mods, language, files.ReadAllBytes(file), () => files.ReadStockGameFile(file)) is not { } table)
        {
            _context.Logger.Warn($"Item Forge: could not read {file}; its passives show the game's values.");
            return;
        }
        if (changes.Count > 0)
        {
            var (changed, count) = PassiveFiles.Change(table, changes);
            // Over a table Raider Ascendancy serves (50), under Pyro's Tweaks' (100).
            _context.TrackDisposable(files.RegisterVirtualFile(file, changed, priority: 60));
            files.Invalidate(file);
            if (language.Length == 0) _context.Logger.Info($"Item Forge: {count} of {changes.Count} changed passives are in the client's table.");
        }
        // Kept without changes too: the server half can then show the first one at the next start.
        PassiveFiles.Keep(mods, kept, language, table);
    }

    /// <summary>Reads the report again when it is new.</summary>
    void Look()
    {
        _nextLook = Environment.TickCount64 + 2000;
        try
        {
            var written = File.GetLastWriteTimeUtc(_path);
            if (written == _read || !File.Exists(_path)) return;
            using var json = JsonDocument.Parse(File.ReadAllText(_path));
            var errors = json.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString() ?? "").ToList();
            _read = written;
            if (!errors.SequenceEqual(_errors)) _open = errors.Count > 0;
            _errors = errors;
            foreach (string error in errors) _context.Logger.Warn($"Item Forge: {error}");
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException)
        {
            // The server may be writing it: the next look reads it.
        }
    }

    void Draw(IOverlayDraw ui)
    {
        if (Environment.TickCount64 >= _nextLook) Look();
        if (!_open || _errors.Count == 0) return;
        ui.SetNextWindowSize(760, 360);
        ui.SetNextWindowPos(60, 60);
        if (ui.BeginWindow("Item Forge: some items could not be changed###itemforge.mistakes", ref _open))
        {
            ui.TextWrapped("These items stay as the game has them until the files in data\\mods\\itemforge\\edits are corrected. "
                + "Saving a file is enough: the server reads it again at once.");
            ui.Separator();
            ui.BeginChild("itemforge.list", 0, -36);
            foreach (string error in _errors) ui.TextWrapped(error, OverlayColors.Warn);
            ui.EndChild();
            if (ui.Button("Close")) _open = false;
        }
        ui.EndWindow();
    }
}
