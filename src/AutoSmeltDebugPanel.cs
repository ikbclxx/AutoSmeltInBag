using System.Collections.Generic;
using UnityEngine;

namespace AutoSmeltInBag
{
    /// <summary>
    /// Stage 1 draggable IMGUI floating debug & control console toggled with F9.
    /// Boundary fault injector controls are stripped automatically in Release builds via #if DEBUG.
    /// </summary>
    public sealed class AutoSmeltDebugPanel
    {
        private const int WindowId = 947201;

        private readonly AutoSmeltEngine _engine;
        private readonly List<TransactionLogEntry> _logBuffer = new List<TransactionLogEntry>(SmeltTelemetry.MaxLogEntries);

        private Rect _windowRect = new Rect(36f, 60f, 640f, 700f);
        private Vector2 _oreScrollPos;
        private Vector2 _logScrollPos;
        private bool _isVisible;
        private bool _stylesInitialized;

        private GUIStyle _headerStyle;
        private GUIStyle _sectionStyle;
        private GUIStyle _richLabelStyle;
        private GUIStyle _logLabelStyle;
        private GUIStyle _activeButtonStyle;
        private GUIStyle _normalButtonStyle;

        public bool IsVisible => _isVisible;

        public AutoSmeltDebugPanel(AutoSmeltEngine engine)
        {
            _engine = engine;
        }

        public void OnUpdate()
        {
            if (!_engine.Config.EnableDiagnosticPanel.Value)
            {
                _isVisible = false;
                return;
            }

            if (Input.GetKeyDown(KeyCode.F9))
            {
                _isVisible = !_isVisible;
                if (_isVisible)
                {
                    _engine.EnsureCatalogInitialized();
                }
            }
        }

        public void OnGUI()
        {
            if (!_isVisible || !_engine.Config.EnableDiagnosticPanel.Value)
                return;

            EnsureStyles();

            // Clamp window inside screen bounds
            _windowRect.width = Mathf.Min(640f, Screen.width - 20f);
#if DEBUG
            _windowRect.height = Mathf.Min(720f, Screen.height - 20f);
            string title = $"AutoSmeltInBag 便携熔炉控制台 v{PluginInfo.PLUGIN_VERSION} [DEBUG] (F9 显隐)";
#else
            _windowRect.height = Mathf.Min(600f, Screen.height - 20f);
            string title = $"AutoSmeltInBag 便携熔炉控制面板 v{PluginInfo.PLUGIN_VERSION} (F9 显隐)";
#endif
            _windowRect.x = Mathf.Clamp(_windowRect.x, 0f, Mathf.Max(0f, Screen.width - _windowRect.width));
            _windowRect.y = Mathf.Clamp(_windowRect.y, 0f, Mathf.Max(0f, Screen.height - _windowRect.height));

            _windowRect = GUI.Window(WindowId, _windowRect, DrawWindowContents, title);
        }

        private void EnsureStyles()
        {
            if (_stylesInitialized)
                return;

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                richText = true
            };

            _sectionStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(8, 8, 6, 6),
                margin = new RectOffset(0, 0, 4, 4)
            };

            _richLabelStyle = new GUIStyle(GUI.skin.label)
            {
                richText = true,
                wordWrap = true
            };

            _logLabelStyle = new GUIStyle(GUI.skin.label)
            {
                richText = true,
                fontSize = 12,
                wordWrap = true
            };

            _normalButtonStyle = new GUIStyle(GUI.skin.button)
            {
                richText = true
            };

            _activeButtonStyle = new GUIStyle(GUI.skin.button)
            {
                richText = true,
                fontStyle = FontStyle.Bold
            };

            _stylesInitialized = true;
        }

        private void DrawWindowContents(int id)
        {
            Player player = GameMain.mainPlayer;
            Mecha mecha = player?.mecha;
            StorageComponent pkg = player?.package;
            GameHistoryData history = GameMain.history;
            SmeltTelemetry t = _engine.Telemetry;
            AutoSmeltConfig cfg = _engine.Config;

            // 1. Real-time Status Probe
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label("<color=#7FD4FF>【1. 实时状态探针】</color>", _headerStyle);

            double energyMJ = mecha != null ? mecha.coreEnergy / 1e6 : 0.0;
            double capMJ = mecha != null ? mecha.coreEnergyCap / 1e6 : 0.0;
            double energyPct = (mecha != null && mecha.coreEnergyCap > 0) ? (mecha.coreEnergy / mecha.coreEnergyCap) * 100.0 : 0.0;

            string lockText;
            if (!cfg.UseMechaEnergy.Value)
                lockText = "<color=#AAAAAA>已绕过 (免费模式)</color>";
            else if (t.IsLowEnergyLocked)
                lockText = "<color=#FF6B6B>已触发 20% 低电休眠锁</color>";
            else
                lockText = "<color=#66FF99>正常供电</color>";

            int liveInhand = player != null ? player.inhandItemId : 0;
            string inhandText = liveInhand > 0
                ? $"<color=#FFCC44>保护触发 (ItemID={liveInhand}: {SmeltRecipeCatalog.GetItemName(liveInhand)})</color>"
                : "<color=#66FF99>空闲 (0)</color>";

            float repSpeed = mecha != null ? mecha.replicateSpeed : 1f;
            int liveCap = Mathf.Max(1, Mathf.RoundToInt(cfg.BaseBatchesPerTick.Value * repSpeed));

            GUILayout.Label(
                $"最近扫描耗时: <b>{t.LastScanMicroseconds:F1} μs</b>   |   累计批次数: <b>{t.TotalBatchesSmelted}</b>   |   状态: {t.LastSkipReason}",
                _richLabelStyle);
            GUILayout.Label(
                $"机甲电量: <b>{energyMJ:F2} / {capMJ:F2} MJ ({energyPct:F1}%)</b>   |   20% 休眠锁: {lockText}",
                _richLabelStyle);
            GUILayout.Label(
                $"抓物保护 (inhandItemId): {inhandText}",
                _richLabelStyle);
            GUILayout.Label(
                $"合成速度倍率 (replicateSpeed): <b>{repSpeed:F2}x</b>   |   单次批次数上限: <b>{liveCap}</b> (基础 {cfg.BaseBatchesPerTick.Value})",
                _richLabelStyle);
            GUILayout.EndVertical();

            // 2. Complete Functional Controls
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label("<color=#7FD4FF>【2. 功能开关与矿石目标产物】</color>", _headerStyle);

            GUILayout.BeginHorizontal();
            string enabledLabel = cfg.Enabled.Value
                ? "<color=#66FF99>● 总开关：已开启</color>"
                : "<color=#FF6B6B>○ 总开关：已关闭</color>";
            if (GUILayout.Button(enabledLabel, cfg.Enabled.Value ? _activeButtonStyle : _normalButtonStyle, GUILayout.Height(26f)))
            {
                cfg.Enabled.Value = !cfg.Enabled.Value;
                t.AddLog("设置", $"总开关切换为 {(cfg.Enabled.Value ? "开启" : "关闭")}");
            }

            string energyLabel = cfg.UseMechaEnergy.Value
                ? "<color=#FFD966>⚡ 机甲耗能：开启 (20%锁)</color>"
                : "<color=#AAAAAA>⚡ 机甲耗能：关闭 (免费)</color>";
            if (GUILayout.Button(energyLabel, cfg.UseMechaEnergy.Value ? _activeButtonStyle : _normalButtonStyle, GUILayout.Height(26f)))
            {
                cfg.UseMechaEnergy.Value = !cfg.UseMechaEnergy.Value;
                t.AddLog("设置", $"机甲耗能切换为 {(cfg.UseMechaEnergy.Value ? "开启" : "关闭(免费)")}");
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            bool newPopup = GUILayout.Toggle(cfg.ShowPopupTip.Value, " 产物气泡提示");
            if (newPopup != cfg.ShowPopupTip.Value) cfg.ShowPopupTip.Value = newPopup;

            bool newStats = GUILayout.Toggle(cfg.RecordPlanetStatistics.Value, " 同步星球产耗统计");
            if (newStats != cfg.RecordPlanetStatistics.Value) cfg.RecordPlanetStatistics.Value = newStats;

            bool newEchoLog = GUILayout.Toggle(cfg.EchoLogsToConsole.Value, " 写入 BepInEx 日志");
            if (newEchoLog != cfg.EchoLogsToConsole.Value) cfg.EchoLogsToConsole.Value = newEchoLog;
            GUILayout.EndHorizontal();

            // Ore target branch buttons
            _oreScrollPos = GUILayout.BeginScrollView(_oreScrollPos, GUILayout.Height(185f));
            if (!_engine.Catalog.IsInitialized)
            {
                GUILayout.Label("<color=#FFCC44>LDB 配方尚未加载（请等待游戏初始化完成）...</color>", _richLabelStyle);
            }
            else
            {
                bool mockUnlock = _engine.DebugMockUnlockAllBranches;
                for (int i = 0; i < _engine.Catalog.Groups.Count; i++)
                {
                    OreSmeltGroup group = _engine.Catalog.Groups[i];
                    int bagCount = pkg != null ? pkg.GetItemCount(group.OreItemId) : 0;
                    int configuredOutputId = cfg.GetConfiguredTargetOutput(group);
                    SmeltOption effective = _engine.Catalog.ResolveEffectiveOption(
                        group,
                        configuredOutputId,
                        history,
                        mockUnlock,
                        out bool didFallback,
                        out int missingOutputId);

                    GUILayout.BeginHorizontal();
                    string oreTitle = $"<b>{group.OreName}</b> <color=#BBBBBB>(x{bagCount})</color>";
                    GUILayout.Label(oreTitle, _richLabelStyle, GUILayout.Width(135f));

                    // Pause button
                    bool isPaused = configuredOutputId == 0;
                    string pauseText = isPaused ? "<color=#FF9999>[暂停]</color>" : "暂停";
                    if (GUILayout.Button(pauseText, isPaused ? _activeButtonStyle : _normalButtonStyle, GUILayout.Width(56f)))
                    {
                        cfg.SetConfiguredTargetOutput(group.OreItemId, 0);
                        t.AddLog("设置", $"{group.OreName} 设为 [暂停]");
                    }

                    int unlockedShown = 0;
                    for (int j = 0; j < group.Options.Count; j++)
                    {
                        SmeltOption opt = group.Options[j];
                        if (!_engine.Catalog.IsOptionUnlocked(opt, history, mockUnlock))
                            continue;

                        unlockedShown++;
                        bool isConfiguredSelected = configuredOutputId == opt.OutputItemId;
                        bool isEffectiveActive = effective != null && effective.OutputItemId == opt.OutputItemId;

                        string badge = opt.IsVirtualDirect ? "直通" : $"{opt.InputCount}:{opt.OutputCount}";
                        string btnText = $"{opt.OutputName}({badge})";
                        if (isConfiguredSelected)
                            btnText = $"<color=#66FF99>[{btnText}]</color>";
                        else if (didFallback && isEffectiveActive)
                            btnText = $"<color=#FFCC44>[回退:{btnText}]</color>";

                        if (GUILayout.Button(btnText, (isConfiguredSelected || isEffectiveActive) ? _activeButtonStyle : _normalButtonStyle, GUILayout.ExpandWidth(false)))
                        {
                            cfg.SetConfiguredTargetOutput(group.OreItemId, opt.OutputItemId);
                            t.AddLog("设置", $"{group.OreName} 目标切换为 [{opt.OutputName}]");
                        }
                    }

                    if (unlockedShown == 0)
                    {
                        GUILayout.Label("<color=#999999>(当前存档无已解锁冶炼分支)</color>", _richLabelStyle);
                    }
                    else if (didFallback)
                    {
                        GUILayout.Label(
                            $"<color=#FFCC44>※配置[{SmeltRecipeCatalog.GetItemName(missingOutputId)}]未解锁</color>",
                            _richLabelStyle);
                    }

                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            // 3. Scheduler / Scan Frequency
            GUILayout.BeginVertical(_sectionStyle);
#if DEBUG
            GUILayout.Label("<color=#7FD4FF>【3. 单步调度器 (#if DEBUG)】</color>", _headerStyle);

            GUILayout.BeginHorizontal();
            _engine.DebugPauseScheduledScan = GUILayout.Toggle(_engine.DebugPauseScheduledScan, " 暂停定时扫描", GUILayout.Width(130f));
            if (GUILayout.Button("单步执行 1 轮 (Step Once)", GUILayout.Height(24f), GUILayout.Width(210f)))
            {
                _engine.ExecuteStepOnce();
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
#else
            GUILayout.Label("<color=#7FD4FF>【3. 扫描频率与吞吐设置】</color>", _headerStyle);
#endif

            GUILayout.BeginHorizontal();
            int currentInterval = cfg.ScanIntervalTicks.Value;
            GUILayout.Label($"扫描间隔: <b>{currentInterval}</b> 帧 ({currentInterval / 60.0f:F2}s)", _richLabelStyle, GUILayout.Width(175f));
            int nextInterval = Mathf.RoundToInt(GUILayout.HorizontalSlider(currentInterval, 1f, 120f));
            if (nextInterval != currentInterval)
            {
                cfg.ScanIntervalTicks.Value = Mathf.Clamp(nextInterval, 1, 120);
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            int currentBaseBatches = cfg.BaseBatchesPerTick.Value;
            GUILayout.Label($"基础单轮批数: <b>{currentBaseBatches}</b> 批", _richLabelStyle, GUILayout.Width(175f));
            int nextBaseBatches = Mathf.RoundToInt(GUILayout.HorizontalSlider(currentBaseBatches, 1f, 20f));
            if (nextBaseBatches != currentBaseBatches)
            {
                cfg.BaseBatchesPerTick.Value = Mathf.Clamp(nextBaseBatches, 1, 20);
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

#if DEBUG
            // 4. Boundary Fault Injector (DEBUG build only; stripped in Release)
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label("<color=#FFCC44>【4. 边界故障注入器 (#if DEBUG)】</color>", _headerStyle);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("设为 19% 电量"))
            {
                if (mecha != null)
                {
                    mecha.coreEnergy = mecha.coreEnergyCap * 0.19;
                    t.AddLog("调试", $"注入电量 -> 19% ({mecha.coreEnergy / 1e6:F2} MJ)");
                }
            }
            if (GUILayout.Button("设为 21% 电量"))
            {
                if (mecha != null)
                {
                    mecha.coreEnergy = mecha.coreEnergyCap * 0.21;
                    t.AddLog("调试", $"注入电量 -> 21% ({mecha.coreEnergy / 1e6:F2} MJ)");
                }
            }
            if (GUILayout.Button("一键充满"))
            {
                if (mecha != null)
                {
                    mecha.coreEnergy = mecha.coreEnergyCap;
                    t.AddLog("调试", $"注入电量 -> 100% ({mecha.coreEnergy / 1e6:F2} MJ)");
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("+50 满增产(4级)铁矿"))
            {
                if (pkg != null)
                {
                    int added = pkg.AddItemStacked(SmeltRecipeCatalog.IronOreId, 50, 200, out _);
                    t.AddLog("调试", $"注入满增产铁矿: 实际放入 {added}/50 (inc={added * 4})");
                }
            }
            if (GUILayout.Button("+20 金伯利矿石(1出2测试)"))
            {
                if (pkg != null)
                {
                    int added = pkg.AddItemStacked(SmeltRecipeCatalog.KimberliteOreId, 20, 0, out _);
                    t.AddLog("调试", $"注入金伯利矿石: 实际放入 {added}/20");
                }
            }
            GUILayout.EndHorizontal();

            bool nextMock = GUILayout.Toggle(_engine.DebugMockUnlockAllBranches, " Mock 强制解锁全部冶炼分支（取消勾选可验证跨档自动降级）");
            if (nextMock != _engine.DebugMockUnlockAllBranches)
            {
                _engine.DebugMockUnlockAllBranches = nextMock;
            }
            GUILayout.EndVertical();
#endif

            // Transaction Log (latest 15 entries)
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.BeginHorizontal();
#if DEBUG
            GUILayout.Label($"<color=#7FD4FF>【5. 环形事务日志 (最近 {SmeltTelemetry.MaxLogEntries} 条)】</color>", _headerStyle);
#else
            GUILayout.Label($"<color=#7FD4FF>【4. 运行事务日志 (最近 {SmeltTelemetry.MaxLogEntries} 条)】</color>", _headerStyle);
#endif
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("清空日志", GUILayout.Width(72f)))
            {
                t.ClearLogs();
            }
            GUILayout.EndHorizontal();

            t.CopyLogs(_logBuffer);
            _logScrollPos = GUILayout.BeginScrollView(_logScrollPos, GUILayout.ExpandHeight(true));
            if (_logBuffer.Count == 0)
            {
                GUILayout.Label("<color=#888888>暂无事务日志...</color>", _logLabelStyle);
            }
            else
            {
                // Show newest first for easy real-time inspection
                for (int i = _logBuffer.Count - 1; i >= 0; i--)
                {
                    TransactionLogEntry e = _logBuffer[i];
                    string color = GetCategoryColor(e.Category);
                    GUILayout.Label($"<color=#999999>[{e.Timestamp}]</color> <color={color}>[{e.Category}]</color> {e.Message}", _logLabelStyle);
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            // Drag handle along window title bar
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 24f));
        }

        private static string GetCategoryColor(string category)
        {
            switch (category)
            {
                case "熔炼": return "#66FF99";
                case "低电": return "#FF6B6B";
                case "降级": return "#FFCC44";
                case "满包": return "#FFA94D";
                case "回滚": return "#FF5555";
                case "保护": return "#74C0FC";
                case "异常": return "#FF4444";
                default: return "#CCCCCC";
            }
        }
    }
}
