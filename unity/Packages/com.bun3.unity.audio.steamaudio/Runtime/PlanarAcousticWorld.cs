using System;
using System.Collections.Generic;
using Bun3.Unity.Acoustics;
using Bun3.Unity.Audio.SteamAudio;
using UnityEngine;
using SA = global::SteamAudio;

namespace Bun3.Unity.Audio.SteamAudio
{
    /// <summary>A generation-checked source handle owned by one planar world.</summary>
    public readonly struct PlanarAcousticSourceHandle
    {
        internal readonly PlanarAcousticWorld Owner;
        internal readonly int Index;
        internal readonly uint Generation;

        internal PlanarAcousticSourceHandle(PlanarAcousticWorld owner, int index, uint generation)
        {
            Owner = owner;
            Index = index;
            Generation = generation;
        }

        /// <summary>Whether the owning world still holds this source generation.</summary>
        public bool IsValid => Owner != null && Owner.Contains(this);
    }

    /// <summary>A validated native path with its listener frame and obstruction gain.</summary>
    public readonly struct PlanarAcousticPath
    {
        /// <summary>Native listener coordinate frame for rendering.</summary>
        public SA.CoordinateSpace3 Listener
        {
            get;
        }

        /// <summary>Current native path and obstruction result.</summary>
        public SteamAudioPathSimulationResult SimulationResult
        {
            get;
        }

        /// <summary>Additional obstruction gain, separate from native distance attenuation.</summary>
        public float Gain
        {
            get;
        }

        internal PlanarAcousticPath(SA.CoordinateSpace3 listener, SteamAudioPathSimulationResult result, float gain)
        {
            Listener = listener;
            SimulationResult = result;
            Gain = gain;
        }
    }

    /// <summary>One control-thread owner for a baked map, live door geometry, and bounded path sources.</summary>
    public class PlanarAcousticWorld : IDisposable
    {
        struct Source
        {
            public bool Active;
            public uint Generation;
            public Vector2 Position;
            public SteamAudioSimulationSourceHandle Native;
        }

        internal struct Quad
        {
            public Vector2 A,
                B,
                C,
                D;

            public bool Overlaps(Quad other) =>
                OverlapsOnAxis(other, B - A)
                && OverlapsOnAxis(other, D - A)
                && other.OverlapsOnAxis(this, other.B - other.A)
                && other.OverlapsOnAxis(this, other.D - other.A);

            bool OverlapsOnAxis(Quad other, Vector2 edge)
            {
                var axis = new Vector2(-edge.y, edge.x);
                ProjectOnto(axis, out float minimum, out float maximum);
                other.ProjectOnto(axis, out float otherMinimum, out float otherMaximum);
                float overlapEnd = Mathf.Min(maximum, otherMaximum);
                float overlapStart = Mathf.Max(minimum, otherMinimum);
                // Boundary contact alone must not close an adjacent cell.
                return overlapEnd > overlapStart + 0.000001f * axis.magnitude;
            }

            void ProjectOnto(Vector2 axis, out float minimum, out float maximum)
            {
                float a = Vector2.Dot(A, axis);
                float b = Vector2.Dot(B, axis);
                float c = Vector2.Dot(C, axis);
                float d = Vector2.Dot(D, axis);
                minimum = Mathf.Min(Mathf.Min(a, b), Mathf.Min(c, d));
                maximum = Mathf.Max(Mathf.Max(a, b), Mathf.Max(c, d));
            }
        }

        sealed class Door
        {
            public Matrix4x4 Matrix;
            public Vector2 Offset,
                Size;
            public Quad Polygon;
            public SteamAudioMeshScope Mesh;
            public bool Closed;
        }

        readonly int _thread = Environment.CurrentManagedThreadId;
        readonly PlanarAcousticMap _map;
        readonly PlanarAcousticSettings _config;
        readonly AcousticGridQuery _query;
        readonly Source[] _sources;
        readonly Dictionary<int, Door> _doors = new Dictionary<int, Door>();
        SA.Context _context;
        SteamAudioAcousticSceneScope _scene;
        SteamAudioPathSimulationScope _simulation;
        SA.CoordinateSpace3 _listener;
        Vector2 _listenerPosition;
        ulong _geometryRevision;
        double _lastTime = -1;
        bool _disposed;

        /// <summary>Whether native ownership has ended.</summary>
        public bool IsDisposed => _disposed;

        /// <summary>Last simulated listener position in the planar input coordinates.</summary>
        public Vector2 ListenerPosition => _listenerPosition;

        /// <summary>Creates independent native simulation ownership for the supplied map and settings.</summary>
        public PlanarAcousticWorld(PlanarAcousticMap map, PlanarAcousticSettings config)
        {
            if (map == null)
            {
                throw new ArgumentNullException(nameof(map));
            }

            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            if (
                config.SourceCapacity <= 0
                || !Finite(config.OcclusionRadius)
                || config.OcclusionRadius < 0
                || config.OcclusionSamples < 1
                || config.OcclusionSamples > 32
            )
            {
                throw new ArgumentException("Acoustic source settings are invalid.", nameof(config));
            }

            _map = map;
            _config = config;
            _query = map.CreateGridQuery();
            _sources = new Source[config.SourceCapacity];
            try
            {
                _context = new SA.Context();
                _scene = new SteamAudioAcousticSceneScope(_context, map.Baked);
                AudioSettings.GetDSPBufferSize(out int frameSize, out _);
                var settings = map.Baked.BakeSettings;
                _simulation = new SteamAudioPathSimulationScope(
                    _context,
                    _scene.Scene,
                    _scene.Probes,
                    _sources.Length,
                    AudioSettings.outputSampleRate,
                    frameSize,
                    1,
                    settings.VisibilityRadius,
                    settings.VisibilityThreshold,
                    settings.VisibilityRange,
                    32
                );
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Registers a bounded source, returning false when capacity is exhausted.</summary>
        public bool TryRegisterSource(Vector2 position, out PlanarAcousticSourceHandle handle)
        {
            Ensure();
            Validate(position);
            handle = default;
            for (int i = 0; i < _sources.Length; i++)
            {
                ref var source = ref _sources[i];
                if (source.Active || source.Generation == uint.MaxValue)
                {
                    continue;
                }

                var coordinates = Coordinates(position);
                if (!_simulation.TryRegisterSource(coordinates, out var native))
                {
                    return false;
                }

                try
                {
                    _simulation.SetOcclusion(
                        native,
                        SA.OcclusionType.Volumetric,
                        _config.OcclusionRadius,
                        _config.OcclusionSamples
                    );
                }
                catch
                {
                    _simulation.RemoveSource(native);
                    throw;
                }

                source.Generation++;
                source.Active = true;
                source.Position = position;
                source.Native = native;
                handle = new PlanarAcousticSourceHandle(this, i, source.Generation);
                return true;
            }

            return false;
        }

        /// <summary>Updates a live source position; stale handles return false.</summary>
        public bool SetSourcePosition(PlanarAcousticSourceHandle handle, Vector2 position)
        {
            Ensure();
            Validate(position);
            if (!Contains(handle))
            {
                return false;
            }

            ref var source = ref _sources[handle.Index];
            if (source.Position.Equals(position))
            {
                return true;
            }

            var coordinates = Coordinates(position);
            _simulation.SetSource(source.Native, coordinates);
            source.Position = position;
            return true;
        }

        /// <summary>Updates the native path distance model; unity gain extends to this authored minimum.</summary>
        public bool SetSourceMinimumDistance(PlanarAcousticSourceHandle handle, float minimumDistance)
        {
            Ensure();
            if (!Finite(minimumDistance))
            {
                throw new ArgumentOutOfRangeException(nameof(minimumDistance));
            }

            return Contains(handle)
                && _simulation.SetSourceMinimumDistance(_sources[handle.Index].Native, minimumDistance);
        }

        /// <summary>Releases a source generation; stale handles return false.</summary>
        public bool RemoveSource(PlanarAcousticSourceHandle handle)
        {
            Ensure();
            if (!Contains(handle))
            {
                return false;
            }

            ref var source = ref _sources[handle.Index];
            _simulation.RemoveSource(source.Native);
            source.Active = false;
            return true;
        }

        /// <summary>
        /// Moves a listener inside a wall, a closed door or outside the grid to the nearest open cell so it still hears the
        /// room it overlooks. Walkable positions return unchanged.
        /// </summary>
        public Vector2 ResolveListener(Vector2 position)
        {
            Ensure();
            Validate(position);
            return _query.TryFindNearestWalkablePoint(Point(position), out var point)
                ? new Vector2(point.x, -point.z)
                : position;
        }

        /// <summary>Simulates at a nondecreasing control-thread timestamp.</summary>
        public void Tick(Vector2 position, double time)
        {
            Ensure();
            Validate(position);
            if (double.IsNaN(time) || double.IsInfinity(time) || time < 0 || time < _lastTime)
            {
                throw new ArgumentOutOfRangeException(nameof(time));
            }

            var coordinates = Coordinates(position);
            _simulation.SetListener(coordinates);
            _simulation.Simulate(time);
            _listener = coordinates;
            _listenerPosition = position;
            _lastTime = time;
        }

        /// <summary>
        /// Queries current grid connectivity and grid-visible probe attachment without running or changing native simulation.
        /// Bounded native probe selection may still skip every visible probe; <see cref="TryGetPath"/> then finds no
        /// path evaluated by the current native run and stays silent.
        /// </summary>
        public bool IsRouteCovered(Vector2 source, Vector2 target)
        {
            Ensure();
            Validate(source);
            Validate(target);
            var coverage = _query.Query(Point(source), Point(target));
            return coverage.Reachability == AcousticGridReachability.Connected
                && HasVisibleProbe(coverage.SourceCoverage)
                && HasVisibleProbe(coverage.ListenerCoverage);
        }

        static bool HasVisibleProbe(AcousticEndpointCoverage coverage) =>
            coverage.Status == AcousticEndpointCoverageStatus.GridVisible
            || coverage.Status == AcousticEndpointCoverageStatus.SelectionUncertain;

        /// <summary>
        /// Copies a current, covered native path; stale or silent results return false. The current native run must have
        /// evaluated at least one path: native pathing keeps its previous output when no selected endpoint probe is visible.
        /// </summary>
        public bool TryGetPath(PlanarAcousticSourceHandle handle, float[] coefficients, out PlanarAcousticPath path)
        {
            Ensure();
            path = default;
            if (coefficients == null)
            {
                throw new ArgumentNullException(nameof(coefficients));
            }

            Array.Clear(coefficients, 0, coefficients.Length);
            if (coefficients.Length != 4)
            {
                throw new ArgumentException("Order-one paths require four coefficients.", nameof(coefficients));
            }

            if (!Contains(handle) || _lastTime < 0)
            {
                return false;
            }

            var source = _sources[handle.Index];
            if (!IsRouteCovered(source.Position, _listenerPosition))
            {
                return false;
            }

            if (
                !_simulation.TryCopyResult(source.Native, coefficients, out var result)
                || result.Status != SteamAudioPathSimulationStatus.Valid
                || result.GeometryRevision != _geometryRevision
                || !result.HasPathSignal
                || !_simulation.TryGetPathDistanceRange(source.Native, out _, out _, out _, out _)
            )
            {
                Array.Clear(coefficients, 0, coefficients.Length);
                return false;
            }

            float obstruction = _config.ObstructedPathGain;
            float gain = Finite(obstruction)
                ? Mathf.Lerp(Mathf.Clamp01(obstruction), 1, Mathf.Clamp01(result.DirectOcclusion))
                : 0;
            if (!(gain > 0))
            {
                Array.Clear(coefficients, 0, coefficients.Length);
                return false;
            }

            path = new PlanarAcousticPath(_listener, result, gain);
            return true;
        }

        // The live native simulation source of a registered source, or zero.
        internal IntPtr NativeSource(PlanarAcousticSourceHandle handle)
        {
            Ensure();
            return Contains(handle) ? _simulation.NativeSource(_sources[handle.Index].Native) : IntPtr.Zero;
        }

        /// <summary>Sets the immutable native distance curve for a live source.</summary>
        public bool SetSourceDistanceCurve(
            PlanarAcousticSourceHandle handle,
            Bun3.Unity.Audio.DistanceAttenuationCurve curve
        )
        {
            Ensure();
            return Contains(handle) && _simulation.SetSourceDistanceCurve(_sources[handle.Index].Native, curve);
        }

        /// <summary>Enables or disables native distance gain for a live source.</summary>
        public bool SetSourceDistanceAttenuationEnabled(PlanarAcousticSourceHandle handle, bool enabled)
        {
            Ensure();
            return Contains(handle)
                && _simulation.SetSourceDistanceAttenuationEnabled(_sources[handle.Index].Native, enabled);
        }

        /// <summary>Updates the fallback attenuation endpoint and edge fade.</summary>
        public bool SetSourceDistanceRange(PlanarAcousticSourceHandle handle, float maximum, float fadeFraction)
        {
            Ensure();
            return Contains(handle)
                && _simulation.SetSourceDistanceRange(_sources[handle.Index].Native, maximum, fadeFraction);
        }

        /// <summary>Reads native evaluated-distance bounds and evaluation counts.</summary>
        public bool TryGetNativePathDistances(
            PlanarAcousticSourceHandle handle,
            out float shortest,
            out float longest,
            out int evaluatedCount,
            out int nonzeroGainCount
        )
        {
            Ensure();
            shortest = longest = 0;
            evaluatedCount = nonzeroGainCount = 0;
            return Contains(handle)
                && _simulation.TryGetPathDistanceRange(
                    _sources[handle.Index].Native,
                    out shortest,
                    out longest,
                    out evaluatedCount,
                    out nonzeroGainCount
                );
        }

        /// <summary>
        /// Gets output stereo width from the shortest native evaluated path. Missing path measurements retain full width;
        /// this never substitutes straight-line/grid distance or changes audibility, path EQ or attenuation.
        /// </summary>
        public float GetSpatialBlend(PlanarAcousticSourceHandle handle)
        {
            return TryGetNativePathDistances(handle, out float shortest, out _, out _, out _)
                ? _config.EvaluateSpatialBlend(shortest)
                : 1;
        }

        /// <summary>Evaluates an output-specific shared or inline stereo-width range using only native path measurements.</summary>
        public float GetSpatialBlend(
            PlanarAcousticSourceHandle handle,
            Bun3.Unity.Audio.SpatialBlendProfile profile,
            float monoDistance,
            float fullSpatialDistance
        )
        {
            if (!TryGetNativePathDistances(handle, out float shortest, out _, out _, out _))
            {
                return 1;
            }

            return profile != null
                ? profile.Evaluate(shortest)
                : Bun3.Unity.Audio.SpatialBlendProfile.Evaluate(shortest, monoDistance, fullSpatialDistance);
        }

        /// <summary>Whether the loaded native SDK exposes path diagnostic extensions.</summary>
        public bool SupportsNativePathDiagnostics => _simulation.SupportsPathDiagnostics;

        /// <summary>Enables opt-in native path capture when supported by the loaded SDK.</summary>
        public bool SetNativePathDiagnosticsEnabled(bool enabled)
        {
            Ensure();
            return _simulation.SetPathDiagnosticsEnabled(enabled);
        }

        /// <summary>Copies captured paths into caller-owned storage and reports dropped entries.</summary>
        public int CopyNativePathDiagnostics(
            PlanarAcousticSourceHandle handle,
            Span<SteamAudioPathDiagnostic> destination,
            out int dropped
        )
        {
            Ensure();
            dropped = 0;
            return Contains(handle)
                ? _simulation.CopyPathDiagnostics(_sources[handle.Index].Native, destination, out dropped)
                : 0;
        }

        /// <summary>Copies one captured path polyline into caller-owned storage.</summary>
        public int CopyNativePathDiagnosticPoints(
            PlanarAcousticSourceHandle handle,
            int index,
            Span<SA.Vector3> destination,
            out bool truncated
        )
        {
            Ensure();
            truncated = false;
            return Contains(handle)
                ? _simulation.CopyPathDiagnosticPoints(_sources[handle.Index].Native, index, destination, out truncated)
                : 0;
        }

        /// <summary>Updates an extruded planar box obstacle and invalidates prior paths before committing geometry.</summary>
        public void SetObstacle(int id, BoxCollider2D collider, bool closed)
        {
            Ensure();
            if (collider == null)
            {
                throw new ArgumentNullException(nameof(collider));
            }

            var matrix = collider.transform.localToWorldMatrix;
            var offset = collider.offset;
            var size = collider.size;
            Validate(offset);
            Validate(size);
            if (size.x <= 0 || size.y <= 0)
            {
                throw new ArgumentException("Door dimensions must be positive.", nameof(collider));
            }

            for (int i = 0; i < 16; i++)
            {
                if (!Finite(matrix[i]))
                {
                    throw new ArgumentException("Door transform must be finite.", nameof(collider));
                }
            }

            bool exists = _doors.TryGetValue(id, out var door);
            bool shapeChanged =
                !exists || !door.Matrix.Equals(matrix) || !door.Offset.Equals(offset) || !door.Size.Equals(size);
            if (!shapeChanged && door.Closed == closed)
            {
                return;
            }

            Door replacement = null;
            if (shapeChanged)
            {
                var polygon = CreateDoorPolygon(matrix, offset, size);
                if (Mathf.Abs(Cross(polygon.B - polygon.A, polygon.D - polygon.A)) < 0.0000001f)
                {
                    throw new ArgumentException("Door world shape is degenerate.", nameof(collider));
                }

                replacement = new Door
                {
                    Matrix = matrix,
                    Offset = offset,
                    Size = size,
                    Polygon = polygon,
                };
                replacement.Mesh = CreateDoorMesh(polygon);
            }

            try
            {
                Invalidate();
            }
            catch
            {
                if (replacement != null)
                {
                    replacement.Mesh.Dispose();
                }

                throw;
            }

            if (shapeChanged)
            {
                if (exists)
                {
                    if (door.Closed)
                    {
                        door.Mesh.Remove();
                    }

                    door.Mesh.Dispose();
                }

                door = replacement;
                _doors[id] = door;
            }
            else if (door.Closed)
            {
                door.Mesh.Remove();
            }

            door.Closed = closed;
            if (closed)
            {
                door.Mesh.Add();
            }

            CommitDoors();
        }

        /// <summary>Removes an obstacle and invalidates prior paths.</summary>
        public bool RemoveObstacle(int id)
        {
            Ensure();
            if (!_doors.TryGetValue(id, out var door))
            {
                return false;
            }

            Invalidate();
            if (door.Closed)
            {
                door.Mesh.Remove();
            }

            door.Mesh.Dispose();
            _doors.Remove(id);
            CommitDoors();
            return true;
        }

        internal static Quad CreateDoorPolygon(Matrix4x4 matrix, Vector2 offset, Vector2 size)
        {
            var half = size * .5f;
            return new Quad
            {
                A = matrix.MultiplyPoint3x4(offset + new Vector2(-half.x, -half.y)),
                B = matrix.MultiplyPoint3x4(offset + new Vector2(half.x, -half.y)),
                C = matrix.MultiplyPoint3x4(offset + new Vector2(half.x, half.y)),
                D = matrix.MultiplyPoint3x4(offset + new Vector2(-half.x, half.y)),
            };
        }

        void Invalidate()
        {
            if (_geometryRevision == ulong.MaxValue)
            {
                throw new InvalidOperationException("Geometry revision cannot wrap.");
            }

            _simulation.InvalidateGeometry(++_geometryRevision);
        }

        void CommitDoors()
        {
            _scene.Scene.Commit();
            var frame = _map.Frame;
            for (int y = 0; y < _map.Height; y++)
            {
                for (int x = 0; x < _map.Width; x++)
                {
                    bool blocked = _map.IsBlocked(x, y) || IsCellBlockedByDoor(frame, x, y);
                    _query.SetBlocked(x, y, blocked);
                }
            }
        }

        bool IsCellBlockedByDoor(AcousticGridFrame frame, int x, int y)
        {
            var cell = CellRun(frame, x, x + 1, y);
            foreach (var pair in _doors)
            {
                if (pair.Value.Closed && cell.Overlaps(pair.Value.Polygon))
                {
                    return true;
                }
            }

            return false;
        }

        internal static Quad CellRun(AcousticGridFrame frame, int start, int end, int y)
        {
            Vector3 corner = frame.Origin + frame.CellX * start + frame.CellY * y;
            Vector3 length = frame.CellX * (end - start);
            return new Quad
            {
                A = GamePoint(corner),
                B = GamePoint(corner + length),
                C = GamePoint(corner + length + frame.CellY),
                D = GamePoint(corner + frame.CellY),
            };
        }

        SteamAudioMeshScope CreateDoorMesh(Quad polygon)
        {
            // The grid closes every cell the door touches; the native mesh closes the same cells so a collider
            // that stops short of a wall cannot leave a native slit the grid treats as closed.
            var boxes = new List<Quad>
            {
                polygon
            };
            var frame = _map.Frame;
            for (int y = 0; y < _map.Height; y++)
            {
                int start = -1;
                for (int x = 0; x <= _map.Width; x++)
                {
                    bool covered = x < _map.Width && CellRun(frame, x, x + 1, y).Overlaps(polygon);
                    if (covered && start < 0)
                    {
                        start = x;
                    }
                    else if (!covered && start >= 0)
                    {
                        boxes.Add(CellRun(frame, start, x, y));
                        start = -1;
                    }
                }
            }

            var vertices = new SA.Vector3[8 * boxes.Count];
            var triangles = new SA.Triangle[12 * boxes.Count];
            int[] topology =
            {
                0,
                1,
                2,
                0,
                2,
                3,
                4,
                6,
                5,
                4,
                7,
                6,
                0,
                4,
                5,
                0,
                5,
                1,
                1,
                5,
                6,
                1,
                6,
                2,
                2,
                6,
                7,
                2,
                7,
                3,
                3,
                7,
                4,
                3,
                4,
                0,
            };
            for (int b = 0; b < boxes.Count; b++)
            {
                var box = boxes[b];
                var corners = new[]
                {
                    box.A,
                    box.B,
                    box.C,
                    box.D
                };
                for (int i = 0; i < 4; i++)
                {
                    vertices[8 * b + i] = new SA.Vector3
                    {
                        x = corners[i].x,
                        y = frame.Origin.y + _map.FloorHeight,
                        z = -corners[i].y,
                    };
                    vertices[8 * b + i + 4] = new SA.Vector3
                    {
                        x = corners[i].x,
                        y = frame.Origin.y + _map.CeilingHeight,
                        z = -corners[i].y,
                    };
                }

                for (int i = 0; i < 12; i++)
                {
                    triangles[12 * b + i] = new SA.Triangle
                    {
                        index0 = 8 * b + topology[3 * i],
                        index1 = 8 * b + topology[3 * i + 1],
                        index2 = 8 * b + topology[3 * i + 2],
                    };
                }
            }

            return new SteamAudioMeshScope(
                _scene.Scene,
                vertices,
                triangles,
                new int[triangles.Length],
                new[]
                {
                    new SA.Material
                    {
                        absorptionLow = .1f,
                        absorptionMid = .1f,
                        absorptionHigh = .1f,
                        scattering = .5f,
                    },
                }
            );
        }

        internal bool Contains(PlanarAcousticSourceHandle handle) =>
            !_disposed
            && ReferenceEquals(handle.Owner, this)
            && handle.Index >= 0
            && handle.Index < _sources.Length
            && _sources[handle.Index].Active
            && _sources[handle.Index].Generation == handle.Generation;

        Vector3 Point(Vector2 value) => new Vector3(value.x, _map.Frame.Origin.y + _map.EarHeight, -value.y);

        SA.CoordinateSpace3 Coordinates(Vector2 value)
        {
            var point = Point(value);
            return new SA.CoordinateSpace3
            {
                origin = new SA.Vector3
                {
                    x = point.x,
                    y = point.y,
                    z = point.z,
                },
                right = new SA.Vector3
                {
                    x = 1
                },
                up = new SA.Vector3
                {
                    y = 1
                },
                ahead = new SA.Vector3
                {
                    z = -1
                },
            };
        }

        static Vector2 GamePoint(Vector3 point) => new Vector2(point.x, -point.z);

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        static void Validate(Vector2 value)
        {
            if (!Finite(value.x) || !Finite(value.y))
            {
                throw new ArgumentException("Position must be finite.", nameof(value));
            }
        }

        void EnsureThread()
        {
            if (Environment.CurrentManagedThreadId != _thread)
            {
                throw new InvalidOperationException("Acoustic world operations belong to the creating thread.");
            }
        }

        void Ensure()
        {
            EnsureThread();
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(PlanarAcousticWorld));
            }
        }

        /// <summary>Releases retained resources. Repeated disposal is harmless.</summary>
        public void Dispose()
        {
            EnsureThread();
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _simulation?.Dispose();
            _simulation = null;
            foreach (var pair in _doors)
            {
                var door = pair.Value;
                if (door.Closed)
                {
                    door.Mesh.Remove();
                }

                door.Mesh.Dispose();
            }

            _doors.Clear();
            _scene?.Dispose();
            _scene = null;
            _context?.Release();
            _context = null;
        }
    }
}
