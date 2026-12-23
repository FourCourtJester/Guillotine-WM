using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Guillotine.Core;
using Guillotine.Windows;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Guillotine.App;

/// <summary>
/// The flyout: a small always-on-top panel shown above the notification area. It hides when it loses
/// focus or on Esc, and closing it only hides it; the app keeps running in the tray.
/// </summary>
public partial class MainWindow : FluentWindow
{
    private const int HotkeyId = 0x4755; // "GU"

    private readonly SettingsStore _store;
    private readonly IntPtr _hwnd;
    private readonly GlobalHotkey _hotkey;
    private readonly DispatcherTimer _keepOnTop;
    private readonly DispatcherTimer _statusTimeout;

    private bool _allowClose;
    private DateTime _hiddenAt = DateTime.MinValue;
    private bool _capturingHotkey;

    // The window whose settings are shown, so a list refresh does not overwrite the user's edits.
    private IntPtr _placementWindow;

    // Set while code changes the size, so the size list, the badges and the boxes do not keep updating each other.
    private bool _settingSize;

    public MainWindow(SettingsStore store)
    {
        _store = store;
        InitializeComponent();

        if (typeof(MainWindow).Assembly.GetName().Version is { } version)
            HeaderTitle.Text = $"Guillotine {version.ToString(3)}";
        AdminBadge.Visibility = StartupRegistration.IsElevated ? Visibility.Visible : Visibility.Collapsed;
        StartupHint.Text = StartupRegistration.IsElevated
            ? "Starts as administrator (scheduled task)"
            : "Starts without administrator rights";

        // The window handle exists before the flyout is first shown, so the hotkey works from --tray.
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        _hotkey = new GlobalHotkey(_hwnd, HotkeyId);
        RegisterHotkeyFromSettings();

        // While open, stay above everything, including games that keep making themselves topmost.
        _keepOnTop = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _keepOnTop.Tick += (_, _) => RaiseToTop();

        // Notifications close themselves (see ShowStatus); errors stay until dismissed.
        _statusTimeout = new DispatcherTimer();
        _statusTimeout.Tick += (_, _) =>
        {
            _statusTimeout.Stop();
            Status.IsOpen = false;
        };

        WidthBox.ValueChanged += (_, _) => MarkSizeInList();
        HeightBox.ValueChanged += (_, _) => MarkSizeInList();
        ListSizes();
        ShowPlacement(_store.Settings.PlacementFor(null));
        StartupSwitch.IsChecked = StartupRegistration.IsEnabled;
        UpdateWindowControls();
    }

    // ---- Showing and hiding -------------------------------------------------------------------

    public void ToggleFlyout()
    {
        if (IsVisible)
            HideFlyout();
        else if (DateTime.UtcNow - _hiddenAt > TimeSpan.FromMilliseconds(300))
            ShowFlyout(); // A click on the tray icon first hides the open flyout (focus moves away); do not reopen it.
    }

    public void ShowFlyout()
    {
        if (!IsVisible)
            Show();
        UpdateLayout();
        PlaceAboveTray();
        Activate();
        RaiseToTop();
        _keepOnTop.Start();
    }

    public void HideFlyout()
    {
        CancelHotkeyCapture();
        _keepOnTop.Stop();
        _hiddenAt = DateTime.UtcNow;
        Hide();
    }

    public void AllowClose() => _allowClose = true;

    public void ReleaseHotkey() => _hotkey.Dispose();

    private void PlaceAboveTray()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var size = new PixelSize((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        int margin = (int)Math.Round(12 * dpi.DpiScaleX);

        var taskbar = Taskbar.Get();
        var rect = taskbar is not null
            ? FlyoutPlacement.Compute(taskbar.Monitor.Bounds, taskbar.Edge, taskbar.Thickness, size, margin)
            : FlyoutPlacement.Compute(Monitors.ForWindow(_hwnd).Bounds, TaskbarEdge.Bottom, 0, size, margin);
        WindowController.MoveWindow(_hwnd, rect.Left, rect.Top, topmost: true);
    }

    private void RaiseToTop()
    {
        if (IsVisible)
            WindowController.KeepAboveOtherApps(_hwnd); // without moving, activating or covering our own dropdowns
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SystemThemeWatcher.Watch(this);
        if (_store.LoadError is not null)
            ShowStatus(InfoBarSeverity.Error, "Using the built-in settings", $"settings.json could not be loaded. {_store.LoadError}");
    }

    // Pick up windows that opened while the flyout was hidden.
    private void OnActivated(object? sender, EventArgs e) => RefreshWindows();

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (IsVisible && !_allowClose)
            HideFlyout();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose)
            return;
        e.Cancel = true;
        HideFlyout();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible)
            PlaceAboveTray();
    }

    private void OnHideClicked(object sender, RoutedEventArgs e) => HideFlyout();

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_capturingHotkey)
        {
            HideFlyout();
            e.Handled = true;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_hotkey.IsHotkeyMessage(msg, wParam))
        {
            ToggleFlyout();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ---- Target window ------------------------------------------------------------------------

    private void OnRefreshClicked(object sender, RoutedEventArgs e) => RefreshWindows();

    private void OnWindowSelected(object sender, SelectionChangedEventArgs e)
    {
        UpdateWindowControls();
        if (WindowList.SelectedItem is not WindowInfo window)
            return;

        if (window.Handle != _placementWindow)
        {
            _placementWindow = window.Handle;
            ShowPlacement(_store.Settings.PlacementFor(_store.Settings.FindGame(window.Title, window.ProcessName)));
        }

        ShowDetails(window);
    }

    private void RefreshWindows()
    {
        var selected = (WindowList.SelectedItem as WindowInfo)?.Handle;
        var windows = WindowController.GetWindows();
        WindowList.ItemsSource = windows;

        // Keep the current selection; otherwise pick the running window that best matches a configured game.
        WindowList.SelectedItem =
            windows.FirstOrDefault(w => w.Handle == selected)
            ?? windows.Where(w => _store.Settings.MatchQuality(w.Title, w.ProcessName) > 0)
                      .OrderByDescending(w => _store.Settings.MatchQuality(w.Title, w.ProcessName))
                      .FirstOrDefault();

        // With nothing selected before or after, no selection event says that the list itself changed.
        UpdateWindowControls();
    }

    /// <summary>Shows the placeholder and disables the window controls while no window is selected.</summary>
    private void UpdateWindowControls()
    {
        bool selected = WindowList.SelectedItem is WindowInfo;
        WindowPlaceholder.Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
        WindowControls.IsEnabled = selected;
        if (!selected)
        {
            WindowDetails.Text = WindowList.Items.Count == 0 ? "No windows found" : "Pick a window to size and place it";
            WindowDetails.ToolTip = null;
            ShowBadges();
        }
    }

    /// <summary>Shows the window's current size and state; the switches hold what Apply will do.</summary>
    private void ShowDetails(WindowInfo window)
    {
        var game = _store.Settings.FindGame(window.Title, window.ProcessName);
        var state = (window.IsBorderless ? " · borderless" : "") + (window.IsTopmost ? " · always on top" : "");
        WindowDetails.Text = window.Client.Size.Label + state;
        WindowDetails.ToolTip = $"Now: client {window.Client}{state}"
            + (game is not null ? $"\nMatches \"{game.Match}\" in settings" : "");
        ShowBadges();
    }

    // ---- Size ----------------------------------------------------------------------

    private void OnSizeChosen(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingSize && SizeChoices.SelectedItem is SizeOption option)
        {
            ShowSize(option.Size);
            ShowCustomSize(false);
        }
    }

    private void ShowSize(PixelSize size)
    {
        _settingSize = true;
        WidthBox.Value = size.Width;
        HeightBox.Value = size.Height;
        _settingSize = false;
        MarkSizeInList();
    }

    /// <summary>Fills the size list: the user's own sizes, most used first, then the other standard ones.</summary>
    private void ListSizes()
    {
        var sizes = new ListCollectionView(SizeList.Build(_store.Settings.UsedSizes).ToList());
        sizes.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SizeOption.Group)));

        _settingSize = true;
        SizeChoices.ItemsSource = sizes;
        _settingSize = false;
        MarkSizeInList();
    }

    /// <summary>Selects the size in the boxes in the size list, or nothing when it is not listed.</summary>
    private void MarkSizeInList()
    {
        if (_settingSize)
            return;
        _settingSize = true;
        SizeChoices.SelectedItem = SizeChoices.Items.OfType<SizeOption>()
            .FirstOrDefault(o => o.Size.Width == WidthBox.Value && o.Size.Height == HeightBox.Value);
        SizePlaceholder.Visibility = SizeChoices.SelectedItem is null ? Visibility.Visible : Visibility.Collapsed;
        // While the boxes are open the size may be half typed, so only the badge row's text names it.
        SizePlaceholder.Text = CustomRow.Visibility != Visibility.Visible && SizeInBoxes() is { } size
            ? $"{size.Label} (Apply adds it to this list)"
            : "Custom size (Apply adds it to this list)";
        _settingSize = false;
        MarkBadge();
    }

    private PixelSize? SizeInBoxes() =>
        WidthBox.Value is >= 1 and var width && HeightBox.Value is >= 1 and var height
            ? new PixelSize((int)width, (int)height)
            : null;

    // ---- Quick sizes ----------------------------------------------------------------------------

    /// <summary>Shows a badge for the window's current size and one for each quick size, as many as fit beside Custom.</summary>
    private void ShowBadges()
    {
        SizeBadges.Children.Clear();
        if (BadgeRow.ActualWidth <= 0)
            return; // not laid out yet; OnBadgeRowSizeChanged follows

        // A minimised window has no size to offer.
        var current = WindowList.SelectedItem is WindowInfo { Client: { Width: > 0, Height: > 0 } client } ? client.Size : (PixelSize?)null;
        if (current is { } now)
            TryAddBadge(now, $"Now {now.ShortLabel}", $"The window's current size, {now.Label}");
        foreach (var size in SizeList.Quick(_store.Settings.UsedSizes, current))
        {
            if (!TryAddBadge(size, size.ShortLabel, size.Label))
                break;
        }
        MarkBadge();
    }

    /// <summary>Adds a badge unless it would not fit in the row.</summary>
    private bool TryAddBadge(PixelSize size, string text, string toolTip)
    {
        var badge = new RadioButton
        {
            Style = (Style)FindResource("SizeBadge"),
            Tag = size,
            Content = text,
            ToolTip = toolTip,
        };
        badge.Checked += (_, _) =>
        {
            if (!_settingSize)
                ShowSize(size);
        };
        SizeBadges.Children.Add(badge);

        var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
        SizeBadges.Measure(unlimited);
        CustomButton.Measure(unlimited);
        if (SizeBadges.DesiredSize.Width + CustomButton.DesiredSize.Width <= BadgeRow.ActualWidth)
            return true;
        SizeBadges.Children.Remove(badge);
        return false;
    }

    /// <summary>Highlights the badge of the size Apply will use, if it has one.</summary>
    private void MarkBadge()
    {
        var size = SizeInBoxes();
        _settingSize = true;
        foreach (var badge in SizeBadges.Children.OfType<RadioButton>())
            badge.IsChecked = badge.Tag is PixelSize badgeSize && badgeSize == size;
        _settingSize = false;
    }

    private void OnBadgeRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            ShowBadges();
    }

    private void OnCustomClicked(object sender, RoutedEventArgs e)
    {
        ShowCustomSize(true);
        WidthBox.Focus();
        WidthBox.SelectAll();
    }

    private void OnCustomClosed(object sender, RoutedEventArgs e) => ShowCustomSize(false);

    /// <summary>Swaps the badges for the width and height boxes, or back.</summary>
    private void ShowCustomSize(bool custom)
    {
        CustomRow.Visibility = custom ? Visibility.Visible : Visibility.Hidden;
        BadgeRow.Visibility = custom ? Visibility.Hidden : Visibility.Visible;
        MarkSizeInList();
    }

    // ---- Apply ------------------------------------------------------------------------------------

    /// <summary>Counts an applied size, which adds a new one to the list. Returns an error message, or null.</summary>
    private string? RememberSize(PixelSize size)
    {
        var used = SizeList.Record(_store.Settings.UsedSizes, size);
        var error = _store.Save("usedSizes", JsonSerializer.SerializeToNode(used));
        ListSizes();
        ShowBadges();
        ShowCustomSize(false);
        return error;
    }

    /// <summary>Loads everything Apply uses: size, zone and the window options.</summary>
    private void ShowPlacement(Placement placement)
    {
        ShowSize(placement.Size);
        ShowCustomSize(false);
        BorderlessSwitch.IsChecked = placement.Borderless;
        TopmostSwitch.IsChecked = placement.Topmost;
        WorkAreaSwitch.IsChecked = placement.UseWorkArea;

        foreach (var button in ZoneGrid.Children.OfType<RadioButton>())
            button.IsChecked = Zone.TryParse(button.Tag as string, out var zone) && zone == placement.Zone;
    }

    private Placement? ReadPlacement()
    {
        if (SizeInBoxes() is not { } size)
        {
            ShowStatus(InfoBarSeverity.Error, "Size needed", "Enter a width and height of at least 1 pixel.");
            return null;
        }

        var zoneButton = ZoneGrid.Children.OfType<RadioButton>().FirstOrDefault(b => b.IsChecked == true);
        var zone = zoneButton is not null ? Zone.Parse((string)zoneButton.Tag) : Zone.Center;

        return new Placement(
            size,
            zone,
            BorderlessSwitch.IsChecked == true,
            TopmostSwitch.IsChecked == true,
            WorkAreaSwitch.IsChecked == true);
    }

    private void OnApplyClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedWindow() is not { } window || ReadPlacement() is not { } placement)
            return;

        Run(() =>
        {
            // Settings that cannot work together are explained instead of applied.
            var monitor = Monitors.ForWindow(window.Handle);
            if (PlacementDiagnostics.CheckFits(monitor.Bounds, monitor.WorkArea, placement.Size, placement.UseWorkArea) is { } fitProblem)
            {
                ShowStatus(InfoBarSeverity.Warning, "Size does not fit", fitProblem);
                return;
            }

            var result = WindowController.Apply(window.Handle, placement);
            var notSaved = RememberSize(placement.Size) is { } error ? $" The size was not added to your list. {error}" : "";
            if (result.IsExact)
                ShowStatus(InfoBarSeverity.Success, "Applied",
                    $"Client area is exactly {result.Actual}." +
                    (result.Forced ? " The game refused this size at first, so its size limit was bypassed." : "") + notSaved);
            else if (result.Fallback is not null && result.Actual == result.Fallback)
                ShowStatus(InfoBarSeverity.Warning, $"The game chose {result.Actual.Size}", result.Problem + notSaved);
            else
                ShowStatus(InfoBarSeverity.Warning, "Client area does not match", result.Problem + notSaved);
        });
    }

    private void OnRestoreClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedWindow() is not { } window)
            return;

        Run(() =>
        {
            var restored = WindowController.Restore(window.Handle);
            ShowStatus(InfoBarSeverity.Informational, "Restored", $"Frame is back and always on top is off; window is {restored.Bounds}.");
        });
    }

    // ---- Hotkey -------------------------------------------------------------------------------

    private void RegisterHotkeyFromSettings()
    {
        var text = _store.Settings.Hotkey;
        if (string.IsNullOrEmpty(text))
        {
            ShowHotkey();
            return;
        }

        string? error = $"'{text}' is not a valid hotkey.";
        if (Hotkey.TryParse(text, out var hotkey) && TryRegister(hotkey, out error))
        {
            ShowHotkey();
            return;
        }

        ShowHotkey();
        ShowStatus(InfoBarSeverity.Warning, "Hotkey not active", error ?? $"'{text}' could not be registered.");
    }

    private bool TryRegister(Hotkey hotkey, out string? error)
    {
        if (!HotkeyKeys.TryGetVirtualKey(hotkey.Key, out uint vk))
        {
            error = $"'{hotkey.Key}' is not a key Guillotine can use.";
            return false;
        }
        return _hotkey.TryRegister(hotkey, vk, out error);
    }

    private void ShowHotkey() => HotkeyButton.Content = _hotkey.Current?.ToString() ?? "Off";

    private void OnHotkeyClicked(object sender, RoutedEventArgs e)
    {
        if (_capturingHotkey)
            return;
        _capturingHotkey = true;
        _hotkey.Unregister(); // so pressing the current combination is captured, not acted on
        HotkeyButton.Content = "Press keys…";
        HotkeyButton.Focus();
    }

    private void OnHotkeyPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturingHotkey)
            return;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            CancelHotkeyCapture();
            return;
        }
        if (key is Key.Back or Key.Delete)
        {
            _capturingHotkey = false;
            SaveHotkey(null);
            ShowStatus(InfoBarSeverity.Informational, "Hotkey off", "Use the tray icon to open Guillotine.");
            return;
        }

        if (HotkeyKeys.NameFor(key) is not { } name)
            return; // only a modifier so far; wait for the key

        var hotkey = new Hotkey(HotkeyKeys.ToModifiers(Keyboard.Modifiers), name);
        if (!hotkey.IsUsable)
        {
            HotkeyButton.Content = "Add Ctrl, Alt or Win…";
            return;
        }

        _capturingHotkey = false;
        if (TryRegister(hotkey, out var error))
        {
            SaveHotkey(hotkey);
            ShowStatus(InfoBarSeverity.Success, "Hotkey set", $"{hotkey} shows or hides Guillotine.");
        }
        else
        {
            RegisterHotkeyFromSettings();
            ShowStatus(InfoBarSeverity.Warning, "Hotkey not changed", error!);
        }
    }

    private void OnHotkeyLostFocus(object sender, KeyboardFocusChangedEventArgs e) => CancelHotkeyCapture();

    private void CancelHotkeyCapture()
    {
        if (!_capturingHotkey)
            return;
        _capturingHotkey = false;
        RegisterHotkeyFromSettings();
    }

    private void SaveHotkey(Hotkey? hotkey)
    {
        if (hotkey is null)
            _hotkey.Unregister();
        ShowHotkey();
        if (_store.Save("hotkey", JsonValue.Create(hotkey?.ToString() ?? "")) is { } error)
            ShowStatus(InfoBarSeverity.Warning, "Hotkey not saved", error);
    }

    // ---- Start with Windows -------------------------------------------------------------------

    private void OnStartupClicked(object sender, RoutedEventArgs e)
    {
        bool enable = StartupSwitch.IsChecked == true;
        var error = Environment.ProcessPath is { } exe
            ? StartupRegistration.Set(enable, exe)
            : "Could not find Guillotine.exe.";

        StartupSwitch.IsChecked = StartupRegistration.IsEnabled;
        if (error is not null)
            ShowStatus(InfoBarSeverity.Error, "Start with Windows not changed", error);
        else
            ShowStatus(InfoBarSeverity.Informational, "Start with Windows", StartupRegistration.Describe());
    }

    // ---- Helpers ------------------------------------------------------------------------------

    private WindowInfo? SelectedWindow()
    {
        if (WindowList.SelectedItem is WindowInfo window)
            return window;
        ShowStatus(InfoBarSeverity.Error, "No window selected", "Pick a window from the list first.");
        return null;
    }

    /// <summary>Runs a window operation, reports failures, refreshes, and puts the flyout back on top.</summary>
    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (WindowOperationException ex)
        {
            ShowStatus(InfoBarSeverity.Error, "Could not change the window", ex.Message);
        }
        RefreshWindows();
        RaiseToTop();
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        Status.Severity = severity;
        Status.Title = title;
        Status.Message = message;
        Status.IsOpen = true;

        _statusTimeout.Stop();
        if (severity != InfoBarSeverity.Error)
        {
            // Warnings explain a problem, so they get longer to be read.
            _statusTimeout.Interval = TimeSpan.FromSeconds(severity == InfoBarSeverity.Warning ? 30 : 15);
            _statusTimeout.Start();
        }
    }
}
