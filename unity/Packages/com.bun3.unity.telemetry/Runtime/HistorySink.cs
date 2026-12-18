using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;

namespace Bun3.Unity.Telemetry
{
    /// <summary>Keeps records in memory while open so they can be read back by name. Never leaves the device.</summary>
    public sealed class HistorySink : ITelemetrySink
    {
        /// <summary>Default maximum number of kept records.</summary>
        public const int DefaultCapacity = 4000;

        readonly int _capacity;
        readonly List<TelemetryRecord> _records = new();
        bool _open;

        /// <summary>Creates a closed sink.</summary>
        /// <param name="capacity">Maximum number of kept records. Debug-tier records are dropped first, then the oldest.</param>
        public HistorySink(int capacity = DefaultCapacity) => _capacity = capacity;

        /// <inheritdoc />
        public bool Remote => false;

        /// <summary>True while records are being kept.</summary>
        public bool IsOpen => _open;

        /// <summary>Clears the history and starts keeping records. Clears even when already open.</summary>
        public void Open()
        {
            _records.Clear();
            _open = true;
        }

        /// <summary>Clears the history and stops keeping records.</summary>
        public void Close()
        {
            _records.Clear();
            _open = false;
        }

        /// <inheritdoc />
        public void Write(TelemetryRecord record)
        {
            if (!_open)
            {
                return;
            }

            _records.Add(record);
            if (_records.Count > _capacity)
            {
                DropOne();
            }
        }

        // ponytail: linear scan and RemoveAt; cost only appears once the capacity is exceeded.
        void DropOne()
        {
            for (var i = 0; i < _records.Count; i++)
            {
                if (TelemetryCategories.Tier(_records[i].Category) == TelemetryTier.Debug)
                {
                    _records.RemoveAt(i);
                    return;
                }
            }

            _records.RemoveAt(0);
        }

        /// <summary>Kept records with one of the given names, ordered by sequence number. All records when no name is given.</summary>
        /// <param name="names">Event names to match.</param>
        public IReadOnlyList<TelemetryRecord> Find(params string[] names)
        {
            var found = new List<TelemetryRecord>();
            foreach (var r in _records)
            {
                if (names == null || names.Length == 0 || Array.IndexOf(names, r.Name) >= 0)
                {
                    found.Add(r);
                }
            }

            found.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            return found;
        }

        /// <inheritdoc />
        public void Tick(double now)
        {
        }

        /// <inheritdoc />
        public UniTask FlushAsync(TimeSpan timeout) => UniTask.CompletedTask;
    }
}
