using System;
using Bun3.Unity.Audio.SteamAudio;
using UnityEngine;
using SA = global::SteamAudio;

namespace Bun3.Unity.Audio.Dissonance.SteamAudio
{
    /// <summary>Connects Dissonance output generations to a planar simulation without game dependencies.</summary>
    public sealed class DissonancePlanarAcousticOutput
        : IPlanarAcousticOutput,
            IPlanarAcousticDiagnostics,
            IPlanarSpatialBlendDiagnostics,
            IDisposable
    {
        readonly PlanarAcousticBinding binding = new();
        readonly DissonanceSteamAudioPlayback _playback;
        readonly IResolvedSoundAcousticSettings _settings;
        static readonly SA.CoordinateSpace3 Listener = new()
        {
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
        long _preparedGeneration;

        /// <inheritdoc/>
        public PlanarAcousticSourceHandle SourceHandle => binding.Handle;

        /// <inheritdoc/>
        public string Label => _playback != null ? _playback.PlayerName : string.Empty;

        /// <inheritdoc/>
        public Vector2 Position => _playback != null ? (Vector2)_playback.transform.position : Vector2.zero;

        /// <inheritdoc/>
        public bool IsBlocked => _playback == null || _playback.Parameters == null || _playback.Parameters.IsBlocked;

        /// <inheritdoc/>
        public bool DistanceAttenuation => ResolvedAcoustics.DistanceAttenuation;

        /// <inheritdoc/>
        public DistanceAttenuationProfile AttenuationProfile => ResolvedAcoustics.AttenuationProfile;

        /// <inheritdoc/>
        public float MinimumDistance => ResolvedAcoustics.MinDistance;

        /// <inheritdoc/>
        public float MaximumDistance => ResolvedAcoustics.MaxDistance;

        /// <inheritdoc/>
        public bool RequiresSimulation =>
            _playback != null
            && _playback.IsSpeaking
            && !_playback.IsRetiring
            && _playback.Parameters != null
            && _playback.Parameters.Generation != _preparedGeneration;

        /// <summary>Creates an output backed by the shared resolved acoustic settings contract.</summary>
        public static DissonancePlanarAcousticOutput FromAcoustics(
            DissonanceSteamAudioPlayback playback,
            IResolvedSoundAcousticSettings settings
        ) => new(playback, settings);

        DissonancePlanarAcousticOutput(DissonanceSteamAudioPlayback playback, IResolvedSoundAcousticSettings settings)
        {
            _playback = playback != null ? playback : throw new System.ArgumentNullException(nameof(playback));
            _settings = settings ?? throw new System.ArgumentNullException(nameof(settings));
            playback.StartBlocked = true;
            playback.Configure(CreateRenderer, binding.Coefficients, Listener);
        }

        static SteamAudioPathRenderer CreateRenderer(int rate, int frame) =>
            SteamAudioAvailability.IsAvailable ? SteamAudioPathRenderer.CreateDefault(rate, frame) : null;

        /// <summary>Detaches the source registration. Playback owns its DSP lifetime.</summary>
        public void Dispose() => BlockAndDetach();

        /// <inheritdoc/>
        public void Prepare(PlanarAcousticWorld world)
        {
            var parameters = _playback != null ? _playback.Parameters : null;
            bool active = _playback != null && _playback.IsSpeaking && !_playback.IsRetiring && parameters != null;
            bool available = _settings != null && _settings.IsAvailable;
            binding.Prepare(world, _playback.transform.position, active && available);
            if (active && available)
            {
                var acoustic = _settings.Acoustics;
                binding.ApplyDistanceProfile(
                    acoustic.DistanceAttenuation,
                    acoustic.AttenuationProfile,
                    acoustic.MinDistance,
                    acoustic.MaxDistance
                );
            }

            // Capacity failure retries on the normal interval, without forcing a native tick every frame.
            _preparedGeneration = active ? parameters.Generation : 0;
        }

        /// <inheritdoc/>
        public void Publish(PlanarAcousticWorld world)
        {
            var parameters = _playback != null ? _playback.Parameters : null;
            if (parameters == null)
            {
                return;
            }

            bool available = _settings != null && _settings.IsAvailable;
            if (!available)
            {
                parameters.TrySetBlocked(parameters.Generation, true);
                return;
            }

            var acoustic = _settings.Acoustics;
            if (!binding.TryGet(world, out var path))
            {
                parameters.TrySetBlocked(parameters.Generation, true);
                return;
            }

            var result = path.SimulationResult;
            var pathSettings = new PathPlaybackSettings(
                path.Listener,
                result.EqLow,
                result.EqMid,
                result.EqHigh,
                path.Gain,
                result.NormalizeEq,
                GetSpatialBlend(world, acoustic)
            );
            bool published = parameters.TryPublish(parameters.Generation, binding.Coefficients, pathSettings);
            parameters.TrySetBlocked(parameters.Generation, !published);
        }

        /// <inheritdoc/>
        public void PublishFallback(PlanarAcousticGridRoutes routes, Vector2 listener)
        {
            var parameters = _playback != null ? _playback.Parameters : null;
            if (parameters == null)
            {
                return;
            }

            if (_settings == null || !_settings.IsAvailable)
            {
                parameters.TrySetBlocked(parameters.Generation, true);
                return;
            }

            float distance = PlanarAcousticGridRoutes.Distance(routes, Position, listener);
            if (float.IsPositiveInfinity(distance))
            {
                parameters.TrySetBlocked(parameters.Generation, true);
                return;
            }

            float gain = PlanarAcousticBinding.StraightLineGain(_settings.Acoustics, distance);
            bool published = parameters.TryPublish(
                parameters.Generation,
                binding.Coefficients,
                new PathPlaybackSettings(Listener, gain: gain)
            );
            parameters.TrySetBlocked(parameters.Generation, !published);
        }

        /// <inheritdoc/>
        public float GetSpatialBlend(PlanarAcousticWorld world)
        {
            return GetSpatialBlend(world, ResolvedAcoustics);
        }

        float GetSpatialBlend(PlanarAcousticWorld world, SoundAcousticSettings acoustic) =>
            acoustic.InheritSpatialBlend
                ? world.GetSpatialBlend(binding.Handle)
                : world.GetSpatialBlend(
                    binding.Handle,
                    acoustic.SpatialBlendProfile,
                    acoustic.MonoDistance,
                    acoustic.FullSpatialDistance
                );

        SoundAcousticSettings ResolvedAcoustics =>
            _settings != null && _settings.IsAvailable ? _settings.Acoustics : SoundAcousticSettings.Default;

        /// <inheritdoc/>
        public void Gate(PlanarAcousticWorld world, Vector2 listener)
        {
            var config = _settings;
            if (config == null || !config.IsAvailable || !world.IsRouteCovered(_playback.transform.position, listener))
            {
                Block();
            }
        }

        /// <inheritdoc/>
        public void Block()
        {
            var parameters = _playback != null ? _playback.Parameters : null;
            parameters?.TrySetBlocked(parameters.Generation, true);
        }

        /// <inheritdoc/>
        public void BlockAndDetach()
        {
            Block();
            binding.Detach();
            _preparedGeneration = 0;
        }
    }
}
