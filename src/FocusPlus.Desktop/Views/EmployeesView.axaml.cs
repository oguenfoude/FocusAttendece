using Avalonia;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FocusPlus.Application;
using FocusPlus.Application.ViewModels;

namespace FocusPlus.Desktop.Views;

public partial class EmployeesView : UserControl
{
    private readonly EmployeesViewModel _vm;
    private readonly ListBox _list;
    private readonly Border _drawer;
    private readonly Border _loading;
    private readonly StackPanel _empty;
    private readonly TextBox _arNameBox;
    private bool _exporting;
    private bool _loadFailed;
    private bool _detached;

    public EmployeesView()
    {
        AvaloniaXamlLoader.Load(this);
        _vm = new EmployeesViewModel(App.Host, App.Messenger);
        DataContext = _vm;

        _list = this.FindControl<ListBox>("EmployeeList")!;
        _drawer = this.FindControl<Border>("Drawer")!;
        _loading = this.FindControl<Border>("LoadingPanel")!;
        _empty = this.FindControl<StackPanel>("EmptyPanel")!;
        _arNameBox = this.FindControl<TextBox>("ArNameBox")!;

        _vm.Employees.CollectionChanged += OnRowsChanged;
        _vm.PropertyChanged += OnVmPropertyChanged;
        App.LanguageChanged += ApplyLanguage;
        DetachedFromVisualTree += OnDetached;
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

        ApplyLanguage();
        SetLoading(true);
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loadFailed = false;
        try
        {
            await _vm.RefreshAsync();
        }
        catch (Exception ex)
        {
            _loadFailed = true;
            App.Host.Logger.Error("Employee workspace load failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorLoad"), UiSeverity.Error);
        }
        finally
        {
            // The VM enables import only after the device list is populated; it does not raise
            // CanExecuteChanged itself when the collection grows.
            _vm.ImportFromDeviceCommand.RaiseCanExecuteChanged();
            SetLoading(false);
        }
    }

    private void EmployeeList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_detached || e.AddedItems.Count == 0 || e.AddedItems[0] is not EmployeeRowVm row)
        {
            return;
        }

        _vm.EditCommand.Execute(row);
        FocusDrawer();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EmployeesViewModel.IsDrawerOpen) && !_vm.IsDrawerOpen)
        {
            // Clearing the selection lets the same row raise SelectionChanged again on reopen.
            _vm.SelectedEmployee = null;
            RestoreListFocus();
        }
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_vm.SelectedEmployee is { } selected && !_vm.Employees.Contains(selected))
        {
            _vm.SelectedEmployee = null;
        }

        UpdateEmptyState();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_vm.IsDrawerOpen)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            _vm.CloseDrawerCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (DrawerFocusTrap.TryHandleTab(_drawer, TopLevel.GetTopLevel(this), e))
        {
            e.Handled = true;
        }
    }

    private void FocusDrawer() =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_vm.IsDrawerOpen)
            {
                _arNameBox.Focus();
            }
        }, DispatcherPriority.Input);

    private void RestoreListFocus() =>
        Dispatcher.UIThread.Post(() => _list.Focus(), DispatcherPriority.Input);

    private void SetLoading(bool loading)
    {
        _loading.IsVisible = loading;
        UpdateEmptyState();
    }

    private void UpdateEmptyState() =>
        _empty.IsVisible = !_loading.IsVisible && !_loadFailed && _vm.Employees.Count == 0;

    private async void ExportCsv_Click(object? sender, RoutedEventArgs e) => await ExportCsvAsync();

    private async Task ExportCsvAsync()
    {
        if (_exporting || _vm.IsBusy)
        {
            return;
        }

        _exporting = true;
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null)
            {
                App.Messenger.Notify(Lang.Get("ExportFailed"), UiSeverity.Error);
                return;
            }

            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Lang.Get("ExportCsv"),
                SuggestedFileName = string.Create(
                    CultureInfo.InvariantCulture,
                    $"employees-{DateTime.Now:yyyyMMdd}.csv"),
                DefaultExtension = "csv",
                ShowOverwritePrompt = true,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("CSV")
                    {
                        Patterns = new[] { "*.csv" }
                    }
                }
            });

            if (file is null)
            {
                App.Messenger.Notify(Lang.Get("ExportCancelled"), UiSeverity.Info);
                return;
            }

            var path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                App.Messenger.Notify(Lang.Get("ExportFailed"), UiSeverity.Error);
                return;
            }

            var written = _vm.ExportCsv(path);
            App.Messenger.Notify(
                $"{Lang.Get("ExportSaved")}: {Path.GetFileName(written)}",
                UiSeverity.Success);
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Employee export failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorExport"), UiSeverity.Error);
        }
        finally
        {
            _exporting = false;
        }
    }

    private void ApplyLanguage()
    {
        FlowDirection = App.Direction;

        Set("SearchBox", "Search");
        Set("NewButton", "NewEmployee");
        Set("RefreshButton", "Refresh");
        Set("ImportButton", "ImportFromDevice");
        Set("ManageDepartmentsButton", "ManageDepartments");
        Set("ExportCsvButton", "ExportCsv");
        Set("ClearButton", "ClearFilters");

        Set("DepartmentFilterLabel", "Services");
        Set("DeviceFilterLabel", "Device");
        Set("ShiftFilterLabel", "Shifts");
        Set("DayFilterLabel", "Date");
        Set("ArchivedCheck", "ShowArchived");

        Set("ArNameLabel", "FullNameAr");
        Set("FrFirstNameLabel", "FirstName");
        Set("FrLastNameLabel", "LastName");
        Set("MatriculeLabel", "Matricule");
        Set("PinLabel", "Pin");
        Set("SiteLabel", "Site");
        Set("DepartmentLabel", "Services");
        Set("ShiftLabel", "Shifts");
        Set("DeviceLabel", "PrimaryDevice");
        Set("JobTitleArLabel", "JobTitleAr");
        Set("JobTitleFrLabel", "JobTitleFr");
        Set("PhoneLabel", "Phone");
        Set("DevicePasswordLabel", "Password");
        Set("HireDateLabel", "HireDate");
        Set("EndDateLabel", "EndDate");
        Set("PrivilegeLabel", "DevicePrivilege");
        Set("CardNumberLabel", "CardNumber");
        Set("BaseSalaryLabel", "BaseSalary");
        Set("DailyRateLabel", "DailyRate");
        Set("HourlyRateLabel", "HourlyRate");
        Set("OvertimeLabel", "OvertimeMultiplier");
        Set("NoteLabel", "Note");
        Set("DaysLabel", "WorkDays");

        Set("SaveButton", "Save");
        Set("PushButton", "PushToDevice");
        Set("DeleteDeviceButton", "DeleteFromDevice");
        Set("ArchiveButton", "Archive");
        Set("RestoreButton", "Restore");
        Set("CloseButton", "Close");

        Set("SunCheck", "Sun");
        Set("MonCheck", "Mon");
        Set("TueCheck", "Tue");
        Set("WedCheck", "Wed");
        Set("ThuCheck", "Thu");
        Set("FriCheck", "Fri");
        Set("SatCheck", "Sat");

        Set("EmptyTitle", "EmptyEmployees");
        Set("EmptyHint", "EmptyEmployeesHint");
        Set("EmptyAction", "NewEmployee");
        Set("LoadingText", "Loading");
    }

    private void Set(string control, string key) => SetText(control, Lang.Get(key));

    private void SetText(string control, string text)
    {
        switch (this.FindControl<Control>(control))
        {
            case TextBlock label:
                label.Text = text;
                break;
            case CheckBox check:
                check.Content = text;
                break;
            case Button button:
                button.Content = text;
                break;
            case TextBox box:
                box.Watermark = text;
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
        _vm.Employees.CollectionChanged -= OnRowsChanged;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        App.LanguageChanged -= ApplyLanguage;
    }
}
