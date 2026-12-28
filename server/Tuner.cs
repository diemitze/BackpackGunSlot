using System.Reflection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;

namespace BackpackGunSlot;

// After APBS's item import (PostLoad + 69), which otherwise walks the new slot's weapon filter
// and logs a recursive loop through unrelated scope mounts.
[Injectable(TypePriority = OnLoadOrder.PostLoad + 75)]
public class Tuner(
    TemplateTable templates,
    BotTable bots,
    ItemHelper itemHelper,
    JsonUtil jsonUtil,
    ModHelper modHelper,
    IServiceProvider serviceProvider,
    ISptLogger<Tuner> logger
) : IOnLoad
{
    private const string BackpackBaseClass = "5448e53e4bdc2d60728b4567";
    private const string GrenadeLauncherNode = "5447bedf4bdc2d87278b4568";
    private const string WeaponNode = "5422acb9af1c889c16000029";
    private const string OtherCategory = "Other";

    // The Revolver node mixes revolvers, the MTs-255 and the M32A1, so those are listed by tpl.
    private static readonly Dictionary<string, string[]> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Pistol"] =
        [
            "5447b5cf4bdc2d65278b4567",
            "61a4c8884f95bc3b2c5dc96f", // Chiappa Rhino 50DS
            "624c2e8614da335f1e034d8c", // Chiappa Rhino 200DS
            "633ec7c2a6918cb895019c6c", // RSh-12
        ],
        ["SMG"] = ["5447b5e04bdc2d62278b4567"],
        ["AssaultRifle"] = ["5447b5f14bdc2d61278b4567"],
        ["AssaultCarbine"] = ["5447b5fc4bdc2d87278b4567"],
        ["Shotgun"] = ["5447b6094bdc2dc3278b4567", "60db29ce99594040e04c4a27"], // + MTs-255
        ["MarksmanRifle"] = ["5447b6194bdc2d67278b4567"],
        ["SniperRifle"] = ["5447b6254bdc2dc3278b4568"],
        ["MachineGun"] = ["5447bed64bdc2d97278b4568"],
        ["GrenadeLauncher"] = ["5447bedf4bdc2d87278b4568", "6275303a9f372d6ea97f9ec7"], // + M32A1
        ["SpecialWeapon"] = ["5447bee84bdc2dc3278b4569"],
        ["Revolver"] = ["617f1ef5e8b54b0998387733"],
        ["RocketLauncher"] = ["67446d4f04141c10630604e7"],
        ["WeaponCase"] = ["59fb023c86f7746d0d4b423c", "5b6d9ce188a4501afc1b2b25"], // airdrop Weapon case + THICC
    };

    // Weapons outside every mapped node (modded categories), found at load.
    private string[] _otherWeapons = [];

    // The "Sealed weapon case" variants are event containers, not under the weapon case tpls.
    private string[] _sealedCases = [];

    private readonly ConfigModel _config = LoadConfig(jsonUtil, modHelper);

    private static ConfigModel LoadConfig(JsonUtil jsonUtil, ModHelper modHelper)
    {
        var path = System.IO.Path.Join(
            modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly()), "config", "config.json");
        var config = System.IO.File.Exists(path) ? jsonUtil.DeserializeFromFile<ConfigModel>(path) : null;
        config ??= new();
        // tpl ids are lowercase, so a pasted uppercase override would never match
        config.Overrides = new Dictionary<string, string>(config.Overrides ?? new(), StringComparer.OrdinalIgnoreCase);
        return config;
    }

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        if (!_config.Enabled)
        {
            logger.Info("[BackpackGunSlot] disabled by config");
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(_config.SlotName))
        {
            logger.Error("[BackpackGunSlot] slotName cannot be empty; no templates changed");
            return Task.CompletedTask;
        }
        _config.SlotName = _config.SlotName.Trim();
        var tiers = (_config.Tiers ?? []).Where(t => t is not null && t.MaxCells > 0)
            .OrderBy(t => t.MaxCells).ToList();
        var flares = FindFlareCartridges();
        _otherWeapons = FindUnmappedWeapons();
        _sealedCases = templates.Items
            .Where(kv => kv.Value.Name?.StartsWith("event_container_airdrop_", StringComparison.Ordinal) == true)
            .Select(kv => kv.Key.ToString())
            .ToArray();
        if (_otherWeapons.Length > 0)
        {
            logger.Info($"[BackpackGunSlot] {_otherWeapons.Length} weapon(s) outside the known categories, filed under '{OtherCategory}'");
        }
        var patched = 0;
        var patchedTpls = new List<MongoId>();
        var skipped = 0;

        foreach ((var tpl, var item) in templates.Items)
        {
            if (!itemHelper.IsOfBaseclass(tpl, BackpackBaseClass))
            {
                continue;
            }

            var props = item.Properties;
            if (props is null)
            {
                continue;
            }

            var slots = props.Slots?.ToList() ?? new List<Slot>();
            if (slots.Any(s => s.Name == _config.SlotName))
            {
                continue;
            }

            var categories = ResolveCategories(tpl, CountCells(props), tiers, out var tierLabel);
            if (categories.Count == 0)
            {
                skipped++;
                continue;
            }

            slots.Add(BuildWeaponSlot(tpl, categories, flares));
            props.Slots = slots;
            patched++;
            patchedTpls.Add(tpl);

            logger.Debug($"[BackpackGunSlot] {itemHelper.GetItemName(tpl)} ({tpl}) -> tier '{tierLabel}': {string.Join("/", categories.Keys)}");
        }

        RegisterEmptyBotModPools(patchedTpls);
        logger.Success($"[BackpackGunSlot] patched {patched} backpack(s), skipped {skipped}, {flares.Count} flare cartridge(s) kept out");
        return Task.CompletedTask;
    }

    // Bot gen warns per bot without a mod pool for the slot. Empty pool means no gun.
    private void RegisterEmptyBotModPools(List<MongoId> backpackTpls)
    {
        foreach (var botType in bots.Types.Values)
        {
            var mods = botType?.BotInventory?.Mods;
            if (mods is null)
            {
                continue;
            }

            foreach (var tpl in backpackTpls)
            {
                mods.TryAdd(tpl, new Dictionary<string, HashSet<MongoId>>());
            }
        }

        RegisterApbsModPools(backpackTpls);
    }

    // APBS builds bots from its own per-tier mod pools, so bots.Types alone doesn't silence it.
    // Its config reload re-reads the pools from disk, which drops these until the next restart.
    private void RegisterApbsModPools(List<MongoId> backpackTpls)
    {
        var loaderType = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("ProgressiveBotSystem.Helpers.DataLoader", false))
            .FirstOrDefault(t => t is not null);
        if (loaderType is null)
        {
            return;
        }

        try
        {
            var loader = serviceProvider.GetService(loaderType);
            var tiersPatched = 0;
            foreach (var propName in new[] { "AllTierDataClean", "AllTierDataDirty" })
            {
                var allTiers = loaderType.GetProperty(propName)?.GetValue(loader);
                if (allTiers?.GetType().GetProperty("Tiers")?.GetValue(allTiers) is not System.Collections.IDictionary tiers)
                {
                    continue;
                }

                foreach (var tier in tiers.Values)
                {
                    if (tier?.GetType().GetProperty("ModsData")?.GetValue(tier)
                        is not Dictionary<MongoId, Dictionary<string, HashSet<MongoId>>> mods)
                    {
                        continue;
                    }

                    foreach (var tpl in backpackTpls)
                    {
                        mods.TryAdd(tpl, new Dictionary<string, HashSet<MongoId>>());
                    }
                    tiersPatched++;
                }
            }

            logger.Info($"[BackpackGunSlot] APBS detected, registered backpack mod pools in {tiersPatched} tier table(s)");
        }
        catch (Exception ex)
        {
            logger.Warning($"[BackpackGunSlot] couldn't register APBS mod pools: {ex.Message}");
        }
    }

    private static int CountCells(TemplateItemProperties props)
    {
        var total = 0;
        foreach (var grid in props.Grids ?? [])
        {
            var gp = grid.Properties;
            total += (int)((gp?.CellsH ?? 0) * (gp?.CellsV ?? 0));
        }

        return total;
    }

    private Dictionary<string, string[]> ResolveCategories(MongoId tpl, int cells, List<TierModel> tiers, out string tierLabel)
    {
        if (_config.Overrides?.TryGetValue(tpl.ToString(), out var forced) == true)
        {
            forced = forced?.Trim() ?? "none";
            tierLabel = $"override:{forced}";
            if (forced.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return new();
            }

            return MapCategories(forced.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        if (_config.AllowAnyGun)
        {
            tierLabel = "allowAnyGun";
            return MapCategories(Categories.Keys.Append(OtherCategory));
        }

        var tier = tiers.FirstOrDefault(t => cells <= t.MaxCells) ?? tiers.LastOrDefault();
        tierLabel = tier is null ? "none" : $"<={tier.MaxCells}c";
        return tier is null ? new() : MapCategories(tier.Categories ?? []);
    }

    private Dictionary<string, string[]> MapCategories(IEnumerable<string> names)
    {
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var normalized = name?.Trim();
            if (OtherCategory.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            {
                if (_otherWeapons.Length > 0)
                {
                    result[OtherCategory] = _otherWeapons;
                }
            }
            else if (!string.IsNullOrEmpty(normalized) && Categories.TryGetValue(normalized, out var ids))
            {
                result[normalized] = normalized.Equals("WeaponCase", StringComparison.OrdinalIgnoreCase)
                    ? [.. ids, .. _sealedCases]
                    : ids;
            }
            else
            {
                logger.Warning($"[BackpackGunSlot] unknown weapon category '{name}' in config, ignored");
            }
        }

        return result;
    }

    private string[] FindUnmappedWeapons()
    {
        var mapped = Categories.Values.SelectMany(v => v).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach ((var tpl, var item) in templates.Items)
        {
            if (!string.Equals(item.Type, "Item", StringComparison.OrdinalIgnoreCase)
                || !itemHelper.IsOfBaseclass(tpl, WeaponNode))
            {
                continue;
            }

            var covered = mapped.Contains(tpl.ToString());
            for (var cur = item.Parent; !covered && templates.Items.TryGetValue(cur, out var node); cur = node.Parent)
            {
                covered = mapped.Contains(cur.ToString());
            }

            if (!covered)
            {
                result.Add(tpl.ToString());
            }
        }

        return result.ToArray();
    }

    // RSP-30/ROP-30 flares sit under the GrenadeLauncher node.
    private HashSet<MongoId> FindFlareCartridges()
    {
        return templates.Items
            .Where(kv => kv.Value.Parent == GrenadeLauncherNode && !(kv.Value.Properties?.Chambers?.Any() ?? false))
            .Select(kv => kv.Key)
            .ToHashSet();
    }

    private Slot BuildWeaponSlot(MongoId backpackTpl, Dictionary<string, string[]> categories, HashSet<MongoId> flares)
    {
        var filter = new SlotFilter
        {
            Filter = new HashSet<MongoId>(categories.Values.SelectMany(v => v).Select(v => new MongoId(v)))
        };
        if (categories.ContainsKey("GrenadeLauncher") && flares.Count > 0)
        {
            // The server model lacks ExcludedFilter, but the client reads the same JSON key.
            filter.ExtensionData = new Dictionary<string, object>
            {
                ["ExcludedFilter"] = flares.Select(f => f.ToString()).ToList()
            };
        }

        return new Slot
        {
            Name = _config.SlotName,
            Id = new MongoId(),
            Parent = backpackTpl,
            Required = false,
            MergeSlotWithChildren = false,
            Properties = new SlotProperties
            {
                Filters = new List<SlotFilter> { filter }
            }
        };
    }
}
