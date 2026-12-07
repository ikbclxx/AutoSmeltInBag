using System;
using System.Collections.Generic;
using BepInEx.Logging;

namespace AutoSmeltInBag
{
    public struct TransactionLogEntry
    {
        public string Timestamp;
        public string Category;
        public string Message;

        public override string ToString()
        {
            return $"[{Timestamp}] [{Category}] {Message}";
        }
    }

    /// <summary>
    /// Fixed-capacity ring buffer for recent smelting transactions plus live telemetry counters.
    /// Optionally mirrors logs to the BepInEx console window.
    /// </summary>
    public sealed class SmeltTelemetry
    {
        public const int MaxLogEntries = 15;

        private readonly TransactionLogEntry[] _ring = new TransactionLogEntry[MaxLogEntries];
        private readonly ManualLogSource _logger;
        private readonly Func<bool> _shouldEchoToConsole;
        private int _head;
        private int _count;

        public SmeltTelemetry(ManualLogSource logger = null, Func<bool> shouldEchoToConsole = null)
        {
            _logger = logger;
            _shouldEchoToConsole = shouldEchoToConsole;
        }

        public double LastScanMicroseconds { get; set; }
        public long TotalBatchesSmelted { get; set; }
        public int LastBatchesExecuted { get; set; }
        public int LastMaxBatchesCap { get; set; }
        public bool IsLowEnergyLocked { get; set; }
        public bool IsInhandProtected { get; set; }
        public int InhandItemId { get; set; }
        public string LastSkipReason { get; set; } = "就绪";
        public int ActiveFallbackCount { get; set; }

        public void AddLog(string category, string message)
        {
            var entry = new TransactionLogEntry
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                Category = category,
                Message = message
            };

            int writeIndex = (_head + _count) % MaxLogEntries;
            if (_count < MaxLogEntries)
            {
                _ring[writeIndex] = entry;
                _count++;
            }
            else
            {
                _ring[_head] = entry;
                _head = (_head + 1) % MaxLogEntries;
            }

            if (_logger != null && (_shouldEchoToConsole == null || _shouldEchoToConsole()))
            {
                string line = $"[{category}] {message}";
                switch (category)
                {
                    case "异常":
                        _logger.LogError(line);
                        break;
                    case "低电":
                    case "降级":
                    case "满包":
                    case "回滚":
                        _logger.LogWarning(line);
                        break;
                    default:
                        _logger.LogInfo(line);
                        break;
                }
            }
        }

        public void ClearLogs()
        {
            _head = 0;
            _count = 0;
            Array.Clear(_ring, 0, _ring.Length);
        }

        public void CopyLogs(List<TransactionLogEntry> destination)
        {
            destination.Clear();
            for (int i = 0; i < _count; i++)
            {
                int idx = (_head + i) % MaxLogEntries;
                destination.Add(_ring[idx]);
            }
        }

        public void ResetSessionTelemetry()
        {
            LastScanMicroseconds = 0;
            LastBatchesExecuted = 0;
            LastMaxBatchesCap = 0;
            IsLowEnergyLocked = false;
            IsInhandProtected = false;
            InhandItemId = 0;
            LastSkipReason = "等待存档加载";
            ActiveFallbackCount = 0;
        }
    }
}
