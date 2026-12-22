namespace MusicPumpCard.Audio;

internal enum AudioFault
{
	NoDevice,
	Unavailable
}

/// <summary>A restartable source of mono audio at the capture rate plus faults when no audio can be read.</summary>
internal interface IAudioSource : IDisposable
{
	event Action<float[], int, int>? Audio;

	event Action<AudioFault>? Fault;

	void Start();
}
