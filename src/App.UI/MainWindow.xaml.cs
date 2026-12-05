using System.ComponentModel;
using AutoUpdater.Core.Models;
using AutoUpdater.UI.Services;
using AutoUpdater.UI.ViewModels;
using AutoUpdater.UI.Views;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace AutoUpdater.UI;

/// <summary>
/// Shell window: Mica backdrop, custom title bar, NavigationView whose pane mode follows the device profile
/// (Left on desktop/laptop, compact on VMs, Top on handhelds), and gamepad shoulder-button navigation.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["Dashboard"] = typeof(DashboardPage),
        ["Apps"] = typeof(AppsPage),
        ["Drivers"] = typeof(DriversPage),
        ["SystemInfo"] = typeof(SystemInfoPage),
        ["Bios"] = typeof(BiosAdvisorPage),
        ["Security"] = typeof(SecurityPage),
        ["Activity"] = typeof(ActivityPage),
        ["Settings"] = typeof(SettingsPage),
    };

    public MainWindow()
    {
        ViewModel = App.GetService<ShellViewModel>();
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        SystemBackdrop = MicaController.IsSupported() ? new MicaBackdrop() : new DesktopAcrylicBackdrop();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        SizeAndCenter(1440, 920);

        // Theme: Settings > Appearance (System / Light / Dark), applied now and whenever settings change.
        var settings = App.GetService<Core.Settings.ISettingsStore>();
        ApplyTheme(settings.Current.Theme);
        settings.Changed += (_, _) =>
        {
            // Settings.Changed fires for every setting; only react when the theme value actually changed.
            if (!string.Equals(settings.Current.Theme, appliedTheme, StringComparison.Ordinal))
            {
                DispatcherQueue.TryEnqueue(() => ApplyTheme(settings.Current.Theme));
            }
        };
        RootGrid.ActualThemeChanged += (_, _) => UpdateCaptionButtonColors();

        AppTitleBar.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        ProfileChip.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        ViewModel.PropertyChanged += OnShellPropertyChanged;

        ContentFrame.Navigate(typeof(DashboardPage));
        _ = StartupAsync();
    }

    public ShellViewModel ViewModel { get; }

    /// <summary>Requested size in effective pixels, scaled by DPI and capped to 92% of the work area, centered.</summary>
    private void SizeAndCenter(int width, int height)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var w = (int)Math.Min(width * scale, work.Width * 0.92);
        var h = (int)Math.Min(height * scale, work.Height * 0.92);
        AppWindow.MoveAndResize(new RectInt32(work.X + ((work.Width - w) / 2), work.Y + ((work.Height - h) / 2), w, h));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>Sets the theme on the window content; "System" (Default) follows the Windows app mode.</summary>
    private string? appliedTheme;

    private void ApplyTheme(string theme)
    {
        appliedTheme = theme;
        var requested = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        if (RootGrid.RequestedTheme != requested)
        {
            RootGrid.RequestedTheme = requested;
        }

        UpdateCaptionButtonColors();
    }

    /// <summary>Minimize/maximize/close glyphs must contrast with the custom title bar in both themes.</summary>
    private void UpdateCaptionButtonColors()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonForegroundColor = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        titleBar.ButtonHoverForegroundColor = titleBar.ButtonForegroundColor;
        titleBar.ButtonHoverBackgroundColor = dark ? Windows.UI.Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF) : Windows.UI.Color.FromArgb(0x20, 0, 0, 0);
        titleBar.ButtonInactiveForegroundColor = dark ? Windows.UI.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF) : Windows.UI.Color.FromArgb(0x99, 0, 0, 0);
    }

    /// <summary>Navigate by tag ("Apps", "Drivers"...). Used by dashboard tiles.</summary>
    public void NavigateTo(string tag)
    {
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (item is not null)
        {
            Nav.SelectedItem = item;
        }
    }

    private async Task StartupAsync()
    {
        var scanner = App.GetService<ScanCoordinator>();
        await scanner.DetectProfileAsync().ConfigureAwait(true);
        await scanner.ScanAllAsync().ConfigureAwait(true);
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.Profile) && ViewModel.Profile == DeviceProfile.Handheld && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            // Handhelds have small screens: use all of it.
            presenter.Maximize();
        }
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag } && Pages.TryGetValue(tag, out var page) && ContentFrame.CurrentSourcePageType != page)
        {
            ContentFrame.Navigate(page);
        }
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        App.GetService<AppsViewModel>().SearchText = args.QueryText;
        App.GetService<AppsViewModel>().UpdatesOnly = false;
        NavigateTo("Apps");
    }

    /// <summary>LB / RB (or Ctrl+PageUp/PageDown) cycle through sections — handheld D-pad friendly.</summary>
    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var direction = e.Key switch
        {
            VirtualKey.GamepadLeftShoulder => -1,
            VirtualKey.GamepadRightShoulder => 1,
            VirtualKey.PageUp when ctrl => -1,
            VirtualKey.PageDown when ctrl => 1,
            _ => 0,
        };
        if (direction == 0)
        {
            return;
        }

        var items = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().ToList();
        var index = items.IndexOf(Nav.SelectedItem as NavigationViewItem ?? items[0]);
        Nav.SelectedItem = items[(index + direction + items.Count) % items.Count];
        e.Handled = true;
    }

    /// <summary>Lets the profile chip receive clicks although it sits inside the draggable title bar.</summary>
    private void UpdateTitleBarPassthrough()
    {
        if (ProfileChip.XamlRoot is null)
        {
            return;
        }

        var scale = ProfileChip.XamlRoot.RasterizationScale;
        var bounds = ProfileChip.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, ProfileChip.ActualWidth, ProfileChip.ActualHeight));
        var rect = new RectInt32((int)(bounds.X * scale), (int)(bounds.Y * scale), (int)(bounds.Width * scale), (int)(bounds.Height * scale));
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, [rect]);
    }
}
