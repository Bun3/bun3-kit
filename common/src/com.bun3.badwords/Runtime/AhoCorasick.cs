using System;
using System.Collections.Generic;

namespace Bun3.BadWords
{
    [Flags]
    internal enum PatternFlags : byte
    {
        None = 0,
        Allow = 1,
        BoundaryStart = 2,
        BoundaryEnd = 4,
    }

    internal readonly struct Match
    {
        public readonly int Start;
        public readonly int End;
        public readonly int Pattern;

        public Match(int start, int end, int pattern)
        {
            Start = start;
            End = end;
            Pattern = pattern;
        }
    }

    /// <summary>
    /// Immutable Aho-Corasick automaton over distinct, non-empty patterns.
    /// Edges are sorted per state in flattened arrays; lookups use binary search. Safe to share across threads.
    /// </summary>
    internal sealed class AhoCorasick
    {
        internal const int SpanCapacity = 32;

        readonly int[] _firstEdge;
        readonly char[] _edgeChar;
        readonly int[] _edgeTarget;
        readonly int[] _fail;
        readonly int[] _statePattern;
        readonly int[] _firstOutput;
        readonly int[] _nextOutput;
        readonly int[] _patternLength;
        readonly PatternFlags[] _patternFlags;

        internal AhoCorasick(IReadOnlyList<string> patterns, IReadOnlyList<PatternFlags> flags)
        {
            var children = new List<Dictionary<char, int>>
            {
                new Dictionary<char, int>()
            };
            var terminal = new List<int>
            {
                -1
            };
            _patternLength = new int[patterns.Count];
            _patternFlags = new PatternFlags[patterns.Count];
            for (int p = 0; p < patterns.Count; p++)
            {
                string pattern = patterns[p];
                if (string.IsNullOrEmpty(pattern))
                {
                    throw new ArgumentException("Patterns must be non-empty.", nameof(patterns));
                }

                int state = 0;
                foreach (char c in pattern)
                {
                    if (!children[state].TryGetValue(c, out int next))
                    {
                        next = children.Count;
                        children.Add(new Dictionary<char, int>());
                        terminal.Add(-1);
                        children[state].Add(c, next);
                    }

                    state = next;
                }

                if (terminal[state] >= 0)
                {
                    throw new ArgumentException("Patterns must be distinct.", nameof(patterns));
                }

                terminal[state] = p;
                _patternLength[p] = pattern.Length;
                _patternFlags[p] = flags[p];
            }

            int count = children.Count;
            _statePattern = terminal.ToArray();
            _firstEdge = new int[count + 1];
            for (int s = 0; s < count; s++)
            {
                _firstEdge[s + 1] = _firstEdge[s] + children[s].Count;
            }

            _edgeChar = new char[_firstEdge[count]];
            _edgeTarget = new int[_firstEdge[count]];
            for (int s = 0; s < count; s++)
            {
                int e = _firstEdge[s];
                foreach (var pair in children[s])
                {
                    _edgeChar[e] = pair.Key;
                    _edgeTarget[e] = pair.Value;
                    e++;
                }

                Array.Sort(_edgeChar, _edgeTarget, _firstEdge[s], children[s].Count);
            }

            _fail = new int[count];
            _firstOutput = new int[count];
            _nextOutput = new int[count];
            _firstOutput[0] = -1;
            _nextOutput[0] = -1;
            var queue = new Queue<int>();
            for (int e = _firstEdge[0]; e < _firstEdge[1]; e++)
            {
                queue.Enqueue(_edgeTarget[e]);
            }

            while (queue.Count > 0)
            {
                int s = queue.Dequeue();
                _nextOutput[s] = _firstOutput[_fail[s]];
                _firstOutput[s] = _statePattern[s] >= 0 ? s : _nextOutput[s];
                for (int e = _firstEdge[s]; e < _firstEdge[s + 1]; e++)
                {
                    int target = _edgeTarget[e];
                    _fail[target] = Next(_fail[s], _edgeChar[e]);
                    queue.Enqueue(target);
                }
            }
        }

        internal MatchEnumerator Matches(ReadOnlySpan<char> text) => new MatchEnumerator(this, text);

        internal bool ContainsBlocked(ReadOnlySpan<char> text) => TryFindBlocked(text, out _);

        internal bool TryFindBlocked(ReadOnlySpan<char> text, out Match blocked)
        {
            Span<Match> first = stackalloc Match[1];
            bool found = FindBlocked(text, first) > 0;
            blocked = found ? first[0] : default;
            return found;
        }

        // A block span is suppressed when an allow span of the same scan covers it; blocks past SpanCapacity are always hits.
        // Writes hits to output until it is full and returns the total number of hits.
        internal int FindBlocked(ReadOnlySpan<char> text, Span<Match> output)
        {
            Span<Match> blocks = stackalloc Match[SpanCapacity];
            Span<Match> allows = stackalloc Match[SpanCapacity];
            int blockCount = 0,
                allowCount = 0,
                found = 0;
            foreach (Match match in Matches(text))
            {
                PatternFlags flags = _patternFlags[match.Pattern];
                if (!IsValid(flags, text, match))
                {
                    continue;
                }

                if ((flags & PatternFlags.Allow) != 0)
                {
                    if (allowCount < SpanCapacity)
                    {
                        allows[allowCount++] = match;
                    }
                }
                else if (blockCount == SpanCapacity)
                {
                    if (found < output.Length)
                    {
                        output[found] = match;
                    }

                    found++;
                }
                else
                {
                    blocks[blockCount++] = match;
                }
            }

            for (int b = 0; b < blockCount; b++)
            {
                bool covered = false;
                for (int a = 0; a < allowCount && !covered; a++)
                {
                    covered = allows[a].Start <= blocks[b].Start && blocks[b].End <= allows[a].End;
                }

                if (covered)
                {
                    continue;
                }

                if (found < output.Length)
                {
                    output[found] = blocks[b];
                }

                found++;
            }

            return found;
        }

        static bool IsValid(PatternFlags flags, ReadOnlySpan<char> text, Match match)
        {
            if ((flags & PatternFlags.BoundaryStart) != 0 && match.Start > 0 && text[match.Start - 1] != ' ')
            {
                return false;
            }

            if ((flags & PatternFlags.BoundaryEnd) != 0 && match.End < text.Length && text[match.End] != ' ')
            {
                return false;
            }

            return true;
        }

        int Next(int state, char c)
        {
            while (true)
            {
                int target = Edge(state, c);
                if (target >= 0)
                {
                    return target;
                }

                if (state == 0)
                {
                    return 0;
                }

                state = _fail[state];
            }
        }

        int Edge(int state, char c)
        {
            int low = _firstEdge[state],
                high = _firstEdge[state + 1] - 1;
            while (low <= high)
            {
                int middle = (low + high) >> 1;
                char key = _edgeChar[middle];
                if (key == c)
                {
                    return _edgeTarget[middle];
                }

                if (key < c)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return -1;
        }

        internal ref struct MatchEnumerator
        {
            readonly AhoCorasick _automaton;
            readonly ReadOnlySpan<char> _text;
            int _position;
            int _state;
            int _output;

            internal MatchEnumerator(AhoCorasick automaton, ReadOnlySpan<char> text)
            {
                _automaton = automaton;
                _text = text;
                _position = 0;
                _state = 0;
                _output = -1;
                Current = default;
            }

            public Match Current
            {
                get;
                private set;
            }

            public MatchEnumerator GetEnumerator() => this;

            public bool MoveNext()
            {
                while (_output < 0)
                {
                    if (_position == _text.Length)
                    {
                        return false;
                    }

                    _state = _automaton.Next(_state, _text[_position++]);
                    _output = _automaton._firstOutput[_state];
                }

                int pattern = _automaton._statePattern[_output];
                Current = new Match(_position - _automaton._patternLength[pattern], _position, pattern);
                _output = _automaton._nextOutput[_output];
                return true;
            }
        }
    }
}
