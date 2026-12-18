using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;

namespace Bun3.Unity.Audio
{
    /// <summary>How a played sound is positioned in the world.</summary>
    public enum SpatialMode
    {
        /// <summary>2D playback, no spatialization.</summary>
        None,

        /// <summary>3D playback at a fixed position.</summary>
        Positional,

        /// <summary>3D playback tracking a Transform every frame.</summary>
        Follow,
    }

    /// <summary>
    /// Designer-tuned sound definition. The asset reference itself is the runtime key —
    /// no string or enum IDs. Fields are read once at play time; live edits apply to
    /// subsequent plays. With a shared profile assigned, each <c>Effective*</c> value comes from
    /// the profile unless that field is overridden, in which case the def's local value is used.
    /// </summary>
    [CreateAssetMenu(menuName = "Bun3/Audio/Sound Def", fileName = "SoundDef")]
    public sealed class SoundDef : ScriptableObject
    {
        /// <summary>Optional shared playback settings; null preserves the local group.</summary>
        public SoundPlaybackProfile PlaybackProfile;

        /// <summary>Optional shared routing settings; null preserves the local group.</summary>
        public SoundRoutingProfile RoutingProfile;

        /// <summary>Optional shared concurrency settings; null preserves the local group.</summary>
        public SoundConcurrencyProfile ConcurrencyProfile;

        /// <summary>Optional shared spatial settings; null preserves the local group.</summary>
        public SoundSpatialProfile SpatialProfile;

        /// <summary>Whether <paramref name="field"/> uses this def's local value instead of its shared profile's.</summary>
        public bool IsOverridden(SoundDefField field) => (_overrides & field) != 0;

        /// <summary>Raw override flags; a flag only matters while the field's profile is assigned.</summary>
        internal SoundDefField Overrides
        {
            get => _overrides;
            set => _overrides = value;
        }

        /// <summary>Resolved Volume from the shared playback profile or local settings.</summary>
        public FloatRange EffectiveVolume =>
            PlaybackProfile != null && !IsOverridden(SoundDefField.Volume) ? PlaybackProfile.Volume : Volume;

        /// <summary>Resolved Pitch from the shared playback profile or local settings.</summary>
        public FloatRange EffectivePitch =>
            PlaybackProfile != null && !IsOverridden(SoundDefField.Pitch) ? PlaybackProfile.Pitch : Pitch;

        /// <summary>Resolved Loop from the shared playback profile or local settings.</summary>
        public bool EffectiveLoop =>
            PlaybackProfile != null && !IsOverridden(SoundDefField.Loop) ? PlaybackProfile.Loop : Loop;

        /// <summary>Resolved MixerGroup from the shared routing profile or local settings.</summary>
        public AudioMixerGroup EffectiveMixerGroup =>
            RoutingProfile != null && !IsOverridden(SoundDefField.MixerGroup) ? RoutingProfile.MixerGroup : MixerGroup;

        /// <summary>Resolved VolumeGroup from the shared routing profile or local settings.</summary>
        public string EffectiveVolumeGroup =>
            RoutingProfile != null && !IsOverridden(SoundDefField.VolumeGroup)
                ? RoutingProfile.VolumeGroup
                : VolumeGroup;

        /// <summary>Resolved MaxInstances from the shared concurrency profile or local settings.</summary>
        public int EffectiveMaxInstances =>
            ConcurrencyProfile != null && !IsOverridden(SoundDefField.MaxInstances)
                ? ConcurrencyProfile.MaxInstances
                : MaxInstances;

        /// <summary>Resolved Cooldown from the shared concurrency profile or local settings.</summary>
        public float EffectiveCooldown =>
            ConcurrencyProfile != null && !IsOverridden(SoundDefField.Cooldown)
                ? ConcurrencyProfile.Cooldown
                : Cooldown;

        /// <summary>Resolved Priority from the shared concurrency profile or local settings, clamped to 0..255.</summary>
        public int EffectivePriority =>
            Mathf.Clamp(
                ConcurrencyProfile != null && !IsOverridden(SoundDefField.Priority)
                    ? ConcurrencyProfile.Priority
                    : Priority,
                0,
                255
            );

        /// <summary>Resolved Spatial from the shared spatial profile or local settings.</summary>
        public SpatialMode EffectiveSpatial =>
            SpatialProfile != null && !IsOverridden(SoundDefField.Spatial) ? SpatialProfile.Spatial : Spatial;

        /// <summary>Local or shared acoustic settings.</summary>
        public SoundAcousticSelection Acoustics => _acoustics;

        /// <summary>Resolved acoustic settings from the selected spatial owner.</summary>
        public SoundAcousticSettings EffectiveAcoustics =>
            SpatialProfile != null && !IsOverridden(SoundDefField.Acoustics)
                ? SpatialProfile.Acoustics.Resolve()
                : Acoustics.Resolve();

        /// <summary>Resolved Occlusion from the shared spatial profile or local settings.</summary>
        public bool EffectiveOcclusion =>
            SpatialProfile != null && !IsOverridden(SoundDefField.Occlusion) ? SpatialProfile.Occlusion : Occlusion;

        /// <summary>Resolved OcclusionVolumeAtFull from the shared spatial profile or local settings.</summary>
        public float EffectiveOcclusionVolumeAtFull =>
            SpatialProfile != null && !IsOverridden(SoundDefField.OcclusionVolumeAtFull)
                ? SpatialProfile.OcclusionVolumeAtFull
                : OcclusionVolumeAtFull;

        /// <summary>Candidate clips; one is chosen per play, avoiding the previous pick.</summary>
        public AudioClip[] Clips;

        /// <summary>Base volume range rolled per play.</summary>
        public FloatRange Volume = new(1f, 1f);

        /// <summary>Pitch range rolled per play.</summary>
        public FloatRange Pitch = new(1f, 1f);

        /// <summary>Whether playback loops until stopped.</summary>
        public bool Loop;

        /// <summary>Target mixer group; null falls back to the system's SFX group.</summary>
        public AudioMixerGroup MixerGroup;

        /// <summary>Optional logical group passed to the system gain resolver; independent of mixer routing.</summary>
        [Tooltip("Logical volume group interpreted by the game's gain resolver, e.g. sfx or ui.")]
        public string VolumeGroup = "sfx";

        /// <summary>Max simultaneous voices for this def; 0 = unlimited. Exceeding steals the oldest.</summary>
        public int MaxInstances;

        /// <summary>Minimum seconds between retriggers; 0 = none. Blocked plays return an invalid handle.</summary>
        public float Cooldown;

        /// <summary>
        /// Voice importance, 0 = most important, 255 = least. A full pool steals the least important
        /// voice (oldest on ties) and refuses a play less important than every active voice. Also
        /// applied as AudioSource.priority, which the engine uses to pick virtualized voices.
        /// </summary>
        [Range(0, 255)]
        public int Priority = 128;

        /// <summary>Spatialization mode.</summary>
        public SpatialMode Spatial = SpatialMode.None;

        /// <summary>Whether this sound participates in occlusion evaluation (3D sounds only).</summary>
        public bool Occlusion;

        /// <summary>Optional full-obstruction gain override; a negative value uses system settings.</summary>
        public float OcclusionVolumeAtFull = -1f;

        /// <summary>Progress curves and fades used only when this definition plays as a charge loop.</summary>
        public SoundChargeSettings Charge = new();

        [SerializeField, HideInInspector]
        private SoundDefField _overrides;

        [SerializeField, HideInInspector]
        private SoundAcousticSelection _acoustics = new();

        /// <summary>Round-robin memory: index of the clip chosen on the previous play.</summary>
        [System.NonSerialized]
        internal int LastClipIndex = -1;

#if BUN3_ADDRESSABLES
        /// <summary>
        /// Addressable clip alternative to <see cref="Clips"/>. Load with
        /// SoundSystem.PreloadAsync before playing; unpreloaded defs play nothing.
        /// </summary>
        public UnityEngine.AddressableAssets.AssetReferenceT<AudioClip>[] AddressableClips;
#endif

        /// <summary>
        /// Runtime clip cache; when set it takes precedence over <see cref="Clips"/>.
        /// Populated by preloading (or manually for runtime-created defs).
        /// </summary>
        [System.NonSerialized]
        internal AudioClip[] RuntimeClips;

        /// <summary>
        /// Gets the effective playback clips without copying: loaded runtime clips take precedence
        /// over authored clips. Returns null when neither source is assigned.
        /// </summary>
        public IReadOnlyList<AudioClip> PlaybackClips => EffectiveClips;

        internal AudioClip[] EffectiveClips => RuntimeClips ?? Clips;
    }
}
