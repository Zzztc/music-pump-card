namespace MusicPumpCard;

internal enum PulseStatus
{
	Waiting,
	Listening,
	Locked,
	NoDevice,
	Unavailable
}

/// <summary>
/// One visual frame of the engine. <c>Kick/Snare/Hat</c> are percussive hit envelopes (held vocal notes are
/// filtered out of the mid and high bands); <c>AllKick/AllSnare/AllHat</c> are the raw envelopes every onset
/// feeds, used by cards that switch vocal-note suppression off. Beat is the tempo-grid pulse (every beat);
/// OddBeat fires on the first, third, fifth... grid beats and EvenBeat on the second, fourth, sixth... for
/// the alternate border rates; BPM is 0 until the grid locks. Values are quantized before publishing so
/// unchanged frames produce no UI patches.
/// </summary>
internal sealed record PulseSnapshot(float Kick, float Snare, float Hat, float Beat, double Bpm, PulseStatus Status,
	float AllKick = 0, float AllSnare = 0, float AllHat = 0, float OddBeat = 0, float EvenBeat = 0)
{
	internal static PulseSnapshot Waiting { get; } = new(0, 0, 0, 0, 0, PulseStatus.Waiting);

	/// <summary>Sample-like snapshot where raw and percussive envelopes and every beat pulse coincide.</summary>
	internal static PulseSnapshot Plain(float kick, float snare, float hat, float beat, double bpm, PulseStatus status = PulseStatus.Locked, float oddBeat = float.NaN, float evenBeat = float.NaN)
		=> new(kick, snare, hat, beat, bpm, status, kick, snare, hat, float.IsNaN(oddBeat) ? beat : oddBeat, float.IsNaN(evenBeat) ? beat : evenBeat);
}
