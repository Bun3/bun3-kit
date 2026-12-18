using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bun3.Unity.Audio.SteamAudio
{
    /// <summary>Registry of reusable output bindings, shared across acoustic world replacements.</summary>
    public sealed class PlanarAcousticOutputs
    {
        private readonly List<IPlanarAcousticOutput> _outputs = new();

        /// <summary>Registered outputs in processing order.</summary>
        public IReadOnlyList<IPlanarAcousticOutput> Items => _outputs;

        /// <summary>Adds an output and keeps it silent until the next valid simulation.</summary>
        public void Register(IPlanarAcousticOutput output)
        {
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            if (_outputs.Contains(output))
            {
                return;
            }

            output.BlockAndDetach();
            _outputs.Add(output);
        }

        /// <summary>Detaches and removes an output.</summary>
        public void Unregister(IPlanarAcousticOutput output)
        {
            if (_outputs.Remove(output))
            {
                output.BlockAndDetach();
            }
        }

        /// <summary>Silences every output before geometry changes.</summary>
        public void Block()
        {
            for (int i = 0; i < _outputs.Count; i++)
            {
                _outputs[i].Block();
            }
        }

        /// <summary>Silences and detaches all outputs while retaining registrations.</summary>
        public void Detach()
        {
            for (int i = 0; i < _outputs.Count; i++)
            {
                _outputs[i].BlockAndDetach();
            }
        }

        /// <summary>Clears registrations after detachment.</summary>
        public void Clear()
        {
            Detach();
            _outputs.Clear();
        }
    }

    /// <summary>Owns world/device lifetime and listener-driven, allocation-free steady-state output scheduling.</summary>
    public sealed class PlanarAcousticSessionScope : IDisposable
    {
        private readonly PlanarAcousticOutputs _outputs;
        private readonly Func<PlanarAcousticWorld> _createWorld;
        private readonly Func<PlanarAcousticGridRoutes> _createRoutes;
        private readonly Func<bool> _updateGeometry;
        private readonly Action _releaseGeometry;
        private AudioListener _listener;
        private float _nextTick,
            _nextListenerSearch;
        private bool _disposed;

        /// <summary>The current world; null after disposal or failed device reconstruction.</summary>
        public PlanarAcousticWorld World
        {
            get;
            private set;
        }

        /// <summary>Managed wall and door routes used while Steam Audio cannot run; null with a world or without a routes factory.</summary>
        public PlanarAcousticGridRoutes Routes
        {
            get;
            private set;
        }

        /// <summary>Last world initialization failure; null after successful reconstruction.</summary>
        public Exception LastInitializationError
        {
            get;
            private set;
        }

        /// <summary>
        /// Creates a world and subscribes to device changes. Geometry hooks must not mutate output registration.
        /// On a machine where Steam Audio cannot run, <paramref name="createRoutes"/> supplies the grid routes that
        /// <paramref name="updateGeometry"/> then feeds through <see cref="Routes"/>; without it sound ignores walls.
        /// </summary>
        public PlanarAcousticSessionScope(
            PlanarAcousticOutputs outputs,
            Func<PlanarAcousticWorld> createWorld,
            Func<bool> updateGeometry,
            Action releaseGeometry,
            Func<PlanarAcousticGridRoutes> createRoutes = null
        )
        {
            _outputs = outputs ?? throw new ArgumentNullException(nameof(outputs));
            _createWorld = createWorld ?? throw new ArgumentNullException(nameof(createWorld));
            _updateGeometry = updateGeometry;
            _releaseGeometry = releaseGeometry;
            _createRoutes = createRoutes;
            AudioSettings.OnAudioConfigurationChanged += OnDeviceChanged;
            TryReinitialize();
        }

        /// <summary>
        /// Finds the active listener and publishes current paths at the requested interval, immediately after geometry or source changes.
        /// On a machine where Steam Audio cannot run it publishes distance attenuation every tick instead, along
        /// <see cref="Routes"/> when present and refreshed at the same interval.
        /// </summary>
        public void Tick(float now, double simulationTime, float interval)
        {
            if (_disposed)
            {
                return;
            }

            if (World == null)
            {
                if (!SteamAudioAvailability.IsAvailable)
                {
                    PublishFallback(now, interval);
                }

                return;
            }

            try
            {
                if (float.IsNaN(interval) || float.IsInfinity(interval) || interval <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(interval));
                }

                RefreshListener(now);
                if (_listener == null)
                {
                    _outputs.Detach();
                    return;
                }

                bool geometryChanged = _updateGeometry != null && _updateGeometry();
                bool needsInitialSimulation = false;
                var items = _outputs.Items;
                var ear = World.ResolveListener(_listener.transform.position);
                for (int i = 0; i < items.Count; i++)
                {
                    items[i].Gate(World, ear);
                    needsInitialSimulation |= items[i].RequiresSimulation;
                }

                if (now < _nextTick && !geometryChanged && !needsInitialSimulation)
                {
                    return;
                }

                _nextTick = now + interval;
                for (int i = 0; i < items.Count; i++)
                {
                    items[i].Prepare(World);
                }

                World.Tick(ear, simulationTime);
                for (int i = 0; i < items.Count; i++)
                {
                    items[i].Publish(World);
                }
            }
            catch
            {
                ReleaseWorld();
                throw;
            }
        }

        private void PublishFallback(float now, float interval)
        {
            RefreshListener(now);
            if (_listener == null)
            {
                _outputs.Block();
                return;
            }

            Vector2 position = _listener.transform.position;
            if (Routes != null)
            {
                // A failing geometry hook degrades to straight lines instead of throwing every tick.
                try
                {
                    bool geometryChanged = _updateGeometry != null && _updateGeometry();
                    if (geometryChanged || !(now < _nextTick))
                    {
                        _nextTick = interval > 0 && !float.IsInfinity(interval) ? now + interval : now;
                        Routes.SetListener(position);
                    }
                }
                catch
                {
                    Routes = null;
                    throw;
                }
            }

            var items = _outputs.Items;
            for (int i = 0; i < items.Count; i++)
            {
                items[i].PublishFallback(Routes, position);
            }
        }

        private void RefreshListener(float now)
        {
            if (_listener != null && !_listener.isActiveAndEnabled)
            {
                _listener = null;
                _nextListenerSearch = 0;
            }

            if (_listener == null && now >= _nextListenerSearch)
            {
                _nextListenerSearch = now + 1f;
#if UNITY_6000_5_OR_NEWER
                var candidates = UnityEngine.Object.FindObjectsByType<AudioListener>();
#else
                var candidates = UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None);
#endif
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (candidates[i].isActiveAndEnabled)
                    {
                        _listener = candidates[i];
                        break;
                    }
                }
            }
        }

        /// <summary>Releases the current world and retries construction while retaining the enabled session's device subscription.</summary>
        public bool TryReinitialize()
        {
            if (_disposed)
            {
                return false;
            }

            ReleaseWorld();
            if (!SteamAudioAvailability.IsAvailable)
            {
                LastInitializationError = SteamAudioAvailability.Error;
                try
                {
                    Routes = _createRoutes?.Invoke();
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                }

                return false;
            }

            try
            {
                World = _createWorld() ?? throw new InvalidOperationException("The world factory returned null.");
                LastInitializationError = null;
                return true;
            }
            catch (Exception error)
            {
                LastInitializationError = error;
                return false;
            }
        }

        private void OnDeviceChanged(bool changed)
        {
            if (!_disposed && !TryReinitialize() && SteamAudioAvailability.IsAvailable)
            {
                Debug.LogException(LastInitializationError);
            }
        }

        private void ReleaseWorld()
        {
            _outputs.Detach();
            World?.Dispose();
            World = null;
            Routes = null;
            _releaseGeometry?.Invoke();
            _listener = null;
            _nextTick = _nextListenerSearch = 0;
        }

        /// <summary>Detaches all outputs and releases native resources and the device subscription.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            AudioSettings.OnAudioConfigurationChanged -= OnDeviceChanged;
            ReleaseWorld();
        }
    }
}
