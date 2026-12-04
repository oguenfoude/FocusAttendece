using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FocusPlus.Application.ViewModels;
using FocusPlus.Hardware;

namespace FocusPlus.Desktop.Views;

public partial class DashboardView : UserControl
{
    private readonly DashboardViewModel _vm;
    private readonly TextBlock _noDevices;
    private readonly TextBlock _noActivity;
    private bool _detached;

    public DashboardView()
    {
        AvaloniaXamlLoader.Load(this);
        _vm = new DashboardViewModel(App.Host, App.Messenger);
        DataContext = _vm;

        _noDevices = this.FindControl<TextBlock>("NoDevicesEmpty")!;
        _noActivity = this.FindControl<TextBlock>("NoActivityEmpty")!;

        _vm.Devices.CollectionChanged += OnCollectionsChanged;
        _vm.Activity.CollectionChanged += OnCollectionsChanged;
        _vm.ScanCompleted += OnScanCompleted;
        App.LanguageChanged += ApplyLanguage;
        DetachedFromVisualTree += OnDetached;

        ApplyLanguage();
        UpdateEmptyStates();
        _ = InitialLoadAsync();
    }

    private async Task InitialLoadAsync()
    {
        try
        {
            await _vm.RefreshAsync();
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Dashboard initial load failed.", ex);
        }
        finally
        {
            UpdateEmptyStates();
        }
    }

    /// <summary>Keeps the visible device/activity cards in sync with whatever the LAN scan just found.</summary>
    private void OnScanCompleted(IReadOnlyList<DiscoveredDevice> found)
    {
        if (_detached)
        {
            return;
        }

        _ = RefreshAfterScanAsync();
    }

    private async Task RefreshAfterScanAsync()
    {
        try
        {
            await _vm.RefreshAsync();
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Dashboard post-scan refresh failed.", ex);
        }
        finally
        {
            UpdateEmptyStates();
        }
    }

    private void OnCollectionsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateEmptyStates();

    private void UpdateEmptyStates()
    {
        var loading = _vm.IsLoading;
        _noDevices.IsVisible = !loading && _vm.Devices.Count == 0;
        _noActivity.IsVisible = !loading && _vm.Activity.Count == 0;
    }

    private void ApplyLanguage()
    {
        FlowDirection = App.Direction;
        Set("KpiPresent", "Present");
        Set("KpiLate", "Late");
        Set("KpiAbsent", "Absent");
        Set("KpiLunch", "OnLunch");
        Set("KpiTerminals", "OnlineTerminals");
        Set("KpiScans", "TodayScans");
        Set("HoursLabel", "RegularHours");
        Set("ExtraLabel", "ExtraHours");
        Set("DevicesTitle", "Terminals");
        Set("ActivityTitle", "Activity");
        Set("NoDevicesEmpty", "NoDevices");
        Set("NoActivityEmpty", "NoActivity");
        Set("ScanButton", "ScanLan");
        Set("PullButton", "PullAll");
        Set("ClockButton", "SyncAll");
        Set("RefreshButton", "Refresh");
    }

    private void Set(string control, string key)
    {
        // FindControl<T> throws when the named control has another type, so resolve the
        // control once and pattern-match instead of probing one type at a time.
        switch (this.FindControl<Control>(control))
        {
            case TextBlock text:
                text.Text = Lang.Get(key);
                break;
            case Button button:
                button.Content = Lang.Get(key);
                break;
        }
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        _vm.Devices.CollectionChanged -= OnCollectionsChanged;
        _vm.Activity.CollectionChanged -= OnCollectionsChanged;
        _vm.ScanCompleted -= OnScanCompleted;
        App.LanguageChanged -= ApplyLanguage;
    }
}
