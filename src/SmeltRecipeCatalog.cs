using System;
using System.Collections.Generic;
using BepInEx.Logging;

namespace AutoSmeltInBag
{
    public sealed class SmeltOption
    {
        public int OreItemId;
        public int OutputItemId;
        public int InputCount;
        public int OutputCount;
        public int TimeSpendTicks;
        public double EnergyCostJoules;
        public int[] RequiredRecipeIds;
        public int PrimaryRecipeId;
        public bool IsVirtualDirect;

        public string OutputName => SmeltRecipeCatalog.GetItemName(OutputItemId);
    }

    public sealed class OreSmeltGroup
    {
        public int OreItemId;
        public string ConfigKey;
        public bool DefaultEnabled;
        public int DefaultPrimaryOutputId;
        public readonly List<SmeltOption> Options = new List<SmeltOption>();

        public string OreName => SmeltRecipeCatalog.GetItemName(OreItemId);
    }

    /// <summary>
    /// Dynamically builds smelting branches from LDB.recipes after VFPreload completes,
    /// avoiding hardcoded RecipeIds and registering the virtual direct Iron Ore -> Steel branch.
    /// </summary>
    public sealed class SmeltRecipeCatalog
    {
        // Arc Smelter power: 360 kW = 360,000 J/s = 6,000 J/tick (60 ticks/sec)
        public const double ArcSmelterJoulesPerTick = 6000.0;

        public const int IronOreId = 1001;
        public const int CopperOreId = 1002;
        public const int SiliconOreId = 1003;
        public const int TitaniumOreId = 1004;
        public const int StoneId = 1005;
        public const int CoalId = 1006;
        public const int KimberliteOreId = 1012;
        public const int FractalSiliconId = 1013;

        public const int IronIngotId = 1101;
        public const int SteelId = 1103;

        private struct OreSpec
        {
            public int ItemId;
            public string ConfigKey;
            public bool DefaultEnabled;
        }

        private static readonly OreSpec[] TargetOres =
        {
            // Default enabled primary ores
            new OreSpec { ItemId = IronOreId, ConfigKey = "Target_1001_IronOre", DefaultEnabled = true },
            new OreSpec { ItemId = CopperOreId, ConfigKey = "Target_1002_CopperOre", DefaultEnabled = true },
            new OreSpec { ItemId = SiliconOreId, ConfigKey = "Target_1003_SiliconOre", DefaultEnabled = true },
            new OreSpec { ItemId = TitaniumOreId, ConfigKey = "Target_1004_TitaniumOre", DefaultEnabled = true },
            new OreSpec { ItemId = StoneId, ConfigKey = "Target_1005_Stone", DefaultEnabled = true },

            // Default paused ores (protect early fuel / proliferator Mk.I / rare ores)
            new OreSpec { ItemId = CoalId, ConfigKey = "Target_1006_Coal", DefaultEnabled = false },
            new OreSpec { ItemId = KimberliteOreId, ConfigKey = "Target_1012_Kimberlite", DefaultEnabled = false },
            new OreSpec { ItemId = FractalSiliconId, ConfigKey = "Target_1013_FractalSilicon", DefaultEnabled = false }
        };

        private readonly List<OreSmeltGroup> _groups = new List<OreSmeltGroup>();
        private readonly Dictionary<int, OreSmeltGroup> _groupsByOreId = new Dictionary<int, OreSmeltGroup>();

        public bool IsInitialized { get; private set; }
        public IReadOnlyList<OreSmeltGroup> Groups => _groups;

        public static string GetItemName(int itemId)
        {
            if (itemId <= 0)
                return "暂停";

            try
            {
                ItemProto proto = LDB.items?.Select(itemId);
                if (proto != null && !string.IsNullOrEmpty(proto.name))
                    return proto.name;
            }
            catch
            {
                // Ignore if LDB is not yet loaded
            }

            return $"Item#{itemId}";
        }

        public bool TryGetGroup(int oreItemId, out OreSmeltGroup group)
        {
            return _groupsByOreId.TryGetValue(oreItemId, out group);
        }

        public bool BuildFromLdb(ManualLogSource logger)
        {
            if (LDB.recipes == null || LDB.recipes.dataArray == null || LDB.items == null)
                return false;

            _groups.Clear();
            _groupsByOreId.Clear();

            // 1. Validate target raw ore IDs against live LDB.items
            for (int i = 0; i < TargetOres.Length; i++)
            {
                OreSpec spec = TargetOres[i];
                ItemProto oreProto = LDB.items.Select(spec.ItemId);
                if (oreProto == null)
                {
                    logger?.LogWarning($"[Catalog] Target ore ID {spec.ItemId} ({spec.ConfigKey}) not found in LDB.items, skipping.");
                    continue;
                }

                var group = new OreSmeltGroup
                {
                    OreItemId = spec.ItemId,
                    ConfigKey = spec.ConfigKey,
                    DefaultEnabled = spec.DefaultEnabled
                };
                _groups.Add(group);
                _groupsByOreId[spec.ItemId] = group;
                logger?.LogInfo($"[Catalog] Verified Ore {spec.ItemId}: {oreProto.name} (DefaultEnabled={spec.DefaultEnabled})");
            }

            // 2. Scan all native single-input, single-output Smelt recipes from LDB.recipes
            RecipeProto ironIngotRecipe = null;
            RecipeProto steelRecipe = null;

            RecipeProto[] recipes = LDB.recipes.dataArray;
            for (int i = 0; i < recipes.Length; i++)
            {
                RecipeProto recipe = recipes[i];
                if (recipe == null || recipe.Type != ERecipeType.Smelt)
                    continue;

                if (recipe.Items == null || recipe.Items.Length != 1 ||
                    recipe.ItemCounts == null || recipe.ItemCounts.Length != 1 ||
                    recipe.Results == null || recipe.Results.Length != 1 ||
                    recipe.ResultCounts == null || recipe.ResultCounts.Length != 1)
                {
                    continue;
                }

                int inputId = recipe.Items[0];
                int inputCount = recipe.ItemCounts[0];
                int outputId = recipe.Results[0];
                int outputCount = recipe.ResultCounts[0];

                if (inputCount <= 0 || outputCount <= 0 || outputId <= 0 || inputId == outputId)
                    continue;

                // Track Iron Ore -> Iron Ingot and Iron Ingot -> Steel for virtual direct recipe
                if (inputId == IronOreId && outputId == IronIngotId && ironIngotRecipe == null)
                {
                    ironIngotRecipe = recipe;
                }
                else if (inputId == IronIngotId && outputId == SteelId && steelRecipe == null)
                {
                    steelRecipe = recipe;
                }

                if (!_groupsByOreId.TryGetValue(inputId, out OreSmeltGroup group))
                    continue;

                // Avoid duplicate options targeting the same output item
                bool exists = false;
                for (int j = 0; j < group.Options.Count; j++)
                {
                    if (group.Options[j].OutputItemId == outputId)
                    {
                        exists = true;
                        break;
                    }
                }
                if (exists)
                    continue;

                var option = new SmeltOption
                {
                    OreItemId = inputId,
                    OutputItemId = outputId,
                    InputCount = inputCount,
                    OutputCount = outputCount,
                    TimeSpendTicks = recipe.TimeSpend,
                    EnergyCostJoules = recipe.TimeSpend * ArcSmelterJoulesPerTick,
                    RequiredRecipeIds = new[] { recipe.ID },
                    PrimaryRecipeId = recipe.ID,
                    IsVirtualDirect = false
                };

                group.Options.Add(option);
            }

            // 3. Sort native options by Recipe ID ascending so primary smelting recipes come first
            for (int i = 0; i < _groups.Count; i++)
            {
                OreSmeltGroup group = _groups[i];
                group.Options.Sort((a, b) => a.PrimaryRecipeId.CompareTo(b.PrimaryRecipeId));
                if (group.Options.Count > 0)
                {
                    group.DefaultPrimaryOutputId = group.Options[0].OutputItemId;
                }
            }

            // 4. Register virtual direct recipe: Iron Ore -> Steel (never touches standby Iron Ingots)
            if (_groupsByOreId.TryGetValue(IronOreId, out OreSmeltGroup ironGroup) &&
                ironIngotRecipe != null &&
                steelRecipe != null)
            {
                int ingotsRequired = steelRecipe.ItemCounts[0];
                int ingotsPerIronBatch = ironIngotRecipe.ResultCounts[0];
                if (ingotsPerIronBatch > 0 && ingotsRequired > 0)
                {
                    int ironBatches = (ingotsRequired + ingotsPerIronBatch - 1) / ingotsPerIronBatch;
                    int directOreInput = ironBatches * ironIngotRecipe.ItemCounts[0];
                    int directSteelOutput = steelRecipe.ResultCounts[0];
                    int totalTimeTicks = ironBatches * ironIngotRecipe.TimeSpend + steelRecipe.TimeSpend;

                    var virtualSteel = new SmeltOption
                    {
                        OreItemId = IronOreId,
                        OutputItemId = SteelId,
                        InputCount = directOreInput,
                        OutputCount = directSteelOutput,
                        TimeSpendTicks = totalTimeTicks,
                        EnergyCostJoules = totalTimeTicks * ArcSmelterJoulesPerTick,
                        RequiredRecipeIds = new[] { ironIngotRecipe.ID, steelRecipe.ID },
                        PrimaryRecipeId = steelRecipe.ID,
                        IsVirtualDirect = true
                    };

                    ironGroup.Options.Add(virtualSteel);
                    logger?.LogInfo(
                        $"[Catalog] Registered virtual direct recipe: {directOreInput}x{GetItemName(IronOreId)} -> " +
                        $"{directSteelOutput}x{GetItemName(SteelId)} (Time={totalTimeTicks}t, Energy={virtualSteel.EnergyCostJoules / 1e6:F2} MJ, " +
                        $"Requires Recipes [{ironIngotRecipe.ID}, {steelRecipe.ID}])");
                }
            }
            else
            {
                logger?.LogWarning("[Catalog] Could not build virtual direct Iron Ore -> Steel recipe (missing Iron Ingot or Steel recipe in LDB).");
            }

            // Remove any ore groups that ended up with no smelting recipes
            for (int i = _groups.Count - 1; i >= 0; i--)
            {
                if (_groups[i].Options.Count == 0)
                {
                    _groupsByOreId.Remove(_groups[i].OreItemId);
                    _groups.RemoveAt(i);
                }
                else
                {
                    OreSmeltGroup g = _groups[i];
                    var branchSummaries = new List<string>(g.Options.Count);
                    for (int j = 0; j < g.Options.Count; j++)
                    {
                        SmeltOption o = g.Options[j];
                        string tag = o.IsVirtualDirect ? "[直通]" : $"[R{o.PrimaryRecipeId}]";
                        branchSummaries.Add($"{o.InputCount}->{o.OutputCount} {o.OutputName}{tag}");
                    }
                    logger?.LogInfo($"[Catalog] {g.OreName}({g.OreItemId}): {string.Join(", ", branchSummaries)}");
                }
            }

            IsInitialized = _groups.Count > 0;
            return IsInitialized;
        }

        public bool IsOptionUnlocked(SmeltOption option, GameHistoryData history, bool mockUnlockAll)
        {
            if (option == null)
                return false;

#if DEBUG
            if (mockUnlockAll)
                return true;
#endif

            if (history == null || option.RequiredRecipeIds == null || option.RequiredRecipeIds.Length == 0)
                return false;

            for (int i = 0; i < option.RequiredRecipeIds.Length; i++)
            {
                if (!history.RecipeUnlocked(option.RequiredRecipeIds[i]))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Resolves the effective smelting option for the current save without mutating saved config.
        /// If the configured product is locked in the current save, falls back in memory to the first unlocked
        /// primary product (or null if none are unlocked).
        /// </summary>
        public SmeltOption ResolveEffectiveOption(
            OreSmeltGroup group,
            int configuredTargetOutputId,
            GameHistoryData history,
            bool mockUnlockAll,
            out bool didFallback,
            out int missingConfiguredOutputId)
        {
            didFallback = false;
            missingConfiguredOutputId = 0;

            if (group == null || configuredTargetOutputId <= 0)
                return null;

            // Check if configured target exists and is unlocked in this save
            for (int i = 0; i < group.Options.Count; i++)
            {
                SmeltOption opt = group.Options[i];
                if (opt.OutputItemId == configuredTargetOutputId)
                {
                    if (IsOptionUnlocked(opt, history, mockUnlockAll))
                        return opt;
                    break;
                }
            }

            // Cross-save auto-fallback: pick the first unlocked native/primary option in memory
            didFallback = true;
            missingConfiguredOutputId = configuredTargetOutputId;

            for (int i = 0; i < group.Options.Count; i++)
            {
                SmeltOption opt = group.Options[i];
                if (IsOptionUnlocked(opt, history, mockUnlockAll))
                    return opt;
            }

            return null;
        }
    }
}
