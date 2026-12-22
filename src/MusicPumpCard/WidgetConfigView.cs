using MacroDeck.Localization;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Config.Options;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Runtime;

namespace MusicPumpCard;

internal static class WidgetConfigView
{
	internal static UiElement Build(CardOptions c)
	{
		static UiChoiceInput Select(string key, LocalizedString label, string value, params UiOption[] choices) => new()
		{
			Key = key, Label = label, Segmented = true, Binding = Bind.To(new UiState<string>(value)),
			Options = UiValue.Of<IReadOnlyList<UiOption>>(choices)
		};
		static UiNumberInput Number(string key, LocalizedString label, double value) => new()
		{ Key = key, Label = label, Binding = Bind.To(new UiState<double>(value)) };
		static UiStringInput Text(string key, LocalizedString label, string value) => new()
		{ Key = key, Label = label, LiteralOnly = true, Binding = Bind.To(new UiState<string>(value)) };
		static UiBooleanInput Flag(string key, LocalizedString label, bool value) => new()
		{ Key = key, Label = label, Binding = Bind.To(new UiState<bool>(value)) };
		static UiColorInput Color(string key, LocalizedString label, string value) => new()
		{ Key = key, Label = label, Binding = Bind.To(new UiState<string>(value)) };
		return new UiWidgetConfiguration
		{
			Key = "edit", Properties = new UiWidgetProperties
			{
				Key = "properties", Children =
				[
					Select("palette", Strings.Card.Palette(), c.Palette, UiOption.Of("neon", Strings.Palette.Neon()),
						UiOption.Of("sunset", Strings.Palette.Sunset()), UiOption.Of("ice", Strings.Palette.Ice()),
						UiOption.Of("custom", Strings.Palette.Custom())),
					Color("kickColor", Strings.Card.KickColor(), c.KickColor) with
					{ VisibleWhen = new UiVisibleWhen { ParameterName = "palette", Values = ["custom"] } },
					Color("snareColor", Strings.Card.SnareColor(), c.SnareColor) with
					{ VisibleWhen = new UiVisibleWhen { ParameterName = "palette", Values = ["custom"] } },
					Color("hatColor", Strings.Card.HatColor(), c.HatColor) with
					{ VisibleWhen = new UiVisibleWhen { ParameterName = "palette", Values = ["custom"] } },
					Color("baseColor", Strings.Card.BaseColor(), c.BaseColor),
					Flag("showBorder", Strings.Card.ShowBorder(), c.ShowBorder),
					Color("borderColor", Strings.Card.BorderColor(), c.BorderColor),
					Number("borderWidth", Strings.Card.BorderWidth(), c.BorderWidth) with { Min = 1, Max = 10 },
					Select("borderRate", Strings.Card.BorderRate(), c.BorderRate, UiOption.Of("beat", Strings.BorderRate.Beat()),
						UiOption.Of("odd", Strings.BorderRate.Odd()), UiOption.Of("even", Strings.BorderRate.Even()),
						UiOption.Of("drums", Strings.BorderRate.Drums())),
					Number("gain", Strings.Card.Gain(), c.Gain) with { Min = 0.4, Max = 2.5, Description = Strings.Card.GainHelp() },
					Number("fadeMs", Strings.Card.FadeMs(), c.FadeMs) with { Min = 60, Max = 600, Description = Strings.Card.FadeMsHelp() },
					Select("glow", Strings.Card.Glow(), c.Glow, UiOption.Of("soft", Strings.Glow.Soft()),
						UiOption.Of("standard", Strings.Glow.Standard()), UiOption.Of("sharp", Strings.Glow.Sharp())),
					Flag("showBpm", Strings.Card.ShowBpm(), c.ShowBpm),
					Flag("showMeters", Strings.Card.ShowMeters(), c.ShowMeters),
					Flag("showStatus", Strings.Card.ShowStatus(), c.ShowStatus),
					Flag("suppressVocals", Strings.Card.SuppressVocals(), c.SuppressVocals),
					Flag("showTitle", Strings.Card.ShowTitle(), c.ShowTitle),
					Text("title", Strings.Card.Title(), c.Title),
					Text("subtitle", Strings.Card.Subtitle(), c.Subtitle)
				]
			}
		};
	}
}
