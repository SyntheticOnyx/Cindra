using System.Collections.Concurrent;

namespace Cindra.Core
{
    public sealed class ConcurrentByteSet
    {
        private readonly ConcurrentDictionary<byte, byte> _items = new();

        public bool Add(byte id) => _items.TryAdd(id, 0);
        public bool Remove(byte id) => _items.TryRemove(id, out _);
        public bool Contains(byte id) => _items.ContainsKey(id);
        public void Clear() => _items.Clear();
    }
}
