using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bun3.Unity.Audio.SteamAudio
{
    /// <summary>
    /// Shortest walkable distances from the listener over a map's occupancy grid and live door obstacles.
    /// Runs without the native library, so a machine where Steam Audio cannot run still stops sound at walls and closed doors.
    /// </summary>
    public sealed class PlanarAcousticGridRoutes
    {
        struct Door
        {
            public PlanarAcousticWorld.Quad Polygon;
            public bool Closed;
        }

        readonly PlanarAcousticMap _map;
        readonly int _width,
            _height;
        readonly bool[] _blocked;
        readonly float[] _distances;
        readonly int[] _heap,
            _slots,
            _parents;
        readonly Dictionary<int, Door> _doors = new Dictionary<int, Door>();
        readonly Vector3 _origin,
            _cellX,
            _cellY;
        readonly float _stepX,
            _stepY,
            _stepDiagonal;
        int _heapCount,
            _listenerCell = -1;
        Vector2 _listenerPoint;
        bool _dirty = true,
            _located;

        /// <summary>Copies nothing native: reads the map's baked occupancy and grid frame.</summary>
        public PlanarAcousticGridRoutes(PlanarAcousticMap map)
        {
            _map = map != null ? map : throw new ArgumentNullException(nameof(map));
            _width = map.Width;
            _height = map.Height;
            if (_width <= 0 || _height <= 0)
            {
                throw new InvalidOperationException("Acoustic map data is incomplete.");
            }

            var frame = map.Frame;
            _origin = frame.Origin;
            _cellX = frame.CellX;
            _cellY = frame.CellY;
            _stepX = _cellX.magnitude;
            _stepY = _cellY.magnitude;
            _stepDiagonal = Mathf.Sqrt(_stepX * _stepX + _stepY * _stepY);
            int count = checked(_width * _height);
            _blocked = new bool[count];
            _distances = new float[count];
            _heap = new int[count];
            _slots = new int[count];
            _parents = new int[count];
        }

        /// <summary>Adds or updates a box obstacle; a closed one blocks every cell it overlaps.</summary>
        public void SetObstacle(int id, BoxCollider2D collider, bool closed)
        {
            if (collider == null)
            {
                throw new ArgumentNullException(nameof(collider));
            }

            _doors[id] = new Door
            {
                Polygon = PlanarAcousticWorld.CreateDoorPolygon(
                    collider.transform.localToWorldMatrix,
                    collider.offset,
                    collider.size
                ),
                Closed = closed,
            };
            _dirty = true;
        }

        /// <summary>Removes an obstacle.</summary>
        public bool RemoveObstacle(int id)
        {
            if (!_doors.Remove(id))
            {
                return false;
            }

            _dirty = true;
            return true;
        }

        /// <summary>Recomputes routes when the listener entered another cell or an obstacle changed.</summary>
        public void SetListener(Vector2 listener)
        {
            if (_dirty)
            {
                RebuildOccupancy();
            }

            bool found = TryLocate(listener, out int cell, out var point);
            _listenerPoint = point;
            if (!_dirty && found == _located && (!found || cell == _listenerCell))
            {
                return;
            }

            _dirty = false;
            _located = found;
            _listenerCell = found ? cell : -1;
            if (found)
            {
                Solve(cell);
            }
        }

        /// <summary>
        /// Route length in metres from the last listener to <paramref name="source"/>, never shorter than the straight line;
        /// positive infinity when walls and closed doors leave no route. An endpoint outside the grid uses the straight line.
        /// </summary>
        public float Distance(Vector2 source, Vector2 listener)
        {
            float straight = Vector2.Distance(source, listener);
            if (!_located || !TryLocate(source, out int cell, out var point))
            {
                return straight;
            }

            if (float.IsPositiveInfinity(_distances[cell]))
            {
                return float.PositiveInfinity;
            }

            // Eight-direction steps overestimate by up to 8%, enough to silence a steep attenuation curve, so the cell
            // route is pulled into straight segments between mutually visible cells.
            float total = 0;
            while (cell != _listenerCell && !HasLineOfSight(point, _listenerPoint))
            {
                int best = _parents[cell];
                for (int next = _parents[best]; next >= 0 && HasLineOfSight(point, Center(next)); next = _parents[next])
                {
                    best = next;
                }

                var center = Center(best);
                total += Metres(point, center);
                point = center;
                cell = best;
            }

            return Mathf.Max(straight, total + Metres(point, _listenerPoint));
        }

        /// <summary>Route length through <paramref name="routes"/>, or the straight line when there is no grid.</summary>
        public static float Distance(PlanarAcousticGridRoutes routes, Vector2 source, Vector2 listener) =>
            routes != null ? routes.Distance(source, listener) : Vector2.Distance(source, listener);

        void RebuildOccupancy()
        {
            bool anyClosed = false;
            foreach (var pair in _doors)
            {
                anyClosed |= pair.Value.Closed;
            }

            var frame = _map.Frame;
            for (int y = 0; y < _height; y++)
            {
                for (int x = 0; x < _width; x++)
                {
                    _blocked[y * _width + x] = _map.IsBlocked(x, y) || (anyClosed && IsBlockedByDoor(frame, x, y));
                }
            }
        }

        bool IsBlockedByDoor(Bun3.Unity.Acoustics.AcousticGridFrame frame, int x, int y)
        {
            var cell = PlanarAcousticWorld.CellRun(frame, x, x + 1, y);
            foreach (var pair in _doors)
            {
                if (pair.Value.Closed && cell.Overlaps(pair.Value.Polygon))
                {
                    return true;
                }
            }

            return false;
        }

        Vector2 Center(int cell) => new Vector2(cell % _width + .5f, cell / _width + .5f);

        float Metres(Vector2 a, Vector2 b)
        {
            float dx = (a.x - b.x) * _stepX,
                dy = (a.y - b.y) * _stepY;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        // Whether the segment between two grid points crosses only free cells; passing exactly through a corner needs both sides free.
        bool HasLineOfSight(Vector2 a, Vector2 b)
        {
            int x = (int)a.x,
                y = (int)a.y,
                targetX = (int)b.x,
                targetY = (int)b.y;
            float dx = b.x - a.x,
                dy = b.y - a.y;
            int signX = dx > 0 ? 1
                : dx < 0 ? -1
                : 0,
                signY = dy > 0 ? 1
                : dy < 0 ? -1
                : 0;
            float stepTX = signX == 0 ? float.PositiveInfinity : signX / dx,
                stepTY = signY == 0 ? float.PositiveInfinity : signY / dy;
            float nextX = signX == 0 ? float.PositiveInfinity : ((signX > 0 ? x + 1 : x) - a.x) / dx;
            float nextY = signY == 0 ? float.PositiveInfinity : ((signY > 0 ? y + 1 : y) - a.y) / dy;
            for (int guard = _width + _height + 2; (x != targetX || y != targetY) && guard > 0; guard--)
            {
                if (Mathf.Abs(nextX - nextY) < 1e-5f)
                {
                    if (!Free(x + signX, y) || !Free(x, y + signY))
                    {
                        return false;
                    }

                    x += signX;
                    y += signY;
                    nextX += stepTX;
                    nextY += stepTY;
                }
                else if (nextX < nextY)
                {
                    x += signX;
                    nextX += stepTX;
                }
                else
                {
                    y += signY;
                    nextY += stepTY;
                }

                if (!Free(x, y))
                {
                    return false;
                }
            }

            return x == targetX && y == targetY;
        }

        // The containing cell, or the nearest free neighbour when a body touching a wall sits in a blocked cell.
        // The grid point is the input position, or the neighbour's centre.
        bool TryLocate(Vector2 point, out int cell, out Vector2 grid)
        {
            cell = -1;
            grid = default;
            var offset = new Vector3(point.x, _origin.y, -point.y) - _origin;
            float gx = Vector3.Dot(offset, _cellX) / (_stepX * _stepX),
                gy = Vector3.Dot(offset, _cellY) / (_stepY * _stepY);
            if (!(gx >= 0 && gy >= 0 && gx < _width && gy < _height))
            {
                return false;
            }

            int cx = (int)gx,
                cy = (int)gy;
            if (!_blocked[cy * _width + cx])
            {
                cell = cy * _width + cx;
                grid = new Vector2(gx, gy);
                return true;
            }

            float best = float.PositiveInfinity;
            for (int ny = cy - 1; ny <= cy + 1; ny++)
            {
                for (int nx = cx - 1; nx <= cx + 1; nx++)
                {
                    if (nx < 0 || ny < 0 || nx >= _width || ny >= _height || _blocked[ny * _width + nx])
                    {
                        continue;
                    }

                    float dx = (nx + .5f - gx) * _stepX,
                        dy = (ny + .5f - gy) * _stepY,
                        d = dx * dx + dy * dy;
                    if (d < best)
                    {
                        best = d;
                        cell = ny * _width + nx;
                    }
                }
            }

            if (cell >= 0)
            {
                grid = Center(cell);
            }

            return cell >= 0;
        }

        void Solve(int start)
        {
            for (int i = 0; i < _distances.Length; i++)
            {
                _distances[i] = float.PositiveInfinity;
                _slots[i] = -1;
                _parents[i] = -1;
            }

            _heapCount = 0;
            _distances[start] = 0;
            Push(start);
            while (_heapCount > 0)
            {
                int cell = Pop(),
                    x = cell % _width,
                    y = cell / _width;
                float d = _distances[cell];
                bool left = Free(x - 1, y),
                    right = Free(x + 1, y),
                    down = Free(x, y - 1),
                    up = Free(x, y + 1);
                if (left)
                {
                    Relax(cell - 1, d + _stepX, cell);
                }

                if (right)
                {
                    Relax(cell + 1, d + _stepX, cell);
                }

                if (down)
                {
                    Relax(cell - _width, d + _stepY, cell);
                }

                if (up)
                {
                    Relax(cell + _width, d + _stepY, cell);
                }

                // A diagonal step needs both adjacent cells free so a route cannot squeeze past a wall corner.
                if (left && down && Free(x - 1, y - 1))
                {
                    Relax(cell - _width - 1, d + _stepDiagonal, cell);
                }

                if (right && down && Free(x + 1, y - 1))
                {
                    Relax(cell - _width + 1, d + _stepDiagonal, cell);
                }

                if (left && up && Free(x - 1, y + 1))
                {
                    Relax(cell + _width - 1, d + _stepDiagonal, cell);
                }

                if (right && up && Free(x + 1, y + 1))
                {
                    Relax(cell + _width + 1, d + _stepDiagonal, cell);
                }
            }
        }

        bool Free(int x, int y) => x >= 0 && y >= 0 && x < _width && y < _height && !_blocked[y * _width + x];

        void Relax(int cell, float d, int parent)
        {
            if (!(d < _distances[cell]))
            {
                return;
            }

            _distances[cell] = d;
            _parents[cell] = parent;
            if (_slots[cell] < 0)
            {
                Push(cell);
            }
            else
            {
                SiftUp(_slots[cell]);
            }
        }

        void Push(int cell)
        {
            _heap[_heapCount] = cell;
            _slots[cell] = _heapCount;
            SiftUp(_heapCount++);
        }

        int Pop()
        {
            int top = _heap[0],
                last = _heap[--_heapCount];
            _slots[top] = -1;
            if (_heapCount > 0)
            {
                _heap[0] = last;
                _slots[last] = 0;
                int i = 0;
                while (true)
                {
                    int child = 2 * i + 1;
                    if (child >= _heapCount)
                    {
                        break;
                    }

                    if (child + 1 < _heapCount && _distances[_heap[child + 1]] < _distances[_heap[child]])
                    {
                        child++;
                    }

                    if (!(_distances[_heap[child]] < _distances[_heap[i]]))
                    {
                        break;
                    }

                    Swap(i, child);
                    i = child;
                }
            }

            return top;
        }

        void SiftUp(int i)
        {
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (!(_distances[_heap[i]] < _distances[_heap[parent]]))
                {
                    break;
                }

                Swap(i, parent);
                i = parent;
            }
        }

        void Swap(int a, int b)
        {
            int ca = _heap[a],
                cb = _heap[b];
            _heap[a] = cb;
            _heap[b] = ca;
            _slots[cb] = a;
            _slots[ca] = b;
        }
    }
}
