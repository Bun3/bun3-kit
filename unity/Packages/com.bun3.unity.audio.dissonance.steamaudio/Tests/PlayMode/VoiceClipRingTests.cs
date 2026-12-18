using System;
using NUnit.Framework;

namespace Bun3.Unity.Audio.Dissonance.SteamAudio.Tests
{
    public sealed class VoiceClipRingTests
    {
        static RingWrite[] Plan(VoiceClipRing ring, int play)
        {
            var writes = new RingWrite[4];
            int count = ring.Plan(play, writes);
            return writes.AsSpan(0, count).ToArray();
        }

        static void AssertWrite(RingWrite write, int start, int count, bool silence)
        {
            Assert.That(write.Start, Is.EqualTo(start));
            Assert.That(write.Count, Is.EqualTo(count));
            Assert.That(write.Silence, Is.EqualTo(silence));
        }

        [Test]
        public void FirstPlanWritesLeadThenSilence()
        {
            var ring = new VoiceClipRing(48000, lengthSeconds: 1f);
            Assert.That(ring.LengthFrames, Is.EqualTo(48000));
            Assert.That(ring.BlockFrames, Is.EqualTo(480));
            var writes = Plan(ring, 0);
            Assert.That(writes, Has.Length.EqualTo(2));
            AssertWrite(writes[0], 0, 2880, false);
            AssertWrite(writes[1], 2880, 44640, true);
        }

        [Test]
        public void SteadyPlanWritesOnlyTheAdvance()
        {
            var ring = new VoiceClipRing(48000, lengthSeconds: 1f);
            Plan(ring, 0);
            var writes = Plan(ring, 480);
            Assert.That(ring.AdvancedFrames, Is.EqualTo(480));
            Assert.That(writes, Has.Length.EqualTo(2));
            AssertWrite(writes[0], 2880, 480, false);
            AssertWrite(writes[1], 47520, 480, true);
            Assert.That(ring.Underruns, Is.Zero);
        }

        [Test]
        public void OverrunResyncsWithoutRepeatingAudio()
        {
            var ring = new VoiceClipRing(48000, lengthSeconds: 1f);
            Plan(ring, 0);
            var writes = Plan(ring, 10000);
            Assert.That(ring.Underruns, Is.EqualTo(1));
            Assert.That(
                ring.SkipFrames,
                Is.EqualTo(10080 - 2880),
                "The speech the play position passed is consumed, not written."
            );
            AssertWrite(writes[0], 10080, 2880, false);
            Plan(ring, 10560);
            Assert.That(ring.SkipFrames, Is.Zero);
        }

        [Test]
        public void LateStartSkipsWholeDueBlocksOnce()
        {
            var ring = new VoiceClipRing(48000, lengthSeconds: 1f);
            ring.Start(0, 1000);
            var writes = Plan(ring, 0);
            Assert.That(ring.SkipFrames, Is.EqualTo(960));
            Assert.That(ring.Underruns, Is.Zero, "A late start is not a stall.");
            AssertWrite(writes[0], 0, 2880, false);
            Plan(ring, 480);
            Assert.That(ring.SkipFrames, Is.Zero);
            Assert.That(ring.SpeechFramesPlayed, Is.EqualTo(960 + 480));
        }

        [Test]
        public void SilenceAheadClearsWrittenSpeechBeyondTheMargin()
        {
            var ring = new VoiceClipRing(48000, lengthSeconds: 1f);
            Plan(ring, 0);
            Plan(ring, 480);
            var writes = new RingWrite[4];
            int count = ring.SilenceAhead(1024, writes);
            Assert.That(count, Is.EqualTo(1));
            AssertWrite(writes[0], 1920, 1440, true);
            Assert.That(ring.SilenceAhead(4000, writes), Is.Zero, "Nothing written beyond the margin needs clearing.");
        }

        [Test]
        public void DefaultRingOutlastsLongStalls()
        {
            Assert.That(new VoiceClipRing(48000).LengthFrames, Is.EqualTo(4 * 48000));
        }

        [Test]
        public void SpeechFramesPlayedIncludeSkippedSpeech()
        {
            var ring = new VoiceClipRing(48000, lengthSeconds: 1f);
            Plan(ring, 0);
            Plan(ring, 1440);
            Assert.That(ring.SpeechFramesPlayed, Is.EqualTo(1440));
            Plan(ring, 10000);
            Assert.That(ring.Underruns, Is.EqualTo(1));
            Plan(ring, 10560);
            Assert.That(
                ring.SpeechFramesPlayed,
                Is.EqualTo(10560),
                "Skipped speech is consumed from the stream, so it counts as delivered."
            );
        }

        [Test]
        public void WrapAroundSplitsWrites()
        {
            var ring = new VoiceClipRing(48000, lengthSeconds: 1f);
            Plan(ring, 0);
            var writes = Plan(ring, 45600);
            AssertWrite(writes[0], 45600, 2400, false);
            AssertWrite(writes[1], 0, 480, false);
        }
    }
}
