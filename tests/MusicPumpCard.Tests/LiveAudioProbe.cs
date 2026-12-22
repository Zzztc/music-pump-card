using System.Buffers.Binary;
using System.Runtime.InteropServices;
using MusicPumpCard.Audio;
using NUnit.Framework;
using Serilog;

namespace MusicPumpCard.Tests;

/// <summary>
/// Manual probe: plays a synthesized 120 BPM groove through the default output device and checks that WASAPI
/// loopback capture, onset detection and tempo tracking work on real system audio. Explicit: not part of CI.
/// </summary>
[TestFixture, Explicit]
public sealed class LiveAudioProbe
{
	[DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "PlaySoundW")]
	private static extern bool PlaySound(string sound, IntPtr module, uint flags);

	private const uint Sync = 0x0000, NoDefault = 0x0002, Filename = 0x20000;

	private static void Play(string path) => PlaySound(path, IntPtr.Zero, Sync | NoDefault | Filename);

	private static void WriteWav(string path, float[] mono, double gain)
	{
		const int rate = Drums.Rate;
		var data = new byte[mono.Length * 4];
		for (var i = 0; i < mono.Length; i++)
		{
			var value = (short)Math.Clamp((int)(mono[i] * gain * 32767), -32768, 32767);
			BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 4), value);
			BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 4 + 2), value);
		}
		using var stream = File.Create(path);
		using var writer = new BinaryWriter(stream);
		writer.Write("RIFF"u8); writer.Write(36 + data.Length); writer.Write("WAVE"u8);
		writer.Write("fmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)2);
		writer.Write(rate); writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)16);
		writer.Write("data"u8); writer.Write(data.Length); writer.Write(data);
	}

	[Test]
	public async Task Loopback_captures_the_default_output_and_locks_to_120()
	{
		const double seconds = 12;
		var samples = Drums.Render(seconds, track =>
		{
			for (var i = 0; i * 0.5 + 0.4 < seconds - 0.2; i++)
			{
				var at = 0.4 + i * 0.5;
				track.Kick(at);
				if (i % 2 == 1) track.Snare(at);
				track.Hat(at, 0.3);
				track.Hat(at + 0.25, 0.3);
			}
		});
		var wav = Path.Combine(TestContext.CurrentContext.WorkDirectory, "live-probe-120.wav");
		WriteWav(wav, samples, 0.6);

		var onsets = new List<Onset>();
		var tracker = new TempoTracker();
		BeatDetector? detector = null;
		var captured = 0L;
		var peak = 0f;
		var faults = new List<AudioFault>();
		using var source = new LoopbackAudioSource(Log.Logger);
		source.Audio += (buffer, count, rate) =>
		{
			Interlocked.Add(ref captured, count);
			for (var i = 0; i < count; i++) if (Math.Abs(buffer[i]) > peak) peak = Math.Abs(buffer[i]);
			detector ??= new BeatDetector(rate, (time, flux) => { tracker.AddEnvelope(time, flux); tracker.MaybeUpdate(time); }, onsets.Add);
			detector.Process(buffer.AsSpan(0, count));
		};
		source.Fault += fault => { lock (faults) faults.Add(fault); };
		source.Start();
		await Task.Delay(700);
		await Task.Run(() => { Play(wav); });
		await Task.Delay(1200);
		TestContext.Progress.WriteLine($"captured={captured} samples ({captured / 48000.0:F1}s) peak={peak:F3} onsets={onsets.Count} L={onsets.Count(o => o.Band == Band.Low)} M={onsets.Count(o => o.Band == Band.Mid)} H={onsets.Count(o => o.Band == Band.High)} locked={tracker.Locked} bpm={tracker.Bpm:F1} conf={tracker.Confidence:F2} purity={tracker.Purity:F2} faults={string.Join(",", faults.Distinct())}");
		TestContext.Progress.WriteLine(string.Join(" ", onsets.Take(30).Select(o => $"{o.Band.ToString()[0]}@{o.TimeSeconds:F2}:{o.Strength:F2}")));
		Assert.That(captured, Is.GreaterThan(48000 * 5), "expected seconds of captured system audio");
		Assert.That(tracker.Locked, Is.True, "the 120 BPM groove should lock from live loopback audio");
		Assert.That(tracker.Bpm, Is.EqualTo(120).Within(1.5));
		Assert.That(onsets.Count(o => o.Band == Band.Low), Is.GreaterThan(8), "kicks should be detected in the low band");
	}
}
