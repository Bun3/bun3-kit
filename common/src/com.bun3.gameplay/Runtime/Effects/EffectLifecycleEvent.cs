#nullable enable
namespace Bun3.Gameplay.Effects
{
    /// <summary>Kind of an effect-instance lifecycle event.</summary>
    public enum EffectLifecycleKind : byte
    {
        /// <summary>Newly applied.</summary>
        Applied = 0,

        /// <summary>Expired normally after its duration elapsed.</summary>
        Expired = 1,

        /// <summary>Removed early (e.g. by an ongoing condition).</summary>
        RemovedPrematurely = 2,

        /// <summary>Stack count changed.</summary>
        StackChanged = 3,
    }

    /// <summary>One lifecycle event of an effect instance.</summary>
    public readonly struct EffectLifecycleEvent
    {
        /// <summary>Creates an event.</summary>
        /// <param name="kind">Event kind.</param>
        /// <param name="target">Unit the instance is active on.</param>
        /// <param name="instanceId">Id of the affected effect instance.</param>
        /// <param name="effectId">Effect id.</param>
        /// <param name="stack">Stack count at the time of the event.</param>
        /// <param name="source">Caster that applied the instance.</param>
        /// <param name="level">Instance level at the time of the event.</param>
        public EffectLifecycleEvent(
            EffectLifecycleKind kind,
            TargetId target,
            ulong instanceId,
            int effectId,
            int stack,
            TargetId source,
            int level
        )
        {
            Kind = kind;
            Target = target;
            InstanceId = instanceId;
            EffectId = effectId;
            Stack = stack;
            Source = source;
            Level = level;
        }

        /// <summary>Event kind.</summary>
        public EffectLifecycleKind Kind
        {
            get;
        }

        /// <summary>Unit the instance is active on.</summary>
        public TargetId Target
        {
            get;
        }

        /// <summary>Id of the affected effect instance.</summary>
        public ulong InstanceId
        {
            get;
        }

        /// <summary>Effect id.</summary>
        public int EffectId
        {
            get;
        }

        /// <summary>Stack count at the time of the event.</summary>
        public int Stack
        {
            get;
        }

        /// <summary>Caster that applied the instance.</summary>
        public TargetId Source
        {
            get;
        }

        /// <summary>Instance level at the time of the event.</summary>
        public int Level
        {
            get;
        }
    }
}
