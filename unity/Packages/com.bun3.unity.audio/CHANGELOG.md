# Changelog

## [0.11.0] - 2026-12-08

### Added

- `IAttenuatingSoundVoiceOutput`: a started output can scale the source volume with `OutputGain`. The system multiplies it into the voice volume every tick and before `Play`, so an output that cannot render natively can still attenuate.

## [0.10.0] - 2026-11-06

### Added

- Sound Catalog table: a toolbar menu shows the table's tooltips in English or Korean.
  The choice is saved per user in EditorPrefs; translations live in
  `Editor/Localization/ko.po`, keyed by the English text, and a text without one stays English.

## [0.9.0] - 2026-11-05

### Added

- Sound Catalog table inspector, also in a resizable window (**Window > Bun3 > Sound
  Catalog** or **Open in Window**): search, filter chips, sorting, prefix grouping and
  column tooltips; cell editing with undo; Volume and Priority bulk edits on the selected
  rows that are shown; a cell menu (override, revert, select profile, copy to selected
  rows, preview, duplicate, rename, delete); **+ Add Sound**; a detail pane for the
  selected sound; and preview at the sound's rolled volume and pitch. Rows without clips
  and invalid rows are marked in place instead of one warning box per key.
- Per-field profile overrides: `SoundDefField` flags with `SoundDef.IsOverridden`, and
  `SoundAcousticField` flags in `SoundAcousticSelection.Overrides`. Each `Effective*` value
  and `SoundAcousticSelection.Resolve()` use the local value of an overridden field;
  without flags nothing changes.
- `SoundCatalogEditing` (`AddSound`, `Duplicate`, `Rename`, `Delete`, `IsOwnedBy`,
  `Validate`) and `SoundDefOverrides` (`IsInherited`, `Override`, `Revert`, `UseLocal` and
  the acoustic variants), the editor API the table and setup code share.
- Static `SoundSystem.PlayCharge(key, fallbackKey)`, `PlayChargeAt` and a
  Transform-following overload, with `SoundDef.Charge` (`SoundChargeSettings`) on the loop
  definition. The one-shots are the keys `key.start`, `key.complete` and `key.cancel`,
  each falling back to the fallback key's part.
- `ChargeSoundHandle.Stop()` ends a charge at once without a one-shot.

### Changed

- Detaching a profile (Use local, or setting it to None) copies its values into the local
  fields first, so the sound does not change. Assigning a profile still copies nothing.
- Definitions live as hidden sub-assets of the catalog file, created and managed from the
  table. The table marks rows whose definition is outside the catalog file;
  `ValidateOrThrow` still accepts them.
- The SoundDef inspector shows inherited values disabled with per-field Override and Revert
  on right-click, plus Use local and Edit profile per group, instead of editing the shared
  profile. It shows the charge settings of a looping definition, and its preview applies
  the rolled volume and pitch.

### Breaking

- `ChargeSoundDef` and the instance `PlayCharge(ChargeSoundDef…)` overloads are removed.
  Use `SoundSystem.PlayCharge(key, fallbackKey)` with the loop definition's
  `SoundDef.Charge`.

## [0.8.1] - 2026-11-05

### Fixed

- PlayMode tests no longer emit the Unity 6000.5 `FindObjectsByType(FindObjectsSortMode)` deprecation warning; earlier editors keep the old call.

## [0.8.0] - 2026-11-02

### Added

- `SoundSystem.Play(key, fallbackKey)` and `PlayAt(key, fallbackKey, position)` play
  the fallback key only when the first key has nothing to play.

### Changed

- Static `Play` and `PlayAt` return the started `SoundHandle` instead of `void`, so a
  looping definition played by key can be stopped. Unknown keys return
  `SoundHandle.Invalid`. Callers that converted these methods to `Action` delegates
  must wrap them in a lambda.
- Static key calls treat a definition without loaded clips like an unknown key: `Play`
  and `PlayAt` fall back or return `SoundHandle.Invalid` without the per-call Editor
  warning, and `PlayMusic` stops the music. Catalog entries can be authored before
  their audio arrives.

## [0.7.0] - 2026-11-01

### Added

- Static entry point: `SoundSystem.Initialize(catalog, config)` validates the
  catalog, creates `SoundSystem.Current` and prepares every catalog definition;
  `Shutdown()` disposes it and also runs on application quit. `Play(key)` plays in
  2D, `PlayAt(key, position)` plays positionally unless the definition's spatial
  mode is None, `PlayMusic(key)` keeps the same key playing and stops music for an
  unknown key, and `StopMusic()` fades it out. Unknown keys are ignored without a
  log; calls before `Initialize` are ignored with one Editor warning. Key playback
  does not allocate. Disposing `Current` directly clears the static state.
- `SoundSystemConfig.MusicFadeSeconds` (default 1) for the static music calls,
  `PrepareDefinition` (runs per catalog definition during `Initialize`; a thrown
  exception is logged and initialization continues) and `OnDisposed` (runs once
  after disposal, or when construction fails after config validation).
- Audio configuration change recovery: every `SoundSystem` handles
  `AudioSettings.OnAudioConfigurationChanged` (device switch or
  `AudioSettings.Reset`) and recovers only what actually stopped. A voice whose
  source stopped completes and frees its slot, including voices waiting for an
  output adapter's completion; while `AudioListener.pause` is set this waits for
  the first unpaused tick. Stopped music resumes from the playhead cached each
  tick with a 0.05 s fade-in, rescheduling the loop from the remaining intro; a
  stopped fading-out track, or one whose clip lost its data, is silenced; paused
  music stays paused and is restored by `ResumeMusic`. Sources, clips and
  prepared definitions are not recreated.
- In the Editor, a catalog definition whose clips or spatial mode change while playing is
  prepared again on the next tick, and `PrepareDefinition` runs for it again.

### Fixed

- `SoundSystem.Dispose` (and therefore `Shutdown`) outside Play Mode destroys the
  pool root with `DestroyImmediate` instead of logging "Destroy may not be called
  from edit mode".

## [0.6.0] - 2026-10-29

### Added

- `SoundDef.Priority` / `SoundConcurrencyProfile.Priority` (0 = most important,
  255 = least, default 128) and `SoundDef.EffectivePriority`. A full voice pool
  steals the least important voice, oldest on ties, and refuses a play that every
  active voice outranks; a refused play starts no cooldown. The priority is applied
  as `AudioSource.priority` for engine voice virtualization.
- `SoundSystem.PlayMusic(SoundDef, fade)` plays a catalog definition on the music
  channels with the existing crossfade rules. Its volume follows the live
  `GroupGain` of the definition's `VolumeGroup`.

### Changed

- Music sources use `AudioSource.priority` 0.
- With equal priorities, stealing is unchanged (oldest voice).

## [0.5.0] - 2026-10-14

### Added

- `ChargeSoundDef` and `SoundSystem.PlayCharge` (2D, fixed position, transform
  follow) returning `ChargeSoundHandle`: a looping layer whose volume and pitch
  follow `SetProgress(0..1)` through `VolumeByProgress`/`PitchByProgress` curves,
  with optional start, complete and cancel one-shots. `Complete`/`Cancel` fade the
  loop out once and return the one-shot's handle; stolen, ended or disposed charges
  do nothing. Progress updates do not allocate.

## [0.4.0] - 2026-09-20

Covers 0.3.1 through 0.4.0.

### Added

- `SoundAcousticSettings`, the shareable `SoundAcousticProfile` asset and
  `SoundAcousticSelection` (shared profile or local settings) as
  `SoundDef.Acoustics` and `SoundSpatialProfile.Acoustics`;
  `SoundDef.EffectiveAcoustics` resolves the active settings. Inspector drawers for
  acoustic selections. `IResolvedSoundAcousticSettings` exposes live resolved
  settings to native playback adapters.
- `SoundSystem.Prepare(SoundDef)` / `Prepare(SoundCatalog)` prewarm cooldown
  bookkeeping so the first cooldown playback does not allocate.
- `SoundDef.PlaybackClips` exposes the clips playback uses (preloaded clips first).

### Changed

- `DistanceAttenuationProfile.CreateLegacyCurve` is now `CreateInverseDistanceCurve`.
- Basic AudioSource playback honors the resolved distance-attenuation setting
  (flat rolloff when disabled).

### Removed

- **Breaking:** per-field acoustic members on `SoundDef` and `SoundSpatialProfile`
  (`MinDistance`, `MaxDistance`, `DistanceAttenuation`, `AttenuationProfile`,
  `InheritSpatialBlend`, `SpatialBlendProfile`, `MonoDistance`,
  `FullSpatialDistance`) and their `Effective*` accessors. Use `Acoustics` /
  `EffectiveAcoustics`.
- **Breaking:** `DistanceAttenuationProfile.MinimumDistance`, `MaximumDistance`
  and `FadeFraction`.

## [0.3.0] - 2026-09-13

### Added

- `SoundCatalog`: ordinal string keys mapped to `SoundDef` assets, with validation
  and allocation-free warm lookup.
- Shared definition profiles referenced from `SoundDef`: `SoundPlaybackProfile`,
  `SoundRoutingProfile`, `SoundConcurrencyProfile` and `SoundSpatialProfile`, plus
  `DistanceAttenuationProfile` and `SpatialBlendProfile` for native adapters.
- Request-local `Play(def, position, spatial, volumeScale)` and
  `ISpatialSoundVoiceOutput` for owners that receive the effective request mode.
- `SoundDef.VolumeGroup` with live `SoundSystemConfig.GroupGain`.
- Add SDK-independent Editor setup commands to explicitly synchronize installed optional adapters or disable them before SDK removal on Standalone, Android, iOS and WebGL.


## [0.2.0] - 2026-09-12

### Added

- Optional prewarmed `ISoundVoiceOutput` owners through `SoundSystemConfig.CreateVoiceOutput`.
  Owners can replace SFX processing and driver configuration while the core retains gain,
  fades and mixer routing. Native output completion can include processing tails.
- Explicit Unsupported/Started/Unavailable start results prevent handled failures from
  falling back to dry clips. Retirement precedes source reuse, stop and disposal; logical
  pitch updates reach the owner without modifying its driver pitch.
- Owned spatial processing bypasses the core's occlusion queries, low-pass and occlusion
  gain. Null/unsupported owners preserve ordinary playback and music behavior.

## [0.1.2] - 2026-09-12

### Added

- `SoundSystemConfig.OnSourceCreated` prepares each pooled SFX source once at
  construction. Callback failure destroys the partial pool before registration.

## [0.1.1] - 2026-09-11

### Added

- Fixed-capacity external playback registrations with generation-safe handles,
  explicit gain, mixer routing and existing low-pass filter ownership, and
  restoration on release or disposal without changing playback state.

### Fixed

- A reentrant stolen-voice completion callback can no longer make an outer
  `Play` call return a handle belonging to the callback's replacement voice.
- A reentrant source-configuration callback can no longer make the outer `Play`
  restart a replacement voice occupying the same pool slot.

## [0.1.0] - 2026-09-04

### Added

- Initial core: `SoundSystem` with a prewarmed `AudioSource` pool driven by a
  single player-loop tick (no MonoBehaviours, no coroutines).
- Generation-validated `SoundHandle` — stale handles no-op instead of throwing.
  `SoundHandle` exposes `IsValid` only; a speculative `IsPlaying` alias was
  removed before this package's first release.
- `SoundSystem.SetCompletionCallback`: registers a callback invoked once when
  a voice ends (natural end, fade-out, steal, Stop, or dispose), with the
  original (now-stale) handle.
- Coroutine-free fade-in/fade-out.
- Per-`SoundDef` voice limits (oldest steals when exceeded) and cooldowns.
- Pitch/volume variation via rolled `FloatRange`s.
- 2D, fixed-position, and transform-following 3D playback.
- Logical channel volumes (`Master`/`Music`/`Sfx`/`Voice`) via `AudioMixer`.
- UniTask-based playback awaiting (`PlayAsync`, `SoundHandle.WaitAsync`/`StopAsync`).
- Zero-allocation hot play/tick path (asserted by a PlayMode test).
- Isolated variation RNG (private `System.Random`, optional `RandomSeed`) — never
  consumes `UnityEngine.Random` state, so seeded gameplay stays deterministic.
- Music subsystem: sample-accurate intro+loop via `PlayScheduled`, crossfade with
  newest-wins channel stealing, pause/resume with loop-schedule recomputation,
  and awaitable transitions (`PlayMusicAsync`/`StopMusicAsync`).
- Occlusion: pluggable `IOcclusionProvider` (built-in raycast default),
  round-robin per-frame evaluation, smoothed volume attenuation and low-pass
  filtering via `SoundDef.Occlusion` and `SoundSystemConfig` tuning.
  `OcclusionChecksPerFrame = 0` disables the pipeline entirely (no raycasts,
  no filters) — the off switch for external spatializer adapters.
- `SoundSystemConfig.OnVoiceConfigured`: per-play hook invoked after an SFX
  source is fully configured, just before `Play` — lets adapters (e.g. the
  Steam Audio package) attach and configure components on the pooled
  `AudioSource`.
- `PitchWithTimescale` (SFX pitch scaled by `Time.timeScale`) and
  `SoundSystem.TransitionTo` (thin `AudioMixerSnapshot.TransitionTo` wrapper).
- Bundled default `AudioMixer` (`Bun3DefaultAudioMixer`, groups `Music`/`SFX`/
  `Voice`, params `MasterVolume`/`MusicVolume`/`SfxVolume`/`VoiceVolume`,
  snapshots `Normal`/`Paused`) as a zero-setup fallback.
- `SoundDef.AddressableClips` (requires `com.unity.addressables`, otherwise
  compiles out entirely): `SoundSystem.PreloadAsync`/`IsPreloaded`/
  `ReleasePreloaded` load and release Addressable clips ahead of `Play`;
  unpreloaded defs play nothing, and load failures silent-skip with a
  development-build warning.
- `SoundDef` inspector Preview/Stop buttons (new `Editor` assembly), reached via
  reflection over `UnityEditor.AudioUtil` with a graceful no-throw fallback when
  the expected methods are missing.
- `Samples~/AudioDemo`: an asset-free demo (procedurally-generated intro/loop/SFX
  clips) that ear-verifies the intro-loop DSP seam and exercises crossfade,
  pause/resume, and pitch-varied SFX.
