#nullable enable
using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace HyPlayer.UI.Dialogs;

/// <summary>Shared numeric controls and a local preview; editing does not change saved settings.</summary>
internal static class LyricRenderSettingsEditor
{
    public static void Slider(StackPanel panel, string label, double value, double minimum, double maximum, Action<float> changed)
    {
        var caption = new TextBlock { Text = $"{label}：{value:0.##}" };
        var slider = new Slider { Minimum = minimum, Maximum = maximum, Value = value };
        slider.ValueChanged += (_, args) =>
        {
            caption.Text = $"{label}：{args.NewValue:0.##}";
            changed((float)args.NewValue);
        };
        panel.Children.Add(caption);
        panel.Children.Add(slider);
    }

    public static void Toggle(StackPanel panel, string label, bool value, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { Header = label, IsOn = value };
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        panel.Children.Add(toggle);
    }

    public static void Choice<T>(StackPanel panel, string label, T value, (string Name, T Value)[] choices, Action<T> changed) where T : struct
    {
        var combo = new ComboBox { Header = label, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var item in choices)
        {
            var option = new ComboBoxItem { Content = item.Name, Tag = item.Value };
            combo.Items.Add(option);
            if (item.Value.Equals(value)) combo.SelectedItem = option;
        }
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: T selected }) changed(selected);
        };
        panel.Children.Add(combo);
    }
}
