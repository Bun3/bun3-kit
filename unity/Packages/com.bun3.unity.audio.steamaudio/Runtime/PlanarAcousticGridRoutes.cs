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
        struct Door { public PlanarAcousticWorld.Quad Polygon; public bool Closed; }
        readonly PlanarAcousticMap map;
        readonly int width, height;
        readonly bool[] blocked;
        readonly float[] distances;
        readonly int[] heap, slots, parents;
        readonly Dictionary<int, Door> doors = new Dictionary<int, Door>();
        readonly Vector3 origin, cellX, cellY;
        readonly float stepX, stepY, stepDiagonal;
        int heapCount, listenerCell = -1;
        Vector2 listenerPoint;
        bool dirty = true, located;

        /// <summary>Copies nothing native: reads the map's baked occupancy and grid frame.</summary>
        public PlanarAcousticGridRoutes(PlanarAcousticMap map)
        {
            this.map = map != null ? map : throw new ArgumentNullException(nameof(map));
            width = map.Width; height = map.Height;
            if (width <= 0 || height <= 0) throw new InvalidOperationException("Acoustic map data is incomplete.");
            var frame = map.Frame;
            origin = frame.Origin; cellX = frame.CellX; cellY = frame.CellY;
            stepX = cellX.magnitude; stepY = cellY.magnitude; stepDiagonal = Mathf.Sqrt(stepX * stepX + stepY * stepY);
            int count = checked(width * height);
            blocked = new bool[count]; distances = new float[count]; heap = new int[count]; slots = new int[count]; parents = new int[count];
        }

        /// <summary>Adds or updates a box obstacle; a closed one blocks every cell it overlaps.</summary>
        public void SetObstacle(int id, BoxCollider2D collider, bool closed)
        {
            if (collider == null) throw new ArgumentNullException(nameof(collider));
            doors[id] = new Door
            {
                Polygon = PlanarAcousticWorld.CreateDoorPolygon(collider.transform.localToWorldMatrix, collider.offset, collider.size),
                Closed = closed
            };
            dirty = true;
        }

        /// <summary>Removes an obstacle.</summary>
        public bool RemoveObstacle(int id)
        {
            if (!doors.Remove(id)) return false;
            dirty = true;
            return true;
        }

        /// <summary>Recomputes routes when the listener entered another cell or an obstacle changed.</summary>
        public void SetListener(Vector2 listener)
        {
            if (dirty) RebuildOccupancy();
            bool found = TryLocate(listener, out int cell, out var point);
            listenerPoint = point;
            if (!dirty && found == located && (!found || cell == listenerCell)) return;
            dirty = false; located = found; listenerCell = found ? cell : -1;
            if (found) Solve(cell);
        }

        /// <summary>
        /// Route length in metres from the last listener to <paramref name="source"/>, never shorter than the straight line;
        /// positive infinity when walls and closed doors leave no route. An endpoint outside the grid uses the straight line.
        /// </summary>
        public float Distance(Vector2 source, Vector2 listener)
        {
            float straight = Vector2.Distance(source, listener);
            if (!located || !TryLocate(source, out int cell, out var point)) return straight;
            if (float.IsPositiveInfinity(distances[cell])) return float.PositiveInfinity;
            // Eight-direction steps overestimate by up to 8%, enough to silence a steep attenuation curve, so the cell
            // route is pulled into straight segments between mutually visible cells.
            float total = 0;
            while (cell != listenerCell && !HasLineOfSight(point, listenerPoint))
            {
                int best = parents[cell];
                for (int next = parents[best]; next >= 0 && HasLineOfSight(point, Center(next)); next = parents[next]) best = next;
                var center = Center(best);
                total += Metres(point, center);
                point = center; cell = best;
            }
            return Mathf.Max(straight, total + Metres(point, listenerPoint));
        }

        /// <summary>Route length through <paramref name="routes"/>, or the straight line when there is no grid.</summary>
        public static float Distance(PlanarAcousticGridRoutes routes, Vector2 source, Vector2 listener) =>
            routes != null ? routes.Distance(source, listener) : Vector2.Distance(source, listener);

        void RebuildOccupancy()
        {
            bool anyClosed = false;
            foreach (var pair in doors) anyClosed |= pair.Value.Closed;
            var frame = map.Frame;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    blocked[y * width + x] = map.IsBlocked(x, y) || (anyClosed && IsBlockedByDoor(frame, x, y));
        }

        bool IsBlockedByDoor(Bun3.Unity.Acoustics.AcousticGridFrame frame, int x, int y)
        {
            var cell = PlanarAcousticWorld.CellRun(frame, x, x + 1, y);
            foreach (var pair in doors)
                if (pair.Value.Closed && cell.Overlaps(pair.Value.Polygon)) return true;
            return false;
        }

        Vector2 Center(int cell) => new Vector2(cell % width + .5f, cell / width + .5f);

        float Metres(Vector2 a, Vector2 b)
        {
            float dx = (a.x - b.x) * stepX, dy = (a.y - b.y) * stepY;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        // Whether the segment between two grid points crosses only free cells; passing exactly through a corner needs both sides free.
        bool HasLineOfSight(Vector2 a, Vector2 b)
        {
            int x = (int)a.x, y = (int)a.y, targetX = (int)b.x, targetY = (int)b.y;
            float dx = b.x - a.x, dy = b.y - a.y;
            int signX = dx > 0 ? 1 : dx < 0 ? -1 : 0, signY = dy > 0 ? 1 : dy < 0 ? -1 : 0;
            float stepTX = signX == 0 ? float.PositiveInfinity : signX / dx, stepTY = signY == 0 ? float.PositiveInfinity : signY / dy;
            float nextX = signX == 0 ? float.PositiveInfinity : ((signX > 0 ? x + 1 : x) - a.x) / dx;
            float nextY = signY == 0 ? float.PositiveInfinity : ((signY > 0 ? y + 1 : y) - a.y) / dy;
            for (int guard = width + height + 2; (x != targetX || y != targetY) && guard > 0; guard--)
            {
                if (Mathf.Abs(nextX - nextY) < 1e-5f)
                {
                    if (!Free(x + signX, y) || !Free(x, y + signY)) return false;
                    x += signX; y += signY; nextX += stepTX; nextY += stepTY;
                }
                else if (nextX < nextY) { x += signX; nextX += stepTX; }
                else { y += signY; nextY += stepTY; }
                if (!Free(x, y)) return false;
            }
            return x == targetX && y == targetY;
        }

        // The containing cell, or the nearest free neighbour when a body touching a wall sits in a blocked cell.
        // The grid point is the input position, or the neighbour's centre.
        bool TryLocate(Vector2 point, out int cell, out Vector2 grid)
        {
            cell = -1; grid = default;
            var offset = new Vector3(point.x, origin.y, -point.y) - origin;
            float gx = Vector3.Dot(offset, cellX) / (stepX * stepX), gy = Vector3.Dot(offset, cellY) / (stepY * stepY);
            if (!(gx >= 0 && gy >= 0 && gx < width && gy < height)) return false;
            int cx = (int)gx, cy = (int)gy;
            if (!blocked[cy * width + cx]) { cell = cy * width + cx; grid = new Vector2(gx, gy); return true; }
            float best = float.PositiveInfinity;
            for (int ny = cy - 1; ny <= cy + 1; ny++)
            {
                for (int nx = cx - 1; nx <= cx + 1; nx++)
                {
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height || blocked[ny * width + nx]) continue;
                    float dx = (nx + .5f - gx) * stepX, dy = (ny + .5f - gy) * stepY, d = dx * dx + dy * dy;
                    if (d < best) { best = d; cell = ny * width + nx; }
                }
            }
            if (cell >= 0) grid = Center(cell);
            return cell >= 0;
        }

        void Solve(int start)
        {
            for (int i = 0; i < distances.Length; i++) { distances[i] = float.PositiveInfinity; slots[i] = -1; parents[i] = -1; }
            heapCount = 0;
            distances[start] = 0; Push(start);
            while (heapCount > 0)
            {
                int cell = Pop(), x = cell % width, y = cell / width;
                float d = distances[cell];
                bool left = Free(x - 1, y), right = Free(x + 1, y), down = Free(x, y - 1), up = Free(x, y + 1);
                if (left) Relax(cell - 1, d + stepX, cell);
                if (right) Relax(cell + 1, d + stepX, cell);
                if (down) Relax(cell - width, d + stepY, cell);
                if (up) Relax(cell + width, d + stepY, cell);
                // A diagonal step needs both adjacent cells free so a route cannot squeeze past a wall corner.
                if (left && down && Free(x - 1, y - 1)) Relax(cell - width - 1, d + stepDiagonal, cell);
                if (right && down && Free(x + 1, y - 1)) Relax(cell - width + 1, d + stepDiagonal, cell);
                if (left && up && Free(x - 1, y + 1)) Relax(cell + width - 1, d + stepDiagonal, cell);
                if (right && up && Free(x + 1, y + 1)) Relax(cell + width + 1, d + stepDiagonal, cell);
            }
        }

        bool Free(int x, int y) => x >= 0 && y >= 0 && x < width && y < height && !blocked[y * width + x];

        void Relax(int cell, float d, int parent)
        {
            if (!(d < distances[cell])) return;
            distances[cell] = d; parents[cell] = parent;
            if (slots[cell] < 0) Push(cell); else SiftUp(slots[cell]);
        }

        void Push(int cell) { heap[heapCount] = cell; slots[cell] = heapCount; SiftUp(heapCount++); }

        int Pop()
        {
            int top = heap[0], last = heap[--heapCount];
            slots[top] = -1;
            if (heapCount > 0)
            {
                heap[0] = last; slots[last] = 0;
                int i = 0;
                while (true)
                {
                    int child = 2 * i + 1;
                    if (child >= heapCount) break;
                    if (child + 1 < heapCount && distances[heap[child + 1]] < distances[heap[child]]) child++;
                    if (!(distances[heap[child]] < distances[heap[i]])) break;
                    Swap(i, child); i = child;
                }
            }
            return top;
        }

        void SiftUp(int i)
        {
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (!(distances[heap[i]] < distances[heap[parent]])) break;
                Swap(i, parent); i = parent;
            }
        }

        void Swap(int a, int b)
        {
            int ca = heap[a], cb = heap[b];
            heap[a] = cb; heap[b] = ca; slots[cb] = a; slots[ca] = b;
        }
    }
}
