// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace NekoDrop;

/// <summary>
/// A third-party module's show_dialog. nekodrop draws it, with the module's name
/// on top. It opens above other windows without taking the keyboard, and its
/// buttons wait a moment, so typing or a click meant for something else never
/// answers it.
/// </summary>
public partial class ModuleDialogWindow : Window
{
    static readonly TimeSpan Arm = TimeSpan.FromMilliseconds(600);

    /// <summary>The button pressed (from 0); null when closed without an answer.</summary>
    public int? Pressed { get; private set; }
    public string InputValue => InputBox.Text;
    /// <summary>The user wants no more dialogs from this module.</summary>
    public bool Blocked { get; private set; }

    public ModuleDialogWindow(string who, ModuleDialog dialog)
    {
        InitializeComponent();
        Title = who;
        WhoText.Text = who;
        LeadText.Text = dialog.Title;
        BodyText.Text = dialog.Text;
        BlockText.Text = L.T("plugin.dialogBlock");
        if (dialog.Text.Length == 0) BodyScroll.Visibility = Visibility.Collapsed;
        if (dialog.Input is { } input)
        {
            InputLabel.Text = input.Label;
            if (input.Label.Length == 0) InputLabel.Visibility = Visibility.Collapsed;
            InputBox.MaxLength = input.MaxLength;
            InputBox.Text = input.Value;
            System.Windows.Automation.AutomationProperties.SetName(InputBox, input.Label.Length > 0 ? input.Label : dialog.Title);
        }
        else InputPanel.Visibility = Visibility.Collapsed;

        IReadOnlyList<string> labels = dialog.Buttons.Count > 0 ? dialog.Buttons : [L.T("dialog.confirm")];
        for (int i = 0; i < labels.Count; i++)
        {
            int index = i;
            bool main = i == labels.Count - 1;
            var button = new Button
            {
                // A TextBlock: in a plain string "_" would mark an access key.
                Content = new TextBlock { Text = labels[i] },
                Height = 31, MinWidth = 72, Padding = new Thickness(15, 0, 15, 0), FontSize = 11.5,
                Margin = new Thickness(8, 2, 0, 2),
                // Enter answers only from the text box the user clicked into.
                IsDefault = main && dialog.Input is not null,
            };
            button.SetResourceReference(StyleProperty, main ? "WinPrimary" : "WinButton");
            System.Windows.Automation.AutomationProperties.SetName(button, labels[i]);
            button.Click += (_, _) => { Pressed = index; Close(); };
            ButtonRow.Children.Add(button);
        }
        RefreshThemeVisuals();
        ButtonRow.IsEnabled = false;
        ContentRendered += (_, _) =>
        {
            var timer = new DispatcherTimer { Interval = Arm };
            timer.Tick += (_, _) => { timer.Stop(); ButtonRow.IsEnabled = true; };
            timer.Start();
        };
    }

    public void RefreshThemeVisuals() => CardShadow.Opacity = 0.22 * Theme.Current.ShadowScale;

    void HeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    void Block_Click(object sender, RoutedEventArgs e) { Blocked = true; Close(); }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
