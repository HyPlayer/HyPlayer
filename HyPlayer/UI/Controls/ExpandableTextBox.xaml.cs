using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

//https://go.microsoft.com/fwlink/?LinkId=234236 上介绍了“用户控件”项模板

namespace HyPlayer.UI.Controls;

public sealed partial class ExpandableTextBox : UserControl
{
    public static readonly DependencyProperty SelectableProperty = DependencyProperty.Register(
        "Selectable", typeof(bool), typeof(ExpandableTextBox), new PropertyMetadata(true));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        "Text", typeof(string), typeof(ExpandableTextBox), new PropertyMetadata(default(string), OnTextChanged));

    public static readonly DependencyProperty MaxLinesProperty = DependencyProperty.Register(
        "MaxLines", typeof(int), typeof(ExpandableTextBox), new PropertyMetadata(3, OnMaxLinesChanged));

    public static readonly DependencyProperty TextWrappingProperty = DependencyProperty.Register(
        "TextWrapping", typeof(TextWrapping), typeof(ExpandableTextBox),
        new PropertyMetadata(default(TextWrapping)));

    public static readonly DependencyProperty ExpandedMaxHeightProperty = DependencyProperty.Register(
        "ExpandedMaxHeight", typeof(double), typeof(ExpandableTextBox),
        new PropertyMetadata(double.PositiveInfinity));

    public ExpandableTextBox()
    {
        InitializeComponent();
        MyTextBlock.MaxLines = MaxLines;
    }

    public double ExpandedMaxHeight
    {
        get => (double)GetValue(ExpandedMaxHeightProperty);
        set => SetValue(ExpandedMaxHeightProperty, value);
    }

    public bool Selectable
    {
        get => (bool)GetValue(SelectableProperty);
        set => SetValue(SelectableProperty, value);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }


    public int MaxLines
    {
        get => (int)GetValue(MaxLinesProperty);
        set => SetValue(MaxLinesProperty, value);
    }

    public TextWrapping TextWrapping
    {
        get => (TextWrapping)GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (ExpandableTextBox)sender;
        control.ExpandButton.IsChecked = false;
        control.UpdatePreview();
    }

    private static void OnMaxLinesChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        => ((ExpandableTextBox)sender).UpdatePreview();

    private void MyTextBlock_IsTextTrimmedChanged(TextBlock sender, IsTextTrimmedChangedEventArgs args)
        => UpdatePreview();

    private void ExpandOrCollapseText(object sender, RoutedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        var expanded = ExpandButton.IsChecked == true;
        MyTextBlock.MaxLines = expanded ? 0 : MaxLines;
        ExpandButton.Content = expanded ? "收起" : "展开";
        ExpandButton.Visibility = expanded || MyTextBlock.IsTextTrimmed ? Visibility.Visible : Visibility.Collapsed;
    }
}
