using System;
using System.Runtime.CompilerServices;

namespace CadViewer.Core.Util
{
    /// <summary>可增长的值类型数组，避免 List&lt;T&gt; 的额外开销，并能直接取 Span</summary>
    public sealed class ValueList<T> where T : struct
    {
        private T[] _items;
        private int _count;

        public ValueList(int capacity = 16)
        {
            _items = new T[Math.Max(4, capacity)];
        }

        public int Count => _count;

        public T[] RawArray => _items;

        public ref T this[int index] => ref _items[index];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(in T item)
        {
            if (_count == _items.Length)
            {
                Grow(_count + 1);
            }
            _items[_count++] = item;
        }

        public void AddRange(ReadOnlySpan<T> items)
        {
            if (_count + items.Length > _items.Length)
            {
                Grow(_count + items.Length);
            }
            items.CopyTo(_items.AsSpan(_count));
            _count += items.Length;
        }

        public void Clear() => _count = 0;

        public void RemoveLast(int n) => _count = Math.Max(0, _count - n);

        public Span<T> AsSpan() => _items.AsSpan(0, _count);

        public T[] ToArray() => _items.AsSpan(0, _count).ToArray();

        private void Grow(int min)
        {
            int n = Math.Max(min, _items.Length * 2);
            Array.Resize(ref _items, n);
        }
    }
}
