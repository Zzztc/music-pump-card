using MacroDeck.Localization;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Previews;
using MacroDeck.Ui.Runtime;

namespace MusicPumpCard;

internal static class WidgetView
{
	internal static UiElement Build(UiState<PulseSnapshot> feed, CardOptions card, bool sample = false)
	{
		PulseSnapshot? rendered = null;
		PulseReading? reading = null;
		PulseReading Read()
		{
			var current = feed.Value;
			if (!ReferenceEquals(current, rendered) || reading == null)
			{
				reading = PulseReading.From(current, card);
				rendered = current;
			}
			return reading;
		}
		UiText StatusText()
		{
			if (sample) return UiText.Of(Strings.Status.Sample());
			return feed.Value.Status switch
			{
				PulseStatus.NoDevice => UiText.Of(Strings.Status.NoDevice()),
				PulseStatus.Unavailable => UiText.Of(Strings.Status.Unavailable()),
				PulseStatus.Waiting => UiText.Of(Strings.Status.Waiting()),
				PulseStatus.Listening => UiText.Of(Strings.Status.Listening()),
				_ => UiText.Of(card.Subtitle)
			};
		}
		bool ShowStatus() => sample || (card.ShowStatus && (feed.Value.Status != PulseStatus.Locked || card.Subtitle.Length > 0));

		var header = new UiStack
		{
			Key = "header", Direction = UiComponentDirections.Horizontal, Justify = UiComponentJustify.Start,
			Align = UiComponentAlignments.Center, Gap = 0.012,
			Children =
			[
				new UiTextRun
				{
					Key = "title", Text = string.IsNullOrWhiteSpace(card.Title) ? UiText.Of(Strings.Widget.Title()) : UiText.Of(card.Title),
					Color = UiValue.From(() => Read().Ink), Size = UiSize.Capped(0.112, 17),
					Weight = UiComponentTextWeights.SemiBold, MaxLines = 1
				}
			]
		};
		var bpm = new UiStack
		{
			Key = "bpm", Fill = true, Direction = UiComponentDirections.Horizontal, Justify = UiComponentJustify.Center,
			Align = UiComponentAlignments.Center, Gap = 0.014,
			Children =
			[
				new UiTextRun
				{
					Key = "value", Text = UiText.From(() => Read().Bpm), Color = UiValue.From(() => Read().Ink),
					Size = UiSize.Capped(0.27, 40), MinSize = UiSize.Capped(0.14, 18), Weight = UiComponentTextWeights.Bold, MaxLines = 1
				},
				new UiTextRun
				{
					Key = "unit", Text = UiText.Of(Strings.Widget.BpmUnit()), Color = UiValue.From(() => Read().InkMuted),
					Size = UiSize.Capped(0.081, 12), Weight = UiComponentTextWeights.SemiBold, MaxLines = 1
				}
			]
		};
		var status = new UiWhen
		{
			Key = "statusGate", Condition = ShowStatus,
			Content = () => new UiTextRun
			{
				Key = "status", Text = UiText.Optional(StatusText), Color = UiValue.From(() => Read().InkMuted),
				Size = UiSize.Capped(0.081, 12), Align = UiComponentAlignments.Center, MaxLines = 1
			}
		};
		var colors = card.Colors;
		UiRangeBar Bar(string key, UiValue<double> end, string color) => new()
		{
			Key = key, Start = 0.0, End = end, StartColor = color, EndColor = color, Thickness = UiSize.Capped(0.05, 5), Fill = true
		};
		var meters = new UiWhen
		{
			Key = "metersGate", Condition = () => card.ShowMeters,
			Content = () => new UiStack
			{
				Key = "meters", Direction = UiComponentDirections.Horizontal, Gap = 0.014,
				Children =
				[
					Bar("kick", UiValue.From(() => Read().Kick), colors.Kick),
					Bar("snare", UiValue.From(() => Read().Snare), colors.Snare),
					Bar("hat", UiValue.From(() => Read().Hat), colors.Hat)
				]
			}
		};
		var body = new UiStack
		{
			Key = "body", Fill = true, Direction = UiComponentDirections.Vertical, Padding = UiSize.Capped(0.065, 12), Gap = 0.012,
			Children =
			[
				new UiWhen { Key = "titleGate", Condition = () => card.ShowTitle, Content = () => header },
				new UiWhen { Key = "bpmGate", Condition = () => card.ShowBpm, Content = () => bpm },
				status,
				meters
			]
		};
		return new UiLayer
		{
			Key = "tile", Children =
			[
				new UiModifier
				{
					Key = "frame", Child = new UiButton
					{
						Key = "pulse", Background = UiValue.From(() => Read().Background), Events = [], Children = [body]
					},
					BorderWidth = UiSize.Capped(1.0, card.BorderWidth), BorderColor = UiValue.From(() => Read().Border),
					BorderLine = UiComponentBorderLines.Solid, Radius = UiSize.Capped(0.165, 20)
				}
			]
		};
	}

	internal static PulseSnapshot Example() => PulseSnapshot.Plain(0.95f, 0.12f, 0.3f, 0.4f, 128);

	// Default options show nothing but the flashing tile; the scenario previews opt into the extra readouts.
	private static readonly CardOptions Plain = new();
	private static readonly CardOptions Readouts = new(ShowBpm: true, ShowMeters: true);
	private static readonly CardOptions Everything = new(ShowTitle: true, ShowStatus: true, ShowBpm: true, ShowMeters: true, Subtitle: "On air");

	[UiPreview("Playing", Profile = UiPreviewProfiles.Widget)]
	public static UiElement Playing() => Build(new(Example()), Plain, true);
	[UiPreview("Kick", Profile = UiPreviewProfiles.Widget)]
	public static UiElement Kick() => Build(new(PulseSnapshot.Plain(1f, 0.08f, 0.2f, 0.9f, 120)), Readouts, false);
	[UiPreview("Snare", Profile = UiPreviewProfiles.Widget)]
	public static UiElement Snare() => Build(new(PulseSnapshot.Plain(0.2f, 0.95f, 0.3f, 0.55f, 96)), Readouts with { Palette = "sunset" }, false);
	[UiPreview("Hat", Profile = UiPreviewProfiles.Widget)]
	public static UiElement Hat() => Build(new(PulseSnapshot.Plain(0.12f, 0.3f, 1f, 0.6f, 174)), Readouts with { Palette = "ice" }, false);
	[UiPreview("Full", Profile = UiPreviewProfiles.Widget)]
	public static UiElement Full() => Build(new(PulseSnapshot.Plain(0.9f, 0.2f, 0.4f, 0.5f, 126)), Everything, false);
	[UiPreview("LongFade", Profile = UiPreviewProfiles.Widget)]
	public static UiElement LongFade() => Build(new(PulseSnapshot.Plain(0.3f, 0.15f, 0.1f, 0.3f, 120)), Readouts with { FadeMs = 320 }, false);
	[UiPreview("Listening", Profile = UiPreviewProfiles.Widget)]
	public static UiElement Listening() => Build(new(PulseSnapshot.Plain(0.5f, 0.1f, 0.25f, 0.3f, 0, PulseStatus.Listening)), Readouts with { ShowStatus = true }, false);
	[UiPreview("Waiting", Profile = UiPreviewProfiles.Widget)]
	public static UiElement Waiting() => Build(new(PulseSnapshot.Waiting), Readouts with { ShowStatus = true }, false);
	[UiPreview("NoDevice", Profile = UiPreviewProfiles.Widget)]
	public static UiElement NoDevice() => Build(new(PulseSnapshot.Waiting with { Status = PulseStatus.NoDevice }), Readouts with { ShowStatus = true }, false);
}
