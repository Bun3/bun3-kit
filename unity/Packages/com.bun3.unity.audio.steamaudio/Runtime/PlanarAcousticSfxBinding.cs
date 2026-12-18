using System;
using Bun3.Unity.Audio.SteamAudio;
using UnityEngine;

namespace Bun3.Unity.Audio.SteamAudio
{
    /// <summary>Binds one native SFX output to a planar simulation source and its authored distance profile.</summary>
    public class PlanarAcousticSfxBinding
        : IPlanarAcousticOutput,
            IPlanarAcousticDiagnostics,
            IPlanarSpatialBlendDiagnostics,
            IDisposable
    {
        readonly AudioSource _source;
        readonly SteamAudioSoundOutput _output;
        readonly PlanarAcousticBinding _binding = new();
        long _preparedGeneration;

        /// <inheritdoc/>
        public PlanarAcousticSourceHandle SourceHandle => _binding.Handle;

        /// <inheritdoc/>
        public string Label => _source != null ? _source.name : string.Empty;

        /// <inheritdoc/>
        public Vector2 Position => _source != null ? (Vector2)_source.transform.position : Vector2.zero;

        /// <inheritdoc/>
        public bool IsBlocked => _output.IsBlocked;

        /// <inheritdoc/>
        public bool DistanceAttenuation => _output.Acoustics.DistanceAttenuation;

        /// <inheritdoc/>
        public DistanceAttenuationProfile AttenuationProfile => _output.Acoustics.AttenuationProfile;

        /// <inheritdoc/>
        public float MinimumDistance => _output.Acoustics.MinDistance;

        /// <inheritdoc/>
        public float MaximumDistance => _output.Acoustics.MaxDistance;

        /// <summary>Whether the active native output generation has not been prepared yet.</summary>
        public bool RequiresSimulation => _output.IsActive && _output.Generation != _preparedGeneration;

        /// <summary>Binds an existing pooled source and native output without owning their disposal.</summary>
        public PlanarAcousticSfxBinding(AudioSource source, SteamAudioSoundOutput output)
        {
            _source = source;
            _output = output;
        }

        /// <summary>Synchronizes source position, generation and attenuation before simulation.</summary>
        public void Prepare(PlanarAcousticWorld world)
        {
            var acoustic = _output.Acoustics;
            bool active = _output.IsActive && _output.IsAvailable;
            _binding.Prepare(
                world,
                _source != null ? (Vector2)_source.transform.position : Vector2.zero,
                _source != null && active
            );
            if (active)
            {
                _binding.ApplyDistanceProfile(
                    acoustic.DistanceAttenuation,
                    acoustic.AttenuationProfile,
                    acoustic.MinDistance,
                    acoustic.MaxDistance
                );
            }

            _preparedGeneration = _output.Generation;
        }

        /// <summary>Publishes current native coefficients and gates missing paths silent.</summary>
        public void Publish(PlanarAcousticWorld world)
        {
            if (!_output.IsActive)
            {
                return;
            }

            var acoustic = _output.Acoustics;
            if (!_output.IsAvailable || !_binding.TryGet(world, out var path))
            {
                _output.Block();
                return;
            }

            _output.SetSimulationSource(world.NativeSource(_binding.Handle));
            _output.SetPath(path.Gain, GetSpatialBlend(world, acoustic), path.SimulationResult.NormalizeEq);
        }

        /// <inheritdoc/>
        public float GetSpatialBlend(PlanarAcousticWorld world) => GetSpatialBlend(world, _output.Acoustics);

        float GetSpatialBlend(PlanarAcousticWorld world, SoundAcousticSettings acoustic) =>
            acoustic.InheritSpatialBlend
                ? world.GetSpatialBlend(_binding.Handle)
                : world.GetSpatialBlend(
                    _binding.Handle,
                    acoustic.SpatialBlendProfile,
                    acoustic.MonoDistance,
                    acoustic.FullSpatialDistance
                );

        /// <summary>Immediately gates sources without current connectivity and probe coverage.</summary>
        public void Gate(PlanarAcousticWorld world, Vector2 listener)
        {
            if (!_output.IsActive)
            {
                return;
            }

            if (_source == null || !world.IsRouteCovered(_source.transform.position, listener))
            {
                Block();
            }
        }

        /// <inheritdoc/>
        public void PublishFallback(PlanarAcousticGridRoutes routes, Vector2 listener)
        {
            if (!_output.IsActive)
            {
                return;
            }

            if (!_output.IsAvailable || _source == null)
            {
                _output.Block();
                return;
            }

            float distance = PlanarAcousticGridRoutes.Distance(routes, _source.transform.position, listener);
            if (float.IsPositiveInfinity(distance))
            {
                _output.Block();
                return;
            }

            _output.SetPath(PlanarAcousticBinding.StraightLineGain(_output.Acoustics, distance), 1, false);
        }

        /// <summary>Silences the active native generation.</summary>
        public void Block() => _output.Block();

        /// <summary>Silences output and releases source registration.</summary>
        public void BlockAndDetach()
        {
            Block();
            _output.SetSimulationSource(IntPtr.Zero);
            _binding.Detach();
            _preparedGeneration = 0;
        }

        /// <summary>Detaches this binding; the caller retains ownership of the playback output.</summary>
        public virtual void Dispose()
        {
            BlockAndDetach();
        }
    }
}
