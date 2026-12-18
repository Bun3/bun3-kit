using System;

namespace Bun3.Unity.UI.Lists
{
    /// <summary>
    /// Item heights for <see cref="VirtualList"/> with O(log n) offsets: a Fenwick tree of (height + spacing)
    /// in doubles, so repeated updates do not accumulate float error. Removing from the start only moves
    /// <c>head</c>; storage is compacted once the dead prefix outweighs the live items.
    /// </summary>
    internal sealed class VirtualListLayout
    {
        float[] _heights = new float[16];
        bool[] _measured = new bool[16];
        double[] _tree = new double[17];
        int _head;
        int _tail;
        int _topStep = 16;
        float _spacing;

        public VirtualListLayout(float spacing) => _spacing = spacing;

        public float Spacing
        {
            get => _spacing;
            set
            {
                _spacing = value;
                Rebuild();
            }
        }

        public int Count => _tail - _head;

        public float ContentHeight => Count == 0 ? 0 : (float)(Prefix(_tail) - Prefix(_head) - _spacing);

        public void Clear()
        {
            _head = _tail = 0;
            Array.Clear(_tree, 0, _tree.Length);
        }

        public void Append(float estimatedHeight)
        {
            if (_tail == _heights.Length)
            {
                Reorganize(_head * 2 >= _heights.Length ? _heights.Length : _heights.Length * 2);
            }

            _heights[_tail] = estimatedHeight;
            _measured[_tail] = false;
            Add(_tail, estimatedHeight + _spacing);
            _tail++;
        }

        public void RemoveFromStart(int count)
        {
            if ((uint)count > (uint)Count)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            _head += count;
            if (_head == _tail)
            {
                Clear();
            }
            else if (_head * 2 > _tail)
            {
                Reorganize(_heights.Length);
            }
        }

        public void SetMeasured(int index, float height)
        {
            int slot = Slot(index);
            Add(slot, height - _heights[slot]);
            _heights[slot] = height;
            _measured[slot] = true;
        }

        public void SetEstimated(int index, float height)
        {
            int slot = Slot(index);
            _heights[slot] = height;
            _measured[slot] = false;
        }

        public void Rebuild() => Reorganize(_heights.Length);

        public bool IsMeasured(int index) => _measured[Slot(index)];

        public float GetHeight(int index) => _heights[Slot(index)];

        public float GetTop(int index)
        {
            if ((uint)index > (uint)Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return (float)(Prefix(_head + index) - Prefix(_head));
        }

        public int IndexAt(float offset)
        {
            if (Count == 0)
            {
                return -1;
            }

            if (offset <= 0)
            {
                return 0;
            }

            double remaining = Prefix(_head) + offset;
            int position = 0;
            for (int step = _topStep; step > 0; step >>= 1)
            {
                int next = position + step;
                if (next <= _heights.Length && _tree[next] <= remaining)
                {
                    position = next;
                    remaining -= _tree[next];
                }
            }

            return Math.Min(Math.Max(position - _head, 0), Count - 1);
        }

        int Slot(int index)
        {
            if ((uint)index >= (uint)Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return _head + index;
        }

        double Prefix(int slots)
        {
            double sum = 0;
            for (int i = slots; i > 0; i -= i & -i)
            {
                sum += _tree[i];
            }

            return sum;
        }

        void Add(int slot, double delta)
        {
            for (int i = slot + 1; i <= _heights.Length; i += i & -i)
            {
                _tree[i] += delta;
            }
        }

        void Reorganize(int capacity)
        {
            int count = Count;
            if (capacity != _heights.Length)
            {
                var newHeights = new float[capacity];
                var newMeasured = new bool[capacity];
                Array.Copy(_heights, _head, newHeights, 0, count);
                Array.Copy(_measured, _head, newMeasured, 0, count);
                _heights = newHeights;
                _measured = newMeasured;
                _tree = new double[capacity + 1];
                _topStep = 1;
                while (_topStep * 2 <= capacity)
                {
                    _topStep *= 2;
                }
            }
            else if (_head > 0)
            {
                Array.Copy(_heights, _head, _heights, 0, count);
                Array.Copy(_measured, _head, _measured, 0, count);
            }

            _head = 0;
            _tail = count;
            Array.Clear(_tree, 0, _tree.Length);
            for (int slot = 0; slot < _tail; slot++)
            {
                _tree[slot + 1] += _heights[slot] + _spacing;
            }

            for (int i = 1; i <= capacity; i++)
            {
                int parent = i + (i & -i);
                if (parent <= capacity)
                {
                    _tree[parent] += _tree[i];
                }
            }
        }
    }
}
