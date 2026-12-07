using System.Collections.Generic;
using UnityEngine;

namespace AutoSmeltInBag
{
    /// <summary>
    /// Legacy F9 IMGUI diagnostic panel (retired in v2.0, disabled by default).
    /// Only listens to F9 when Diagnostics.EnableDiagnosticPanel = true in config.
    /// In Release builds it is strictly read-only telemetry + transaction logs;
    /// fault injector & single-step scheduler exist only under #if DEBUG.
    /// </summary>
    public sealed class AutoSmeltDebugPanel
    {
        private const int WindowId = 947201;

        private readonly AutoSmeltEngine _engine;
        private readonly List<TransactionLogEntry> _logBuffer = new List<TransactionLogEntry>(SmeltTelemetry.MaxLogEntries);

        private Rect _windowRect = new Rect(36f, 60f, 620f, 520f);
        private Vector2 _logScrollPos;
        private bool _isVisible;
        private bool _stylesInitialized;

        private GUIStyle _headerStyle;
        private GUIStyle _sectionStyle;
        private GUIStyle _richLabelStyle;
        private GUIStyle _logLabelStyle;

        public bool IsVisible => _isVisible;

        public AutoSmeltDebugPanel(AutoSmeltEngine engine)
        {
            _engine = engine;
        }

        public void OnUpdate()
        {
            if (!_engine.Config.EnableDiagnosticPanel.Value)
            {
                if (_isVisible) _isVisible = false;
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

            _windowRect.width = Mathf.Min(620f, Screen.width - 20f);
#if DEBUG
            _windowRect.height = Mathf.Min(560f, Screen.height - 20f);
            string title = $"AutoSmeltInBag 诊断浮窗 v{PluginInfo.PLUGIN_VERSION} [DEBUG] (F9 隐藏)";
#else
            _windowRect.height = Mathf.Min(420f, Screen.height - 20f);
            string title = $"AutoSmeltInBag 只读诊断面板 v{PluginInfo.PLUGIN_VERSION} (F9 隐藏)";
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

            _stylesInitialized = true;
        }

        private void DrawWindowContents(int id)
        {
            Player player = GameMain.mainPlayer;
            Mecha mecha = player?.mecha;
            StorageComponent pkg = player?.package;
            SmeltTelemetry t = _engine.Telemetry;
            AutoSmeltConfig cfg = _engine.Config;

            // 1. Read-only Status Probe
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label("<color=#7FD4FF>【运行诊断探针 (只读)】</color>", _headerStyle);

            double energyMJ = mecha != null ? mecha.coreEnergy / 1e6 : 0.0;
            double capMJ = mecha != null ? mecha.coreEnergyCap / 1e6 : 0.0;
            double energyPct = (mecha != null && mecha.coreEnergyCap > 0) ? (mecha.coreEnergy / mecha.coreEnergyCap) * 100.0 : 0.0;

            string lockText;
            if (!cfg.UseMechaEnergy.Value)
                lockText = "<color=#AAAAAA>无消耗模式</color>";
            else if (t.IsLowEnergyLocked)
                lockText = "<color=#FF6B6B>20% 低电休眠锁已触发</color>";
            else
                lockText = "<color=#66FF99>正常供电</color>";

            int liveInhand = player != null ? player.inhandItemId : 0;
            string inhandText = liveInhand > 0
                ? $"<color=#FFCC44>保护触发 (ItemID={liveInhand})</color>"
                : "<color=#66FF99>空闲 (0)</color>";

            float repSpeed = mecha != null ? mecha.replicateSpeed : 1f;
            int liveCap = Mathf.Max(1, Mathf.RoundToInt(cfg.BaseBatchesPerTick.Value * repSpeed));

            GUILayout.Label(
                $"总开关: <b>{(cfg.Enabled.Value ? "<color=#66FF99>启用</color>" : "<color=#FF6B6B>暂停</color>")}</b>   |   " +
                $"扫描间隔: <b>{cfg.ScanIntervalTicks.Value}</b> 帧   |   最近耗时: <b>{t.LastScanMicroseconds:F1} μs</b>",
                _richLabelStyle);
            GUILayout.Label(
                $"累计批次数: <b>{t.TotalBatchesSmelted}</b>   |   单轮上限: <b>{liveCap}</b> ({repSpeed:F2}x)   |   状态: {t.LastSkipReason}",
                _richLabelStyle);
            GUILayout.Label(
                $"机甲电量: <b>{energyMJ:F2} / {capMJ:F2} MJ ({energyPct:F1}%)</b>   |   供电: {lockText}   |   抓物: {inhandText}",
                _richLabelStyle);
            GUILayout.EndVertical();

#if DEBUG
            // 2. DEBUG-only Single-step & Boundary Fault Injector (stripped completely in Release)
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label("<color=#FFCC44>【边界故障注入器与单步调度 (#if DEBUG)】</color>", _headerStyle);

            GUILayout.BeginHorizontal();
            _engine.DebugPauseScheduledScan = GUILayout.Toggle(_engine.DebugPauseScheduledScan, " 暂停定时扫描", GUILayout.Width(120f));
            if (GUILayout.Button("单步执行 1 轮 (Step Once)", GUILayout.Width(190f)))
            {
                _engine.ExecuteStepOnce();
            }
            bool nextMock = GUILayout.Toggle(_engine.DebugMockUnlockAllBranches, " Mock 强制解锁全部分支");
            if (nextMock != _engine.DebugMockUnlockAllBranches)
            {
                _engine.DebugMockUnlockAllBranches = nextMock;
                AutoSmeltPlugin.Instance?.InventoryBar?.OnRecipeUnlocked();
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("设为 19% 电量"))
            {
                if (mecha != null)
                {
                    mecha.coreEnergy = mecha.coreEnergyCap * 0.19;
                    _engine.SyncLiveLowEnergyState(player);
                    t.AddLog("调试", $"注入电量 -> 19% ({mecha.coreEnergy / 1e6:F2} MJ)");
                }
            }
            if (GUILayout.Button("设为 21% 电量"))
            {
                if (mecha != null)
                {
                    mecha.coreEnergy = mecha.coreEnergyCap * 0.21;
                    _engine.SyncLiveLowEnergyState(player);
                    t.AddLog("调试", $"注入电量 -> 21% ({mecha.coreEnergy / 1e6:F2} MJ)");
                }
            }
            if (GUILayout.Button("一键充满"))
            {
                if (mecha != null)
                {
                    mecha.coreEnergy = mecha.coreEnergyCap;
                    _engine.SyncLiveLowEnergyState(player);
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
                    _engine.RecordSeenOresFromPackage(pkg);
                    t.AddLog("调试", $"注入满增产铁矿: 实际放入 {added}/50 (inc={added * 4})");
                }
            }
            if (GUILayout.Button("+20 金伯利矿石(1出2测试)"))
            {
                if (pkg != null)
                {
                    int added = pkg.AddItemStacked(SmeltRecipeCatalog.KimberliteOreId, 20, 0, out _);
                    _engine.RecordSeenOresFromPackage(pkg);
                    t.AddLog("调试", $"注入金伯利矿石: 实际放入 {added}/20");
                }
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
#endif

            // 3. Ring Transaction Log
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label($"<color=#7FD4FF>【环形事务日志 (最近 {SmeltTelemetry.MaxLogEntries} 条)】</color>", _headerStyle);

            t.CopyLogs(_logBuffer);
            _logScrollPos = GUILayout.BeginScrollView(_logScrollPos, GUILayout.ExpandHeight(true));
            if (_logBuffer.Count == 0)
            {
                GUILayout.Label("<color=#888888>暂无事务日志...</color>", _logLabelStyle);
            }
            else
            {
                for (int i = _logBuffer.Count - 1; i >= 0; i--)
                {
                    TransactionLogEntry e = _logBuffer[i];
                    string color = GetCategoryColor(e.Category);
                    GUILayout.Label($"<color=#999999>[{e.Timestamp}]</color> <color={color}>[{e.Category}]</color> {e.Message}", _logLabelStyle);
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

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
