using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.App.Views.Dialogs;

internal static class ScheduleEditorDialog
{
    private const double ScheduleMinWidthPhysical = 760;
    private const double ScheduleMinHeightPhysical = 500;
    private const double ScheduleDescriptionMinHeightPhysical = 96;
    private const double ScheduleUpperHorizontalBreakpointPhysical = 900;

    public static ScheduleEditorResult? Show(
        DialogUiFactory ui,
        ScheduleEditorRequest request,
        Func<bool> hideOwner,
        Action showOwner)
    {
        var window = ui.CreateOwnedDialog(
            request.IsNew ? "スケジュールの追加" : "スケジュールの編集",
            1180,
            720,
            usePhysicalPixelSize: true,
            resizeMode: ResizeMode.CanResize,
            minWidth: ScheduleMinWidthPhysical,
            minHeight: ScheduleMinHeightPhysical,
            fitToWorkArea: true);
        var root = ui.CreateEditorDialogRoot();
        window.Content = root;

        var startDate = ui.CreateDatePickerWithTodayButton(request.StartDate, out var startDateEditor);
        var endDate = ui.CreateDatePickerWithTodayButton(request.EndDate, out var endDateEditor);
        var startTime = TimeComboBox(request.StartTime);
        var endTime = TimeComboBox(request.EndTime);
        var startOffsetChoice = CreateOffsetChoiceCombo();
        var endOffsetChoice = CreateOffsetChoiceCombo();
        var dayCount = new TextBox { Width = ui.X(64), Text = "1", HorizontalContentAlignment = HorizontalAlignment.Right };
        TextEditingBehavior.Attach(dayCount);
        var isAllDay = new CheckBox
        {
            Content = "終日",
            IsChecked = request.IsAllDay,
            VerticalAlignment = VerticalAlignment.Center
        };
        var appReminderEditor = new ReminderListEditor(
            "アプリ内通知",
            ResolveReminderValues(request.AppReminderMinutesBeforeStart, request.IsAppReminderEnabled, request.ReminderMinutesBeforeStart),
            request.ReminderOptions);
        var googleEmailReminderEditor = new ReminderListEditor(
            "Googleメール通知",
            ResolveReminderValues(request.GoogleEmailReminderMinutesBeforeStart, request.IsGoogleEmailReminderEnabled, request.ReminderMinutesBeforeStart),
            request.ReminderOptions);
        var googleEmailReminder = new TextBlock
        {
            Text = request.GoogleEmailReminderDisplayText,
            Margin = new Thickness(0, ui.Y(4), 0, ui.Y(8))
        };
        var location = CreateEditableHistoryComboBox(request.Location, request.LocationHistory);
        var calendar = new ComboBox
        {
            ItemsSource = request.AvailableCalendars,
            DisplayMemberPath = nameof(GoogleCalendarSelectionItem.Summary),
            SelectedValuePath = nameof(GoogleCalendarSelectionItem.Id),
            SelectedValue = request.CalendarId
        };
        var color = ui.CreateColorComboBox(request.ColorId);
        var title = CreateEditableHistoryComboBox(request.Title, request.TitleHistory);
        var description = new TextBox
        {
            Text = request.Description,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsTab = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = ui.Y(ScheduleDescriptionMinHeightPhysical),
            VerticalContentAlignment = VerticalAlignment.Top
        };
        TextEditingBehavior.Attach(description);
        System.Windows.Automation.AutomationProperties.SetName(title, "予定名");
        System.Windows.Automation.AutomationProperties.SetName(location, "場所");
        System.Windows.Automation.AutomationProperties.SetName(calendar, "保存先カレンダー");
        System.Windows.Automation.AutomationProperties.SetName(startDate, "開始日");
        System.Windows.Automation.AutomationProperties.SetName(endDate, "終了日");
        System.Windows.Automation.AutomationProperties.SetName(startTime, "開始時刻");
        System.Windows.Automation.AutomationProperties.SetName(endTime, "終了時刻");
        System.Windows.Automation.AutomationProperties.SetName(startOffsetChoice, "開始時刻の夏時間候補");
        System.Windows.Automation.AutomationProperties.SetName(endOffsetChoice, "終了時刻の夏時間候補");
        System.Windows.Automation.AutomationProperties.SetName(description, "予定の内容");
        KeyboardNavigation.SetTabIndex(title, 0);
        KeyboardNavigation.SetTabIndex(location, 1);
        KeyboardNavigation.SetTabIndex(calendar, 2);
        KeyboardNavigation.SetTabIndex(color, 3);
        KeyboardNavigation.SetTabIndex(startDate, 4);
        KeyboardNavigation.SetTabIndex(endDate, 5);
        KeyboardNavigation.SetTabIndex(startTime, 6);
        KeyboardNavigation.SetTabIndex(endTime, 7);
        KeyboardNavigation.SetTabIndex(startOffsetChoice, 8);
        KeyboardNavigation.SetTabIndex(endOffsetChoice, 9);
        KeyboardNavigation.SetTabIndex(isAllDay, 10);
        KeyboardNavigation.SetTabIndex(description, 11);

        var updatingDateRange = false;
        void UpdateDayCount()
        {
            if (updatingDateRange || startDate.SelectedDate is null || endDate.SelectedDate is null)
            {
                return;
            }

            updatingDateRange = true;
            var days = Math.Max(1, (endDate.SelectedDate.Value.Date - startDate.SelectedDate.Value.Date).Days + 1);
            if (endDate.SelectedDate.Value.Date < startDate.SelectedDate.Value.Date)
            {
                endDate.SelectedDate = startDate.SelectedDate;
            }
            dayCount.Text = days.ToString(CultureInfo.InvariantCulture);
            updatingDateRange = false;
        }

        void UpdateEndDateFromCount()
        {
            if (updatingDateRange || startDate.SelectedDate is null)
            {
                return;
            }

            var start = startDate.SelectedDate.Value.Date;
            var fallbackDays = endDate.SelectedDate is null
                ? 1
                : Math.Max(1, (endDate.SelectedDate.Value.Date - start).Days + 1);
            var maximumDays = (DateTime.MaxValue.Date - start).Days + 1;
            var days = NormalizeDayCount(dayCount.Text, fallbackDays, maximumDays);

            updatingDateRange = true;
            dayCount.Text = days.ToString(CultureInfo.InvariantCulture);
            endDate.SelectedDate = start.AddDays(days - 1);
            updatingDateRange = false;
        }

        startDate.SelectedDateChanged += (_, _) => UpdateDayCount();
        endDate.SelectedDateChanged += (_, _) => UpdateDayCount();
        dayCount.LostFocus += (_, _) => UpdateEndDateFromCount();
        UpdateDayCount();

        var previousStartTime = NormalizeTimeText(startTime.Text);
        var shiftingEndTime = false;
        void ShiftEndTimeForStartTimeChange()
        {
            if (shiftingEndTime || isAllDay.IsChecked == true)
            {
                return;
            }

            var updatedStartTime = NormalizeTimeText(startTime.Text);
            if (TryShiftEndTimeForStartChange(
                    previousStartTime,
                    updatedStartTime,
                    endTime.Text,
                    out var shiftedEndTime,
                    out var endDateOffset))
            {
                shiftingEndTime = true;
                startTime.Text = updatedStartTime;
                endTime.Text = shiftedEndTime;
                if (endDateOffset != 0 && endDate.SelectedDate is { } selectedEndDate)
                {
                    endDate.SelectedDate = selectedEndDate.Date.AddDays(endDateOffset);
                }
                shiftingEndTime = false;
            }

            previousStartTime = updatedStartTime;
        }

        startTime.SelectionChanged += (_, _) => ShiftEndTimeForStartTimeChange();
        startTime.LostKeyboardFocus += (_, _) => ShiftEndTimeForStartTimeChange();

        void RefreshAmbiguousOffsetChoices()
        {
            UpdateAmbiguousOffsetChoice(startOffsetChoice, startDate.SelectedDate ?? request.StartDate, startTime.Text,
                request.StartTimeZoneId, request.PreferredStartOffset, isAllDay.IsChecked == true);
            UpdateAmbiguousOffsetChoice(endOffsetChoice, endDate.SelectedDate ?? request.EndDate, endTime.Text,
                request.EndTimeZoneId ?? request.StartTimeZoneId, request.PreferredEndOffset, isAllDay.IsChecked == true);
        }

        startDate.SelectedDateChanged += (_, _) => RefreshAmbiguousOffsetChoices();
        endDate.SelectedDateChanged += (_, _) => RefreshAmbiguousOffsetChoices();
        startTime.SelectionChanged += (_, _) => RefreshAmbiguousOffsetChoices();
        startTime.LostKeyboardFocus += (_, _) => RefreshAmbiguousOffsetChoices();
        endTime.SelectionChanged += (_, _) => RefreshAmbiguousOffsetChoices();
        endTime.LostKeyboardFocus += (_, _) => RefreshAmbiguousOffsetChoices();
        isAllDay.Checked += (_, _) => RefreshAmbiguousOffsetChoices();
        isAllDay.Unchecked += (_, _) => RefreshAmbiguousOffsetChoices();
        RefreshAmbiguousOffsetChoices();

        void ApplyDurationShortcut(TimeSpan duration)
        {
            if (startDate.SelectedDate is { } selectedStartDate
                && TryCreateEndTimeFromDuration(startTime.Text, duration, out var endTimeText, out var endDateOffset))
            {
                startTime.Text = NormalizeTimeText(startTime.Text);
                endTime.Text = endTimeText;
                endDate.SelectedDate = selectedStartDate.Date.AddDays(endDateOffset);
                isAllDay.IsChecked = false;
            }
        }

        var timeGroup = new GroupBox { Header = "開始時間／終了時間", Margin = new Thickness(0, 0, ui.X(10), ui.Y(10)), Padding = ui.Thickness(14, 14, 14, 6) };
        var timeGrid = new Grid();
        timeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        timeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ui.X(28)) });
        timeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        startDate.MinWidth = endDate.MinWidth = 136;
        timeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        timeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        timeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        timeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        timeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ui.AddLabeledField(timeGrid, 0, 0, "開始日", startDateEditor, rightMarginPhysicalPixels: 0);
        ui.AddLabeledField(timeGrid, 0, 2, "終了日", endDateEditor, rightMarginPhysicalPixels: 0);
        var dayPanel = new StackPanel { Orientation = Orientation.Horizontal };
        dayPanel.Children.Add(dayCount);
        dayPanel.Children.Add(new TextBlock { Text = " 日数", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
        dayPanel.Margin = new Thickness(0, 0, 0, ui.Y(12));
        Grid.SetRow(dayPanel, 1);
        Grid.SetColumn(dayPanel, 2);
        timeGrid.Children.Add(dayPanel);
        ui.AddLabeledField(timeGrid, 2, 0, "開始時間", startTime, rightMarginPhysicalPixels: 0);
        var rangeMark = new TextBlock { Text = "～", VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, ui.Y(20)) };
        Grid.SetRow(rangeMark, 2);
        Grid.SetColumn(rangeMark, 1);
        timeGrid.Children.Add(rangeMark);
        ui.AddLabeledField(timeGrid, 2, 2, "終了時間", endTime, rightMarginPhysicalPixels: 0);
        var quickTimePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, ui.Y(2), 0, ui.Y(8)) };
        quickTimePanel.Children.Add(ShortcutButton("30分", () => ApplyDurationShortcut(TimeSpan.FromMinutes(30))));
        quickTimePanel.Children.Add(ShortcutButton("1時間", () => ApplyDurationShortcut(TimeSpan.FromHours(1))));
        quickTimePanel.Children.Add(ShortcutButton("2時間", () => ApplyDurationShortcut(TimeSpan.FromHours(2))));
        isAllDay.Margin = new Thickness(ui.X(16), 0, 0, 0);
        isAllDay.VerticalAlignment = VerticalAlignment.Center;
        quickTimePanel.Children.Add(isAllDay);
        Grid.SetRow(quickTimePanel, 3);
        Grid.SetColumnSpan(quickTimePanel, 3);
        timeGrid.Children.Add(quickTimePanel);
        var startOffsetPanel = AmbiguousOffsetPanel(startOffsetChoice, "開始時刻の候補");
        Grid.SetRow(startOffsetPanel, 4);
        Grid.SetColumn(startOffsetPanel, 0);
        timeGrid.Children.Add(startOffsetPanel);
        var endOffsetPanel = AmbiguousOffsetPanel(endOffsetChoice, "終了時刻の候補");
        Grid.SetRow(endOffsetPanel, 4);
        Grid.SetColumn(endOffsetPanel, 2);
        timeGrid.Children.Add(endOffsetPanel);
        timeGroup.Content = timeGrid;
        RefreshAmbiguousOffsetChoices();

        var alarmGroup = new GroupBox { Header = "アラーム", Margin = new Thickness(0, 0, 0, ui.Y(10)), Padding = ui.Thickness(14, 14, 14, 6) };
        var alarmGrid = new Grid();
        alarmGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        alarmGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        alarmGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        alarmGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        alarmGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(appReminderEditor.Root, 0);
        Grid.SetColumn(appReminderEditor.Root, 0);
        alarmGrid.Children.Add(appReminderEditor.Root);
        Grid.SetRow(googleEmailReminderEditor.Root, 1);
        Grid.SetColumn(googleEmailReminderEditor.Root, 0);
        alarmGrid.Children.Add(googleEmailReminderEditor.Root);
        Grid.SetRow(googleEmailReminder, 2);
        Grid.SetColumn(googleEmailReminder, 0);
        alarmGrid.Children.Add(googleEmailReminder);
        alarmGroup.Content = alarmGrid;

        var upper = new Grid();
        bool? upperUsesHorizontalLayout = null;
        upper.Children.Add(timeGroup);
        upper.Children.Add(alarmGroup);

        void ApplyUpperLayout()
        {
            // Two date pickers, Today buttons, range separator, group padding and gutter.
            var timeMinimum = 2 * (startDate.MinWidth + Math.Max(52, ui.X(58)) + ui.X(8)) + ui.X(66) + 8;
            var alarmMinimum = Math.Max(264, ui.X(320));
            var useHorizontalLayout = upper.ActualWidth >= Math.Max(ui.X(ScheduleUpperHorizontalBreakpointPhysical), timeMinimum + alarmMinimum);
            if (upperUsesHorizontalLayout == useHorizontalLayout)
            {
                return;
            }

            upperUsesHorizontalLayout = useHorizontalLayout;
            upper.RowDefinitions.Clear();
            upper.ColumnDefinitions.Clear();
            if (useHorizontalLayout)
            {
                upper.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = timeMinimum, Width = new GridLength(1.45, GridUnitType.Star) });
                upper.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = alarmMinimum, Width = new GridLength(1, GridUnitType.Star) });
                upper.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                timeGroup.Margin = new Thickness(0, 0, ui.X(10), ui.Y(10));
                alarmGroup.Margin = new Thickness(0, 0, 0, ui.Y(10));
                Grid.SetRow(timeGroup, 0);
                Grid.SetColumn(timeGroup, 0);
                Grid.SetRow(alarmGroup, 0);
                Grid.SetColumn(alarmGroup, 1);
            }
            else
            {
                upper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                upper.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                upper.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                timeGroup.Margin = new Thickness(0, 0, 0, ui.Y(10));
                alarmGroup.Margin = new Thickness(0, 0, 0, ui.Y(10));
                Grid.SetRow(timeGroup, 0);
                Grid.SetColumn(timeGroup, 0);
                Grid.SetRow(alarmGroup, 1);
                Grid.SetColumn(alarmGroup, 0);
            }
        }

        upper.SizeChanged += (_, _) => ApplyUpperLayout();
        ApplyUpperLayout();

        var detailsGroup = new GroupBox { Header = "予定詳細", Padding = ui.Thickness(18, 14, 18, 10), Margin = new Thickness(0, 0, 0, ui.Y(10)) };
        var details = new Grid();
        details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        details.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ui.X(16)) });
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ui.X(16)) });
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
        ui.AddLabeledField(details, 0, 0, "件名", title, columnSpan: 5);
        ui.AddLabeledField(details, 1, 0, "場所", location);
        ui.AddLabeledField(details, 1, 2, "予定の色", color, rightMarginPhysicalPixels: 0);
        ui.AddLabeledField(details, 1, 4, "カレンダー", calendar);
        ui.AddLabeledField(details, 2, 0, "内容", description, columnSpan: 5, stretchVertically: true);
        detailsGroup.Content = details;

        var form = new Grid();
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(upper, 0);
        form.Children.Add(upper);
        Grid.SetRow(detailsGroup, 1);
        form.Children.Add(detailsGroup);

        var formScrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = form
        };
        Grid.SetRow(formScrollViewer, 0);
        Grid.SetRowSpan(formScrollViewer, 2);
        root.Children.Add(formScrollViewer);

        var validationMessage = new TextBlock
        {
            Foreground = System.Windows.Media.Brushes.Firebrick,
            Margin = new Thickness(0, 4, 12, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };
        buttons.Children.Add(validationMessage);
        var save = new Button { Content = request.IsNew ? "登録" : "保存", MinWidth = 96 };
        save.SetResourceReference(Control.BackgroundProperty, SystemColors.HighlightBrushKey);
        save.SetResourceReference(Control.ForegroundProperty, SystemColors.HighlightTextBrushKey);
        save.FontWeight = FontWeights.SemiBold;
        var cancel = new Button { Content = "キャンセル", MinWidth = 96 };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);

        var hasUnsavedChanges = false;
        void MarkUnsavedChanges() => hasUnsavedChanges = true;
        void TrackComboBox(ComboBox combo)
        {
            combo.SelectionChanged += (_, _) => MarkUnsavedChanges();
            combo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => MarkUnsavedChanges()));
        }

        TrackComboBox(title);
        TrackComboBox(location);
        TrackComboBox(calendar);
        TrackComboBox(color);
        TrackComboBox(startTime);
        TrackComboBox(endTime);
        TrackComboBox(startOffsetChoice);
        TrackComboBox(endOffsetChoice);
        dayCount.TextChanged += (_, _) => MarkUnsavedChanges();
        description.TextChanged += (_, _) => MarkUnsavedChanges();
        startDate.SelectedDateChanged += (_, _) => MarkUnsavedChanges();
        endDate.SelectedDateChanged += (_, _) => MarkUnsavedChanges();
        isAllDay.Checked += (_, _) => MarkUnsavedChanges();
        isAllDay.Unchecked += (_, _) => MarkUnsavedChanges();
        appReminderEditor.Changed += MarkUnsavedChanges;
        googleEmailReminderEditor.Changed += MarkUnsavedChanges;
        var closeGuard = new UnsavedChangesCloseGuard(window, () => hasUnsavedChanges);

        void FocusValidationField(ScheduleValidationField field)
        {
            FrameworkElement target = field switch
            {
                ScheduleValidationField.Title => title,
                ScheduleValidationField.StartDate => startDate,
                ScheduleValidationField.EndDate => endDate,
                ScheduleValidationField.StartTime => startTime,
                _ => endTime
            };
            target.Focus();
        }

        void SaveIfValid()
        {
            UpdateEndDateFromCount();
            if (!TryValidateInput(title.Text, startDate.SelectedDate, endDate.SelectedDate, isAllDay.IsChecked == true, startTime.Text, endTime.Text, out var error, out var field))
            {
                validationMessage.Text = error;
                FocusValidationField(field);
                return;
            }

            RefreshAmbiguousOffsetChoices();
            if (startOffsetChoice.Visibility == Visibility.Visible && startOffsetChoice.SelectedItem is null)
            {
                validationMessage.Text = "開始時刻が夏時間の切替で重複しています。該当する時刻を選択してください。";
                startOffsetChoice.Focus();
                return;
            }
            if (endOffsetChoice.Visibility == Visibility.Visible && endOffsetChoice.SelectedItem is null)
            {
                validationMessage.Text = "終了時刻が夏時間の切替で重複しています。該当する時刻を選択してください。";
                endOffsetChoice.Focus();
                return;
            }

            window.DialogResult = true;
        }

        save.Click += (_, _) => SaveIfValid();
        cancel.Click += (_, _) => closeGuard.Cancel();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.S && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            {
                SaveIfValid();
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.Escape)
            {
                closeGuard.Cancel();
                e.Handled = true;
            }
        };
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        window.Loaded += (_, _) =>
        {
            hasUnsavedChanges = false;
            title.Focus();
        };

        var accepted = false;
        var shouldRestoreOwner = hideOwner();
        try
        {
            accepted = window.ShowDialog() == true;
        }
        finally
        {
            if (shouldRestoreOwner)
            {
                showOwner();
            }
        }

        if (!accepted)
        {
            return null;
        }

        UpdateEndDateFromCount();
        var appReminderValues = appReminderEditor.GetValues();
        var googleEmailReminderValues = googleEmailReminderEditor.GetValues();
        return new ScheduleEditorResult(
            calendar.SelectedValue?.ToString() ?? request.CalendarId,
            color.SelectedValue?.ToString(),
            startDate.SelectedDate ?? request.StartDate,
            endDate.SelectedDate ?? startDate.SelectedDate ?? request.StartDate,
            startTime.Text,
            endTime.Text,
            isAllDay.IsChecked == true,
            FirstOrDefaultOrNull(appReminderValues),
            appReminderValues.Count > 0,
            googleEmailReminderValues.Count > 0,
            location.Text,
            title.Text,
            description.Text,
            appReminderValues,
            googleEmailReminderValues,
            startOffsetChoice.SelectedValue is TimeSpan startOffset ? startOffset : null,
            endOffsetChoice.SelectedValue is TimeSpan endOffset ? endOffset : null);
    }

    private static IReadOnlyList<int> ResolveReminderValues(IReadOnlyList<int>? configured, bool enabled, int? fallback)
    {
        var values = CalendarEvent.NormalizeReminderMinutes(configured);
        if (values.Count > 0)
        {
            return values;
        }

        return enabled && fallback is int minutes ? [minutes] : [];
    }

    private static int? FirstOrDefaultOrNull(IReadOnlyList<int> values) => values.Count == 0 ? null : values[0];

    private static ComboBox CreateEditableHistoryComboBox(string text, IReadOnlyList<string> history)
    {
        var comboBox = new ComboBox
        {
            ItemsSource = history,
            Text = text
        };
        EditableHistoryComboBoxBehavior.Attach(comboBox);
        return comboBox;
    }

    private sealed class ReminderListEditor
    {
        private readonly IReadOnlyList<ReminderOption> _options;
        private readonly StackPanel _rows = new();
        private readonly List<ComboBox> _combos = [];
        private readonly CheckBox _enabled;

        public ReminderListEditor(string title, IReadOnlyList<int> values, IEnumerable<ReminderOption> options)
        {
            _options = options.Where(item => item.MinutesBeforeStart is not null).ToArray();
            _enabled = new CheckBox
            {
                Content = title,
                IsChecked = values.Count > 0,
                Margin = new Thickness(0, 0, 0, 4)
            };
            Root = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            Root.Children.Add(_enabled);
            Root.Children.Add(_rows);
            var addButton = new Button
            {
                Content = "追加",
                Width = 64,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 0)
            };
            addButton.Click += (_, _) =>
            {
                AddRow(DefaultMinutes);
                Changed?.Invoke();
            };
            Root.Children.Add(addButton);
            _enabled.Checked += (_, _) =>
            {
                SetRowsEnabled(true);
                Changed?.Invoke();
            };
            _enabled.Unchecked += (_, _) =>
            {
                SetRowsEnabled(false);
                Changed?.Invoke();
            };

            IEnumerable<int> initialValues = values.Count == 0 ? [DefaultMinutes] : values;
            foreach (var minutes in initialValues)
            {
                AddRow(minutes);
            }

            SetRowsEnabled(_enabled.IsChecked == true);
        }

        public StackPanel Root { get; }

        public event Action? Changed;

        public IReadOnlyList<int> GetValues()
        {
            if (_enabled.IsChecked != true)
            {
                return [];
            }

            return CalendarEvent.NormalizeReminderMinutes(_combos.Select(combo => combo.SelectedValue).OfType<int>());
        }

        private int DefaultMinutes => _options.FirstOrDefault(item => item.MinutesBeforeStart == 10)?.MinutesBeforeStart ?? _options.FirstOrDefault()?.MinutesBeforeStart ?? 0;

        private void AddRow(int selectedMinutes)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var remove = new Button
            {
                Content = "-",
                Width = 28,
                MinWidth = 28,
                Margin = new Thickness(4, 0, 0, 0)
            };
            var combo = new ComboBox
            {
                ItemsSource = _options,
                DisplayMemberPath = nameof(ReminderOption.Label),
                SelectedValuePath = nameof(ReminderOption.MinutesBeforeStart),
                SelectedValue = selectedMinutes,
                MinWidth = 150
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(combo);
            remove.Click += (_, _) =>
            {
                if (_combos.Count <= 1)
                {
                    combo.SelectedValue = DefaultMinutes;
                    return;
                }

                _combos.Remove(combo);
                _rows.Children.Remove(row);
                UpdateRemoveDescriptions();
                Changed?.Invoke();
            };
            combo.SelectionChanged += (_, _) => Changed?.Invoke();
            _combos.Add(combo);
            _rows.Children.Add(row);
            UpdateRemoveDescriptions();
            SetRowsEnabled(_enabled.IsChecked == true);
        }

        private void UpdateRemoveDescriptions()
        {
            var index = 0;
            foreach (DockPanel row in _rows.Children)
            {
                if (row.Children[0] is not Button button) continue;
                var description = _rows.Children.Count == 1
                    ? "通知時間を既定値に戻す。通知をオフにするにはチェックを外してください"
                    : $"{++index}件目の通知を削除";
                button.ToolTip = description;
                System.Windows.Automation.AutomationProperties.SetName(button, description);
            }
        }

        private void SetRowsEnabled(bool enabled)
        {
            _rows.IsEnabled = enabled;
        }
    }

    private static ComboBox TimeComboBox(string selected)
    {
        var combo = new ComboBox
        {
            IsEditable = true,
            IsTextSearchEnabled = true,
            Text = selected,
            ItemsSource = TimeChoices().ToArray()
        };
        TextEditingBehavior.Attach(combo);
        combo.LostKeyboardFocus += (_, _) => combo.Text = NormalizeTimeText(combo.Text);
        return combo;
    }

    private static Button ShortcutButton(string text, Action action)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 54,
            Height = 24,
            Padding = new Thickness(6, 0, 6, 0),
            Margin = new Thickness(0, 0, 4, 0)
        };
        button.Click += (_, _) => action();
        return button;
    }

    internal static int NormalizeDayCount(string? value, int fallback, int maximum)
    {
        maximum = Math.Max(1, maximum);
        fallback = Math.Clamp(fallback, 1, maximum);
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
            ? Math.Clamp(days, 1, maximum)
            : fallback;
    }

    internal static string NormalizeTimeText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value ?? "";
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 4
            && trimmed.All(char.IsDigit)
            && int.TryParse(trimmed[..2], out var compactHour)
            && int.TryParse(trimmed[2..], out var compactMinute)
            && compactHour is >= 0 and <= 23
            && compactMinute is >= 0 and <= 59)
        {
            return $"{compactHour:00}:{compactMinute:00}";
        }

        if (TimeSpan.TryParseExact(
            trimmed,
            ["h\\:mm", "hh\\:mm"],
            CultureInfo.InvariantCulture,
            out var time)
            && time.Days == 0
            && time.Hours is >= 0 and <= 23
            && time.Minutes is >= 0 and <= 59
            && time.Seconds == 0)
        {
            return $"{time.Hours:00}:{time.Minutes:00}";
        }

        return value;
    }

    internal static bool TryValidateInput(
        string? title,
        DateTime? startDate,
        DateTime? endDate,
        bool isAllDay,
        string? startTime,
        string? endTime,
        out string error,
        out ScheduleValidationField field)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            error = "件名を入力してください。";
            field = ScheduleValidationField.Title;
            return false;
        }

        if (startDate is null)
        {
            error = "開始日を入力してください。";
            field = ScheduleValidationField.StartDate;
            return false;
        }

        if (endDate is null || endDate.Value.Date < startDate.Value.Date)
        {
            error = "終了日は開始日以降にしてください。";
            field = ScheduleValidationField.EndDate;
            return false;
        }

        if (isAllDay)
        {
            error = "";
            field = ScheduleValidationField.Title;
            return true;
        }

        if (!TryParseTimeOfDay(startTime, out var start))
        {
            error = "開始時刻を HH:mm 形式で入力してください。";
            field = ScheduleValidationField.StartTime;
            return false;
        }

        if (!TryParseTimeOfDay(endTime, out var end))
        {
            error = "終了時刻を HH:mm 形式で入力してください。";
            field = ScheduleValidationField.EndTime;
            return false;
        }

        if (startDate.Value.Date == endDate.Value.Date && end <= start)
        {
            error = "終了時刻は開始時刻より後にしてください。";
            field = ScheduleValidationField.EndTime;
            return false;
        }

        error = "";
        field = ScheduleValidationField.Title;
        return true;
    }

    internal static bool TryCreateEndTimeFromDuration(string? startTime, TimeSpan duration, out string endTime)
    {
        return TryCreateEndTimeFromDuration(startTime, duration, out endTime, out _);
    }

    internal static bool TryCreateEndTimeFromDuration(
        string? startTime,
        TimeSpan duration,
        out string endTime,
        out int dayOffset)
    {
        endTime = startTime ?? "";
        dayOffset = 0;
        var normalized = NormalizeTimeText(startTime);
        if (!TimeSpan.TryParseExact(
                normalized,
                "hh\\:mm",
                CultureInfo.InvariantCulture,
                out var start)
            || start.Days != 0
            || start.Hours is < 0 or > 23
            || start.Minutes is < 0 or > 59
            || start.Seconds != 0)
        {
            return false;
        }

        var end = start.Add(duration);
        dayOffset = end.Days;
        endTime = $"{end.Hours:00}:{end.Minutes:00}";
        return true;
    }

    internal static bool TryShiftEndTimeForStartChange(
        string? previousStartTime,
        string? updatedStartTime,
        string? currentEndTime,
        out string endTime)
    {
        return TryShiftEndTimeForStartChange(
            previousStartTime,
            updatedStartTime,
            currentEndTime,
            out endTime,
            out _);
    }

    internal static bool TryShiftEndTimeForStartChange(
        string? previousStartTime,
        string? updatedStartTime,
        string? currentEndTime,
        out string endTime,
        out int dayOffset)
    {
        endTime = currentEndTime ?? "";
        dayOffset = 0;
        if (!TryParseTimeOfDay(previousStartTime, out var previousStart)
            || !TryParseTimeOfDay(updatedStartTime, out var updatedStart)
            || !TryParseTimeOfDay(currentEndTime, out var currentEnd))
        {
            return false;
        }

        var minutesInDay = (int)TimeSpan.FromDays(1).TotalMinutes;
        var shiftedTotalMinutes = (int)currentEnd.TotalMinutes + (int)(updatedStart - previousStart).TotalMinutes;
        dayOffset = (int)Math.Floor(shiftedTotalMinutes / (double)minutesInDay);
        var shiftedMinutes = shiftedTotalMinutes - dayOffset * minutesInDay;

        endTime = $"{shiftedMinutes / 60:00}:{shiftedMinutes % 60:00}";
        return true;
    }

    private static bool TryParseTimeOfDay(string? value, out TimeSpan time)
    {
        return TimeSpan.TryParseExact(
            NormalizeTimeText(value),
            "hh\\:mm",
            CultureInfo.InvariantCulture,
            out time)
            && time.Days == 0
            && time.Hours is >= 0 and <= 23
            && time.Minutes is >= 0 and <= 59
            && time.Seconds == 0;
    }

    private static IEnumerable<string> TimeChoices()
    {
        for (var hour = 0; hour < 24; hour++)
        {
            for (var minute = 0; minute < 60; minute += 30)
            {
                yield return $"{hour:00}:{minute:00}";
            }
        }
    }

    private static ComboBox CreateOffsetChoiceCombo() => new()
    {
        MinWidth = 180,
        Visibility = Visibility.Collapsed,
        SelectedValuePath = nameof(AmbiguousOffsetChoice.Offset),
        DisplayMemberPath = nameof(AmbiguousOffsetChoice.Label)
    };

    private static StackPanel AmbiguousOffsetPanel(ComboBox combo, string label)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 8, 8), Visibility = Visibility.Collapsed };
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 3) });
        panel.Children.Add(combo);
        combo.Tag = panel;
        return panel;
    }

    private static void UpdateAmbiguousOffsetChoice(
        ComboBox combo, DateTime date, string timeText, string? timeZoneId, TimeSpan? preferredOffset, bool isAllDay)
    {
        if (isAllDay || !TryParseTimeOfDay(timeText, out var time))
        {
            combo.Visibility = Visibility.Collapsed;
            if (combo.Tag is FrameworkElement hiddenPanel) hiddenPanel.Visibility = Visibility.Collapsed;
            combo.ItemsSource = null;
            return;
        }

        var candidates = GoogleCalendarTimeZone.GetDateTimeOffsetCandidates(date.Date.Add(time), timeZoneId);
        if (candidates.Count != 2)
        {
            combo.Visibility = Visibility.Collapsed;
            if (combo.Tag is FrameworkElement hiddenPanel) hiddenPanel.Visibility = Visibility.Collapsed;
            combo.ItemsSource = null;
            return;
        }

        var selectedOffset = combo.SelectedValue is TimeSpan current ? current : preferredOffset;
        var choices = candidates.Select((candidate, index) => new AmbiguousOffsetChoice(
            candidate.Offset,
            $"{index + 1}回目（UTC{(candidate.Offset < TimeSpan.Zero ? "-" : "+")}{candidate.Offset.Duration():hh\\:mm}）"))
            .ToArray();
        combo.ItemsSource = choices;
        combo.Visibility = Visibility.Visible;
        if (combo.Tag is FrameworkElement visiblePanel) visiblePanel.Visibility = Visibility.Visible;
        combo.SelectedValue = choices.Any(choice => choice.Offset == selectedOffset)
            ? selectedOffset
            : null;
    }

    private sealed record AmbiguousOffsetChoice(TimeSpan Offset, string Label);
}

internal enum ScheduleValidationField
{
    Title,
    StartDate,
    EndDate,
    StartTime,
    EndTime
}

internal sealed record ScheduleEditorRequest(
    bool IsNew,
    DateTime StartDate,
    DateTime EndDate,
    string StartTime,
    string EndTime,
    bool IsAllDay,
    int? ReminderMinutesBeforeStart,
    bool IsAppReminderEnabled,
    bool IsGoogleEmailReminderEnabled,
    string Location,
    string CalendarId,
    string? ColorId,
    string Title,
    string Description,
    IReadOnlyList<string> LocationHistory,
    IReadOnlyList<string> TitleHistory,
    IEnumerable<GoogleCalendarSelectionItem> AvailableCalendars,
    IEnumerable<ReminderOption> ReminderOptions,
    string GoogleEmailReminderDisplayText,
    IReadOnlyList<int>? AppReminderMinutesBeforeStart = null,
    IReadOnlyList<int>? GoogleEmailReminderMinutesBeforeStart = null,
    string? StartTimeZoneId = null,
    string? EndTimeZoneId = null,
    TimeSpan? PreferredStartOffset = null,
    TimeSpan? PreferredEndOffset = null);

internal sealed record ScheduleEditorResult(
    string CalendarId,
    string? ColorId,
    DateTime StartDate,
    DateTime EndDate,
    string StartTime,
    string EndTime,
    bool IsAllDay,
    int? ReminderMinutesBeforeStart,
    bool IsAppReminderEnabled,
    bool IsGoogleEmailReminderEnabled,
    string Location,
    string Title,
    string Description,
    IReadOnlyList<int>? AppReminderMinutesBeforeStart = null,
    IReadOnlyList<int>? GoogleEmailReminderMinutesBeforeStart = null,
    TimeSpan? StartOffset = null,
    TimeSpan? EndOffset = null);
