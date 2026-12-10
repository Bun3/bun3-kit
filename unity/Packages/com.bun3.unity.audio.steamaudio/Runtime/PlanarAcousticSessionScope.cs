using System;
using System.Collections.Generic;
using UnityEngine;
namespace Bun3.Unity.Audio.SteamAudio
{
    /// <summary>Registry of reusable output bindings, shared across acoustic world replacements.</summary>
    public sealed class PlanarAcousticOutputs
    {
        private readonly List<IPlanarAcousticOutput> outputs = new();
        /// <summary>Registered outputs in processing order.</summary>
        public IReadOnlyList<IPlanarAcousticOutput> Items => outputs;
        /// <summary>Adds an output and keeps it silent until the next valid simulation.</summary>
        public void Register(IPlanarAcousticOutput output)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (outputs.Contains(output)) return;
            output.BlockAndDetach();
            outputs.Add(output);
        }
        /// <summary>Detaches and removes an output.</summary>
        public void Unregister(IPlanarAcousticOutput output)
        { if (outputs.Remove(output)) output.BlockAndDetach(); }
        /// <summary>Silences every output before geometry changes.</summary>
        public void Block() { for (int i = 0; i < outputs.Count; i++) outputs[i].Block(); }
        /// <summary>Silences and detaches all outputs while retaining registrations.</summary>
        public void Detach() { for (int i = 0; i < outputs.Count; i++) outputs[i].BlockAndDetach(); }
        /// <summary>Clears registrations after detachment.</summary>
        public void Clear() { Detach(); outputs.Clear(); }
    }

    /// <summary>Owns world/device lifetime and listener-driven, allocation-free steady-state output scheduling.</summary>
    public sealed class PlanarAcousticSessionScope : IDisposable
    {
        private readonly PlanarAcousticOutputs outputs;
        private readonly Func<PlanarAcousticWorld> createWorld;
        private readonly Func<PlanarAcousticGridRoutes> createRoutes;
        private readonly Func<bool> updateGeometry;
        private readonly Action releaseGeometry;
        private AudioListener listener;
        private float nextTick, nextListenerSearch;
        private bool disposed;
        /// <summary>The current world; null after disposal or failed device reconstruction.</summary>
        public PlanarAcousticWorld World { get; private set; }
        /// <summary>Managed wall and door routes used while Steam Audio cannot run; null with a world or without a routes factory.</summary>
        public PlanarAcousticGridRoutes Routes { get; private set; }
        /// <summary>Last world initialization failure; null after successful reconstruction.</summary>
        public Exception LastInitializationError { get; private set; }
        /// <summary>
        /// Creates a world and subscribes to device changes. Geometry hooks must not mutate output registration.
        /// On a machine where Steam Audio cannot run, <paramref name="createRoutes"/> supplies the grid routes that
        /// <paramref name="updateGeometry"/> then feeds through <see cref="Routes"/>; without it sound ignores walls.
        /// </summary>
        public PlanarAcousticSessionScope(PlanarAcousticOutputs outputs, Func<PlanarAcousticWorld> createWorld,
            Func<bool> updateGeometry, Action releaseGeometry, Func<PlanarAcousticGridRoutes> createRoutes = null)
        {
            this.outputs = outputs ?? throw new ArgumentNullException(nameof(outputs));
            this.createWorld = createWorld ?? throw new ArgumentNullException(nameof(createWorld));
            this.updateGeometry = updateGeometry;
            this.releaseGeometry = releaseGeometry;
            this.createRoutes = createRoutes;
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
            if (disposed) return;
            if (World == null)
            {
                if (!SteamAudioAvailability.IsAvailable) PublishFallback(now, interval);
                return;
            }
            try
            {
                if (float.IsNaN(interval) || float.IsInfinity(interval) || interval <= 0)
                    throw new ArgumentOutOfRangeException(nameof(interval));
                RefreshListener(now);
                if (listener == null) { outputs.Detach(); return; }
                bool geometryChanged = updateGeometry != null && updateGeometry();
                bool needsInitialSimulation = false;
                var items = outputs.Items;
                var ear = World.ResolveListener(listener.transform.position);
                for (int i = 0; i < items.Count; i++)
                {
                    items[i].Gate(World, ear);
                    needsInitialSimulation |= items[i].RequiresSimulation;
                }
                if (now < nextTick && !geometryChanged && !needsInitialSimulation) return;
                nextTick = now + interval;
                for (int i = 0; i < items.Count; i++) items[i].Prepare(World);
                World.Tick(ear, simulationTime);
                for (int i = 0; i < items.Count; i++) items[i].Publish(World);
            }
            catch { ReleaseWorld(); throw; }
        }
        private void PublishFallback(float now, float interval)
        {
            RefreshListener(now);
            if (listener == null) { outputs.Block(); return; }
            Vector2 position = listener.transform.position;
            if (Routes != null)
            {
                // A failing geometry hook degrades to straight lines instead of throwing every tick.
                try
                {
                    bool geometryChanged = updateGeometry != null && updateGeometry();
                    if (geometryChanged || !(now < nextTick))
                    {
                        nextTick = interval > 0 && !float.IsInfinity(interval) ? now + interval : now;
                        Routes.SetListener(position);
                    }
                }
                catch { Routes = null; throw; }
            }
            var items = outputs.Items;
            for (int i = 0; i < items.Count; i++) items[i].PublishFallback(Routes, position);
        }
        private void RefreshListener(float now)
        {
            if (listener != null && !listener.isActiveAndEnabled) { listener = null; nextListenerSearch = 0; }
            if (listener == null && now >= nextListenerSearch)
            {
                nextListenerSearch = now + 1f;
#if UNITY_6000_5_OR_NEWER
                var candidates = UnityEngine.Object.FindObjectsByType<AudioListener>();
#else
                var candidates = UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None);
#endif
                for (int i = 0; i < candidates.Length; i++)
                    if (candidates[i].isActiveAndEnabled) { listener = candidates[i]; break; }
            }
        }

        /// <summary>Releases the current world and retries construction while retaining the enabled session's device subscription.</summary>
        public bool TryReinitialize()
        {
            if (disposed) return false;
            ReleaseWorld();
            if (!SteamAudioAvailability.IsAvailable)
            {
                LastInitializationError = SteamAudioAvailability.Error;
                try { Routes = createRoutes?.Invoke(); }
                catch (Exception error) { Debug.LogException(error); }
                return false;
            }
            try
            {
                World = createWorld() ?? throw new InvalidOperationException("The world factory returned null.");
                LastInitializationError = null;
                return true;
            }
            catch (Exception error) { LastInitializationError = error; return false; }
        }
        private void OnDeviceChanged(bool changed)
        {
            if (!disposed && !TryReinitialize() && SteamAudioAvailability.IsAvailable) Debug.LogException(LastInitializationError);
        }
        private void ReleaseWorld()
        {
            outputs.Detach();
            World?.Dispose(); World = null; Routes = null;
            releaseGeometry?.Invoke();
            listener = null; nextTick = nextListenerSearch = 0;
        }
        /// <summary>Detaches all outputs and releases native resources and the device subscription.</summary>
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            AudioSettings.OnAudioConfigurationChanged -= OnDeviceChanged;
            ReleaseWorld();
        }
    }
}
