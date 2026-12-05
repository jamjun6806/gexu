using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Organizer.App.Views;

public sealed class PromptWindow : Window
{
    private readonly TextBox _input;
    private PromptWindow(Window owner, string title, string label, string initial)
    {
        Owner = owner; Title = title; Width = 420; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(30, 30, 30)); Foreground = Brushes.White; FontFamily = new("Microsoft YaHei UI");
        var body = new StackPanel { Margin = new(24) }; Content = body;
        body.Children.Add(new TextBlock { Text = label, Margin = new(0, 0, 0, 12), FontSize = 16 });
        _input = new TextBox { Text = initial, MaxLength = 255 }; body.Children.Add(_input);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 22, 0, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new(0, 0, 8, 0) };
        var ok = new Button { Content = "确定", IsDefault = true, Background = new SolidColorBrush(Color.FromRgb(37, 116, 111)) };
        ok.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(_input.Text)) DialogResult = true; };
        actions.Children.Add(cancel); actions.Children.Add(ok); body.Children.Add(actions);
        Loaded += (_, _) => { _input.Focus(); _input.SelectAll(); };
    }
    public static string? Ask(Window owner, string title, string label, string initial = "")
    { var window = new PromptWindow(owner, title, label, initial); return window.ShowDialog() == true ? window._input.Text.Trim() : null; }
}
