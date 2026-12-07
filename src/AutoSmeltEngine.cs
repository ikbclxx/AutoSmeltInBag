using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using UnityEngine;

namespace AutoSmeltInBag
{
    /// <summary>
    /// Core background smelting engine with 6 safety constraints:
    /// 1) Configurable interval & replicateSpeed-scaled batch cap
    /// 2) Player alive & inhandItemId drag protection
    /// 3) Optional mecha energy consumption (360 kW baseline) & 20% reserve lock
    /// 4) Pre-check space simulation, lossless inc inheritance, and full-bag transactional rollback
    /// 5) Optional UIItemup popup & planet production/consumption stats
    /// 6) Cross-save in-memory fallback when configured target recipe is locked
    /// </summary>
    public sealed class AutoSmeltEngine
    {
        public const double LowEnergyReserveRatio = 0.20;

        private readonly AutoSmeltConfig _config;
        private readonly SmeltRecipeCatalog _catalog;
        private readonly SmeltTelemetry _telemetry;
        private readonly ManualLogSource _logger;
        private readonly Stopwatch _stopwatch = new Stopwatch();

        // Reused buffers to avoid per-scan GC allocations
        private readonly Dictionary<int, int> _scanPopupCounts = new Dictionary<int, int>();
        private readonly List<OreBatchSummary> _scanSummaries = new List<OreBatchSummary>(8);
        private readonly HashSet<string> _loggedFallbacks = new HashSet<string>();
        private readonly HashSet<int> _loggedFullBagOres = new HashSet<int>();
        private readonly HashSet<int> _seenOreIdsInSave = new HashSet<int>();

        public event Action OnLowEnergyLockChanged;
        public event Action OnSeenOresChanged;

        private int _tickCounter;
        private int _oreRotationOffset;
        private bool _wasLowEnergyLocked;
#if DEBUG
        private bool _debugPauseScheduledScan;
        private bool _debugMockUnlockAllBranches;
#endif

        private struct OreBatchSummary
        {
            public int OreItemId;
            public int OutputItemId;
            public int ConsumedCount;
            public int ProducedCount;
            public int TakenInc;
            public int OutputInc;
            public double EnergyUsedJoules;
        }

        public AutoSmeltConfig Config => _config;
        public SmeltRecipeCatalog Catalog => _catalog;
        public SmeltTelemetry Telemetry => _telemetry;

#if DEBUG
        public bool DebugPauseScheduledScan
        {
            get => _debugPauseScheduledScan;
            set => _debugPauseScheduledScan = value;
        }
#endif

        public bool DebugMockUnlockAllBranches
        {
#if DEBUG
            get => _debugMockUnlockAllBranches;
            set
            {
                if (_debugMockUnlockAllBranches != value)
                {
                    _debugMockUnlockAllBranches = value;
                    _loggedFallbacks.Clear();
                    _telemetry.AddLog("调试", value
                        ? "已开启 Mock 强制解锁全部冶炼分支"
                        : "已关闭 Mock 解锁，将按当前存档科技重新校验/降级");
                }
            }
#else
            get => false;
            set { }
#endif
        }

        public AutoSmeltEngine(
            AutoSmeltConfig config,
            SmeltRecipeCatalog catalog,
            SmeltTelemetry telemetry,
            ManualLogSource logger)
        {
            _config = config;
            _catalog = catalog;
            _telemetry = telemetry;
            _logger = logger;
        }

        public void EnsureCatalogInitialized()
        {
            if (_catalog.IsInitialized)
                return;

            if (_catalog.BuildFromLdb(_logger))
            {
                _config.BindCatalogTargets(_catalog);
                _telemetry.AddLog("系统", $"已从 LDB 动态加载 {_catalog.Groups.Count} 类矿石冶炼配方");
            }
        }

        public void ResetForSaveChange(string reason)
        {
            _tickCounter = 0;
            _oreRotationOffset = 0;
            bool prevLock = _wasLowEnergyLocked;
            _wasLowEnergyLocked = false;
            _loggedFallbacks.Clear();
            _loggedFullBagOres.Clear();
            _seenOreIdsInSave.Clear();
            _telemetry.ResetSessionTelemetry();
            if (prevLock)
            {
                OnLowEnergyLockChanged?.Invoke();
            }
            if (!string.IsNullOrEmpty(reason))
            {
                _telemetry.AddLog("系统", reason);
            }
        }

        public bool HasSeenOreInCurrentSave(int oreItemId)
        {
            return _seenOreIdsInSave.Contains(oreItemId);
        }

        public bool RecordSeenOresFromPackage(StorageComponent pkg)
        {
            if (pkg == null || !_catalog.IsInitialized)
                return false;

            bool changed = false;
            for (int i = 0; i < _catalog.Groups.Count; i++)
            {
                int oreId = _catalog.Groups[i].OreItemId;
                if (!_seenOreIdsInSave.Contains(oreId) && pkg.GetItemCount(oreId) > 0)
                {
                    _seenOreIdsInSave.Add(oreId);
                    changed = true;
                }
            }

            if (changed)
            {
                OnSeenOresChanged?.Invoke();
            }

            return changed;
        }

        public void SyncLiveLowEnergyState(Player player)
        {
            Mecha mecha = player?.mecha;
            if (mecha == null)
                return;

            bool useEnergy = _config.UseMechaEnergy.Value;
            bool locked = useEnergy && mecha.coreEnergyCap > 0 && mecha.coreEnergy <= mecha.coreEnergyCap * LowEnergyReserveRatio;
            if (_telemetry.IsLowEnergyLocked != locked)
            {
                _telemetry.IsLowEnergyLocked = locked;
                _wasLowEnergyLocked = locked;
                OnLowEnergyLockChanged?.Invoke();
            }
        }

        public void OnPlayerGameTick(Player player, long time)
        {
            if (player == null || !GameMain.isRunning || GameMain.isPaused || GameMain.isEnded)
                return;

            if (!ReferenceEquals(player, GameMain.mainPlayer))
                return;

            if (!_catalog.IsInitialized)
            {
                EnsureCatalogInitialized();
                if (!_catalog.IsInitialized)
                    return;
            }

            // Keep live drag protection probe fresh even between scheduled ticks
            _telemetry.InhandItemId = player.inhandItemId;
            _telemetry.IsInhandProtected = player.inhandItemId > 0;

            if (!_config.Enabled.Value)
            {
                _telemetry.LastSkipReason = "总开关已关闭";
                return;
            }

#if DEBUG
            if (_debugPauseScheduledScan)
            {
                _telemetry.LastSkipReason = "定时扫描已暂停 (等待单步)";
                return;
            }
#endif

            int interval = Mathf.Clamp(_config.ScanIntervalTicks.Value, 1, 120);
            _tickCounter++;
            if (_tickCounter < interval)
                return;

            _tickCounter = 0;
            ExecuteScan(player, isManualStep: false);
        }

#if DEBUG
        public void ExecuteStepOnce()
        {
            Player player = GameMain.mainPlayer;
            if (player == null || !GameMain.isRunning || GameMain.isEnded)
            {
                _telemetry.AddLog("调试", "单步执行失败：当前未进入游戏存档");
                return;
            }

            EnsureCatalogInitialized();
            if (!_catalog.IsInitialized)
            {
                _telemetry.AddLog("调试", "单步执行失败：LDB 配方尚未加载");
                return;
            }

            if (!_config.Enabled.Value)
            {
                _telemetry.AddLog("调试", "单步执行已跳过：请先开启 [总开关]");
                _telemetry.LastSkipReason = "总开关已关闭";
                return;
            }

            ExecuteScan(player, isManualStep: true);
        }
#endif

        private void ExecuteScan(Player player, bool isManualStep)
        {
            _stopwatch.Restart();
            _scanPopupCounts.Clear();
            _scanSummaries.Clear();

            try
            {
                // Constraint 2: Player alive, package & mecha valid
                if (player == null || !player.isAlive || player.package == null || player.mecha == null)
                {
                    _telemetry.LastSkipReason = "玩家未存活或背包不可用";
                    _telemetry.LastBatchesExecuted = 0;
                    return;
                }

                // Constraint 2b: Mouse drag / in-hand item protection
                _telemetry.InhandItemId = player.inhandItemId;
                if (player.inhandItemId > 0)
                {
                    _telemetry.IsInhandProtected = true;
                    _telemetry.LastSkipReason = $"抓物保护中 (ItemID={player.inhandItemId})";
                    _telemetry.LastBatchesExecuted = 0;
                    if (isManualStep)
                    {
                        _telemetry.AddLog("保护", $"鼠标正抓持物品 {SmeltRecipeCatalog.GetItemName(player.inhandItemId)}，跳过本次扫描");
                    }
                    return;
                }
                _telemetry.IsInhandProtected = false;

                StorageComponent pkg = player.package;
                Mecha mecha = player.mecha;
                GameHistoryData history = GameMain.history;

                // Constraint 1: Replicate-speed scaled throughput cap
                int maxBatches = Mathf.Max(1, Mathf.RoundToInt(_config.BaseBatchesPerTick.Value * mecha.replicateSpeed));
                _telemetry.LastMaxBatchesCap = maxBatches;

                bool useEnergy = _config.UseMechaEnergy.Value;
                double reserveFloor = mecha.coreEnergyCap * LowEnergyReserveRatio;
                bool mockUnlockAll = DebugMockUnlockAllBranches;

                int groupCount = _catalog.Groups.Count;
                if (groupCount == 0)
                {
                    _telemetry.LastSkipReason = "无可用冶炼配方";
                    _telemetry.LastBatchesExecuted = 0;
                    return;
                }

                int totalBatchesThisScan = 0;
                int activeFallbackCount = 0;
                bool hitLowEnergyLock = false;

                int startIdx = _oreRotationOffset % groupCount;
                _oreRotationOffset = (_oreRotationOffset + 1) % groupCount;

                for (int offset = 0; offset < groupCount; offset++)
                {
                    OreSmeltGroup group = _catalog.Groups[(startIdx + offset) % groupCount];
                    int oreCountInBag = pkg.GetItemCount(group.OreItemId);
                    if (oreCountInBag > 0 && _seenOreIdsInSave.Add(group.OreItemId))
                    {
                        OnSeenOresChanged?.Invoke();
                    }

                    int configuredTarget = _config.GetConfiguredTargetOutput(group);

                    SmeltOption option = _catalog.ResolveEffectiveOption(
                        group,
                        configuredTarget,
                        history,
                        mockUnlockAll,
                        out bool didFallback,
                        out int missingOutputId);

                    if (didFallback)
                    {
                        activeFallbackCount++;
                        string effectiveLabel = option != null ? option.OutputName : "暂停";
                        string fallbackKey = $"{group.OreItemId}:{missingOutputId}->{option?.OutputItemId ?? 0}";
                        if (_loggedFallbacks.Add(fallbackKey) || isManualStep)
                        {
                            _telemetry.AddLog(
                                "降级",
                                $"{group.OreName} 目标[{SmeltRecipeCatalog.GetItemName(missingOutputId)}]未解锁，内存回退至[{effectiveLabel}]");
                        }
                    }

                    if (option == null || totalBatchesThisScan >= maxBatches)
                        continue;

                    int oreConsumed = 0;
                    int outProduced = 0;
                    int sumTakenInc = 0;
                    int sumOutInc = 0;
                    double sumEnergyUsed = 0.0;

                    while (totalBatchesThisScan < maxBatches)
                    {
                        if (pkg.GetItemCount(option.OreItemId) < option.InputCount)
                            break;

                        // Constraint 3: Energy reserve check (20% floor)
                        if (useEnergy && (mecha.coreEnergy - option.EnergyCostJoules) < reserveFloor)
                        {
                            hitLowEnergyLock = true;
                            if (!_wasLowEnergyLocked || isManualStep)
                            {
                                double pct = mecha.coreEnergyCap > 0 ? (mecha.coreEnergy / mecha.coreEnergyCap) * 100.0 : 0.0;
                                _telemetry.AddLog(
                                    "低电",
                                    $"电量 {pct:F1}% 触发20%安全锁，拦截 {group.OreName}->{option.OutputName} (需 {option.EnergyCostJoules / 1e6:F2} MJ)");
                            }
                            break;
                        }

                        // Constraint 4a: Space pre-check (respects grid.filter, StackSize & volume expansion like 1->2)
                        if (!HasSpaceAfterConsuming(pkg, option.OreItemId, option.InputCount, option.OutputItemId, option.OutputCount))
                        {
                            if (_loggedFullBagOres.Add(option.OreItemId) || isManualStep)
                            {
                                _telemetry.AddLog(
                                    "满包",
                                    $"背包空间不足，跳过 {option.InputCount}x{group.OreName} -> {option.OutputCount}x{option.OutputName}");
                            }
                            break;
                        }
                        _loggedFullBagOres.Remove(option.OreItemId);

                        // Constraint 4b: Deduct ore from tail of package (verified ref/out signature)
                        int takeId = option.OreItemId;
                        int takeCount = option.InputCount;
                        pkg.TakeTailItems(ref takeId, ref takeCount, out int takenInc, false);

                        if (takeCount < option.InputCount)
                        {
                            // Unexpected partial take: restore immediately and stop
                            if (takeCount > 0)
                            {
                                pkg.AddItemStacked(option.OreItemId, takeCount, takenInc, out _);
                            }
                            break;
                        }

                        // Constraint 4c: Lossless proliferator (inc) inheritance, capped at 4 per output item
                        int outInc = ComputeInheritedInc(takenInc, option.InputCount, option.OutputCount);

                        // Constraint 4d: Add product & verify exact inserted count (verified AddItemStacked returns addedCount)
                        int addedCount = pkg.AddItemStacked(option.OutputItemId, option.OutputCount, outInc, out int _);
                        if (addedCount < option.OutputCount)
                        {
                            // Transactional rollback: remove any partial output, then restore original ore + original inc
                            if (addedCount > 0)
                            {
                                int undoId = option.OutputItemId;
                                int undoCount = addedCount;
                                pkg.TakeTailItems(ref undoId, ref undoCount, out _, false);
                            }
                            pkg.AddItemStacked(option.OreItemId, takeCount, takenInc, out _);

                            _telemetry.AddLog(
                                "回滚",
                                $"放入 {option.OutputName} 仅成功 {addedCount}/{option.OutputCount}，已完整退回 {takeCount}x{group.OreName} (inc={takenInc})");
                            break;
                        }

                        // Deduct mecha energy only after item transaction succeeded
                        if (useEnergy)
                        {
                            mecha.UseEnergy(option.EnergyCostJoules);
                            sumEnergyUsed += option.EnergyCostJoules;
                        }

                        // Optional planet production/consumption stats
                        if (_config.RecordPlanetStatistics.Value)
                        {
                            RecordPlanetStats(player, option.OreItemId, option.InputCount, option.OutputItemId, option.OutputCount);
                        }

                        oreConsumed += option.InputCount;
                        outProduced += option.OutputCount;
                        sumTakenInc += takenInc;
                        sumOutInc += outInc;
                        totalBatchesThisScan++;
                        _telemetry.TotalBatchesSmelted++;

                        if (_config.ShowPopupTip.Value)
                        {
                            _scanPopupCounts.TryGetValue(option.OutputItemId, out int existing);
                            _scanPopupCounts[option.OutputItemId] = existing + option.OutputCount;
                        }
                    }

                    if (outProduced > 0)
                    {
                        _scanSummaries.Add(new OreBatchSummary
                        {
                            OreItemId = option.OreItemId,
                            OutputItemId = option.OutputItemId,
                            ConsumedCount = oreConsumed,
                            ProducedCount = outProduced,
                            TakenInc = sumTakenInc,
                            OutputInc = sumOutInc,
                            EnergyUsedJoules = sumEnergyUsed
                        });
                    }
                }

                // Emit aggregated UIItemup notifications if enabled
                if (_config.ShowPopupTip.Value && _scanPopupCounts.Count > 0)
                {
                    foreach (var kv in _scanPopupCounts)
                    {
                        if (kv.Value > 0)
                        {
                            UIItemup.Up(kv.Key, kv.Value);
                        }
                    }
                }

                // Emit concise ring-buffer transaction logs
                for (int i = 0; i < _scanSummaries.Count; i++)
                {
                    OreBatchSummary s = _scanSummaries[i];
                    string incInfo = (s.TakenInc > 0 || s.OutputInc > 0) ? $", inc {s.TakenInc}->{s.OutputInc}" : string.Empty;
                    string energyInfo = useEnergy ? $", -{s.EnergyUsedJoules / 1e6:F2} MJ" : ", 免费";
                    _telemetry.AddLog(
                        "熔炼",
                        $"{s.ConsumedCount}x{SmeltRecipeCatalog.GetItemName(s.OreItemId)} -> {s.ProducedCount}x{SmeltRecipeCatalog.GetItemName(s.OutputItemId)}{incInfo}{energyInfo}");
                }

                bool prevLock = _telemetry.IsLowEnergyLocked;
                bool isNowLowEnergyLocked = useEnergy && (hitLowEnergyLock || mecha.coreEnergy <= reserveFloor);
                _telemetry.IsLowEnergyLocked = isNowLowEnergyLocked;
                _wasLowEnergyLocked = isNowLowEnergyLocked;
                if (prevLock != isNowLowEnergyLocked)
                {
                    OnLowEnergyLockChanged?.Invoke();
                }
                _telemetry.ActiveFallbackCount = activeFallbackCount;
                _telemetry.LastBatchesExecuted = totalBatchesThisScan;

                if (totalBatchesThisScan > 0)
                {
                    _telemetry.LastSkipReason = $"本轮完成 {totalBatchesThisScan}/{maxBatches} 批";
                }
                else if (isNowLowEnergyLocked)
                {
                    _telemetry.LastSkipReason = "20% 低电量休眠锁拦截";
                }
                else
                {
                    _telemetry.LastSkipReason = isManualStep ? "单步扫描无可执行矿石" : "空闲 (无可熔炼矿石)";
                    if (isManualStep && !hitLowEnergyLock)
                    {
                        _telemetry.AddLog("调试", "单步扫描完成：当前背包无可转换的已启用矿石");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"[Engine] Exception during ExecuteScan: {ex}");
                _telemetry.AddLog("异常", ex.Message);
                _telemetry.LastSkipReason = "执行异常";
            }
            finally
            {
                _stopwatch.Stop();
                _telemetry.LastScanMicroseconds = _stopwatch.ElapsedTicks * 1_000_000.0 / Stopwatch.Frequency;
            }
        }

        public static int ComputeInheritedInc(int takenInc, int inputCount, int outputCount)
        {
            if (takenInc <= 0 || inputCount <= 0 || outputCount <= 0)
                return 0;

            long scaled = ((long)takenInc * outputCount) / inputCount;
            int maxAllowed = outputCount * 4;
            if (scaled > maxAllowed)
                return maxAllowed;
            return scaled < 0 ? 0 : (int)scaled;
        }

        /// <summary>
        /// Simulates removing inputCount of oreId from the tail of pkg (matching TakeTailItems with useBan=false)
        /// and verifies there is sufficient remaining/freed capacity for outputCount of outputId while respecting grid.filter.
        /// </summary>
        public static bool HasSpaceAfterConsuming(
            StorageComponent pkg,
            int oreId,
            int inputCount,
            int outputId,
            int outputCount)
        {
            if (pkg == null || pkg.grids == null || pkg.size <= 0)
                return false;

            if (inputCount <= 0 || outputCount <= 0)
                return false;

            int limit = Mathf.Min(pkg.size, pkg.grids.Length);
            int outputStackSize = GetItemStackSize(outputId);

            int remainingToTake = inputCount;
            int newlyFreedUnfilteredSlots = 0;

            for (int i = limit - 1; i >= 0 && remainingToTake > 0; i--)
            {
                StorageComponent.GRID grid = pkg.grids[i];
                if (grid.itemId == oreId && grid.count > 0)
                {
                    if (grid.count <= remainingToTake)
                    {
                        remainingToTake -= grid.count;
                        if (grid.filter == 0)
                        {
                            newlyFreedUnfilteredSlots++;
                        }
                    }
                    else
                    {
                        remainingToTake = 0;
                    }
                }
            }

            if (remainingToTake > 0)
                return false;

            long availableCapacity = (long)newlyFreedUnfilteredSlots * outputStackSize;
            if (availableCapacity >= outputCount)
                return true;

            for (int i = 0; i < limit; i++)
            {
                StorageComponent.GRID grid = pkg.grids[i];
                if (grid.itemId == outputId)
                {
                    int stack = grid.stackSize > 0 ? grid.stackSize : outputStackSize;
                    int room = stack - grid.count;
                    if (room > 0)
                    {
                        availableCapacity += room;
                        if (availableCapacity >= outputCount)
                            return true;
                    }
                }
                else if (grid.itemId == 0 && (grid.filter == 0 || grid.filter == outputId))
                {
                    availableCapacity += outputStackSize;
                    if (availableCapacity >= outputCount)
                        return true;
                }
            }

            return availableCapacity >= outputCount;
        }

        private static int GetItemStackSize(int itemId)
        {
            if (itemId > 0 && StorageComponent.itemStackCount != null && itemId < StorageComponent.itemStackCount.Length)
            {
                int cached = StorageComponent.itemStackCount[itemId];
                if (cached > 0)
                    return cached;
            }

            ItemProto proto = LDB.items?.Select(itemId);
            if (proto != null && proto.StackSize > 0)
                return proto.StackSize;

            return 100;
        }

        private static void RecordPlanetStats(Player player, int oreId, int consumedCount, int outputId, int producedCount)
        {
            PlanetFactory factory = player.factory;
            if (factory == null)
                return;

            FactoryProductionStat[] pool = GameMain.statistics?.production?.factoryStatPool;
            if (pool == null || factory.index < 0 || factory.index >= pool.Length)
                return;

            FactoryProductionStat stat = pool[factory.index];
            if (stat == null)
                return;

            if (stat.consumeRegister != null && oreId >= 0 && oreId < stat.consumeRegister.Length)
            {
                stat.consumeRegister[oreId] += consumedCount;
            }

            if (stat.productRegister != null && outputId >= 0 && outputId < stat.productRegister.Length)
            {
                stat.productRegister[outputId] += producedCount;
            }
        }
    }
}
