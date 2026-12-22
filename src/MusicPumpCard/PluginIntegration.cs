using System.Text.Json;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.Ui;
using MacroDeck.Sdk.Widgets;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Patches;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using MusicPumpCard.Audio;
using Serilog;

namespace MusicPumpCard;

public sealed class PluginIntegration : IPluginIntegration, IWidgetTypeProvider, IUiProvider, IAsyncDisposable
{
	private readonly TimeProvider _clock;
	private readonly ILogger _logger;
	private readonly Func<IAudioSource> _createSource;
	private readonly UiState<PulseSnapshot> _feed = new(PulseSnapshot.Waiting);
	private readonly object _startGate = new();
	private PulseEngine? _engine;
	private string? _type;

	public PluginIntegration(TimeProvider clock, ILogger logger) : this(clock, logger, () => new LoopbackAudioSource(logger)) { }

	internal PluginIntegration(TimeProvider clock, ILogger logger, Func<IAudioSource> createSource)
	{
		_clock = clock;
		_logger = logger;
		_createSource = createSource;
	}

	public IReadOnlyList<IActionDefinition> Actions => [];

	public IReadOnlyList<UiSurfaceDeclaration> Surfaces { get; } =
	[
		new() { Kind = UiSurfaceKinds.Widget, SessionMode = UiSessionModes.Shared },
		new() { Kind = UiSurfaceKinds.Preview, SessionMode = UiSessionModes.Shared },
		new() { Kind = UiSurfaceKinds.Config, SessionMode = UiSessionModes.Exclusive }
	];

	public async Task InitializeAsync(IWidgetTypeProviderContext context, CancellationToken cancellationToken)
	{
		var registration = await context.RegisterWidgetTypeAsync(new WidgetTypeDescriptor("pulse-card", Strings.Widget.Name(),
			Strings.Widget.Description(), DefaultData: CardOptions.Defaults, DataSchema: CardOptions.Schema,
			HasConfiguration: true), cancellationToken);
		_type = registration.WidgetTypeId;
	}

	public Task InitializeAsync(IIntegrationContext context) => Task.CompletedTask;

	public async ValueTask DisposeAsync() => await ShutdownAsync().ConfigureAwait(false);

	public async Task ShutdownAsync()
	{
		PulseEngine? engine;
		lock (_startGate)
		{
			engine = _engine;
			_engine = null;
		}
		if (engine != null) await engine.DisposeAsync().ConfigureAwait(false);
		_feed.Value = PulseSnapshot.Waiting;
	}

	public Task<IUiSession?> CreateSessionAsync(UiSessionRequest request, CancellationToken cancellationToken)
	{
		var surface = request.Surface;
		string? Attribute(string key) => surface.Attributes.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
		if (_type == null || Attribute(UiWidgetSurfaceAttributes.WidgetType) != _type) return Task.FromResult<IUiSession?>(null);
		if (surface.Kind == UiSurfaceKinds.Config && Attribute(UiConfigSurfaceAttributes.EntryPoint) == UiConfigEntryPoints.WidgetConfig)
		{
			surface.Attributes.TryGetValue(UiConfigSurfaceAttributes.WidgetData, out var draft);
			return Task.FromResult<IUiSession?>(new ViewSession(new UiView(surface, WidgetConfigView.Build(CardOptions.Read(draft)))));
		}
		if (surface.Kind is not (UiSurfaceKinds.Widget or UiSurfaceKinds.Preview)) return Task.FromResult<IUiSession?>(null);
		surface.Attributes.TryGetValue(UiWidgetSurfaceAttributes.Data, out var data);
		var sample = surface.Kind == UiSurfaceKinds.Preview && surface.Attributes.TryGetValue("sample", out var flag) && flag.ValueKind == JsonValueKind.True;
		if (surface.Kind == UiSurfaceKinds.Widget) EnsureEngine();
		var state = sample ? new UiState<PulseSnapshot>(WidgetView.Example()) : _feed;
		var content = WidgetView.Build(state, CardOptions.Read(data), sample);
		return Task.FromResult<IUiSession?>(new ViewSession(new UiView(surface, content)));
	}

	private void EnsureEngine()
	{
		lock (_startGate)
		{
			if (_engine != null) return;
			_engine = new PulseEngine(_feed, _createSource, _clock, _logger);
			_engine.Start();
		}
	}
}

internal sealed class ViewSession : IUiSession
{
	private readonly UiView _view;
	internal ViewSession(UiView view)
	{
		_view = view;
		_view.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
		_view.HandlerFaulted += (_, e) => Faulted?.Invoke(this, new UiSessionFaultedEventArgs("Widget event failed", e.Exception));
	}
	public event EventHandler? Changed;
	public event EventHandler<UiSessionFaultedEventArgs>? Faulted;
	public UiTree BuildTree() => _view.Tree;
	public IReadOnlyList<UiPatch> DrainPatches() => _view.DrainPatches();
	public void Dispatch(UiEvent uiEvent) => _view.Dispatch(uiEvent);
	public ValueTask DisposeAsync() { _view.Dispose(); return ValueTask.CompletedTask; }
}
