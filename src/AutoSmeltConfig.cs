using System.Collections.Generic;
using BepInEx.Configuration;

namespace AutoSmeltInBag
{
    public sealed class AutoSmeltConfig
    {
        private const int UnsetSentinel = -1;

        private readonly ConfigFile _configFile;
        private readonly Dictionary<int, ConfigEntry<int>> _oreTargetEntries = new Dictionary<int, ConfigEntry<int>>();

        public ConfigEntry<bool> Enabled { get; }
        public ConfigEntry<bool> UseMechaEnergy { get; }
        public ConfigEntry<int> ScanIntervalTicks { get; }
        public ConfigEntry<int> BaseBatchesPerTick { get; }
        public ConfigEntry<bool> ShowPopupTip { get; }
        public ConfigEntry<bool> RecordPlanetStatistics { get; }
        public ConfigEntry<bool> EnableDiagnosticPanel { get; }
        public ConfigEntry<bool> EchoLogsToConsole { get; }

        public AutoSmeltConfig(ConfigFile configFile)
        {
            _configFile = configFile;

            Enabled = configFile.Bind(
                "General",
                "Enabled",
                true,
                "总开关：是否启用背包便携熔炉后台自动冶炼。");

            UseMechaEnergy = configFile.Bind(
                "General",
                "UseMechaEnergy",
                true,
                "机甲耗能开关：开启时按电弧熔炉功耗(360kW)消耗机甲能量并启用20%低电量安全锁；关闭时免费熔炼。");

            ScanIntervalTicks = configFile.Bind(
                "General",
                "ScanIntervalTicks",
                30,
                new ConfigDescription(
                    "后台扫描间隔（帧/Tick，60 Tick = 1 秒，默认 30 Tick = 0.5 秒）。",
                    new AcceptableValueRange<int>(1, 120)));

            BaseBatchesPerTick = configFile.Bind(
                "General",
                "BaseBatchesPerTick",
                4,
                new ConfigDescription(
                    "基础单次扫描批次数上限，实际单次上限 = Round(BaseBatchesPerTick * mecha.replicateSpeed)。",
                    new AcceptableValueRange<int>(1, 50)));

            ShowPopupTip = configFile.Bind(
                "General",
                "ShowPopupTip",
                false,
                "是否在每次转换产物时调用 UIItemup 弹出获得物品提示（默认关闭以防刷屏）。");

            RecordPlanetStatistics = configFile.Bind(
                "General",
                "RecordPlanetStatistics",
                true,
                "若玩家位于拥有工厂的星球，是否将便携熔炉的产耗同步记录至当前星球生产统计。");

            EnableDiagnosticPanel = configFile.Bind(
                "UI",
                "EnableControlPanel",
                true,
                "是否允许按 F9 打开便携熔炉控制与日志面板。");

            EchoLogsToConsole = configFile.Bind(
                "Logging",
                "EchoLogsToBepInEx",
                true,
                "是否将熔炼/低电/降级/满包/回滚等事务日志实时写入 BepInEx 日志与控制台。");
        }

        public void BindCatalogTargets(SmeltRecipeCatalog catalog)
        {
            if (catalog == null || !catalog.IsInitialized)
                return;

            for (int i = 0; i < catalog.Groups.Count; i++)
            {
                OreSmeltGroup group = catalog.Groups[i];
                if (_oreTargetEntries.ContainsKey(group.OreItemId))
                    continue;

                int defaultValue = group.DefaultEnabled ? group.DefaultPrimaryOutputId : 0;
                ConfigEntry<int> entry = _configFile.Bind(
                    "OreTargets",
                    group.ConfigKey,
                    UnsetSentinel,
                    $"原矿 [{group.OreName}({group.OreItemId})] 的目标产物 ItemID；0 表示暂停，-1 表示使用默认值({defaultValue})。");

                if (entry.Value == UnsetSentinel)
                {
                    entry.Value = defaultValue;
                }

                _oreTargetEntries[group.OreItemId] = entry;
            }
        }

        public int GetConfiguredTargetOutput(OreSmeltGroup group)
        {
            if (group == null)
                return 0;

            if (_oreTargetEntries.TryGetValue(group.OreItemId, out ConfigEntry<int> entry))
            {
                if (entry.Value == UnsetSentinel)
                    return group.DefaultEnabled ? group.DefaultPrimaryOutputId : 0;
                return entry.Value;
            }

            return group.DefaultEnabled ? group.DefaultPrimaryOutputId : 0;
        }

        public void SetConfiguredTargetOutput(int oreItemId, int outputItemId)
        {
            if (_oreTargetEntries.TryGetValue(oreItemId, out ConfigEntry<int> entry))
            {
                entry.Value = outputItemId;
                _configFile.Save();
            }
        }
    }
}
