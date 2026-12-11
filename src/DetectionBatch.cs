using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace RDA
{
    internal enum EnqueueResult { Added, Duplicate, Full }

    // Hold raw identities, not expensive RadarContacts. Drain once per contact refresh.
    internal sealed class DetectionBatch
    {
        private readonly HashSet<object> _pending = new HashSet<object>(IdentityComparer.Instance);
        private readonly int _capacity;
        internal DetectionBatch(int capacity = 4096) { _capacity = capacity; }
        internal int Count => _pending.Count;
        internal EnqueueResult Add(object target)
        {
            if (_pending.Contains(target)) return EnqueueResult.Duplicate;
            if (_pending.Count >= _capacity) return EnqueueResult.Full;
            _pending.Add(target);
            return EnqueueResult.Added;
        }
        internal void DrainTo(List<object> destination)
        {
            destination.Clear();
            destination.AddRange(_pending);
            _pending.Clear();
        }
        internal void Clear() => _pending.Clear();

        private sealed class IdentityComparer : IEqualityComparer<object>
        {
            internal static readonly IdentityComparer Instance = new IdentityComparer();
            public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
