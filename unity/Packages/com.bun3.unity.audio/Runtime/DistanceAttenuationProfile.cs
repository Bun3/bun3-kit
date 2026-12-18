using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bun3.Unity.Audio
{
    /// <summary>Immutable copy of an authored Unity curve, safe from later profile edits.</summary>
    public sealed class DistanceAttenuationCurve
    {
        readonly AnimationCurve _curve;
        readonly Keyframe[] _keys;

        /// <summary>Gets the last key distance; distances at or beyond it are silent.</summary>
        public float MaximumDistance
        {
            get;
        }

        /// <summary>Copies all keys, tangents and weights. Construction is a cold operation.</summary>
        public DistanceAttenuationCurve(AnimationCurve source)
        {
            _keys = source == null ? Array.Empty<Keyframe>() : source.keys;
            _curve = new AnimationCurve(_keys);
            if (source != null)
            {
                _curve.preWrapMode = source.preWrapMode;
                _curve.postWrapMode = source.postWrapMode;
            }

            MaximumDistance = _curve.length == 0 ? 0 : _curve[_curve.length - 1].time;
        }

        internal bool Matches(AnimationCurve source)
        {
            if (
                source == null
                || source.length != _keys.Length
                || source.preWrapMode != _curve.preWrapMode
                || source.postWrapMode != _curve.postWrapMode
            )
            {
                return false;
            }

            for (int i = 0; i < _keys.Length; i++)
            {
                var expected = _keys[i];
                var actual = source[i];
                if (
                    !expected.time.Equals(actual.time)
                    || !expected.value.Equals(actual.value)
                    || !expected.inTangent.Equals(actual.inTangent)
                    || !expected.outTangent.Equals(actual.outTangent)
                    || !expected.inWeight.Equals(actual.inWeight)
                    || !expected.outWeight.Equals(actual.outWeight)
                    || expected.weightedMode != actual.weightedMode
                )
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Evaluates distance with nonfinite input rejected and output clamped to [0,1]. Empty curves are silent.</summary>
        public float Evaluate(float distance)
        {
            bool validDistance = !float.IsNaN(distance) && !float.IsInfinity(distance) && distance >= 0;
            bool hasFiniteEnd = !float.IsNaN(MaximumDistance) && !float.IsInfinity(MaximumDistance);
            if (!validDistance || !hasFiniteEnd || _curve.length == 0 || distance >= MaximumDistance)
            {
                return 0;
            }

            float gain = _curve.Evaluate(distance);
            if (float.IsNaN(gain) || float.IsInfinity(gain))
            {
                return 0;
            }

            return Math.Max(0, Math.Min(1, gain));
        }
    }

    /// <summary>Reusable distance curve consumed by spatial audio adapters.</summary>
    [CreateAssetMenu(menuName = "Bun3/Audio/Distance Attenuation Profile")]
    public sealed class DistanceAttenuationProfile : ScriptableObject
    {
        [
            SerializeField,
            Tooltip(
                "X: native path distance in metres. Y: volume multiplier (0 to 1). At and beyond the last key distance, output is zero. Put the last key at volume zero for a smooth end."
            )
        ]
        AnimationCurve volumeByDistance = CreateInverseDistanceCurve(1, 15, .2f);
        DistanceAttenuationCurve _snapshot;

        /// <summary>Gets or replaces the editable distance-in-metres/volume curve. In-place key edits are detected on snapshot access.</summary>
        public AnimationCurve VolumeByDistance
        {
            get => volumeByDistance ??= new AnimationCurve();
            set
            {
                volumeByDistance = value ?? new AnimationCurve();
                _snapshot = null;
            }
        }

        /// <summary>Returns an immutable native-callback snapshot, allocating only when the authored curve changes. Control thread only.</summary>
        public DistanceAttenuationCurve GetSnapshot()
        {
            var authored = VolumeByDistance;
            if (_snapshot == null || !_snapshot.Matches(authored))
            {
                _snapshot = new DistanceAttenuationCurve(authored);
            }

            return _snapshot;
        }

        /// <summary>Creates editable Hermite keys for inverse-distance attenuation with an edge fade.</summary>
        public static AnimationCurve CreateInverseDistanceCurve(float minimum, float maximum, float fadeFraction)
        {
            if (float.IsNaN(maximum) || float.IsInfinity(maximum) || maximum <= 0)
            {
                maximum = 15;
            }

            var times = new List<float>(24)
            {
                0,
                maximum
            };
            float start = Math.Min(maximum, Math.Max(.01f, minimum));
            for (int i = 1; i < 20; i++)
            {
                times.Add(start * (float)Math.Pow(maximum / start, i / 20d));
            }

            if (minimum > 0 && minimum < maximum)
            {
                times.Add(minimum);
            }

            float edge = maximum * (1 - fadeFraction);
            if (edge > 0 && edge < maximum)
            {
                times.Add(edge);
            }

            times.Sort();
            var keys = new List<Keyframe>(times.Count);
            for (int i = 0; i < times.Count; i++)
            {
                float d = times[i];
                if (i > 0 && d == times[i - 1])
                {
                    continue;
                }

                float epsilon = Math.Max(.000001f, maximum * .000001f);
                float gain = Evaluate(d, minimum, maximum, fadeFraction);
                float incoming = InverseDistanceSlope(Math.Max(0, d - epsilon), minimum, maximum, fadeFraction);
                float outgoing = InverseDistanceSlope(d + epsilon, minimum, maximum, fadeFraction);
                keys.Add(new Keyframe(d, gain, incoming, outgoing));
            }

            return new AnimationCurve(keys.ToArray());
        }

        static float InverseDistanceSlope(float distance, float minimum, float maximum, float fade)
        {
            if (distance >= maximum || fade <= 0)
            {
                return 0;
            }

            float inverse = distance <= minimum ? 1 : minimum / distance;
            float slope = distance <= minimum ? 0 : -minimum / (distance * distance);
            float edge = maximum * (1 - fade);
            return distance < edge
                ? slope
                : slope * (maximum - distance) / (maximum * fade) - inverse / (maximum * fade);
        }

        /// <summary>Evaluates the adapter curve using scalar snapshots, without Unity object access.</summary>
        public static float Evaluate(
            float distance,
            float minimum,
            float maximum,
            float fadeFraction,
            bool enabled = true
        )
        {
            if (!IsFiniteNonNegative(distance))
            {
                return 0;
            }

            if (!enabled)
            {
                return 1;
            }

            if (!IsValidRange(minimum, maximum, fadeFraction))
            {
                return 0;
            }

            float distanceGain = distance <= minimum ? 1 : minimum / distance;
            if (float.IsPositiveInfinity(maximum))
            {
                return distanceGain;
            }

            float remainingDistance = maximum - distance;
            float fadeDistance = maximum * fadeFraction;
            float fadeGain = Math.Max(0, Math.Min(1, remainingDistance / fadeDistance));
            return distanceGain * fadeGain;
        }

        private static bool IsFiniteNonNegative(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0;
        }

        private static bool IsValidRange(float minimum, float maximum, float fadeFraction)
        {
            // Positive infinity is a supported maximum: it disables the end fade.
            return IsFiniteNonNegative(minimum)
                && !float.IsNaN(maximum)
                && maximum > 0
                && IsFiniteNonNegative(fadeFraction)
                && fadeFraction > 0
                && fadeFraction <= 1;
        }
    }
}
