using System.Windows;
using System.Windows.Controls;

namespace PS7ISE;

/// <summary>Small prompt window used for Read-Host, Get-Credential and Go To Line.</summary>
public static class InputDialog
{
    public static string? Show(Window owner, string title, string prompt, bool mask, string initial = "")
    {
        var win = new Window
        {
            Title = title,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height,
            Width = 460,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
        };

        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(prompt) ? "Enter a value:" : prompt,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });

        TextBox? textBox = null;
        PasswordBox? passwordBox = null;
        if (mask)
        {
            passwordBox = new PasswordBox { Padding = new Thickness(3) };
            panel.Children.Add(passwordBox);
        }
        else
        {
            textBox = new TextBox { Text = initial, Padding = new Thickness(3) };
            panel.Children.Add(textBox);
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var ok = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
        ok.Click += (_, _) => win.DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        win.Content = panel;

        win.Loaded += (_, _) =>
        {
            if (passwordBox != null) passwordBox.Focus();
            else { textBox!.Focus(); textBox.SelectAll(); }
        };

        if (win.ShowDialog() != true) return null;
        return passwordBox != null ? passwordBox.Password : textBox!.Text;
    }
}
