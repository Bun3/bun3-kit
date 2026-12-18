using UnityEngine;

namespace Bun3.Unity.Audio.SteamAudio
{
    /// <summary>Coordinates output generation lifetime with a planar acoustic world.</summary>
    public interface IPlanarAcousticOutput
    {
        /// <summary>Whether a new output generation needs immediate simulation.</summary>
        bool RequiresSimulation
        {
            get;
        }

        /// <summary>Registers or updates the source before simulation.</summary>
        void Prepare(PlanarAcousticWorld world);

        /// <summary>Publishes the latest native result to the output.</summary>
        void Publish(PlanarAcousticWorld world);

        /// <summary>Applies immediate connectivity gating between scheduled simulations.</summary>
        void Gate(PlanarAcousticWorld world, Vector2 listener);

        /// <summary>
        /// Publishes distance attenuation while no acoustic world can run: along <paramref name="routes"/> around walls and
        /// closed doors, or along the straight line when <paramref name="routes"/> is null.
        /// </summary>
        void PublishFallback(PlanarAcousticGridRoutes routes, Vector2 listener);

        /// <summary>Silences the current output generation.</summary>
        void Block();

        /// <summary>Silences output and releases its source registration.</summary>
        void BlockAndDetach();
    }

    /// <summary>Coordinates output generation lifetime with a planar acoustic world.</summary>
    public sealed class PlanarAcousticBinding
    {
        /// <summary>Reusable order-one spherical harmonic coefficient storage.</summary>
        public readonly float[] Coefficients = new float[4];
        PlanarAcousticWorld _owner;
        PlanarAcousticSourceHandle _handle;

        /// <summary>Current source registration; invalid while detached or capacity constrained.</summary>
        public PlanarAcousticSourceHandle Handle => _handle;

        /// <summary>Attaches an active source, retries capacity failures and detaches on world replacement.</summary>
        public void Prepare(PlanarAcousticWorld world, Vector2 position, bool active)
        {
            if (!ReferenceEquals(_owner, world))
            {
                Detach();
            }

            if (!active)
            {
                Detach();
                return;
            }

            _owner = world;
            if (!_handle.IsValid)
            {
                world.TryRegisterSource(position, out _handle);
            }
            else
            {
                world.SetSourcePosition(_handle, position);
            }
        }

        /// <summary>Applies the fallback native attenuation minimum to the current source.</summary>
        public bool SetSourceMinimumDistance(float minimumDistance) =>
            _owner != null
            && !_owner.IsDisposed
            && _handle.IsValid
            && _owner.SetSourceMinimumDistance(_handle, minimumDistance);

        /// <summary>Copies a valid path into the retained coefficient buffer.</summary>
        public bool TryGet(PlanarAcousticWorld world, out PlanarAcousticPath path)
        {
            path = default;
            return ReferenceEquals(world, _owner)
                && _handle.IsValid
                && world.TryGetPath(_handle, Coefficients, out path);
        }

        /// <summary>Applies the fallback maximum distance and edge fade.</summary>
        public bool SetSourceDistanceRange(float maximum, float fadeFraction) =>
            _owner != null
            && !_owner.IsDisposed
            && _handle.IsValid
            && _owner.SetSourceDistanceRange(_handle, maximum, fadeFraction);

        /// <summary>Applies an immutable authored curve or sanitized fallback range without steady-state allocation.</summary>
        public void ApplyDistanceProfile(
            bool enabled,
            Bun3.Unity.Audio.DistanceAttenuationProfile profile,
            float fallbackMinimum = 1,
            float fallbackMaximum = 15
        )
        {
            if (_owner == null || _owner.IsDisposed || !_handle.IsValid)
            {
                return;
            }

            _owner.SetSourceDistanceAttenuationEnabled(_handle, enabled);
            _owner.SetSourceDistanceCurve(_handle, profile != null ? profile.GetSnapshot() : null);
            if (profile != null)
            {
                return;
            }

            float minimum = SanitizeFallbackDistance(fallbackMinimum, 0);
            float maximum = SanitizeFallbackDistance(fallbackMaximum, .01f);
            SetSourceMinimumDistance(Mathf.Max(0, minimum));
            SetSourceDistanceRange(Mathf.Max(.01f, maximum), .2f);
        }

        /// <summary>The gain <see cref="ApplyDistanceProfile"/> gives a path of <paramref name="distance"/> metres.</summary>
        public static float StraightLineGain(SoundAcousticSettings acoustic, float distance)
        {
            if (!acoustic.DistanceAttenuation)
            {
                return 1;
            }

            if (acoustic.AttenuationProfile != null)
            {
                return acoustic.AttenuationProfile.GetSnapshot().Evaluate(distance);
            }

            return DistanceAttenuationProfile.Evaluate(
                distance,
                Mathf.Max(0, SanitizeFallbackDistance(acoustic.MinDistance, 0)),
                Mathf.Max(.01f, SanitizeFallbackDistance(acoustic.MaxDistance, .01f)),
                .2f
            );
        }

        static float SanitizeFallbackDistance(float distance, float fallback) =>
            float.IsNaN(distance) || float.IsInfinity(distance) ? fallback : distance;

        /// <summary>Releases the source if its owning world is still live.</summary>
        public void Detach()
        {
            if (_owner != null && !_owner.IsDisposed)
            {
                _owner.RemoveSource(_handle);
            }

            _owner = null;
            _handle = default;
        }
    }
}
